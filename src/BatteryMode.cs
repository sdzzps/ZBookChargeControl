using System;
using System.Management;
using System.Threading;

namespace ZBookChargeControl;

internal static class BatteryMode
{
    internal const string Duration="Maximize my battery duration";
    const string Name="Battery Health Manager";
    const string Scope=@"root\HP\InstrumentedBIOS";
    internal record Setting(string Value, string[] Choices, bool Locked);

    static ManagementObject Find(string query)
    {
        using var search=new ManagementObjectSearcher(Scope,query);
        using var rows=search.Get();
        if(rows.Count!=1) throw new LocalizedException("未找到唯一的 HP BIOS 电池设置接口",
            "A unique HP BIOS battery settings interface could not be found");
        using var it=rows.GetEnumerator();
        if(!it.MoveNext()) throw new LocalizedException("未找到 HP BIOS 接口", "HP BIOS interface unavailable");
        return (ManagementObject)it.Current;
    }

    static Setting Read()
    {
        using var item=Find($"SELECT * FROM HP_BIOSEnumeration WHERE Name='{Name}'");
        var current=item["CurrentValue"] as string;
        if(current==Duration) return new(current,[],false);
        return new(current,item["PossibleValues"] as string[],
            Convert.ToBoolean(item["IsReadOnly"]) || Convert.ToBoolean(item["RequiresPhysicalPresence"]));
    }

    static void SetDuration()
    {
        using var bios=Find("SELECT * FROM HP_BIOSSettingInterface");
        using var input=bios.GetMethodParameters("SetBIOSSetting");
        input["Name"]=Name;
        input["Value"]=Duration;
        input["Password"]="";
        using var output=bios.InvokeMethod("SetBIOSSetting",input,null);
        if(output?["Return"]==null) throw new LocalizedException("BIOS 未返回操作结果", "BIOS returned no result");
        uint code=Convert.ToUInt32(output["Return"]);
        if(code==6) throw new LocalizedException("BIOS 拒绝写入，请检查权限或 BIOS 密码",
            "BIOS denied the write. Check permissions or the BIOS password");
        if(code!=0) throw new LocalizedException($"设置电池模式失败，返回码 {code}", $"Setting the battery mode failed (code {code})");
    }

    internal static bool Ensure()=>Ensure(Read,SetDuration);
    internal static bool Ensure(Func<Setting> read,Action write)
    {
        var state=read();
        if(state.Value==Duration) return false;
        if(string.IsNullOrWhiteSpace(state.Value) || state.Choices==null ||
            Array.IndexOf(state.Choices,Duration)<0)
            throw new LocalizedException("未确认支持 Maximize my battery duration", "Maximize my battery duration is unavailable");
        if(state.Locked) throw new LocalizedException("无法从 Windows 修改此项 BIOS 设置",
            "This BIOS setting cannot be changed from Windows");
        write();
        for(int i=0;i<3;i++) {
            if(i>0) Thread.Sleep(400);
            if(read().Value==Duration) return true;
        }
        throw new LocalizedException("写入后未能确认 Maximize my battery duration",
            "BIOS did not confirm Maximize my battery duration after the write");
    }
}
