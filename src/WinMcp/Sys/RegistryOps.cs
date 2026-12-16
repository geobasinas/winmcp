using System.Text;
using Microsoft.Win32;
using WinMcp.Util;

namespace WinMcp.Sys;

public static class RegistryOps
{
    private static (RegistryKey Hive, string Sub, string HiveName) Split(string path)
    {
        path = path.Trim().Replace('/', '\\').TrimEnd('\\');
        if (path.StartsWith("Registry::", StringComparison.OrdinalIgnoreCase)) path = path[10..];
        var i = path.IndexOf('\\');
        var hive = (i < 0 ? path : path[..i]).TrimEnd(':').ToUpperInvariant();
        var sub = i < 0 ? "" : path[(i + 1)..];
        RegistryKey key = hive switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => Registry.CurrentUser,
            "HKLM" or "HKEY_LOCAL_MACHINE" => Registry.LocalMachine,
            "HKCR" or "HKEY_CLASSES_ROOT" => Registry.ClassesRoot,
            "HKU" or "HKEY_USERS" => Registry.Users,
            "HKCC" or "HKEY_CURRENT_CONFIG" => Registry.CurrentConfig,
            _ => throw new ToolError(ErrorCodes.InvalidArgument, $"Unknown hive in {Text.Quote(path)}; start with HKCU\\, HKLM\\, HKCR\\, HKU\\ or HKCC\\."),
        };
        return (key, sub, hive);
    }

    private static string Fmt(object? v, RegistryValueKind k) => v switch
    {
        null => "(null)",
        string[] a => string.Join(" | ", a),
        byte[] b => Convert.ToHexString(b.Length > 64 ? b[..64] : b) + (b.Length > 64 ? $"… ({b.Length} bytes)" : ""),
        int i when k == RegistryValueKind.DWord => $"{i} (0x{i:X})",
        long l => $"{l} (0x{l:X})",
        _ => v.ToString() ?? "",
    };

    public static string Get(string path, string? name)
    {
        var (hive, sub, _) = Split(path);
        using var k = hive.OpenSubKey(sub) ?? throw new ToolError(ErrorCodes.NotFound, $"Key not found: {path}");
        if (name == null) return List(path, 200);
        var v = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (v == null) throw new ToolError(ErrorCodes.NotFound, $"Value {Text.Quote(name)} not found in {path}");
        var kind = k.GetValueKind(name);
        return $"{path}\\{(name.Length == 0 ? "(Default)" : name)} [{kind}] = {Fmt(v, kind)}";
    }

    public static string Set(string path, string name, string data, string? type)
    {
        var (hive, sub, _) = Split(path);
        using var k = hive.CreateSubKey(sub, true) ?? throw new ToolError(ErrorCodes.Failed, $"Cannot open {path} for writing");
        var kind = (type ?? "string").ToLowerInvariant() switch
        {
            "string" or "sz" or "reg_sz" => RegistryValueKind.String,
            "expand" or "expand_sz" or "reg_expand_sz" => RegistryValueKind.ExpandString,
            "dword" or "reg_dword" => RegistryValueKind.DWord,
            "qword" or "reg_qword" => RegistryValueKind.QWord,
            "multi" or "multi_sz" or "reg_multi_sz" => RegistryValueKind.MultiString,
            "binary" or "reg_binary" => RegistryValueKind.Binary,
            _ => throw new ToolError(ErrorCodes.InvalidArgument, "type must be string, expand, dword, qword, multi or binary"),
        };
        object val = kind switch
        {
            RegistryValueKind.DWord => unchecked((int)ParseU(data, uint.MaxValue)),
            RegistryValueKind.QWord => unchecked((long)ParseU(data, ulong.MaxValue)),
            RegistryValueKind.MultiString => data.Split('\n').Select(s => s.TrimEnd('\r')).ToArray(),
            RegistryValueKind.Binary => Convert.FromHexString(data.Replace(" ", "").Replace(",", "")),
            _ => data,
        };
        var old = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        k.SetValue(name, val, kind);
        return $"set {path}\\{(name.Length == 0 ? "(Default)" : name)} [{kind}] = {Fmt(val, kind)}" + (old != null ? $" (was {Fmt(old, kind)})" : " (new)");
    }

    private static ulong ParseU(string s, ulong max)
    {
        s = s.Trim();
        ulong v = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt64(s[2..], 16)
            : s.StartsWith('-') ? unchecked((ulong)long.Parse(s)) : ulong.Parse(s);
        if (max == uint.MaxValue && s.StartsWith('-')) v &= uint.MaxValue;
        if (v > max) throw new ToolError(ErrorCodes.InvalidArgument, $"{s} is too large");
        return v;
    }

    public static string Delete(string path, string? name)
    {
        var (hive, sub, _) = Split(path);
        if (string.IsNullOrEmpty(sub)) throw new ToolError(ErrorCodes.InvalidArgument, "Refusing to delete a hive root.");
        if (name != null)
        {
            using var k = hive.OpenSubKey(sub, true) ?? throw new ToolError(ErrorCodes.NotFound, $"Key not found: {path}");
            if (k.GetValue(name) == null && !k.GetValueNames().Contains(name)) throw new ToolError(ErrorCodes.NotFound, $"Value {Text.Quote(name)} not found in {path}");
            k.DeleteValue(name);
            return $"deleted value {path}\\{name}";
        }
        using (var check = hive.OpenSubKey(sub)) if (check == null) throw new ToolError(ErrorCodes.NotFound, $"Key not found: {path}");
        hive.DeleteSubKeyTree(sub);
        return $"deleted key {path} (with subkeys)";
    }

    public static string List(string path, int max)
    {
        var (hive, sub, _) = Split(path);
        using var k = (sub.Length == 0 ? hive : hive.OpenSubKey(sub)) ?? throw new ToolError(ErrorCodes.NotFound, $"Key not found: {path}");
        var sb = new StringBuilder();
        var subs = k.GetSubKeyNames();
        var vals = k.GetValueNames();
        sb.Append($"{path}: {subs.Length} subkeys, {vals.Length} values\n");
        foreach (var s in subs.Take(max)) sb.Append(s).Append("\\\n");
        if (subs.Length > max) sb.Append($"… {subs.Length - max} more subkeys\n");
        foreach (var v in vals.Take(max))
        {
            var kind = k.GetValueKind(v);
            sb.Append(v.Length == 0 ? "(Default)" : v).Append(" [").Append(kind).Append("] = ").Append(Text.Truncate(Fmt(k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames), kind), 200)).Append('\n');
        }
        if (vals.Length > max) sb.Append($"… {vals.Length - max} more values\n");
        return sb.ToString().TrimEnd();
    }
}
