using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace OneDriveForceSync.Core;

public sealed class PendingFile
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public long Size { get; set; }
    public string Kind { get; set; } = "new";        // new: OneDrive has not taken it over yet | modified: local change not uploaded
    public DateTime SinceUtc { get; set; }
    public bool Stuck { get; set; }
    public string Reason { get; set; } = "";
    public string ReasonKind { get; set; } = "wait"; // wait | name | path | size | locked | unknown
}

public sealed class PendingResult
{
    public long Files { get; set; }
    public long Synced { get; set; }
    public int Total { get; set; }
    public int StuckCount { get; set; }
    public bool Cancelled { get; set; }
    public long ElapsedMs { get; set; }
    /// <summary>Folders whose files carry no cloud state (Files On-Demand off), where nothing can be concluded.</summary>
    public List<string> Unreadable { get; set; } = new();
    public List<string> Blockers { get; set; } = new();
    public List<PendingFile> Items { get; set; } = new();
}

/// <summary>Finds files whose cloud state is not "in sync". Reads directory listings only; nothing is opened or downloaded.</summary>
public static class PendingScanner
{
    public const int Placeholder = 0x1, InSync = 0x8; // CF_PLACEHOLDER_STATE
    public const int MaxItems = 3000;
    public static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(10);

    public static PendingResult Run(IFileSystemSource source, IEnumerable<ScanRoot> roots, Func<uint, uint, int> state,
        Func<string, (bool? inSync, DateTime? changedUtc)>? confirm, CancellationToken cancel, Action<long, string>? progress = null)
    {
        var result = new PendingResult();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long lastReport = 0;
        foreach (var root in roots)
        {
            long files = 0, placeholders = 0;
            var found = new List<PendingFile>();
            var count = 0;
            var stack = new Stack<string>();
            stack.Push(root.Path.TrimEnd('\\'));
            while (stack.Count > 0)
            {
                if (cancel.IsCancellationRequested) { result.Cancelled = true; break; }
                var dir = stack.Pop();
                IEnumerable<FsEntry> entries;
                try { entries = source.List(dir); }
                catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { continue; }
                foreach (var e in entries)
                {
                    if (FileAttr.IsLinkTag(e.ReparseTag)) continue;
                    var path = dir + "\\" + e.Name;
                    if (e.IsDirectory) { stack.Push(path); continue; }
                    if (NameRules.IsIgnoredByClient(e.Name)) continue;
                    files++;
                    var s = state(e.Attributes, e.ReparseTag);
                    var cloud = (s & Placeholder) != 0;
                    var since = e.LastWriteUtc;
                    if (cloud && (s & InSync) != 0) { placeholders++; result.Synced++; continue; }
                    // The listing is only a hint. Before calling a file "not synced", ask the file itself.
                    if (confirm != null)
                    {
                        var (inSync, changed) = confirm(path);
                        if (inSync != null) cloud = true;
                        if (inSync == true) { placeholders++; result.Synced++; continue; }
                        // Copied or moved files keep their old "modified" date; the change time tells when they arrived.
                        if (changed is { } c && c > since) since = c;
                    }
                    if (cloud) placeholders++;
                    count++;
                    if (found.Count < MaxItems)
                        found.Add(new PendingFile { Path = path, Name = e.Name, Root = root.Path, Size = e.Size, Kind = cloud ? "modified" : "new", SinceUtc = since });
                }
                if (progress != null && clock.ElapsedMilliseconds - lastReport > 200) { lastReport = clock.ElapsedMilliseconds; progress(result.Files + files, dir); }
            }
            result.Files += files;
            // Not one file has a cloud state: On-Demand is off here, so "no state" says nothing about upload.
            if (files > 0 && placeholders == 0) { result.Unreadable.Add(root.Path); continue; }
            result.Total += count;
            result.Items.AddRange(found);
        }
        result.ElapsedMs = clock.ElapsedMilliseconds;
        return result;
    }

    /// <summary>Problem with the file itself, judged by OneDrive's published limits. Null when there is none.</summary>
    public static (string kind, string text)? RuleProblem(PendingFile f)
    {
        var relative = f.Path.Length > f.Root.TrimEnd('\\').Length ? f.Path.Substring(f.Root.TrimEnd('\\').Length + 1) : f.Name;
        foreach (var part in relative.Split('\\'))
            if (NameRules.Check(part) != NameProblem.None)
                return ("name", part == f.Name ? "文件名包含 OneDrive 不接受的内容" : $"所在文件夹“{part}”的名称不被 OneDrive 接受");
        if (relative.Length > NameRules.MaxCloudPathLength) return ("path", $"云端路径 {relative.Length} 个字符，超过 {NameRules.MaxCloudPathLength} 的上限");
        if (f.Size > NameRules.MaxFileBytes) return ("size", "文件超过 250 GB 的上限");
        return null;
    }

    public static void Classify(PendingResult r, IDictionary<string, string> lockedBy, DateTime nowUtc)
    {
        foreach (var f in r.Items)
        {
            var old = nowUtc - f.SinceUtc > StuckAfter;
            if (RuleProblem(f) is { } p) { f.ReasonKind = p.kind; f.Reason = p.text; f.Stuck = true; }
            else if (lockedBy.TryGetValue(f.Path, out var app)) { f.ReasonKind = "locked"; f.Reason = $"正被 {app} 打开，关闭后才会上传"; f.Stuck = old; }
            else if (!old) { f.ReasonKind = "wait"; f.Reason = "刚刚修改，正在排队或上传"; }
            else { f.ReasonKind = "unknown"; f.Stuck = true; f.Reason = "OneDrive 迟迟没有处理，也没有给出原因"; }
        }
        r.Items = r.Items.OrderByDescending(f => f.Stuck).ThenBy(f => f.SinceUtc).ToList();
        r.StuckCount = r.Items.Count(f => f.Stuck);
    }
}
