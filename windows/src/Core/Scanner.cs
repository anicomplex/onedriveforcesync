using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace OneDriveForceSync.Core;

public static class FileAttr
{
    public const uint ReadOnly = 0x1, Hidden = 0x2, System = 0x4, Directory = 0x10, Archive = 0x20, Normal = 0x80,
        Temporary = 0x100, SparseFile = 0x200, ReparsePoint = 0x400, Offline = 0x1000, NotContentIndexed = 0x2000,
        Pinned = 0x80000, Unpinned = 0x100000, RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;

    public const uint TagSymlink = 0xA000000C, TagMountPoint = 0xA0000003;

    /// <summary>IO_REPARSE_TAG_CLOUD and its 16 variants (0x9000x01A).</summary>
    public static bool IsCloudTag(uint tag) => (tag & 0xFFFF0FFF) == 0x9000001A;
    public static bool IsLinkTag(uint tag) => tag == TagSymlink || tag == TagMountPoint;

    /// <summary>True when the content is not stored on this device (Files On-Demand placeholder).</summary>
    public static bool IsCloudOnly(uint attributes) => (attributes & (RecallOnDataAccess | Offline)) != 0;
}

public sealed class FsEntry
{
    public string Name { get; set; } = "";
    public bool IsDirectory { get; set; }
    public uint Attributes { get; set; }
    public long Size { get; set; }
    public DateTime LastWriteUtc { get; set; }
    public DateTime LastAccessUtc { get; set; }
    public uint ReparseTag { get; set; }
}

/// <summary>Lists one directory without following links or opening file contents.</summary>
public interface IFileSystemSource
{
    IEnumerable<FsEntry> List(string directory);
}

public sealed class ScanRoot
{
    public string Path { get; set; } = "";
    public string Label { get; set; } = "";
    public string Kind { get; set; } = "account";
}

public sealed class ScanOptions
{
    public int MaxEntries { get; set; } = 1_500_000;
    public TimeSpan TimeLimit { get; set; } = TimeSpan.FromMinutes(4);
    public int FreeableAfterDays { get; set; } = 60;
    public string MachineName { get; set; } = Environment.MachineName;
    public bool LongPathsEnabled { get; set; }
    public DateTime NowUtc { get; set; } = DateTime.UtcNow;
    public CancellationToken Cancel { get; set; }
    public Action<ScanProgress>? Progress { get; set; }
    public int MaxIssuesPerKind { get; set; } = 2000;
}

public sealed class ScanProgress
{
    public long Entries { get; set; }
    public long Files { get; set; }
    public long Folders { get; set; }
    public long Bytes { get; set; }
    public string Current { get; set; } = "";
    public int Issues { get; set; }
}

public sealed class ScanIssue
{
    public string Kind { get; set; } = "";       // name | cloudPath | localPath | size | link
    public string Severity { get; set; } = "warn"; // warn | error
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? Suggested { get; set; }
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public string? LinkType { get; set; }
}

public sealed class ConflictPair
{
    public string Folder { get; set; } = "";
    public string Original { get; set; } = "";
    public string Copy { get; set; } = "";
    public string Device { get; set; } = "";
    public long OriginalSize { get; set; }
    public long CopySize { get; set; }
    public DateTime OriginalModified { get; set; }
    public DateTime CopyModified { get; set; }
    public bool OriginalLocal { get; set; }
    public bool CopyLocal { get; set; }
}

public sealed class FolderUsage
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public long TotalBytes { get; set; }
    public long LocalBytes { get; set; }
    public long Files { get; set; }
}

public sealed class FileRef
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public DateTime LastUsed { get; set; }
}

public sealed class RootStats
{
    public string Path { get; set; } = "";
    public string Label { get; set; } = "";
    public string Kind { get; set; } = "";
    public bool Exists { get; set; }
    public long Files { get; set; }
    public long Folders { get; set; }
    public long TotalBytes { get; set; }
    public long LocalBytes { get; set; }
    public long CloudOnlyFiles { get; set; }
    public long PinnedFiles { get; set; }
    public long PinnedBytes { get; set; }
    public long FreeableFiles { get; set; }
    public long FreeableBytes { get; set; }
    public long Placeholders { get; set; }
}

public sealed class ScanResult
{
    public List<RootStats> Roots { get; } = new();
    public List<ScanIssue> Issues { get; } = new();
    public List<ConflictPair> Conflicts { get; } = new();
    public List<FolderUsage> TopFolders { get; } = new();
    public List<FileRef> Freeable { get; } = new();
    public List<FileRef> RecentLocalFiles { get; } = new();
    public List<string> OfficeOwnerFiles { get; } = new();
    public long Entries { get; set; }
    public long Files { get; set; }
    public long Folders { get; set; }
    public long TotalBytes { get; set; }
    public long LocalBytes { get; set; }
    public long FreeableBytes { get; set; }
    public long FreeableFiles { get; set; }
    public int UnreadableFolders { get; set; }
    public List<string> UnreadableSamples { get; } = new();
    public bool Truncated { get; set; }
    public string? TruncatedReason { get; set; }
    public bool Cancelled { get; set; }
    public double ElapsedMs { get; set; }
    public Dictionary<string, int> IssueCounts { get; } = new();
}

public sealed class SyncScanner
{
    readonly IFileSystemSource _fs;
    readonly ScanOptions _o;

    public SyncScanner(IFileSystemSource fs, ScanOptions options)
    {
        _fs = fs;
        _o = options;
    }

    public ScanResult Run(IEnumerable<ScanRoot> roots)
    {
        var result = new ScanResult();
        var clock = Stopwatch.StartNew();
        var lastProgress = Stopwatch.StartNew();
        var freeableAll = new List<FileRef>();
        var recent = new List<FileRef>();
        var cutoffFree = _o.NowUtc.AddDays(-Math.Max(1, _o.FreeableAfterDays));
        var cutoffRecent = _o.NowUtc.AddDays(-3);
        var kindCounts = new Dictionary<string, int>();

        void AddIssue(ScanIssue issue)
        {
            kindCounts.TryGetValue(issue.Kind, out var n);
            kindCounts[issue.Kind] = n + 1;
            if (n < _o.MaxIssuesPerKind) result.Issues.Add(issue);
        }

        foreach (var root in roots)
        {
            var stats = new RootStats { Path = root.Path, Label = root.Label, Kind = root.Kind };
            result.Roots.Add(stats);
            var rootName = System.IO.Path.GetFileName(root.Path.TrimEnd('\\', '/'));
            var folderUsage = new Dictionary<string, FolderUsage>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<(string dir, string rel, string? top)>();
            stack.Push((root.Path, "", null));
            stats.Exists = true;
            var first = true;

            while (stack.Count > 0)
            {
                if (_o.Cancel.IsCancellationRequested) { result.Cancelled = true; break; }
                if (result.Entries >= _o.MaxEntries) { result.Truncated = true; result.TruncatedReason = $"已达到单次上限 {_o.MaxEntries:N0} 个项目"; break; }
                if (clock.Elapsed > _o.TimeLimit) { result.Truncated = true; result.TruncatedReason = $"已达到时间上限 {_o.TimeLimit.TotalMinutes:0} 分钟"; break; }

                var (dir, rel, top) = stack.Pop();
                List<FsEntry> entries;
                try
                {
                    entries = _fs.List(dir).ToList();
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
                {
                    if (first) { stats.Exists = false; break; }
                    result.UnreadableFolders++;
                    if (result.UnreadableSamples.Count < 20) result.UnreadableSamples.Add(dir);
                    continue;
                }
                first = false;

                var names = new HashSet<string>(entries.Where(e => !e.IsDirectory).Select(e => e.Name), StringComparer.OrdinalIgnoreCase);
                var byName = entries.Where(e => !e.IsDirectory).GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                foreach (var e in entries)
                {
                    result.Entries++;
                    var path = System.IO.Path.Combine(dir, e.Name);
                    var relPath = rel.Length == 0 ? e.Name : rel + "\\" + e.Name;
                    var topKey = top ?? (e.IsDirectory ? e.Name : "");

                    if (NameRules.IsIgnoredByClient(e.Name))
                    {
                        if (!e.IsDirectory && e.Name.StartsWith("~$", StringComparison.Ordinal) && result.OfficeOwnerFiles.Count < 200)
                            result.OfficeOwnerFiles.Add(path);
                        continue;
                    }

                    var problem = NameRules.Check(e.Name);
                    if (problem != NameProblem.None)
                    {
                        AddIssue(new ScanIssue
                        {
                            Kind = "name", Severity = "error", Path = path, Name = e.Name, Root = root.Path, IsDirectory = e.IsDirectory,
                            Detail = NameRules.Describe(problem), Size = e.Size,
                            Suggested = NameRules.Suggest(e.Name, n => names.Contains(n) || entries.Any(x => x.IsDirectory && string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))),
                        });
                    }

                    // Cloud path = "<library>/<relative path>"; OneDrive limits the decoded path to 400 characters.
                    var cloudLength = rootName.Length + 1 + relPath.Length;
                    if (cloudLength > NameRules.MaxCloudPathLength)
                    {
                        AddIssue(new ScanIssue
                        {
                            Kind = "cloudPath", Severity = "error", Path = path, Name = e.Name, Root = root.Path, IsDirectory = e.IsDirectory,
                            Detail = $"云端路径 {cloudLength} 个字符，超过 OneDrive 的 {NameRules.MaxCloudPathLength} 字符上限",
                        });
                    }
                    else if (!_o.LongPathsEnabled && path.Length >= NameRules.ClassicMaxPath)
                    {
                        AddIssue(new ScanIssue
                        {
                            Kind = "localPath", Severity = "warn", Path = path, Name = e.Name, Root = root.Path, IsDirectory = e.IsDirectory,
                            Detail = $"本地路径 {path.Length} 个字符，超过 260；部分程序将无法打开（系统未启用长路径）",
                        });
                    }

                    var isReparse = (e.Attributes & FileAttr.ReparsePoint) != 0;
                    if (isReparse && FileAttr.IsLinkTag(e.ReparseTag))
                    {
                        AddIssue(new ScanIssue
                        {
                            Kind = "link", Severity = "error", Path = path, Name = e.Name, Root = root.Path, IsDirectory = e.IsDirectory,
                            LinkType = e.ReparseTag == FileAttr.TagMountPoint ? "junction" : "symlink",
                            Detail = e.ReparseTag == FileAttr.TagMountPoint
                                ? "目录联接（Junction）：OneDrive 不支持同步联接，可能导致“正在处理更改”长时间不结束"
                                : "符号链接：OneDrive 不支持同步符号链接，可能导致同步卡住",
                        });
                        continue;
                    }

                    if (e.IsDirectory)
                    {
                        result.Folders++;
                        stats.Folders++;
                        if (isReparse && e.ReparseTag != 0 && !FileAttr.IsCloudTag(e.ReparseTag)) continue; // other reparse types: don't descend
                        stack.Push((path, relPath, topKey));
                        if (top == null && !folderUsage.ContainsKey(e.Name))
                            folderUsage[e.Name] = new FolderUsage { Path = path, Name = e.Name, Root = root.Path };
                        continue;
                    }

                    result.Files++;
                    stats.Files++;
                    var cloudOnly = FileAttr.IsCloudOnly(e.Attributes);
                    var placeholder = isReparse && FileAttr.IsCloudTag(e.ReparseTag) || cloudOnly;
                    var pinned = (e.Attributes & FileAttr.Pinned) != 0;
                    var local = cloudOnly ? 0 : e.Size;
                    stats.TotalBytes += e.Size;
                    stats.LocalBytes += local;
                    result.TotalBytes += e.Size;
                    result.LocalBytes += local;
                    if (placeholder) stats.Placeholders++;
                    if (cloudOnly) stats.CloudOnlyFiles++;
                    if (pinned) { stats.PinnedFiles++; stats.PinnedBytes += e.Size; }

                    var usageKey = top ?? "";
                    if (!folderUsage.TryGetValue(usageKey, out var usage))
                        folderUsage[usageKey] = usage = new FolderUsage { Path = top == null ? root.Path : System.IO.Path.Combine(root.Path, usageKey), Name = top ?? "（根目录中的文件）", Root = root.Path };
                    usage.TotalBytes += e.Size;
                    usage.LocalBytes += local;
                    usage.Files++;

                    if (e.Size > NameRules.MaxFileBytes)
                    {
                        AddIssue(new ScanIssue
                        {
                            Kind = "size", Severity = "error", Path = path, Name = e.Name, Root = root.Path, Size = e.Size,
                            Detail = "文件超过 OneDrive 单文件 250 GB 上限，无法上传",
                        });
                    }

                    var lastUsed = e.LastWriteUtc > e.LastAccessUtc ? e.LastWriteUtc : e.LastAccessUtc;
                    if (!cloudOnly && placeholder && !pinned && e.Size > 0 && lastUsed < cutoffFree)
                    {
                        stats.FreeableFiles++;
                        stats.FreeableBytes += e.Size;
                        result.FreeableFiles++;
                        result.FreeableBytes += e.Size;
                        freeableAll.Add(new FileRef { Path = path, Size = e.Size, LastUsed = lastUsed });
                        if (freeableAll.Count > 20000) TrimBySize(freeableAll, 10000);
                    }
                    if (!cloudOnly && e.LastWriteUtc >= cutoffRecent)
                    {
                        recent.Add(new FileRef { Path = path, Size = e.Size, LastUsed = e.LastWriteUtc });
                    }

                    var original = ConflictRules.OriginalNameFor(e.Name, _o.MachineName);
                    if (original != null && !string.Equals(original, e.Name, StringComparison.OrdinalIgnoreCase) && names.Contains(original))
                    {
                        var o = byName[original];
                        result.Conflicts.Add(new ConflictPair
                        {
                            Folder = dir,
                            Original = System.IO.Path.Combine(dir, o.Name),
                            Copy = path,
                            Device = ConflictRules.DeviceOf(e.Name, _o.MachineName) ?? "",
                            OriginalSize = o.Size, CopySize = e.Size,
                            OriginalModified = o.LastWriteUtc, CopyModified = e.LastWriteUtc,
                            OriginalLocal = !FileAttr.IsCloudOnly(o.Attributes), CopyLocal = !cloudOnly,
                        });
                    }
                }

                if (lastProgress.ElapsedMilliseconds >= 200)
                {
                    lastProgress.Restart();
                    _o.Progress?.Invoke(new ScanProgress
                    {
                        Entries = result.Entries, Files = result.Files, Folders = result.Folders, Bytes = result.TotalBytes,
                        Current = dir, Issues = result.Issues.Count + result.Conflicts.Count,
                    });
                }
            }

            result.TopFolders.AddRange(folderUsage.Values.Where(f => f.Files > 0 || f.TotalBytes > 0));
            if (result.Cancelled || result.Truncated) break;
        }

        result.TopFolders.Sort((a, b) => b.TotalBytes.CompareTo(a.TotalBytes));
        if (result.TopFolders.Count > 40) result.TopFolders.RemoveRange(40, result.TopFolders.Count - 40);
        TrimBySize(freeableAll, 5000);
        result.Freeable.AddRange(freeableAll);
        recent.Sort((a, b) => b.LastUsed.CompareTo(a.LastUsed));
        result.RecentLocalFiles.AddRange(recent.Take(3000));
        foreach (var kv in kindCounts) result.IssueCounts[kv.Key] = kv.Value;
        result.IssueCounts["conflict"] = result.Conflicts.Count;
        result.ElapsedMs = clock.Elapsed.TotalMilliseconds;
        _o.Progress?.Invoke(new ScanProgress { Entries = result.Entries, Files = result.Files, Folders = result.Folders, Bytes = result.TotalBytes, Current = "", Issues = result.Issues.Count + result.Conflicts.Count });
        return result;
    }

    static void TrimBySize(List<FileRef> list, int keep)
    {
        list.Sort((a, b) => b.Size.CompareTo(a.Size));
        if (list.Count > keep) list.RemoveRange(keep, list.Count - keep);
    }
}
