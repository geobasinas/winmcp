using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using WinMcp.Util;

namespace WinMcp.Config;

/// <summary>Settings from %APPDATA%\WinMcp\config.json, overridden by command-line flags.</summary>
public sealed class Options
{
    public string Transport { get; set; } = "stdio";
    public string Bind { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8765;
    public string? Token { get; set; }
    public List<string> ExcludeTools { get; set; } = new();
    public bool ConfirmDestructive { get; set; }
    public int ConfirmTimeoutSeconds { get; set; } = 60;
    public bool Highlight { get; set; } = true;
    public int HighlightMs { get; set; } = 700;
    public string StopHotkey { get; set; } = "ctrl+alt+shift+s";
    public string? LogFile { get; set; }
    public bool Verbose { get; set; }
    public int MaxNodes { get; set; } = 250;
    public int ScreenshotMaxSize { get; set; } = 1280;
    public int ShellTimeoutSeconds { get; set; } = 60;
    public bool Standalone { get; set; }

    [JsonIgnore] public bool AllowNonLocal { get; set; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static Options Load(string? path = null)
    {
        path ??= Paths.ConfigFile;
        try
        {
            if (File.Exists(path)) return JsonSerializer.Deserialize<Options>(File.ReadAllText(path), Json) ?? new Options();
        }
        catch (Exception e) { Console.Error.WriteLine($"winmcp: ignoring invalid config {path}: {e.Message}"); }
        return new Options();
    }

    public void Save(string? path = null)
    {
        path ??= Paths.ConfigFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>Applies command-line flags. Returns unparsed positional arguments.</summary>
    public List<string> Apply(string[] args)
    {
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : throw new ToolError(ErrorCodes.InvalidArgument, $"{a} needs a value");
            string key = a, inlineVal = "";
            int eq = a.IndexOf('=');
            if (a.StartsWith("--") && eq > 0) { key = a[..eq]; inlineVal = a[(eq + 1)..]; }
            string Val() => inlineVal.Length > 0 ? inlineVal : Next()!;
            switch (key)
            {
                case "--http": Transport = "http"; break;
                case "--stdio": Transport = "stdio"; break;
                case "--transport": Transport = Val(); break;
                case "--port": Port = int.Parse(Val()); break;
                case "--bind": Bind = Val(); break;
                case "--allow-remote": AllowNonLocal = true; break;
                case "--token": Token = Val(); break;
                case "--exclude": case "--exclude-tools":
                    ExcludeTools.AddRange(Val().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                case "--confirm-destructive": ConfirmDestructive = true; break;
                case "--no-confirm": ConfirmDestructive = false; break;
                case "--no-highlight": Highlight = false; break;
                case "--stop-hotkey": StopHotkey = Val(); break;
                case "--log-file": LogFile = Val(); break;
                case "--verbose": case "-v": Verbose = true; break;
                case "--max-nodes": MaxNodes = int.Parse(Val()); break;
                case "--standalone": Standalone = true; break;
                default: rest.Add(a); break;
            }
        }
        return rest;
    }

    [JsonIgnore] public bool IsLocalBind => Bind is "127.0.0.1" or "localhost" or "::1" or "[::1]";

    public string EnsureToken()
    {
        var env = Environment.GetEnvironmentVariable("WINMCP_TOKEN");
        if (!string.IsNullOrWhiteSpace(Token)) return Token!;
        if (!string.IsNullOrWhiteSpace(env)) return Token = env.Trim();
        var saved = Load();
        if (!string.IsNullOrWhiteSpace(saved.Token)) return Token = saved.Token!;
        Token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        saved.Token = Token;
        saved.Save();
        return Token;
    }
}
