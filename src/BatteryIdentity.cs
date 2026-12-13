using System;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ZBookChargeControl;

internal static class BatteryIdentity
{
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string id, [Out] char[] list, int length, int flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr sa,uint how,uint flags,IntPtr template);
    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(SafeFileHandle h,uint code,uint[] input,int size,[Out] byte[] output,int max,out int count,IntPtr async);

    public static void Read(Details d)
    {
        var guid = new Guid("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
        var paths=new char[8192];
        if (CM_Get_Device_Interface_ListW(ref guid,null,paths,paths.Length,0)!=0) return;
        foreach(string path in new string(paths).Split('\0',StringSplitOptions.RemoveEmptyEntries)) {
            using var h=CreateFileW(path,0x80000000,3,IntPtr.Zero,3,0,IntPtr.Zero);
            var buffer=new byte[256];
            if (h.IsInvalid || !DeviceIoControl(h,0x294040,[0],4,buffer,4,out int count,IntPtr.Zero) || count!=4) continue;
            uint tag=BitConverter.ToUInt32(buffer,0);
            bool Get(uint level)=>DeviceIoControl(h,0x294044,[tag,level,0],12,buffer,buffer.Length,out count,IntPtr.Zero);
            if(tag==0 || !Get(0) || count<4 || (buffer[3]&128)==0) continue;
            if(Get(4)) d.Model=Encoding.Unicode.GetString(buffer,0,count).TrimEnd('\0');
            if(Get(8)) d.Serial=Encoding.Unicode.GetString(buffer,0,count).TrimEnd('\0');
            if(Get(2) && count==4 && BitConverter.ToUInt32(buffer) is >2200 and <3800)
                d.Temperature=(int)Math.Round(BitConverter.ToUInt32(buffer)/10d-273.15);
            if(Get(5) && count==4) {
                int y=BitConverter.ToUInt16(buffer,2),m=buffer[1],day=buffer[0];
                if(y>=1990 && y<=DateTime.Now.Year && m is >=1 and <=12 && day>=1 && day<=DateTime.DaysInMonth(y,m))
                    d.Date=new DateTime(y,m,day).ToString("yyyy-MM-dd");
            }
            return;
        }
    }
}
