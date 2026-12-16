using Windows.ApplicationModel.DataTransfer;
using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Sys;

/// <summary>WinRT clipboard, called on the STA message thread (the clipboard is OLE-based and wants an STA with a pump).</summary>
public static class ClipboardOps
{
    public static async Task<string> GetAsync(int maxChars)
    {
        var text = await MessageThread.Instance.InvokeAsync(async () =>
        {
            var content = Clipboard.GetContent();
            if (content.Contains(StandardDataFormats.Text)) return (string?)await content.GetTextAsync();
            var formats = string.Join(", ", content.AvailableFormats);
            return formats.Length > 0 ? null : "";
        });
        if (text == null) return "clipboard holds no text (other formats only)";
        if (text.Length == 0) return "clipboard is empty";
        return $"clipboard text ({text.Length} chars):\n" + ShellRunner.Clip(text, maxChars);
    }

    public static async Task<string> SetAsync(string text)
    {
        await MessageThread.Instance.InvokeAsync(async () =>
        {
            var dp = new DataPackage();
            dp.SetText(text);
            Clipboard.SetContent(dp);
            Clipboard.Flush();
            await Task.CompletedTask;
            return true;
        });
        return $"clipboard set ({text.Length} chars)";
    }
}
