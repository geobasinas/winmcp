using System.Text;
using WinMcp.Util;

namespace WinMcp.Sys;

public static class FileOps
{
    public static string Full(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ToolError(ErrorCodes.InvalidArgument, "path is required");
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (path.StartsWith("~")) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        return Path.GetFullPath(path);
    }

    public static string Size(long b) => b < 1024 ? $"{b} B" : b < 1 << 20 ? $"{b / 1024.0:0.#} KB" : b < 1L << 30 ? $"{b / 1048576.0:0.#} MB" : $"{b / 1073741824.0:0.##} GB";

    public static string Read(string path, int offset, int limit, int maxChars)
    {
        var p = Full(path);
        if (!File.Exists(p)) throw new ToolError(ErrorCodes.NotFound, $"File not found: {p}");
        var fi = new FileInfo(p);
        using (var fs = File.OpenRead(p))
        {
            var head = new byte[Math.Min(8000, fi.Length)];
            int n = fs.Read(head, 0, head.Length);
            if (head.Take(n).Contains((byte)0) && !(n >= 2 && (head[0] == 0xFF && head[1] == 0xFE || head[0] == 0xFE && head[1] == 0xFF)))
                return $"{p}: binary file, {Size(fi.Length)}, modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}. Not shown.";
        }
        var lines = File.ReadAllLines(p);
        int start = Math.Max(0, offset - 1);
        int take = limit > 0 ? limit : lines.Length;
        var sb = new StringBuilder();
        int end = Math.Min(lines.Length, start + take);
        for (int i = start; i < end && sb.Length < maxChars; i++) sb.Append(lines[i]).Append('\n');
        var note = $"{p} ({lines.Length} lines, {Size(fi.Length)})";
        if (start > 0 || end < lines.Length || sb.Length >= maxChars) note += $", showing lines {start + 1}-{Math.Min(end, start + sb.ToString().Count(c => c == '\n'))}";
        return note + "\n" + ShellRunner.Clip(sb.ToString().TrimEnd('\n'), maxChars);
    }

    public static string Write(string path, string content, bool append)
    {
        var p = Full(path);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        bool existed = File.Exists(p);
        if (append) File.AppendAllText(p, content, existed ? ExistingEncoding(p) : new UTF8Encoding(false)); else File.WriteAllText(p, content, new UTF8Encoding(false));
        return $"{(append ? "appended to" : existed ? "overwrote" : "created")} {p} ({Size(new FileInfo(p).Length)})";
    }

    /// <summary>Encoding of an existing file from its byte-order mark (UTF-8 when there is none).</summary>
    private static Encoding ExistingEncoding(string p)
    {
        using var r = new StreamReader(p, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        r.Peek();
        return r.CurrentEncoding;
    }

    public static string Copy(string src, string dst, bool overwrite)
    {
        var s = Full(src); var d = Full(dst);
        if (Directory.Exists(d) && File.Exists(s)) d = Path.Combine(d, Path.GetFileName(s));
        if (File.Exists(s)) { Directory.CreateDirectory(Path.GetDirectoryName(d)!); File.Copy(s, d, overwrite); return $"copied {s} → {d}"; }
        if (Directory.Exists(s) && (d + "\\").StartsWith(s.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            throw new ToolError(ErrorCodes.InvalidArgument, $"Cannot copy folder {s} into itself ({d}).");
        if (Directory.Exists(s)) { int n = CopyDir(s, d, overwrite); return $"copied folder {s} → {d} ({n} files)"; }
        throw new ToolError(ErrorCodes.NotFound, $"Not found: {s}");
    }

    private static int CopyDir(string s, string d, bool overwrite)
    {
        Directory.CreateDirectory(d);
        int n = 0;
        foreach (var f in Directory.GetFiles(s)) { File.Copy(f, Path.Combine(d, Path.GetFileName(f)), overwrite); n++; }
        foreach (var sub in Directory.GetDirectories(s)) n += CopyDir(sub, Path.Combine(d, Path.GetFileName(sub)), overwrite);
        return n;
    }

    public static string Move(string src, string dst, bool overwrite)
    {
        var s = Full(src); var d = Full(dst);
        if (Directory.Exists(d) && File.Exists(s)) d = Path.Combine(d, Path.GetFileName(s));
        if (File.Exists(s)) { Directory.CreateDirectory(Path.GetDirectoryName(d)!); File.Move(s, d, overwrite); return $"moved {s} → {d}"; }
        if (Directory.Exists(s)) { Directory.Move(s, d); return $"moved folder {s} → {d}"; }
        throw new ToolError(ErrorCodes.NotFound, $"Not found: {s}");
    }

    public static string Delete(string path, bool recursive)
    {
        var p = Full(path);
        if (p.Length <= 3) throw new ToolError(ErrorCodes.InvalidArgument, "Refusing to delete a drive root.");
        if (File.Exists(p)) { File.Delete(p); return $"deleted {p}"; }
        if (Directory.Exists(p))
        {
            if (!recursive && Directory.EnumerateFileSystemEntries(p).Any())
                throw new ToolError(ErrorCodes.InvalidArgument, $"{p} is a non-empty folder; pass recursive=true to delete it with its contents.");
            Directory.Delete(p, recursive);
            return $"deleted folder {p}";
        }
        throw new ToolError(ErrorCodes.NotFound, $"Not found: {p}");
    }

    public static string List(string path, string? pattern, bool recursive, int max)
    {
        var p = Full(path);
        if (!Directory.Exists(p)) throw new ToolError(ErrorCodes.NotFound, $"Folder not found: {p}");
        var opts = new EnumerationOptions { RecurseSubdirectories = recursive, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System, MatchCasing = MatchCasing.CaseInsensitive };
        var sb = new StringBuilder();
        int n = 0, total = 0;
        foreach (var e in new DirectoryInfo(p).EnumerateFileSystemInfos(string.IsNullOrEmpty(pattern) ? "*" : pattern, opts))
        {
            total++;
            if (n >= max) continue;
            n++;
            var rel = Path.GetRelativePath(p, e.FullName);
            if (e is DirectoryInfo) sb.Append(rel).Append("\\\n");
            else sb.Append(rel).Append("  ").Append(Size(((FileInfo)e).Length)).Append("  ").Append(e.LastWriteTime.ToString("yyyy-MM-dd HH:mm")).Append('\n');
            if (total > max * 20) break;
        }
        var head = $"{p}: {(total > n ? $"{n} of {total}{(total > max * 20 ? "+" : "")}" : n.ToString())} entries\n";
        return head + sb.ToString().TrimEnd();
    }

    public static string Search(string path, string? pattern, string? contains, int max)
    {
        var p = Full(path);
        if (!Directory.Exists(p)) throw new ToolError(ErrorCodes.NotFound, $"Folder not found: {p}");
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        var sb = new StringBuilder();
        int n = 0;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        foreach (var f in Directory.EnumerateFiles(p, string.IsNullOrEmpty(pattern) ? "*" : pattern, opts))
        {
            if (n >= max || sw.ElapsedMilliseconds > 20000) break;
            if (!string.IsNullOrEmpty(contains))
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Length > 20_000_000) continue;
                    int lineNo = 0; string? hit = null;
                    foreach (var line in File.ReadLines(f))
                    {
                        lineNo++;
                        if (line.Contains(contains, StringComparison.OrdinalIgnoreCase)) { hit = $"{lineNo}: {Text.Truncate(line.Trim(), 160)}"; break; }
                        if (line.Contains('\0')) break;
                    }
                    if (hit == null) continue;
                    sb.Append(Path.GetRelativePath(p, f)).Append(':').Append(hit).Append('\n');
                }
                catch { continue; }
            }
            else sb.Append(Path.GetRelativePath(p, f)).Append('\n');
            n++;
        }
        var stopped = sw.ElapsedMilliseconds > 20000 ? " (stopped after 20 s)" : n >= max ? $" (first {max})" : "";
        return $"{n} matches under {p}{stopped}\n" + sb.ToString().TrimEnd();
    }

    public static string Info(string path)
    {
        var p = Full(path);
        if (File.Exists(p))
        {
            var f = new FileInfo(p);
            var ver = "";
            try { var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(p); if (!string.IsNullOrEmpty(v.FileVersion)) ver = $"\nversion: {v.FileVersion} {v.ProductName}"; } catch { }
            return $"{p}\nfile, {Size(f.Length)} ({f.Length} bytes)\ncreated: {f.CreationTime:yyyy-MM-dd HH:mm:ss}\nmodified: {f.LastWriteTime:yyyy-MM-dd HH:mm:ss}\naccessed: {f.LastAccessTime:yyyy-MM-dd HH:mm:ss}\nattributes: {f.Attributes}{ver}";
        }
        if (Directory.Exists(p))
        {
            var d = new DirectoryInfo(p);
            int files = 0, dirs = 0;
            try { files = d.EnumerateFiles().Count(); dirs = d.EnumerateDirectories().Count(); } catch { }
            return $"{p}\nfolder, {files} files, {dirs} folders\ncreated: {d.CreationTime:yyyy-MM-dd HH:mm:ss}\nmodified: {d.LastWriteTime:yyyy-MM-dd HH:mm:ss}\nattributes: {d.Attributes}";
        }
        throw new ToolError(ErrorCodes.NotFound, $"Not found: {p}");
    }
}
