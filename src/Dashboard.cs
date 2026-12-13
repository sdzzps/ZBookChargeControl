using System;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Windowing;
using Windows.Graphics;
using Windows.Foundation;
using Windows.UI;
using WinRT.Interop;
using static ZBookChargeControl.Language;

namespace ZBookChargeControl;

internal sealed class Dashboard : Window
{
    readonly ChargeTray app;
    readonly System.Drawing.Icon windowIcon;
    readonly Grid root=new() {Padding=new Thickness(22,10,22,0),RowSpacing=8};
    readonly SelectorBar tabs=new();
    readonly ScrollViewer scroll=new() {HorizontalScrollMode=ScrollMode.Disabled,HorizontalContentAlignment=HorizontalAlignment.Stretch};
    readonly StackPanel[] pages=[Column(12),Column(12),Column(12)];
    readonly RadioButton limit=new(){GroupName="Mode"};
    readonly RadioButton full=new(){GroupName="Mode"};
    readonly Slider slider=new(){Minimum=50,Maximum=100,StepFrequency=1,TickFrequency=5};
    readonly NumberBox number=new(){Minimum=50,Maximum=100,SmallChange=1,LargeChange=5,Width=112,SpinButtonPlacementMode=NumberBoxSpinButtonPlacementMode.Inline};
    readonly ToggleSwitch stats=new(){MinWidth=108};
    readonly ComboBox language=new(){MinWidth=165};
    readonly TextBlock status=Text("",14,true), infoNote=Text("",12,false,true), threshold=Text("",12,false,true);
    readonly TextBlock live=Text("",24,true),average=Text("",22,true),eta=Text("",22,true),meanLabel=Text("",12,false,true);
    readonly TextBlock etaLabel=Text("",12,false,true);
    readonly Canvas chart=new(){Height=112,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly StackPanel statsBody=Column(12);
    readonly InfoBar alert=new(){Severity=InfoBarSeverity.Warning,IsClosable=false};
    readonly Dictionary<string,TextBlock> fields=new();
    readonly List<Action> translations=new();
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer debounce;
    bool updating,closed;
    int edited;
    public bool NeedsLiveData=>!closed && tabs.SelectedItem!=tabs.Items[2] && !IsIconic(WindowNative.GetWindowHandle(this));
    public bool ShowingInfo=>!closed && tabs.SelectedItem==tabs.Items[1] && !IsIconic(WindowNative.GetWindowHandle(this));

    static Brush Brush(string key)=>(Brush)Application.Current.Resources[key];
    static TextBlock Text(string value,double size=14,bool bold=false,bool muted=false)
    {
        var t=new TextBlock{Text=value,FontSize=size,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
        if(bold) t.FontWeight=Microsoft.UI.Text.FontWeights.SemiBold;
        if(muted) t.Opacity=0.68;
        return t;
    }

    void Translate(Action update) => translations.Add(update);

    TextBlock Label(string chinese, string english, double size=14, bool bold=false, bool muted=false)
    {
        var text=Text("",size,bold,muted);
        Translate(()=>text.Text=L(chinese,english));
        return text;
    }
    static StackPanel Column(double spacing=6)=>new(){Spacing=spacing};
    static StackPanel Row(double spacing=12)=>new(){Spacing=spacing,Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    static Grid Pair(FrameworkElement left,FrameworkElement right,bool equal=false)
    {
        var g=new Grid {ColumnSpacing=12};
        g.ColumnDefinitions.Add(new());
        g.ColumnDefinitions.Add(new(){Width=equal?new GridLength(1,GridUnitType.Star):GridLength.Auto});
        Grid.SetColumn(right,1);g.Children.Add(left);g.Children.Add(right);
        return g;
    }
    static Border Card(UIElement child)=>new(){
        Padding=new Thickness(18,14,18,14),CornerRadius=new CornerRadius(9), BorderThickness=new Thickness(1),
        Background=Brush("CardBackgroundFillColorDefaultBrush"), BorderBrush=Brush("CardStrokeColorDefaultBrush"), Child=child
    };
    static StackPanel Metric(TextBlock label,TextBlock value)
    {
        var box=Column(2);box.Children.Add(label);box.Children.Add(value);return box;
    }

    internal Dashboard(ChargeTray tray)
    {
        app=tray;
        Title=ChargeTray.AppName;
        using(var stream=typeof(Dashboard).Assembly.GetManifestResourceStream("Eco.ico"))
            windowIcon=new System.Drawing.Icon(stream,64,64);
        AppWindow.SetIcon(Microsoft.UI.Win32Interop.GetIconIdFromIcon(windowIcon.Handle));
        SystemBackdrop=new MicaBackdrop();
        var hwnd=WindowNative.GetWindowHandle(this);
        var area=DisplayArea.GetFromWindowId(AppWindow.Id,DisplayAreaFallback.Primary).WorkArea;
        double scale=GetDpiForWindow(hwnd)/96d;
        int w=Math.Min(area.Width,(int)(600*scale)),h=Math.Min(area.Height,(int)(740*scale));
        AppWindow.MoveAndResize(new RectInt32(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h));
        if(AppWindow.Presenter is OverlappedPresenter pres) {
            pres.IsMaximizable=false;pres.IsResizable=false;
        }
        root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        root.RowDefinitions.Add(new(){Height=GridLength.Auto});
        root.RowDefinitions.Add(new());
        foreach(var (chinese,english,glyph) in new[]{
            ("设置","Settings","\uE713"), ("电池信息","Battery information","\uE83F"), ("关于","About","\uE946")}) {
            var tab=new SelectorBarItem{Icon=new FontIcon{Glyph=glyph,FontSize=16}};
            Translate(()=>tab.Text=L(chinese,english));
            tabs.Items.Add(tab);
        }
        root.Children.Add(tabs);
        var retry=new Button();
        Translate(()=>retry.Content=L("重试","Retry"));
        retry.Click+=(_,_)=>app.Retry();
        alert.ActionButton=retry;
        Grid.SetRow(alert,1);root.Children.Add(alert);
        Grid.SetRow(scroll,2);root.Children.Add(scroll);
        Content=root;
        debounce=DispatcherQueue.CreateTimer();
        debounce.Interval=TimeSpan.FromMilliseconds(420);
        debounce.IsRepeating=false;
        debounce.Tick+=OnDebounce;
        BuildSettings();
        BuildInfo();
        BuildAbout();
        UpdateLanguage();
        foreach(var panel in pages) panel.Padding=new Thickness(1,4,5,20);
        tabs.SelectionChanged+=(_,_)=>{
            if(tabs.SelectedItem==null || closed) return;
            Commit();
            scroll.Content=pages[tabs.Items.IndexOf(tabs.SelectedItem)];
            scroll.ChangeView(null,0,null,true);
            app.ViewChanged();
        };
        Closed+=(_,_)=>{closed=true;Commit();debounce.Tick-=OnDebounce;chart.Children.Clear();windowIcon.Dispose();};
        Activated+=(_,e)=>{if(e.WindowActivationState!=WindowActivationState.Deactivated && !closed) app.ViewChanged();};
    }

    internal void UpdateLanguage()
    {
        if(closed) return;
        root.Language=Language.Tag;
        foreach(var update in translations) update();
    }

    internal void ShowTab(int index)
    {
        tabs.SelectedItem=tabs.Items[index];
        scroll.Content=pages[index];
        var hwnd=WindowNative.GetWindowHandle(this);
        if(IsIconic(hwnd)) ShowWindow(hwnd,9);
        Activate();
        SetForegroundWindow(hwnd);
        Update();
    }
    void OnDebounce(Microsoft.UI.Dispatching.DispatcherQueueTimer sender,object args)=>Commit();
    void Commit()
    {
        debounce.Stop();
        if(edited==0) return;
        int n=edited;edited=0;
        app.Change(app.Settings with {Target=n});
        Update();
    }
    void Edit(double value)
    {
        if(updating || double.IsNaN(value)) return;
        edited=Math.Clamp((int)Math.Round(value,MidpointRounding.AwayFromZero),50,100);
        debounce.Stop();debounce.Start();
        Update();
    }
    void BuildSettings()
    {
        var page=pages[0];
        var top=Row(14);
        var meter=new ProgressRing{Width=48,Height=48,IsActive=true,IsIndeterminate=false,Maximum=100};
        var level=Text("",25,true);
        fields.Add("Level",level);ring=meter;
        top.Children.Add(meter);top.Children.Add(Metric(status,level));
        page.Children.Add(Card(Pair(top,Metric(Label("当前电池功率","Live battery power",12,false,true),live))));
        var mode=Column(8);
        var modes=Row(22);
        Translate(()=>limit.Content=L("日常限充","Daily charge limit"));
        Translate(()=>full.Content=L("允许充满","Allow full charge"));
        modes.Children.Add(limit);modes.Children.Add(full);
        mode.Children.Add(Pair(Label("充电模式","Charging mode",15,true),modes));
        var range=Column(1);
        range.Children.Add(Label("充电上限","Charge limit",14,true));
        range.Children.Add(threshold);
        mode.Children.Add(Pair(range,RowWithPercent()));
        mode.Children.Add(slider);
        mode.Children.Add(Pair(Text("50%",12,false,true),Text("100%",12,false,true)));
        page.Children.Add(Card(mode));
        Translate(()=>AutomationProperties.SetName(slider,L("充电上限百分比","Charge limit slider")));
        Translate(()=>AutomationProperties.SetName(number,L("充电上限数值","Charge limit percentage")));
        limit.Checked+=(_,_)=>{if(!updating) app.Change(app.Settings with {Limit=true},true);};
        full.Checked+=(_,_)=>{if(!updating) app.Change(app.Settings with {Limit=false},true);};
        slider.ValueChanged+=(_,e)=>Edit(e.NewValue);
        number.ValueChanged+=(_,e)=>Edit(e.NewValue);
        number.LostFocus+=(_,_)=>{if(double.IsNaN(number.Value)) number.Value=app.Settings.Target;};
        var box=Column(12);
        var header=Column(3);
        header.Children.Add(Label("功率统计","Power statistics",15,true));
        header.Children.Add(Label("仅在本次运行中保留，关闭统计即清空",
            "Kept for this session. Turning statistics off clears the history.",12,false,true));
        box.Children.Add(Pair(header,stats));
        Translate(()=>{
            stats.OnContent=L("已开启","On");
            stats.OffContent=L("已关闭","Off");
            AutomationProperties.SetName(stats,L("后台功率统计","Background power statistics"));
        });
        stats.Toggled+=(_,_)=>{if(!updating) app.Change(app.Settings with {Stats=stats.IsOn});};
        statsBody.Children.Add(Pair(Metric(meanLabel,average),Metric(etaLabel,eta),true));
        statsBody.Children.Add(Pair(Label("平均功率  ·  近 30 分钟","Average power · Last 30 minutes",12,true),
            Label("充电 +    放电 −","Charge +    Discharge −",12,false,true)));
        chart.SizeChanged+=(_,_)=>Draw();
        statsBody.Children.Add(chart);
        var axis=new Grid();
        foreach(var (chinese,english,align) in new[]{("30 分钟前","30 min ago",HorizontalAlignment.Left),
            ("15 分钟前","15 min ago",HorizontalAlignment.Center),("现在","Now",HorizontalAlignment.Right)}) {
            var t=Label(chinese,english,11,false,true);t.HorizontalAlignment=align;axis.Children.Add(t);
        }
        statsBody.Children.Add(axis);
        box.Children.Add(statsBody);
        page.Children.Add(Card(box));
        page.Children.Add(Label("睡眠期间重新接电可能解除暂停，唤醒后会重新检查充电状态。",
            "Reconnecting AC during sleep may resume charging. The app checks charging again on wake.",12,false,true));
    }
    ProgressRing ring;
    StackPanel RowWithPercent()
    {
        var r=Row(6);r.Children.Add(number);r.Children.Add(Text("%"));return r;
    }
    void BuildInfo()
    {
        var page=pages[1];
        void Section(string chinese, string english, params (string Key,string Chinese,string English)[] labels) {
            var stack=Column(12);
            stack.Children.Add(Label(chinese,english,16,true));
            for(int i=0;i<labels.Length;i+=2) {
                StackPanel Field((string Key,string Chinese,string English) field) {
                    var v=Text("—",16,true);fields[field.Key]=v;
                    return Metric(Label(field.Chinese,field.English,12,false,true),v);
                }
                stack.Children.Add(Pair(Field(labels[i]),Field(labels[i+1]),true));
            }
            page.Children.Add(Card(stack));
        }
        Section("容量","Capacity",("Design","设计容量","Design capacity"),("Full","满充容量","Full charge capacity"),
            ("Remaining","剩余电量","Remaining energy"),("Health","容量健康度","Battery health"));
        Section("电池历史","Battery history",("Cycles","循环次数","Cycle count"),("Date","生产日期","Manufacture date"),
            ("Serial","序列号","Serial number"),("Model","电池型号","Battery model"));
        Section("实时传感器","Live sensors",("Power","充放电功率","Battery power"),("Temperature","电池温度","Battery temperature"),
            ("Current","实时电流","Battery current"),("Voltage","当前电压","Battery voltage"),
            ("Nominal","设计电压","Design voltage"),("MaxError","电量计最大误差","Gauge maximum error"));
        Section("电芯组电压","Cell group voltages",("Cell1","第 1 组","Group 1"),("Cell2","第 2 组","Group 2"),
            ("Cell3","第 3 组","Group 3"),("Cell4","第 4 组","Group 4"));
        page.Children.Add(infoNote);
    }
    void BuildAbout()
    {
        var box=Column(12);
        box.Children.Add(Text(ChargeTray.AppName,25,true));
        box.Children.Add(Label("面向 ZBook 和兼容 HP 笔记本的充电管理工具。",
            "A battery charging utility for ZBook and compatible HP laptops."));
        box.Children.Add(Pair(Label("开发者","Developer",14,false,true),Text("sdzzps",14,true)));
        box.Children.Add(Pair(Label("版本","Version",14,false,true),Text(typeof(Dashboard).Assembly.GetName().Version.ToString(3))));
        pages[2].Children.Add(Card(box));
        var systemLanguage=new ComboBoxItem {Tag=DisplayLanguage.System};
        language.Items.Add(systemLanguage);
        language.Items.Add(new ComboBoxItem {Tag=DisplayLanguage.Chinese,Content="简体中文",Language="zh-CN"});
        language.Items.Add(new ComboBoxItem {Tag=DisplayLanguage.English,Content="English",Language="en-US"});
        language.SelectedIndex=(int)app.Settings.Language;
        Translate(()=>{
            systemLanguage.Content=L("跟随系统","Follow Windows");
            AutomationProperties.SetName(language,L("界面语言","Display language"));
        });
        language.SelectionChanged+=(_,_)=>{
            if(language.SelectedItem is ComboBoxItem {Tag: DisplayLanguage preference}) app.SetLanguage(preference);
        };
        pages[2].Children.Add(Card(Pair(Label("界面语言","Display language",15,true),language)));
        var policy=Column(12);
        policy.Children.Add(Label("使用须知","Before you use the app",17,true));
        policy.Children.Add(Label("以管理员权限启动时会检查 BIOS 的 Battery Health Manager，必要时设为 Maximize my battery duration。退出时保留此 BIOS 设置。",
            "When run as administrator, the app checks Battery Health Manager and selects Maximize my battery duration when needed. This BIOS setting stays in place after exit."));
        policy.Children.Add(Label("本工具由独立开发者提供，与 HP 无隶属关系。固件接口的行为可能因主板、BIOS 版本和电池而异。请自行评估并承担使用风险。",
            "This independently developed app is unaffiliated with HP. Firmware behavior varies by motherboard, BIOS version, and battery. Use at your own risk."));
        policy.Children.Add(Label("限充依赖程序运行和固件响应。睡眠、关机、重新接电或程序异常终止后，电池可能继续充电或保持暂停。请定期核对实际状态。",
            "Charge limits depend on the app running and the firmware responding. After sleep, shutdown, reconnecting AC, or an unexpected exit, check whether charging resumed or stayed paused."));
        policy.Children.Add(Label("功率、容量健康度和预计时间仅供参考。本工具不提供设备安全或电池寿命保证。",
            "Power, battery health, and charging times are estimates. Device safety and battery life are your responsibility."));
        policy.Children.Add(Label("设置保存在当前用户的注册表中。统计数据不落盘。使用 --log 启动可记录本地诊断信息。",
            "Settings are saved per Windows user. Statistics stay in memory. Start with --log to write local diagnostic logs.",13,false,true));
        pages[2].Children.Add(Card(policy));
    }
    static string Watt(double? n)=>n.HasValue?n.Value.ToString("+0.0;−0.0;0.0")+" W":"—";
    static string Wh(double? n)=>n.HasValue?$"{n/1000:0.00} Wh":"—";
    internal void Update()
    {
        if(closed) return;
        updating=true;
        try {
            var o=app.Settings;
            var p=app.State;
            alert.Message=(app.Error??app.BiosWarning)?.ToString()??"";
            alert.IsOpen=app.Error!=null || app.BiosWarning!=null;
            status.Text=app.Status;
            limit.IsChecked=o.Limit;full.IsChecked=!o.Limit;
            int target=edited>0?edited:o.Target;
            if(slider.Value!=target) slider.Value=target;
            if(number.Value!=target) number.Value=target;
            threshold.Text=L($"{target}% 暂停，降至 {target-2}% 恢复", $"Pauses at {target}%, resumes at {target-2}%");
            stats.IsOn=o.Stats;statsBody.Opacity=o.Stats?1:0.38;
            fields["Level"].Text=p==null?"—":p.Level+"%";
            ring.Value=p?.Level??0;
            live.Text=Watt(p?.Watts);
            meanLabel.Text=o.Stats && app.History.Seconds<54
                ? L($"平均功率 · 已采样 {app.History.Seconds} 秒", $"Average power · {app.History.Seconds} s sampled")
                : L("近 1 分钟平均功率","1-minute average power");
            average.Text=o.Stats?Watt(app.History.Average):"—";
            etaLabel.Text=o.Limit?L($"预计充至 {target}%", $"Time to {target}%"):L("预计充满","Time to full");
            eta.Text=o.Stats && p!=null?app.History.Estimate(p,o.Limit?target:100,app.Paused):"—";
            if(NeedsLiveData && tabs.SelectedItem==tabs.Items[0]) Draw();
            if(!ShowingInfo) return;
            var d=app.Info;
            string Value(int? n,string unit)=>n.HasValue?n.Value+unit:"—";
            string Volts(int? mv)=>mv.HasValue?$"{mv/1000d:0.000} V":"—";
            double? design=p?.Design, capacity=p?.Full, left=p?.Remaining;
            if(d?.Nominal!=null) {
                design=d.Design*d.Nominal/1000d;capacity=d.Full*d.Nominal/1000d;left=d.Remaining*d.Nominal/1000d;
            }
            fields["Design"].Text=Wh(design);fields["Full"].Text=Wh(capacity);fields["Remaining"].Text=Wh(left);
            fields["Health"].Text=design>0 && capacity>0?$"{100*capacity/design:0.00}%":"—";
            fields["Cycles"].Text=Value(d?.Cycles,L(" 次",""));
            fields["Date"].Text=d?.Date??"—";fields["Serial"].Text=d?.Serial??"—";fields["Model"].Text=d?.Model??"—";
            fields["Power"].Text=Watt(p?.Watts);fields["Temperature"].Text=Value(d?.Temperature," °C");
            fields["Current"].Text=Value(d?.Current," mA");fields["Voltage"].Text=Volts(d?.Voltage);
            fields["Nominal"].Text=Volts(d?.Nominal);fields["MaxError"].Text=Value(d?.MaxError,"%");
            for(int i=0;i<4;i++) fields[$"Cell{i+1}"].Text=Volts(d?.Cells[i]);
            infoNote.Text=d==null ? L("正在读取电池信息…","Reading battery information…") :
                (d.Note?.ToString()??L("HP 电池诊断 · 容量按设计电压折算。",
                    "HP battery diagnostics · Energy is calculated at design voltage."))
                +L("  — 表示无有效读数。"," An em dash indicates an unavailable reading.");
            if(d?.Note!=null) infoNote.Text+=L(" 系统报告的满充容量和健康度可能受 BIOS 限充影响。",
                " BIOS charge limits can affect the full-charge capacity and battery health reported by Windows.");
            else if(p?.Full>0 && capacity>0 && Math.Abs(capacity.Value/p.Full.Value-1)>0.05)
                infoNote.Text+=L(" 系统与电池报告的满充容量不同，限充按系统电量执行。请检查 BIOS 充电模式。",
                    " Windows and the battery report different full-charge capacities. Check the BIOS charge mode. Limits use the battery level reported by Windows.");
        } finally { updating=false; }
    }
    void Draw()
    {
        double w=chart.ActualWidth,h=chart.Height;
        if(w<100 || closed) return;
        chart.Children.Clear();
        var points=app.History.Points;
        var max=Math.Max(10,Math.Ceiling(points.Select(x=>Math.Abs(x.Power??0)).DefaultIfEmpty().Max()/10)*10);
        var ink=Brush("TextFillColorPrimaryBrush");
        var accent=Brush("AccentFillColorDefaultBrush");
        void Place(FrameworkElement el,double x,double y) {
            Canvas.SetLeft(el,x);Canvas.SetTop(el,y);chart.Children.Add(el);
        }
        for(int i=0;i<=4;i++) {
            double y=9+i*(h-18)/4;
            Place(new Line{X2=w-46,Stroke=ink,Opacity=i==2?0.32:0.12},46,y);
            if(i%2==0) Place(Text($"{max*(2-i)/2:0} W",11,false,true),0,y-8);
        }
        if(!app.Settings.Stats || points.Count==0 || points.All(v=>v.Power==null)) {
            var msg=Text(!app.Settings.Stats?L("统计已关闭","Statistics are off"):L("等待有效功率读数","Waiting for power readings"),13);
            msg.Width=w-46;
            msg.TextAlignment=TextAlignment.Center;
            Place(msg,46,h/2-29);return;
        }
        long now=Environment.TickCount64,prev=0;
        Polyline line=null;
        Point? last=null;
        foreach(var item in points) {
            if(item.Power==null || now-item.Time>1800000) {line=null;continue;}
            if(line==null || item.Time-prev>15000) {
                line=new Polyline{Stroke=accent,StrokeThickness=2.4,StrokeLineJoin=PenLineJoin.Round};
                chart.Children.Add(line);
            }
            var point=new Point(w-4-(w-50)*(now-item.Time)/1800000d,h/2-item.Power.Value/max*(h/2-9));
            line.Points.Add(point);prev=item.Time;last=point;
        }
        if(last is Point end) Place(new Ellipse{Width=7,Height=7,Fill=accent},end.X-3.5,end.Y-3.5);
    }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
}

