using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OneDriveForceSync.Core;

public enum NameProblem
{
    None,
    InvalidCharacters,
    ReservedName,
    LeadingOrTrailingSpace,
    TrailingDot,
    VtiSegment,
    LockFile,
}

/// <summary>OneDrive / SharePoint naming restrictions (see Microsoft "Restrictions and limitations in OneDrive and SharePoint").</summary>
public static class NameRules
{
    /// <summary>Paths longer than this (decoded, relative to the library root) are rejected by OneDrive.</summary>
    public const int MaxCloudPathLength = 400;
    /// <summary>Classic Win32 MAX_PATH; longer local paths break many desktop apps unless long paths are enabled.</summary>
    public const int ClassicMaxPath = 260;
    /// <summary>OneDrive upload limit per file.</summary>
    public const long MaxFileBytes = 250L * 1024 * 1024 * 1024;

    const string InvalidChars = "\"*:<>?/\\|";
    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>Items the OneDrive client silently skips. They are not errors, so the scanner does not report them.</summary>
    public static bool IsIgnoredByClient(string name) =>
        name.StartsWith("~$", StringComparison.Ordinal)
        || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
        || name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith("~", StringComparison.Ordinal) && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
        || name.StartsWith(".849C9593-D756-4E56-8D6E-42412F2A707B", StringComparison.OrdinalIgnoreCase);

    public static NameProblem Check(string name)
    {
        if (string.IsNullOrEmpty(name)) return NameProblem.None;
        if (name.IndexOfAny(InvalidChars.ToCharArray()) >= 0 || name.Any(c => c < 0x20)) return NameProblem.InvalidCharacters;
        if (name != name.Trim(' ')) return NameProblem.LeadingOrTrailingSpace;
        if (name.EndsWith(".", StringComparison.Ordinal)) return NameProblem.TrailingDot;
        var stem = name;
        var dot = name.IndexOf('.');
        if (dot > 0) stem = name.Substring(0, dot);
        if (Reserved.Contains(stem.TrimEnd(' '))) return NameProblem.ReservedName;
        if (name.IndexOf("_vti_", StringComparison.OrdinalIgnoreCase) >= 0) return NameProblem.VtiSegment;
        if (name.Equals(".lock", StringComparison.OrdinalIgnoreCase)) return NameProblem.LockFile;
        return NameProblem.None;
    }

    public static string Describe(NameProblem problem) => problem switch
    {
        NameProblem.InvalidCharacters => "包含 OneDrive 不允许的字符（\" * : < > ? / \\ |）",
        NameProblem.ReservedName => "使用了 Windows 保留名称（CON、PRN、AUX、NUL、COM0-9、LPT0-9）",
        NameProblem.LeadingOrTrailingSpace => "名称首尾有空格",
        NameProblem.TrailingDot => "名称以句点结尾",
        NameProblem.VtiSegment => "名称包含 SharePoint 保留片段 _vti_",
        NameProblem.LockFile => "名称为保留的 .lock",
        _ => "",
    };

    static readonly Dictionary<char, char> FullWidth = new()
    {
        ['"'] = '＂', ['*'] = '＊', [':'] = '：', ['<'] = '＜', ['>'] = '＞',
        ['?'] = '？', ['/'] = '／', ['\\'] = '＼', ['|'] = '｜',
    };

    /// <summary>Suggests a valid name that keeps the original look (full-width look-alikes for forbidden characters).</summary>
    public static string Suggest(string name, Func<string, bool>? exists = null)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (FullWidth.TryGetValue(c, out var replacement)) sb.Append(replacement);
            else if (c < 0x20) sb.Append('_');
            else sb.Append(c);
        }
        var result = sb.ToString().Trim(' ');
        while (result.EndsWith(".", StringComparison.Ordinal)) result = result.Substring(0, result.Length - 1).TrimEnd(' ');
        result = Regex.Replace(result, "_vti_", "_vti-", RegexOptions.IgnoreCase);
        if (result.Equals(".lock", StringComparison.OrdinalIgnoreCase)) result = "_lock";
        if (result.Length == 0) result = "未命名";
        var dot = result.IndexOf('.');
        var stem = dot > 0 ? result.Substring(0, dot) : result;
        if (Reserved.Contains(stem)) result = stem + "_" + (dot > 0 ? result.Substring(dot) : "");
        if (exists == null || !exists(result) || string.Equals(result, name, StringComparison.Ordinal)) return result;
        var ext = System.IO.Path.GetExtension(result);
        var baseName = result.Substring(0, result.Length - ext.Length);
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{baseName} ({i}){ext}";
            if (!exists(candidate)) return candidate;
        }
        return baseName + " (" + Guid.NewGuid().ToString("N").Substring(0, 6) + ")" + ext;
    }
}
