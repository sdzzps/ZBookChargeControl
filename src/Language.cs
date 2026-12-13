using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ZBookChargeControl;

internal enum DisplayLanguage { System, Chinese, English }

internal static class Language
{
    public static string Tag { get; private set; } = "en-US";
    public static string L(string chinese, string english) => Tag == "zh-CN" ? chinese : english;

    public static string Resolve(DisplayLanguage preference, string windowsLanguage)
    {
        if (preference == DisplayLanguage.Chinese) return "zh-CN";
        if (preference == DisplayLanguage.English) return "en-US";
        return windowsLanguage.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
            windowsLanguage.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US";
    }

    public static bool Apply(DisplayLanguage preference)
    {
        var windowsLanguage = preference == DisplayLanguage.System ? WindowsLanguage() : "";
        var tag = Resolve(preference, windowsLanguage);
        if (Tag == tag) return false;
        Tag = tag;
        return true;
    }

    public static void ApplyToWinUI()
    {
        try { Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Tag; }
        catch (Exception e) { Log.Write(e.ToString()); }
    }

    static string WindowsLanguage()
    {
        try { return CultureInfo.GetCultureInfo(GetUserDefaultUILanguage()).Name; }
        catch (CultureNotFoundException) { return CultureInfo.CurrentUICulture.Name; }
    }

    [DllImport("kernel32.dll")]
    static extern ushort GetUserDefaultUILanguage();
}

internal sealed record UiMessage(string Chinese, string English)
{
    public override string ToString() => Language.L(Chinese, English);

    public static UiMessage From(Exception exception) => exception is LocalizedException localized
        ? localized.Text
        : new($"系统错误 0x{exception.HResult:X8}，详细信息见诊断日志",
            $"System error 0x{exception.HResult:X8}. See the diagnostic log for details");
}

internal sealed class LocalizedException(UiMessage text) : InvalidOperationException(text.English)
{
    public UiMessage Text { get; } = text;

    public LocalizedException(string chinese, string english) : this(new UiMessage(chinese, english)) { }
}
