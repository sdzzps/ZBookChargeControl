using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Devices.Power;
using Windows.System.Power;

namespace ZBookChargeControl;

internal record Power(bool Online, bool Charging, bool Discharging, double Percent,
    int? Remaining, int? Full, int? Design, double? Watts)
{
    public int Level => Math.Clamp((int)Math.Floor(Percent), 0, 100);
    [StructLayout(LayoutKind.Explicit,Size=32)]
    internal struct BatteryState
    {
        [FieldOffset(0)] public byte AC;
        [FieldOffset(1)] public byte Present;
        [FieldOffset(2)] public byte Charging;
        [FieldOffset(3)] public byte Discharging;
        [FieldOffset(16)] public int Rate;
    }
    [DllImport("powrprof.dll")]
    static extern int CallNtPowerInformation(int level,IntPtr input,uint inputSize,out BatteryState output,uint size);
    internal static BatteryState SystemBattery()
        => CallNtPowerInformation(5,IntPtr.Zero,0,out var state,32)==0 ? state : default;
    internal bool NeedsFallback => (!Online || Discharging || Charging) && Watts is null or 0;

    // Only invoked by a visible power view or an active statistics sample.
    // Both measurements must come from the same primary pack and packet.
    internal Power WithRate(Details d)
    {
        if (!NeedsFallback || d?.Voltage is not int mv || d.Current is not int ma ||
            d.Nominal==null || mv is <2000 or >35000 || ma is <=-30000 or >=30000 or -1 or 0)
            return this;
        if ((Discharging || !Online) ? ma>=0 : !Charging || ma<=0) return this;
        return this with { Watts=mv*ma/1_000_000d };
    }

    internal Power ReadFallback()
    {
        if(!NeedsFallback) return this;
        try {
            var status=Details.One("BatteryStatus",r=>new {
                Voltage=Convert.ToInt64(r["Voltage"]),
                Charge=Convert.ToInt64(r["ChargeRate"]),
                Drain=Convert.ToInt64(r["DischargeRate"]),
                Online=Convert.ToBoolean(r["PowerOnline"])
            });
            if(status==null || status.Online!=Online) return this;
            if((Discharging || !Online) && status.Drain is >0 and <1000000)
                return this with {Watts=-status.Drain/1000d};
            if(Charging && Online && status.Charge is >0 and <1000000)
                return this with {Watts=status.Charge/1000d};
            if(status.Voltage is not (>0 and <65535)) return this;
            var d=new Details {Voltage=(int)status.Voltage};
            d.Parse(HpCharger.Info());
            return WithRate(d);
        } catch(Exception e) { Log.Write("电池功率补读失败 "+e.Message); return this; }
    }
    public static Power Read()
    {
        var b = Battery.AggregateBattery.GetReport();
        if (!GetSystemPowerStatus(out var s) || s.Ac > 1 || b.Status == BatteryStatus.NotPresent)
            throw new LocalizedException("系统没有可用的电池或电源状态", "Windows could not report the battery or power status");
        var full = b.FullChargeCapacityInMilliwattHours;
        var left = b.RemainingCapacityInMilliwattHours;
        double percent = full > 0 && left >= 0 ? 100d * left.Value / full.Value : s.Percent;
        if (percent is < 0 or > 130) throw new LocalizedException("电池电量不可用", "Battery level unavailable");
        double? watts = b.ChargeRateInMilliwatts / 1000d;
        if (watts is < -1000 or > 1000) watts = null;
        bool discharge = b.Status == BatteryStatus.Discharging;
        if ((watts is null or 0) && (discharge || b.Status==BatteryStatus.Charging || s.Ac==0)) {
            var state=SystemBattery();
            if (state.Present!=0 && state.AC==s.Ac && state.Rate is > -1000000 and < 1000000 &&
                ((state.Discharging!=0 && state.Rate<0) || (state.Charging!=0 && state.Rate>0)))
                watts=state.Rate/1000d;
        }
        if (discharge && watts > 0) watts = -watts;
        return new(s.Ac == 1, b.Status == BatteryStatus.Charging, discharge, percent,
            left, full, b.DesignCapacityInMilliwattHours, watts);
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Status { public byte Ac, Flags, Percent, Saver; public uint Life, Total; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out Status status);
}

internal interface ICharger
{
    int Read();
    void Set(bool pause);
}

internal sealed class HpCharger : ICharger
{
    const string Scope = @"root\WMI";
    static byte[] Request(bool write, bool pause, bool details)
    {
        // Only the three protocol shapes tested on 844F. Never probe by writing arbitrary modes.
        var data = details ? new byte[1] : write ? new byte[] { 0, (byte)(pause ? 5 : 0), 0, 0 } : Array.Empty<byte>();
        string method = details ? "hpqBIOSInt128" : write ? "hpqBIOSInt0" : "hpqBIOSInt4";
        using var query = new ManagementObjectSearcher(Scope, "SELECT * FROM hpqBIntM WHERE Active=TRUE");
        using var rows = query.Get();
        using var it = rows.GetEnumerator();
        if (!it.MoveNext()) throw new LocalizedException("未检测到 HP WMI 接口", "HP WMI interface unavailable");
        using var target = (ManagementObject)it.Current;
        if (it.MoveNext()) throw new LocalizedException("检测到多个 HP 接口，已停止写入",
            "Multiple HP interfaces were found. No command was sent");
        using var type = new ManagementClass(Scope, "hpqBDataIn", null);
        using var input = type.CreateInstance();
        input["Sign"] = Encoding.ASCII.GetBytes("SECU");
        input["Command"] = write ? 2u : 1u;
        input["CommandType"] = details ? 0x07u : 0x2Bu;
        input["Size"] = (uint)data.Length;
        input["hpqBData"] = data;
        using var args = target.GetMethodParameters(method);
        args["InData"] = input;
        using var result = target.InvokeMethod(method, args, null);
        using var reply = result["OutData"] as ManagementBaseObject;
        if (reply?["rwReturnCode"] is not uint code) throw new LocalizedException("HP 没有返回有效状态",
            "HP did not return a valid status");
        if (code != 0) throw new LocalizedException($"HP 接口返回错误 {code}", $"HP interface returned error {code}");
        if (write) return data;
        if (reply["Data"] is not byte[] bytes || bytes.Length != (details ? 128 : 4))
            throw new LocalizedException("无法识别 HP 返回数据", "Unrecognized HP response");
        return bytes;
    }
    public int Read() => Request(false, false, false)[0];
    public void Set(bool pause) => Request(true, pause, false);
    public static byte[] Info() => Request(false, false, true);
}

internal sealed class Details
{
    public string Serial, Date, Model;
    public UiMessage Note;
    public int? Cycles, Temperature, Current, Voltage, Nominal, Design, Full, Remaining, MaxError;
    public int?[] Cells = new int?[4];
    public static T One<T>(string name, Func<ManagementObject,T> read)
    {
        using var q = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM " + name + " WHERE Active=TRUE");
        using var rows = q.Get();
        using var it = rows.GetEnumerator();
        if (!it.MoveNext()) return default;
        using var row = (ManagementObject)it.Current;
        if (it.MoveNext()) return default;
        return read(row);
    }
    public static Details Read()
    {
        var d = new Details();
        void Try(Action read) { try { read(); } catch(Exception e) { Log.Write(e.Message); } }
        Try(() => d.Cycles = One<int?>("BatteryCycleCount", r => Convert.ToInt32(r["CycleCount"]) is > 0 and < 65535 ? Convert.ToInt32(r["CycleCount"]) : null));
        Try(() => d.Voltage = One<int?>("BatteryStatus", r => Convert.ToInt32(r["Voltage"]) is > 0 and < 65535 ? Convert.ToInt32(r["Voltage"]) : null));
        Try(() => d.Temperature = One<int?>("BatteryTemperature", r => Convert.ToInt32(r["Temperature"]) is int t && t is > 2200 and < 3800 ? (int)Math.Round(t / 10d - 273.15) : null));
        bool multiple=false;
        Try(() => {
            using var q = new ManagementObjectSearcher("SELECT Name,DeviceID FROM Win32_Battery");
            using var rows = q.Get();
            if (rows.Count != 1) { multiple=rows.Count>1; return; }
            foreach (ManagementObject r in rows) using (r) d.Model = r["Name"] as string;
        });
        if(multiple) return new Details {Note=new("检测到多块电池，仅显示系统汇总读数。",
            "Multiple batteries detected. Showing the Windows totals.")};
        Try(() => d.Serial = One<string>("BatteryStaticData", r => r["SerialNumber"] as string));
        Try(() => BatteryIdentity.Read(d));
        try { d.Parse(HpCharger.Info()); }
        catch(Exception e) {
            Log.Write(e.Message);
            d.Note = new("未能获取 HP 扩展数据，已显示可用的系统读数。",
                "HP battery details are unavailable. Showing the available Windows readings.");
        }
        return d;
    }
    internal void Parse(byte[] data)
    {
        int U(int i) => BitConverter.ToUInt16(data,i);
        if (data.Length != 128 || U(0) is < 100 or > 60000 || U(2) <= 0 || U(2) > U(0)*1.3 ||
            U(4) > U(2)*1.3 || U(16) is < 2000 or > 30000 || U(12) is < 2000 or > 35000 ||
            (Voltage.HasValue && Math.Abs(U(12) - Voltage.Value) > 1500))
            throw new InvalidOperationException("扩展数据布局不匹配");
        Design = U(0); Full = U(2); Remaining = U(4); Nominal = U(16); Voltage = U(12);
        if (U(6) <= 100) MaxError = U(6);
        if (U(8) < 65535) Cycles ??= U(8);
        if (U(10) is > 0 and <= 100) Temperature = U(10);
        int ma = BitConverter.ToInt16(data,14);
        if (Math.Abs(ma) < 30000 && ma != -1) Current = ma;
        for (int i=0; i<4; i++) {
            int mv=U(20+2*i);
            if (mv is >= 1500 and <= 5000) Cells[i]=mv;
        }
        if (Math.Abs(Cells.Sum().GetValueOrDefault() - U(12)) > 250) Array.Clear(Cells);
        var label = Encoding.ASCII.GetString(data,28,16).Split('\0')[0].Trim();
        if (label.Length > 0 && label.All(c => c >= 32 && c < 127)) {
            var parts=label.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && DateTime.TryParseExact(parts[1],"yyyy/MM/dd",
                System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var date)) {
                Date ??= date.ToString("yyyy-MM-dd");
                label=parts[0];
            }
            if (string.IsNullOrWhiteSpace(Serial)) Serial=label;
        }
    }
}
