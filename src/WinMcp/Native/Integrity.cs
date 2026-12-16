using System.Runtime.InteropServices;
using WinMcp.Util;

namespace WinMcp.Native;

/// <summary>Process integrity levels, used to detect when UIPI will block input into elevated windows.</summary>
public static class Integrity
{
    public const int Untrusted = 0, Low = 0x1000, Medium = 0x2000, High = 0x3000, System = 0x4000;

    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int len, out int retLen);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("advapi32.dll")] private static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);

    private static readonly Lazy<int> _self = new(() => OfToken(GetCurrentProcess()) ?? Medium);
    private static readonly Lazy<bool> _elevated = new(() => QueryElevated(GetCurrentProcess()));
    public static int Self => _self.Value;
    public static bool IsElevated => _elevated.Value;

    public static string Describe(int level) => level switch
    {
        >= System => "system",
        >= High => "high (administrator)",
        >= Medium => "medium",
        >= Low => "low",
        _ => "untrusted",
    };

    /// <summary>Integrity level of a process, or null if it cannot be opened (which itself usually means it is protected/elevated).</summary>
    public static int? OfProcess(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try { return OfToken(h); } finally { CloseHandle(h); }
    }

    private static int? OfToken(IntPtr process)
    {
        if (!OpenProcessToken(process, 0x0008, out var tok)) return null;
        try
        {
            GetTokenInformation(tok, 25, IntPtr.Zero, 0, out int len);
            if (len <= 0) return null;
            var buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetTokenInformation(tok, 25, buf, len, out _)) return null;
                var sid = Marshal.ReadIntPtr(buf);
                int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { CloseHandle(tok); }
    }

    private static bool QueryElevated(IntPtr process)
    {
        if (!OpenProcessToken(process, 0x0008, out var tok)) return false;
        try
        {
            var buf = Marshal.AllocHGlobal(4);
            try { return GetTokenInformation(tok, 20, buf, 4, out _) && Marshal.ReadInt32(buf) != 0; }
            finally { Marshal.FreeHGlobal(buf); }
        }
        finally { CloseHandle(tok); }
    }

    /// <summary>True when Windows (UIPI) will block our input/automation into this window.</summary>
    public static bool IsBlocked(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return false;
        uint pid = Win32.GetPid(Win32.RootOf(hwnd));
        if (pid == 0) return false;
        var level = OfProcess(pid);
        return level.HasValue && level.Value > Self;
    }

    public static void EnsureCanControl(IntPtr hwnd)
    {
        if (!IsBlocked(hwnd)) return;
        var top = Win32.RootOf(hwnd);
        throw new ToolError(ErrorCodes.Elevated,
            $"Window {Text.Quote(Win32.GetWindowTitle(top))} ({Win32.GetProcessName(Win32.GetPid(top))}) runs as administrator; Windows blocks input from this non-elevated server. " +
            "Ask the user to do this step, or install the server elevated: winmcp install --elevated (runs at logon with highest privileges).");
    }
}
