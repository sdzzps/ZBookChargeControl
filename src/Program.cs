using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Forms = System.Windows.Forms;
using static ZBookChargeControl.Language;

namespace ZBookChargeControl;

internal static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        Log.Enabled=args.Contains("--log",StringComparer.OrdinalIgnoreCase);
#if QA
        if(args.Contains("--probe-power")) {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            ChargeTray.ProbePower();
            return;
        }
#endif
        const string name=@"Global\ZBookChargeControl.Tray";
        try {
            if(Mutex.TryOpenExisting(name,out var previous)) { previous.Dispose(); return; }
            using var id=WindowsIdentity.GetCurrent();
            bool admin=new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            if(!admin && !args.Contains("--monitor")) {
                try {
                    string switches=string.Join(" ",args.Where(a=>a is "--log" or "--settings" or "--battery"));
                    using var elevated=Process.Start(new ProcessStartInfo(Environment.ProcessPath,switches)
                        {UseShellExecute=true,Verb="runas"});
                    if(elevated!=null) return;
                } catch(System.ComponentModel.Win32Exception e) { Log.Write(e.Message); }
            }
            using var mutex=new Mutex(false,name,out bool first);
            if(!first) return;
            Log.Write("启动");
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Language.Apply(Options.Load().Language);
            Application.Start(_=>{
                var queue=DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(queue));
                try { new TrayApp(admin && !args.Contains("--monitor")); }
                catch(Exception e) { Log.Write(e.ToString()); throw; }
            });
        } catch(UnauthorizedAccessException) {
            Log.Write("已有受保护的全局实例或访问被拒绝");
        } catch(Exception ex) {
            Log.Write(ex.ToString());
            Forms.MessageBox.Show(UiMessage.From(ex).ToString(),ChargeTray.AppName);
        }
    }
}

public sealed partial class TrayApp : Application
{
    // Keep the dispatcher alive when the last visible window is destroyed.
    Window lifetime;
    ChargeTray tray;
    readonly bool control;
    public TrayApp(bool admin)
    {
        control=admin;
        Language.ApplyToWinUI();
        UnhandledException+=(_,e)=>Log.Write(e.Exception.ToString());
        InitializeComponent();
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try {
            // Some unpackaged single-file installs resolve the WinUI framework
            // resources but do not load the application's merged dictionary.
            if(Resources.MergedDictionaries.Count==0)
                Resources.MergedDictionaries.Add(new Microsoft.UI.Xaml.Controls.XamlControlsResources());
            lifetime=new Window();
            tray=new ChargeTray(control);
            lifetime.Closed+=(_,_)=>tray.Dispose();
        } catch(Exception e) { Log.Write(e.ToString()); throw; }
    }
}

internal sealed partial class ChargeTray : IDisposable
{
    public const string AppName="ZBook Charge Control";
    readonly Forms.NotifyIcon icon=new();
    readonly ShellMenu menu;
    readonly DispatcherQueueTimer timer;
    readonly DispatcherQueueTimer leftClick;
    readonly bool enabled;
    readonly object hardware=new();
#if QA
    Controller controllerForTest;
    Controller controller=>controllerForTest;
#else
    readonly Controller controller=new(new HpCharger());
#endif
    internal Options Settings {get;private set;}=Options.Load();
    internal Power State {get;private set;}
    internal readonly History History=new();
    internal bool Paused {get;private set;}
    internal UiMessage Error {get;private set;}
    internal UiMessage BiosWarning {get;private set;}
    bool checkBios;
    internal string Status {get;private set;}="";
    internal Details Info {get;private set;}
    internal bool Busy {get;private set;}
    Dashboard window;
    bool menuOpen, running, pending, check, detailPending, exiting;
    int leftPressClicks;
    long leftMenuDue;
    volatile bool ending;
    long nextRead, nextControl, nextSample, nextDetail, nextCheck;
    long rateTime;
    Power recentRate;
    static readonly UiMessage Conflict=new("HP 显示暂停，系统仍报告充电，请检查电源状态",
        "HP reports charging paused, but Windows still reports charging");
    readonly WarningFilter warning=new();
    Icon image;
    string imageKey;
    UiMessage lastHint;
    readonly DispatcherQueue queue=DispatcherQueue.GetForCurrentThread();
    internal ChargeTray(bool admin)
    {
        enabled=admin;
#if QA
        Settings=new Options();
        Language.Apply(Settings.Language);
        Language.ApplyToWinUI();
        enabled=true;
        controllerForTest=new(new TestCharger());
#else
        checkBios=enabled;
#endif
        menu=new ShellMenu(EndSession);
        menu.PowerChanged+=PowerChange;
        menu.SettingsChanged+=UpdateDisplayLanguage;
        leftClick=queue.CreateTimer();
        leftClick.IsRepeating=false;
        leftClick.Tick+=ShowPendingTrayMenu;
        icon.MouseDown+=TrayMouseDown;
        icon.MouseUp+=TrayMouseUp;
        icon.BalloonTipClicked+=(_,_)=>Open(0);
        timer=queue.CreateTimer();
        timer.IsRepeating=false;
        timer.Tick+=(_,_)=>Tick();
        Render();
        icon.Visible=true;
        queue.TryEnqueue(()=>Refresh(true));
#if QA
        queue.TryEnqueue(RunTest);
#else
        var args=Environment.GetCommandLineArgs();
        if(args.Contains("--settings") || args.Contains("--battery"))
            queue.TryEnqueue(()=>Open(args.Contains("--battery")?1:0));
#endif
    }

    void PowerChange(bool resume) {
        recentRate=null;
        if(resume) {History.Break();ClearWarning();}
        nextCheck=Environment.TickCount64+3500;
        Refresh(true);
    }
    void Schedule()
    {
        if(ending || exiting || running) return;
        long due=nextRead;
        if(nextCheck!=0) due=Math.Min(due,nextCheck);
        if(warning.Due!=0) due=Math.Min(due,warning.Due);
        if(Settings.Stats) due=Math.Min(due,nextSample);
        if(!detailPending && window?.ShowingInfo==true) due=Math.Min(due,nextDetail);
        timer.Stop();
        timer.Interval=TimeSpan.FromMilliseconds(Math.Max(100,due-Environment.TickCount64));
        timer.Start();
    }
    void Tick()
    {
        if(ending || exiting) return;
        long now=Environment.TickCount64;
        if(now>=nextCheck && nextCheck!=0) {nextCheck=0;Refresh(true);return;}
        if(warning.Due!=0 && now>=warning.Due) {Refresh(true);return;}
        if(now>=nextRead || (Settings.Stats && now>=nextSample)) Refresh(false);
        if(window?.ShowingInfo==true && now>=nextDetail) ReadInfo();
        Schedule();
    }
    internal void Change(Options value,bool retry=false)
    {
        if(ending || exiting) return;
        var old=Settings;
        if(old==value && !retry) return;
        if(retry || old.Limit!=value.Limit || old.Target!=value.Target) ClearWarning();
        if(!value.Stats) History.Clear();
        if(value.Stats!=old.Stats) nextSample=0;
        Settings=value;
#if !QA
        SaveSettings();
#endif
        Log.Write($"模式={value.Mode} 目标={value.Target} 统计={value.Stats}");
        Refresh(retry || old.Limit!=value.Limit || old.Target!=value.Target);
    }

    internal void SetLanguage(DisplayLanguage preference)
    {
        if(ending || exiting || Settings.Language==preference) return;
        Settings=Settings with {Language=preference};
        UpdateDisplayLanguage();
#if !QA
        SaveSettings();
#endif
    }

    void SaveSettings()
    {
        try { Settings.Save(); }
        catch(Exception e) {
            Log.Write(e.ToString());
            Hint(L("设置未能保存", "Could not save settings"), UiMessage.From(e).ToString());
        }
    }

    void UpdateDisplayLanguage()
    {
        if(ending || !Language.Apply(Settings.Language)) return;
        Language.ApplyToWinUI();
        window?.UpdateLanguage();
        Render();
    }
    internal void ViewChanged() {
        Info=null;
        nextDetail=0;
        Refresh(false);
        if(window?.ShowingInfo==true) ReadInfo();
    }
    async void ReadInfo()
    {
        if(detailPending || ending || exiting || window?.ShowingInfo!=true) return;
        detailPending=true;
        var owner=window;
        try {
            var data=await Task.Run(()=>{lock(hardware) return Details.Read();});
            if(window==owner && owner.ShowingInfo && !ending) {
                Info=data;
                if(State!=null) State=State.WithRate(data);
                owner.Update();
            }
        } catch(Exception e) { Log.Write(e.Message); }
        finally { detailPending=false; nextDetail=Environment.TickCount64+10000; Schedule(); }
    }

    void Hint(string title,string message)
    {
        Log.Write(title+" "+message);
        icon.ShowBalloonTip(5000,title,message,Forms.ToolTipIcon.Warning);
    }
    internal void Retry()
    {
#if !QA
        checkBios=enabled && BiosWarning!=null;
#endif
        ClearWarning();
        Refresh(true);
    }
    void ClearWarning()
    {
        warning.Clear();
        Error=null;
        lastHint=null;
    }
    static UiMessage ControlError(UiMessage reason) => new("充电控制未确认 · "+reason.Chinese,
        "Charge control unconfirmed · "+reason.English);

    void CheckWarning(UiMessage reason)
    {
        if(!warning.Observe(reason,Environment.TickCount64)) return;
        Error=ControlError(reason);
        if(lastHint==Error) return;
        lastHint=Error;
        Hint(L("请检查充电状态", "Check charging status"), Error.ToString());
    }

    // Coalesce notifications. An in-flight write is always followed by the latest request.
    internal async void Refresh(bool force)
    {
        if(ending) return;
        check|=force;
        if(running) {pending=true;return;}
        running=true;
        try {
            do {
                pending=false;
                bool sync=check;
                check=false;
                var options=Settings;
                bool exit=exiting;
                long now=Environment.TickCount64;
                nextRead=now+(window?.NeedsLiveData==true ? 3000 : options.Limit ? 10000 : 30000);
                try {
                    if(checkBios && !exit) {
                        checkBios=false;
                        Busy=true;
                        Render();
                        try {
                            bool changed=await Task.Run(()=>{lock(hardware) return !ending && BatteryMode.Ensure();});
                            BiosWarning=null;
                            Log.Write(changed?"BIOS 已切换并确认最大续航":"BIOS 已是最大续航");
                            if(changed) nextCheck=Environment.TickCount64+3500;
                        } catch(Exception ex) {
                            var reason=UiMessage.From(ex);
                            BiosWarning=new("BIOS 电池模式未确认 · "+reason.Chinese+"。限充仍按 Windows 电量执行。",
                                "BIOS battery mode unconfirmed · "+reason.English+". Charging limits use the battery level reported by Windows.");
                            Log.Write(ex.ToString());
                        }
                        if(ending) return;
                        if(pending) {check=true;continue;}
                        now=Environment.TickCount64;
                    }
                    if(!exit) {
                        var p=Power.Read();
#if QA
                        reads++;
#endif
                        if(State==null || State.Online!=p.Online) {
                            sync=true; History.Break();recentRate=null;
                            if(State!=null) ClearWarning();
                        }
                        if(p.NeedsFallback && (window?.NeedsLiveData==true || (options.Stats && now>=nextSample))) {
                            if(recentRate!=null && now-rateTime<1500 && recentRate.Online==p.Online &&
                                recentRate.Discharging==p.Discharging && recentRate.Charging==p.Charging) {
                                p=p with { Watts=recentRate.Watts };
                            } else {
                                var raw=p;
                                p=await Task.Run(()=>{lock(hardware) return raw.ReadFallback();});
                                if(ending) return;
                                if(pending) {check|=sync;continue;}
                                recentRate=p;
                                rateTime=now;
                            }
                        }
                        State=p;
                        if (options.Stats && now>=nextSample) {
                            History.Add(now,p.Watts);
                            nextSample=now+5000;
                        }
                        bool transition=Controller.WantPause(options,p,Paused)!=Paused;
                        if(warning.Reason==Conflict && (!p.Charging || !Paused || !p.Online)) ClearWarning();
                        if(warning.Reason==null && (transition || (Paused && p.Charging))) sync=true;
                        if(Log.Enabled) Log.Write($"AC={p.Online} 电量={p.Percent:F2} 功率={p.Watts:F2} W 暂停={Paused}");
                    }
                    if(!enabled) {
                        warning.Clear();
                        Error=new("只读模式。请以管理员身份重新启动以控制充电。",
                            "Read-only mode. Restart as administrator to control charging.");
                    }
                    else if(sync || exit || (now>=nextControl && (options.Limit || Error!=null))) {
                        Busy=true;
                        Render();
                        var sample=State;
                        bool wasPaused=Paused;
                        Paused=await Task.Run(()=>{
                            lock(hardware) {
                                if(ending) return false;
                                return controller.Sync(options,sample,exit);
                            }
                        });
                        nextControl=Environment.TickCount64+60000;
                        if(wasPaused!=Paused) nextRead=0;
                        if(!exit && wasPaused && Paused && sample.Online && sample.Charging) CheckWarning(Conflict);
                        else ClearWarning();
                    }
                    if(exit && !ending) {Finish();return;}
                } catch(Exception e) {
                    if(nextSample<=now) nextSample=now+5000;
                    Log.Write(e.ToString());
                    nextControl=Environment.TickCount64+60000;
                    if(exit) {
                        var reason=UiMessage.From(e);
                        Error=ControlError(reason);
                        exiting=false;
                        if (!controller.MayBePaused && !Paused) { Finish();return; }
                        string exitMessage=L("无法确认已恢复自动充电。退出后可能仍暂停充电，重新插拔电源可能恢复。\n\n",
                            "Automatic charging could not be confirmed. Charging may stay paused after exit. Reconnecting AC power may restore it.\n\n")
                            +reason+L("\n\n仍要退出吗？", "\n\nExit anyway?");
                        if(Forms.MessageBox.Show(exitMessage,AppName,Forms.MessageBoxButtons.YesNo,Forms.MessageBoxIcon.Warning,
                            Forms.MessageBoxDefaultButton.Button2)==Forms.DialogResult.Yes) {Finish();return;}
                    } else CheckWarning(UiMessage.From(e));
                } finally { Busy=false; }
                if(!ending) Render();
            } while(pending && !ending);
        } finally {running=false; Schedule();}
    }
    void Render()
    {
        var (resource,text)=State==null ? ("Full",L("正在读取", "Reading battery")) : Controller.Display(Settings,State,Paused && Error==null);
        Status=exiting ? L("正在恢复自动充电", "Restoring automatic charging") :
            Busy || warning.Due!=0 ? L("正在核对充电状态", "Checking charging status") :
            Error==null ? text : enabled ? L("控制未确认", "Control unconfirmed") : L("只读监测", "Read-only monitoring");
        icon.Text=Settings.Mode+" · "+Status;
        int size=menu.TrayIconSize();
        if(imageKey!=resource+size) {
            using var stream=typeof(ChargeTray).Assembly.GetManifestResourceStream(resource+".ico");
            var next=new Icon(stream,size,size);
            icon.Icon=next;
            image?.Dispose();
            image=next;imageKey=resource+size;
        }
        window?.Update();
    }
    void TrayMouseDown(object sender, Forms.MouseEventArgs e)
    {
        if(e.Button!=Forms.MouseButtons.Left || menuOpen || ending || exiting) return;

        // The shell identifies double-clicks on the second press. Cancel the
        // single-click timer now and wait for release before moving focus.
        leftMenuDue=0;
        leftClick.Stop();
        leftPressClicks=e.Clicks;
    }

    void TrayMouseUp(object sender, Forms.MouseEventArgs e)
    {
        if(menuOpen || ending || exiting) return;

        if(e.Button==Forms.MouseButtons.Right) {
            leftMenuDue=0;
            leftClick.Stop();
            leftPressClicks=0;
            ShowMenu();
            return;
        }

        if(e.Button!=Forms.MouseButtons.Left) return;
        int clicks=leftPressClicks;
        leftPressClicks=0;
        if(clicks==2) {
            Open(0);
        } else if(clicks==1) {
            int delay=Forms.SystemInformation.DoubleClickTime;
            leftMenuDue=Environment.TickCount64+delay;
            leftClick.Interval=TimeSpan.FromMilliseconds(delay);
            leftClick.Start();
        }
    }

    void ShowPendingTrayMenu(DispatcherQueueTimer sender, object args)
    {
        if(leftMenuDue==0) return;
        long remaining=leftMenuDue-Environment.TickCount64;
        if(remaining>0) {
            sender.Interval=TimeSpan.FromMilliseconds(remaining);
            sender.Start();
            return;
        }
        leftMenuDue=0;
        ShowMenu();
    }
    void ShowMenu()
    {
        if(menuOpen || ending || exiting) return;
        menuOpen=true;
        uint action;
        try {
            Render();
            action=menu.Show(Settings.Mode,Status,Settings.Limit,Settings.Target,Busy);
        } finally { menuOpen=false; }
        switch(action) {
            case ShellMenu.Limit: Change(Settings with { Limit=true },true); break;
            case ShellMenu.Full: Change(Settings with { Limit=false },true); break;
            case ShellMenu.Settings: Open(0); break;
            case ShellMenu.Information: Open(1); break;
            case ShellMenu.Exit: RequestExit(); break;
        }
    }
    void Open(int tab)
    {
        try {
            UpdateDisplayLanguage();
            if(window==null) {
                window=new Dashboard(this);
                window.Closed+=(_,_)=>{window=null;Info=null;};
            }
            window.ShowTab(tab);
            ViewChanged();
        } catch(Exception e) {
            Log.Write(e.ToString());
            Hint(L("无法打开窗口", "Could not open the window"), UiMessage.From(e).ToString());
        }
    }
    void RequestExit() { exiting=true; Refresh(true); }
    void EndSession()
    {
        if(ending || !enabled) return;
        ending=true;
        try {
            Task.Run(()=>{lock(hardware) {if(controller.MayBePaused) controller.Sync(Settings,State,true);}}).Wait(1900);
        } catch(Exception e) {Log.Write(e.Message);}
    }
    void Finish()
    {
        ending=true;
        Dispose();
        Application.Current.Exit();
    }
    public void Dispose()
    {
        if(!icon.Visible && image==null) return;
        timer.Stop();
        leftMenuDue=0;
        leftClick.Stop();
        window?.Close();
        icon.Visible=false;
        icon.Dispose();
        image?.Dispose();
        image=null;
        menu.Dispose();
    }
}

