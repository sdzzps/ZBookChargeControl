using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static ZBookChargeControl.Language;

namespace ZBookChargeControl
{
    // The system lays out and renders these menu items at the monitor's DPI.
    internal sealed class ShellMenu : NativeWindow, IDisposable
    {
        internal const uint Limit = 1, Full = 2, Settings = 3, Exit = 4, Information = 5;
        private const uint Gray = 1, Checked = 8, Separator = 0x800;
        private const int QueryEndSession = 0x11, EndSession = 0x16;
        internal event Action<bool> PowerChanged;
        internal event Action SettingsChanged;
        private readonly Action sessionEnding;

        internal ShellMenu(Action sessionEnding)
        {
            this.sessionEnding = sessionEnding;
            CreateHandle(new CreateParams { Caption = ChargeTray.AppName, ExStyle = 0x80 });
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == QueryEndSession)
            {
                message.Result = new IntPtr(1);
                return;
            }
            if (message.Msg == EndSession && message.WParam != IntPtr.Zero) sessionEnding();
            if (message.Msg == 0x218 && (message.WParam.ToInt32() is 10 or 7 or 18)) PowerChanged?.Invoke(message.WParam.ToInt32()!=10);
            if (message.Msg == 0x1A) SettingsChanged?.Invoke();
            base.WndProc(ref message);
        }

        internal int TrayIconSize()
        {
            var taskbar = FindWindow("Shell_TrayWnd", null);
            uint dpi = taskbar == IntPtr.Zero ? GetDpiForSystem() : GetDpiForWindow(taskbar);
            return GetSystemMetricsForDpi(49, dpi == 0 ? 96u : dpi);  // SM_CXSMICON
        }

        internal uint Show(string mode, string message, bool limited, int target, bool busy)
        {
            var menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return 0;
            try
            {
                AppendMenu(menu, Gray, 0, L("当前模式　", "Mode · ") + mode);
                if (message != null) AppendMenu(menu, Gray, 0, Shorten(message));
                AppendMenu(menu, Separator, 0, null);
                uint modeFlags = busy ? Gray : 0;
                AppendMenu(menu, modeFlags | (limited ? Checked : 0), Limit, L($"日常限充（{target}%）", $"Daily charge limit ({target}%)"));
                AppendMenu(menu, modeFlags | (!limited ? Checked : 0), Full, L("允许充满（100%）", "Allow full charge (100%)"));

                AppendMenu(menu, Separator, 0, null);
                AppendMenu(menu, 0, Settings, L("设置", "Settings"));
                AppendMenu(menu, 0, Information, L("电池信息", "Battery information"));
                AppendMenu(menu, Separator, 0, null);
                AppendMenu(menu, busy ? Gray : 0, Exit, L("恢复充满并退出", "Restore full charging and exit"));

                var point = Cursor.Position;
                SetForegroundWindow(Handle);
                uint selected = TrackPopupMenuEx(menu, 0x180, point.X, point.Y, Handle, IntPtr.Zero);
                PostMessage(Handle, 0, IntPtr.Zero, IntPtr.Zero);
                return selected;
            }
            finally { DestroyMenu(menu); }
        }

        private static string Shorten(string text)
        {
            var line = text.Replace('\r', ' ').Replace('\n', ' ');
            return line.Length <= 36 ? line : line.Substring(0, 35) + "…";
        }

        public void Dispose()
        {
            DestroyHandle();
        }

        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string label);
        private static bool AppendMenu(IntPtr menu, uint flags, uint id, string label)
        {
            return AppendMenu(menu, flags, new UIntPtr(id), label);
        }
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
        [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr window, IntPtr reserved);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string name);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    }
}

