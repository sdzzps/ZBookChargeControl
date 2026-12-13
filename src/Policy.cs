using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Microsoft.Win32;
using static ZBookChargeControl.Language;

namespace ZBookChargeControl;

internal record Options(bool Limit = false, int Target = 80, bool Stats = false,
    DisplayLanguage Language = DisplayLanguage.System)
{
    const string Path = @"Software\ZBookChargeControl";
    public static Options Load(string path = Path)
    {
        try {
            using var key=Registry.CurrentUser.OpenSubKey(path);
            return new(key?.GetValue("Limited") is 1, Math.Clamp(key?.GetValue("Threshold") as int? ?? 80,50,100),
                key?.GetValue("Statistics") is 1, (key?.GetValue("Language") as string) switch {
                    "zh-CN" => DisplayLanguage.Chinese,
                    "en-US" => DisplayLanguage.English,
                    _ => DisplayLanguage.System
                });
        } catch(Exception ex) { Log.Write(ex.Message); return new(); }
    }
    public void Save(string path = Path)
    {
        using var key=Registry.CurrentUser.CreateSubKey(path);
        key.SetValue("Limited",Limit?1:0);
        key.SetValue("Threshold",Target);
        key.SetValue("Statistics",Stats?1:0);
        key.SetValue("Language", Language switch {
            DisplayLanguage.Chinese => "zh-CN",
            DisplayLanguage.English => "en-US",
            _ => "system"
        });
    }
    public int Goal => Limit ? Target : 100;
    public string Mode => Limit ? L($"限充至 {Target}%", $"Limit to {Target}%") : L("允许充满", "Allow full charge");
}

internal static class Log
{
    public static bool Enabled;
    public static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ZBookChargeControl","debug.log");
    static readonly object Gate = new();
    public static void Write(string message)
    {
        if (!Enabled) return;
        lock (Gate) try {
            Directory.CreateDirectory(Path.GetDirectoryName(FileName));
            if (File.Exists(FileName) && new FileInfo(FileName).Length >= 2_000_000)
                File.Move(FileName, FileName+".old",true);
            File.AppendAllText(FileName,$"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}\n");
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
    }
}

internal sealed class Controller(ICharger device)
{
    public static bool WantPause(Options settings, Power p, bool paused)
        => settings.Limit && p.Online && (paused ? p.Percent > settings.Target-2 : p.Percent >= settings.Target);

    public static (string Icon,string Caption) Display(Options o, Power p, bool paused)
    {
        if (!p.Online) return ("Drain", L("电池供电", "On battery"));
        if (paused) return o.Limit && p.Level > o.Target+2
            ? ("Eco", L("高于目标，已暂停", "Paused above target"))
            : ("Held", L("已暂停充电", "Charging paused"));
        if (!o.Limit && p.Level>=100 && !p.Charging && !p.Discharging)
            return ("Charged", L("已充满", "Fully charged"));
        return (o.Limit ? "Approach":"Full", p.Discharging ? L("已接电，仍在放电", "Plugged in, discharging") :
            !p.Charging ? L("已接电，未充电", "Plugged in, idle") :
            o.Limit ? L("正在充至目标", "Charging to target") : L("正在充满", "Charging to full"));
    }

    // Caller serializes all HP operations, including session shutdown.
    public bool MayBePaused {get;private set;}
    public bool Sync(Options o,Power p,bool exit=false)
    {
        int current=device.Read();
        if (current is not (0 or 4))
            throw new LocalizedException($"未知 HP 控制状态 {current}，未写入",
                $"Unknown HP control state {current}. No command was sent");
        bool paused=current==4;
        bool want=!exit && WantPause(o,p,paused);
        if (want!=paused) {
            Log.Write(want ? "请求暂停" : "请求自动充电");
            MayBePaused=true;
            device.Set(want);
            for(int i=0;i<4;i++) {
                System.Threading.Thread.Sleep(350);
                current=device.Read();
                if (current==(want?4:0)) {
                    MayBePaused=want;
                    return want;
                }
            }
            throw new LocalizedException($"HP 未确认{(want?"暂停":"恢复")}，回读值 {current}",
                $"HP did not confirm {(want ? "the pause" : "automatic charging")} (readback {current})");
        }
        MayBePaused=paused;
        return paused;
    }
}

// A burst of power broadcasts or window activations is only one observation.
internal sealed class WarningFilter
{
    public UiMessage Reason {get; private set;}
    public long Due {get; private set;}
    int observations;
    public void Clear() { Reason=null; Due=0; observations=0; }
    public bool Observe(UiMessage reason,long now)
    {
        if(Reason!=reason) {Clear();Reason=reason;}
        if(observations>=3) return true;
        if(now<Due) return false;
        observations++;
        Due=observations<3 ? now+5000 : 0;
        return observations>=3;
    }
}

internal sealed class History
{
    readonly Queue<(long Time,double Power)> recent=new();
    public readonly List<(long Time,double? Power)> Points=new();
    public double? Average => recent.Count==0 ? null : recent.Average(x=>x.Power);
    public int Seconds => recent.Count<2 ? 0 : (int)((recent.Last().Time-recent.Peek().Time)/1000);
    public void Clear() { recent.Clear(); Points.Clear(); }
    public void Break() { recent.Clear(); }
    public void Add(long now, double? watts)
    {
        if (recent.Count>0 && now-recent.Last().Time>15000) Break();
        while(recent.Count>0 && now-recent.Peek().Time>=60000) recent.Dequeue();
        if(watts.HasValue) recent.Enqueue((now,watts.Value));
        else Break();
        Points.RemoveAll(p=>now-p.Time>1800000);
        Points.Add((now,Average));
    }
    // Model the last 20% as a gradual slowdown. Integrate in one-percent steps.
    public string Estimate(Power p,int goal,bool paused)
    {
        if (p.Percent>=goal) return L("已达目标", "Target reached");
        if (paused || !p.Online || !p.Charging || !(p.Full>0) || !(Average>0.5)) return "—";
        if (Seconds<10) return L("采样中", "Collecting samples");
        static double Factor(double x)=>Math.Clamp((110-x)/30,0.33,1);
        double minutes=0;
        for(double x=p.Percent;x<goal;x+=1)
            minutes+=Math.Min(1,goal-x)*p.Full.Value*0.0006/Average.Value*Factor(p.Percent)/Factor(x);
        if(minutes>1440) return L("超过 24 小时", "Over 24 hours");
        int n=Math.Max(1,(int)Math.Ceiling(minutes));
        return n>=60 ? L($"约 {n/60} 小时 {n%60} 分", $"About {n/60} h {n%60} min")
            : L($"约 {n} 分钟", $"About {n} min");
    }
}
