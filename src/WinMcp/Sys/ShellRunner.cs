using System.Diagnostics;
using System.Text;
using WinMcp.Util;

namespace WinMcp.Sys;

public static class ShellRunner
{
    public static async Task<string> RunAsync(string command, int timeoutSec, string? cwd, int maxChars, CancellationToken ct)
    {
        var exe = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = string.IsNullOrEmpty(cwd) ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) : Environment.ExpandEnvironmentVariables(cwd),
        };
        foreach (var a in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand" }) psi.ArgumentList.Add(a);
        var script = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;$OutputEncoding=[Text.Encoding]::UTF8;\n" + command;
        psi.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var p = new Process { StartInfo = psi };
        var sw = Stopwatch.StartNew();
        p.Start();
        p.StandardInput.Close();
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        bool timedOut = false;
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, timeoutSec)));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                timedOut = !ct.IsCancellationRequested;
                try { p.Kill(entireProcessTree: true); } catch { }
                if (!timedOut) throw;
            }
        }
        var stdout = await outTask; var stderr = await errTask;
        var sb = new StringBuilder();
        sb.Append(timedOut ? $"TIMED OUT after {timeoutSec}s (process killed)" : $"exit code {p.ExitCode}").Append($" in {sw.ElapsedMilliseconds} ms\n");
        if (stdout.Length > 0) sb.Append(Clip(stdout.TrimEnd(), maxChars)).Append('\n');
        if (stderr.Length > 0) sb.Append("stderr:\n").Append(Clip(CleanErr(stderr).TrimEnd(), Math.Max(2000, maxChars / 4))).Append('\n');
        return sb.ToString().TrimEnd();
    }

    private static string CleanErr(string s) => s.Contains("#< CLIXML") ? System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", " ").Replace("_x000D__x000A_", "\n") : s;

    public static string Clip(string s, int max) => s.Length <= max ? s : s[..(max / 2)] + $"\n… [{s.Length - max} characters omitted] …\n" + s[^(max / 2)..];
}
