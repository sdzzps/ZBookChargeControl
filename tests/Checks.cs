using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ZBookChargeControl;

internal sealed partial class ChargeTray
{
    sealed class TestCharger : ICharger
    {
        public int Value;
        public int Read()=>Value;
        public void Set(bool pause)=>Value=pause?4:0;
    }
    int reads;
    internal static void ProbePower()
    {
        string file=Path.Combine(AppContext.BaseDirectory,"probe.txt");
        using var log=new StreamWriter(file,false){AutoFlush=true};
        for(int i=0;i<4;i++) {
            var b=Windows.Devices.Power.Battery.AggregateBattery.GetReport();
            var s=Power.SystemBattery();
            var p=Power.Read().ReadFallback();
            var wmi=Details.One("BatteryStatus",r=>$"charging={r["ChargeRate"]} discharging={r["DischargeRate"]}");
            log.WriteLine($"{DateTime.Now:HH:mm:ss} WinRT={b.Status} {b.ChargeRateInMilliwatts?.ToString()??"null"} mW; NT AC={s.AC} discharging={s.Discharging} rate={s.Rate} mW; WMI {wmi}; app={p.Watts?.ToString()??"null"} W");
            if(i<3) System.Threading.Thread.Sleep(2000);
        }
    }
    static void Assert(bool ok,string name) { if(!ok) throw new Exception(name); }
    static void CheckPolicy()
    {
        var hp=new TestCharger();
        var c=new Controller(hp);
        var o=new Options(true);
        var p=new Power(true,true,false,79.9,39950,50000,60000,20);
        Assert(!c.Sync(o,p),"below");
        Assert(c.Sync(o,p with {Percent=80}),"target");
        Assert(c.Sync(o,p with {Percent=78.1}),"hold");
        Assert(!c.Sync(o,p with {Percent=78}),"resume");
        Assert(c.Sync(o,p with {Percent=91}),"high");
        Assert(!c.Sync(o,p,true) && hp.Value==0,"exit");
        hp.Value=255;
        try {c.Sync(o,p);throw new Exception("unknown");}catch(InvalidOperationException){}
        Assert(hp.Value==255,"unknown write");
        string Icon(Power state,bool pause=false,bool limit=true)=>Controller.Display(o with {Limit=limit},state,pause).Icon;
        Assert(Icon(p)=="Approach" && Icon(p,false,false)=="Full" && Icon(p with {Online=false})=="Drain"
            && Icon(p with {Percent=100,Charging=false},false,false)=="Charged"
            && Icon(p with {Percent=82},true)=="Held" && Icon(p with {Percent=83},true)=="Eco","icons");
        var h=new History();
        for(int i=0;i<=360;i++) h.Add(i*5000,i);
        Assert(h.Average==354.5 && h.Points.Count==361,"window");
        Assert(h.Estimate(p,100,false).StartsWith(Language.L("约","About")),"estimate");
        h.Clear();Assert(h.Average==null && h.Points.Count==0,"clear");
        var drain=p with {Online=false,Charging=false,Discharging=true,Watts=null};
        var packet=new Details {Voltage=11944,Current=-2910,Nominal=11550};
        Assert(drain.WithRate(packet).Watts==-34.75704 && p.WithRate(packet)==p,"signed watts");
        h.Add(0,drain.WithRate(packet).Watts);
        h.Add(5000,-30);
        Assert(h.Average is < -32 and > -33,"negative mean");
        packet.Current=2000;
        Assert(drain.WithRate(packet).Watts==null,"reject stale current");

        var gate=new WarningFilter();
        var charge=new UiMessage("充电","charge");
        var other=new UiMessage("其他","other");
        Assert(!gate.Observe(charge,0) && !gate.Observe(charge,25) &&
            !gate.Observe(charge,5000) && !gate.Observe(charge,9999),"ignore burst");
        gate.Clear();
        Assert(!gate.Observe(charge,11000) && !gate.Observe(other,16000) &&
            !gate.Observe(other,21000) && gate.Observe(other,26000),"confirm persistent error");
        int writes=0;
        var bios=new BatteryMode.Setting("previous",[BatteryMode.Duration],false);
        void Apply(){writes++;bios=bios with {Value=BatteryMode.Duration};}
        Assert(BatteryMode.Ensure(()=>bios,Apply) && !BatteryMode.Ensure(()=>bios,Apply) && writes==1,"BIOS idempotence");
        bios=new("other",[],false);
        try {BatteryMode.Ensure(()=>bios,Apply);throw new Exception("unsupported");}catch(InvalidOperationException){}
        Assert(writes==1,"BIOS unsupported");
        bios=new("previous",[BatteryMode.Duration],false);
        try {BatteryMode.Ensure(()=>bios,()=>writes++);throw new Exception("readback");}catch(InvalidOperationException){}
        Assert(writes==2,"BIOS readback");
    }

    static void CheckLanguage()
    {
        Assert(Language.Resolve(DisplayLanguage.System,"zh-TW")=="zh-CN" &&
            Language.Resolve(DisplayLanguage.System,"en-GB")=="en-US" &&
            Language.Resolve(DisplayLanguage.System,"ja-JP")=="en-US" &&
            Language.Resolve(DisplayLanguage.English,"zh-CN")=="en-US" &&
            Language.Resolve(DisplayLanguage.Chinese,"en-US")=="zh-CN","Windows language and overrides");
        string path=@"Software\ZBookChargeControl.Tests."+Guid.NewGuid().ToString("N");
        try {
            using(var key=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path)) key.SetValue("Threshold",84);
            var options=Options.Load(path);
            Assert(options.Target==84 && options.Language==DisplayLanguage.System,"older settings follow Windows");
            foreach(var preference in Enum.GetValues<DisplayLanguage>()) {
                var saved=options with {Language=preference,Limit=true};
                saved.Save(path);
                Assert(Options.Load(path)==saved,"language preference persisted: "+preference);
            }
        } finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(path,false); }
    }
    async Task Idle()
    {
        for(int i=0;i<200 && running;i++) await Task.Delay(50);
        Assert(!running,"control timeout");
    }
    async void RunTest()
    {
        var args=Environment.GetCommandLineArgs();
        string path=Path.Combine(AppContext.BaseDirectory,"qa.txt");
        void Note(string s)=>File.AppendAllText(path,DateTime.Now.ToString("HH:mm:ss")+" "+s+"\n");
        try {
            await Idle();
            Note("start "+State+" "+Error);
            CheckPolicy();Note("policy ok");
            if(args.Contains("--language-ui")) {
                CheckLanguage();
                Note("language defaults and persistence ok; Windows resolved to "+Language.Tag);
                Open(2);
                for(int i=0;i<240 && window!=null;i++) await Task.Delay(1000);
                Note("language after interaction="+Settings.Language+"; tooltip="+icon.Text);
            }
            if(args.Contains("--bench")) {
                using var proc=Process.GetCurrentProcess();
                foreach(bool stats in args.Contains("--reverse") ? new[]{true,false} : new[]{false,true}) {
                    Change(Settings with {Stats=stats});
                    await Task.Delay(6000);
                    proc.Refresh();
                    var start=proc.TotalProcessorTime;
                    int count=reads;
                    long bytes=GC.GetTotalAllocatedBytes(true);
                    await Task.Delay(62000);
                    proc.Refresh();
                    Note($"stats={stats} reads={reads-count} cpuMs={(proc.TotalProcessorTime-start).TotalMilliseconds:F2} alloc={GC.GetTotalAllocatedBytes(true)-bytes} ws={proc.WorkingSet64} private={proc.PrivateMemorySize64} handles={proc.HandleCount} points={History.Points.Count}");
                }
                Change(new Options());
            }
            if(args.Contains("--ui-test")) {
                Assert(!icon.Text.Contains(AppName) && icon.Text==Settings.Mode+" · "+Status,"tooltip");
                var firstPress=new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left,1,0,0,0);
                var secondPress=new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left,2,0,0,0);
                var release=new System.Windows.Forms.MouseEventArgs(System.Windows.Forms.MouseButtons.Left,0,0,0,0);
                TrayMouseDown(icon,firstPress);
                TrayMouseUp(icon,release);
                Assert(leftClick.IsRunning && window==null,"single release starts menu timer");
                TrayMouseDown(icon,secondPress);
                Assert(!leftClick.IsRunning && window==null,"double press cancels menu timer");
                TrayMouseUp(icon,release);
                Assert(!leftClick.IsRunning && window!=null,"double release opens only settings");
                TrayMouseUp(icon,release);
                ShowPendingTrayMenu(leftClick,null);
                Assert(!leftClick.IsRunning && leftMenuDue==0,"extra release and queued tick do not open menu");
                await Task.Delay(System.Windows.Forms.SystemInformation.DoubleClickTime+150);
                Assert(!menuOpen && window!=null,"no menu after double-click interval");
                Note("single and double-click event sequence passed; tooltip="+icon.Text);
                for(int i=0;i<240 && window!=null;i++) await Task.Delay(1000);
                Note("window closed="+(window==null));
            }
            if(args.Contains("--hardware")) {
                var hp=new HpCharger();
                var d=await Task.Run(Details.Read);
                Note($"details {d.Note} V={d.Voltage} T={d.Temperature} mA={d.Current} cycles={d.Cycles} cells={string.Join(',',d.Cells)} date={d.Date!=null} serial={d.Serial!=null} nominal={d.Nominal}");
                var initial=await Task.Run(hp.Read);
                Note("initial="+initial);
                Assert(initial==0 && State.Online && State.Percent>=50,"preconditions");
                controllerForTest=new Controller(hp);
                bool exitTest=false;
                try {
                    Change(new Options(true,50));await Idle();
                    await Task.Delay(5000);
                    Note($"limit read={hp.Read()} paused={Paused} error={Error} {Power.Read()}");
                    Assert(Paused && hp.Read()==4,"pause");
                    exitTest=args.Contains("--exit-test");
                } finally {
                    if(!exitTest) {
                        Change(new Options(false,50));await Idle();
                        if(hp.Read()==4) controllerForTest.Sync(Settings,State,true);
                        Note($"auto read={hp.Read()} error={Error}");
                    }
                }
                if(!exitTest) {await Task.Delay(4500);Note("after "+Power.Read());}
            }
        } catch(Exception e) { Note(e.ToString()); }
        Note("exit requested");
        RequestExit();
    }
}
