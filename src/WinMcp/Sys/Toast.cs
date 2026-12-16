using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using WinMcp.Util;

namespace WinMcp.Sys;

/// <summary>Toast notifications for an unpackaged app: registers an AppUserModelID under HKCU once.</summary>
public static class Toast
{
    public const string AppId = "WinMcp.DesktopAutomation";

    private static void EnsureRegistered()
    {
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId);
        if (k.GetValue("DisplayName") == null) k.SetValue("DisplayName", "WinMcp");
        var exe = Environment.ProcessPath;
        if (exe != null && k.GetValue("IconUri") == null) k.SetValue("IconUri", exe);
    }

    public static string Show(string title, string message, bool silent)
    {
        EnsureRegistered();
        var xml = new XmlDocument();
        string esc(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        xml.LoadXml($"<toast><visual><binding template=\"ToastGeneric\"><text>{esc(title)}</text><text>{esc(message)}</text></binding></visual>{(silent ? "<audio silent=\"true\"/>" : "")}</toast>");
        var notifier = ToastNotificationManager.CreateToastNotifier(AppId);
        NotificationSetting? setting = null;
        try { setting = notifier.Setting; } catch (System.Runtime.InteropServices.COMException) { } // not reported for some unpackaged ids
        if (setting is { } st && st != NotificationSetting.Enabled)
            throw new ToolError(ErrorCodes.Failed, $"Notifications are blocked ({st}). Enable them in Settings > System > Notifications.");
        notifier.Show(new ToastNotification(xml) { ExpirationTime = DateTimeOffset.Now.AddMinutes(10) });
        return $"toast shown: {Text.Quote(title)}";
    }
}
