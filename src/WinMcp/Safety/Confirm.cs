using WinMcp.Native;
using WinMcp.Util;

namespace WinMcp.Safety;

/// <summary>Asks the user (topmost Yes/No dialog) before destructive actions when enabled in config.</summary>
public static class Confirm
{
    public static bool Required { get; set; }
    public static int TimeoutSeconds { get; set; } = 60;
    private const int MaxShownChars = 2000;
    private static int _pending;

    /// <summary>While a confirmation dialog is open, no tool may run, so an agent cannot answer the dialog itself.</summary>
    public static void ThrowIfPending()
    {
        if (Volatile.Read(ref _pending) > 0)
            throw new ToolError(ErrorCodes.Declined, "A confirmation dialog is waiting for the user; no other actions run until they answer it.");
    }

    public static async Task EnsureAsync(string action, CancellationToken ct = default)
    {
        EmergencyStop.ThrowIfStopped();
        if (!Required) return;
        if (action.Length > MaxShownChars)
            throw new ToolError(ErrorCodes.Declined, $"This action is too long to show for confirmation ({action.Length} characters, limit {MaxShownChars}); it was not performed. Split it into smaller steps.");
        var text = $"An AI agent wants to:\n\n{action}\n\nAllow it?";
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            // MB_YESNO | MB_ICONWARNING | MB_DEFBUTTON2 | MB_SYSTEMMODAL | MB_SETFOREGROUND | MB_TOPMOST
            int r = Win32.MessageBoxTimeout(IntPtr.Zero, text, "WinMcp: confirm action", 0x4 | 0x30 | 0x100 | 0x1000 | 0x10000 | 0x40000, 0, TimeoutSeconds * 1000);
            tcs.TrySetResult(r);
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        Interlocked.Increment(ref _pending);
        int result;
        try
        {
            t.Start();
            result = await tcs.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        finally { Interlocked.Decrement(ref _pending); }
        if (result != 6)
        {
            Log.Info($"User declined: {action}");
            throw new ToolError(ErrorCodes.Declined, result == 32000
                ? $"The user did not confirm within {TimeoutSeconds}s; the action was not performed."
                : "The user declined this action; it was not performed. Do not retry without asking.");
        }
        Log.Info($"User confirmed: {action}");
    }
}
