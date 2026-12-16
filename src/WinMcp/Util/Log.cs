using System.Text;

namespace WinMcp.Util;

/// <summary>Minimal file logger (daily files, 7 days kept). Never writes to stdout, which carries the stdio transport.</summary>
public static class Log
{
    private static readonly object Lock = new();
    private static string? _dir;
    private static string? _fixedFile;
    public static bool Verbose { get; set; }
    public static bool ToStderr { get; set; }

    public static void Init(string? file, bool verbose, bool stderr)
    {
        Verbose = verbose;
        ToStderr = stderr;
        if (!string.IsNullOrEmpty(file))
        {
            _fixedFile = Path.GetFullPath(Environment.ExpandEnvironmentVariables(file));
            Directory.CreateDirectory(Path.GetDirectoryName(_fixedFile)!);
        }
        else
        {
            _dir = Path.Combine(Paths.DataDir, "logs");
            Directory.CreateDirectory(_dir);
            try
            {
                foreach (var f in Directory.GetFiles(_dir, "winmcp-*.log"))
                    if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-7)) File.Delete(f);
            }
            catch { }
        }
    }

    public static string CurrentFile => _fixedFile ?? Path.Combine(_dir ?? Path.Combine(Paths.DataDir, "logs"), $"winmcp-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string msg) => Write("INF", msg);
    public static void Warn(string msg) => Write("WRN", msg);
    public static void Error(string msg, Exception? e = null) => Write("ERR", e == null ? msg : msg + " :: " + e);
    public static void Debug(string msg) { if (Verbose) Write("DBG", msg); }

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] {msg}";
        lock (Lock)
        {
            try { if (_dir != null || _fixedFile != null) File.AppendAllText(CurrentFile, line + Environment.NewLine, Encoding.UTF8); } catch { }
            if (ToStderr) try { Console.Error.WriteLine(line); } catch { }
        }
    }
}

public static class Paths
{
    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMcp");
    public static string ConfigDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WinMcp");
    public static string ConfigFile => Path.Combine(ConfigDir, "config.json");
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "WinMcp");
}
