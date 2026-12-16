using System.Diagnostics;
using System.Text;
using WinMcp.Util;

namespace WinMcp.Sys;

public static class ProcessOps
{
    public static string List(string? filter, string sort, int max)
    {
        var procs = Process.GetProcesses();
        var rows = new List<(int Pid, string Name, long Mem, string Title, double Cpu)>();
        foreach (var p in procs)
        {
            try
            {
                if (!string.IsNullOrEmpty(filter) && !p.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase) && p.Id.ToString() != filter
                    && !(p.MainWindowTitle?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)) continue;
                double cpu = 0;
                try { cpu = p.TotalProcessorTime.TotalSeconds; } catch { }
                rows.Add((p.Id, p.ProcessName, p.WorkingSet64, p.MainWindowTitle ?? "", cpu));
            }
            catch { }
            finally { p.Dispose(); }
        }
        rows = (sort switch
        {
            "name" => rows.OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            "pid" => rows.OrderBy(r => r.Pid),
            "cpu" => rows.OrderByDescending(r => r.Cpu),
            _ => rows.OrderByDescending(r => r.Mem),
        }).ToList();
        var sb = new StringBuilder();
        sb.Append($"{rows.Count} processes{(rows.Count > max ? $", top {max} by {sort}" : "")}\npid name memory cpu-seconds window\n");
        foreach (var r in rows.Take(max))
            sb.Append(r.Pid).Append(' ').Append(r.Name).Append(' ').Append(FileOps.Size(r.Mem)).Append(' ').Append(r.Cpu.ToString("0.#"))
              .Append(r.Title.Length > 0 ? " " + Text.Quote(Text.Truncate(r.Title, 60)) : "").Append('\n');
        return sb.ToString().TrimEnd();
    }

    public static string Kill(int? pid, string? name, bool tree)
    {
        var targets = new List<Process>();
        if (pid is int id) { try { targets.Add(Process.GetProcessById(id)); } catch { throw new ToolError(ErrorCodes.NotFound, $"No process with pid {id}"); } }
        else if (!string.IsNullOrEmpty(name))
        {
            var n = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
            targets.AddRange(Process.GetProcessesByName(n));
            if (targets.Count == 0) throw new ToolError(ErrorCodes.NotFound, $"No process named {Text.Quote(name)}");
        }
        else throw new ToolError(ErrorCodes.InvalidArgument, "pid or name is required");
        int self = Environment.ProcessId;
        var done = new List<string>();
        var failed = new List<string>();
        foreach (var p in targets)
        {
            using (p)
            {
                if (p.Id == self || p.Id <= 4) { failed.Add($"{p.Id} (protected)"); continue; }
                try { p.Kill(tree); p.WaitForExit(3000); done.Add($"{p.ProcessName} ({p.Id})"); }
                catch (Exception e) { failed.Add($"{p.Id}: {e.Message}"); }
            }
        }
        var s = done.Count > 0 ? "killed " + string.Join(", ", done) : "killed nothing";
        if (failed.Count > 0) s += "; failed: " + string.Join("; ", failed) + (failed.Any(f => f.Contains("denied", StringComparison.OrdinalIgnoreCase)) ? " (elevated process? install with --elevated)" : "");
        return s;
    }
}
