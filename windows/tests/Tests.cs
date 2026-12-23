using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OneDriveForceSync.Core;

static partial class Tests
{
    static int _pass, _fail;

    static void Check(bool ok, string name)
    {
        if (ok) _pass++;
        else
        {
            _fail++;
            Console.WriteLine("FAIL  " + name);
            if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != null) Console.WriteLine("::error title=Core test::" + name.Replace("\n", "%0A"));
        }
    }

    static void Eq<T>(T actual, T expected, string name) =>
        Check(EqualityComparer<T>.Default.Equals(actual, expected), $"{name}: expected <{expected}> got <{actual}>");

    static int Main()
    {
        NameRuleTests();
        ConflictTests();
        JsonTests();
        ScannerTests();
        ScoreTests();
        TreeIndexTests();
        GuardTests();
        PendingTests();
        ErrorCodeTests();
        JunkTests();
        BlackBoxTests();
        Console.WriteLine($"{_pass} passed, {_fail} failed");
        return _fail == 0 ? 0 : 1;
    }

    static void NameRuleTests()
    {
        Eq(NameRules.Check("报告.docx"), NameProblem.None, "normal name");
        Eq(NameRules.Check("a:b.txt"), NameProblem.InvalidCharacters, "colon");
        Eq(NameRules.Check("what?.txt"), NameProblem.InvalidCharacters, "question mark");
        Eq(NameRules.Check("x|y"), NameProblem.InvalidCharacters, "pipe");
        Eq(NameRules.Check(" lead.txt"), NameProblem.LeadingOrTrailingSpace, "leading space");
        Eq(NameRules.Check("trail "), NameProblem.LeadingOrTrailingSpace, "trailing space");
        Eq(NameRules.Check("ends."), NameProblem.TrailingDot, "trailing dot");
        Eq(NameRules.Check("CON"), NameProblem.ReservedName, "CON");
        Eq(NameRules.Check("con.txt"), NameProblem.ReservedName, "con.txt");
        Eq(NameRules.Check("LPT9.log"), NameProblem.ReservedName, "LPT9");
        Eq(NameRules.Check("CONSOLE.txt"), NameProblem.None, "CONSOLE is fine");
        Eq(NameRules.Check("COM10"), NameProblem.None, "COM10 is fine");
        Eq(NameRules.Check("my_vti_file"), NameProblem.VtiSegment, "_vti_");
        Eq(NameRules.Check(".lock"), NameProblem.LockFile, ".lock");
        Eq(NameRules.Check("file.lock"), NameProblem.None, "file.lock is fine");
        Eq(NameRules.Check("#100% done.txt"), NameProblem.None, "# and % allowed");
        Eq(NameRules.Check("emoji 😀.png"), NameProblem.None, "emoji allowed");
        Check(NameRules.IsIgnoredByClient("~$报告.docx"), "office owner file ignored");
        Check(NameRules.IsIgnoredByClient("desktop.ini"), "desktop.ini ignored");
        Check(!NameRules.IsIgnoredByClient("~notes.txt"), "tilde text file not ignored");

        Eq(NameRules.Suggest("报价单: 2026 版?.xlsx"), "报价单： 2026 版？.xlsx", "full-width replacement");
        Eq(NameRules.Suggest("旅行 "), "旅行", "trim");
        Eq(NameRules.Suggest("ends..."), "ends", "trailing dots");
        Eq(NameRules.Suggest("CON.txt"), "CON_.txt", "reserved name");
        Eq(NameRules.Suggest("a_vti_b"), "a_vti-b", "vti");
        Eq(NameRules.Suggest("???"), "？？？", "all invalid");
        Eq(NameRules.Suggest(" . "), "未命名", "empty after cleanup");
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a：b.txt", "a：b (2).txt" };
        Eq(NameRules.Suggest("a:b.txt", taken.Contains), "a：b (3).txt", "unique suggestion");
        foreach (var n in new[] { "a:b", " x ", "CON", "y.", "q_vti_" })
            Eq(NameRules.Check(NameRules.Suggest(n)), NameProblem.None, "suggestion valid for " + n);
    }

    static void ConflictTests()
    {
        Eq(ConflictRules.OriginalNameFor("预算-MYPC.xlsx", "MYPC"), "预算.xlsx", "own machine");
        Eq(ConflictRules.OriginalNameFor("预算-mypc-2.xlsx", "MYPC"), "预算.xlsx", "own machine numbered");
        Eq(ConflictRules.OriginalNameFor("plan-DESKTOP-AB12CDE.pptx", "OTHER"), "plan.pptx", "default desktop name");
        Eq(ConflictRules.OriginalNameFor("plan-LAPTOP-9QX7T2A-3.pptx", "OTHER"), "plan.pptx", "default laptop name numbered");
        Eq(ConflictRules.OriginalNameFor("report-v2.docx", "MYPC"), null, "plain hyphen");
        Eq(ConflictRules.OriginalNameFor("MYPC.txt", "MYPC"), null, "name equals machine");
        Eq(ConflictRules.OriginalNameFor("a-b-MYPC", "MYPC"), "a-b", "no extension");
        Eq(ConflictRules.DeviceOf("plan-DESKTOP-AB12CDE-2.pptx", "X"), "DESKTOP-AB12CDE-2", "device text");
    }

    static void JsonTests()
    {
        var obj = new Dictionary<string, object?>
        {
            ["s"] = "引号\"与\\反斜杠\n换行\u2028", ["n"] = 12.5, ["i"] = 42, ["b"] = true, ["z"] = null,
            ["l"] = new List<object?> { 1, "x", new Dictionary<string, object?> { ["k"] = false } },
            ["d"] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), ["big"] = 5_000_000_000L,
        };
        var text = Json.Serialize(obj);
        var back = (Dictionary<string, object?>)Json.Parse(text)!;
        Eq(back.Str("s"), "引号\"与\\反斜杠\n换行\u2028", "string round trip");
        Eq(back.Num("n"), 12.5, "double");
        Eq(back.Num("i"), 42.0, "int");
        Eq(back.Bool("b"), true, "bool");
        Check(back.ContainsKey("z") && back["z"] == null, "null");
        Eq(back.Str("d"), "2026-01-02T03:04:05.000Z", "date iso");
        Eq(back.Num("big"), 5e9, "long");
        Eq(((Dictionary<string, object?>)back.List("l")[2]!).Bool("k", true), false, "nested");
        Eq(Json.Serialize(new { FileName = "a", Count = 2 }), "{\"fileName\":\"a\",\"count\":2}", "camelCase objects");
        Eq(Json.Serialize(double.NaN), "null", "NaN");
        Eq(Json.Serialize("a\uD800b"), "\"a\\ud800b\"", "lone surrogate escaped");
        Eq(Json.Parse(Json.Serialize("😀")), (object)"😀", "surrogate pair round trip");
        Eq(((Dictionary<string, object?>)Json.Parse("{\"u\":\"\\u4e2d\\u6587\"}")!).Str("u"), "中文", "unicode escapes");
        var threw = false;
        try { Json.Parse("{\"a\":1,}"); } catch (FormatException) { threw = true; }
        Check(threw, "rejects trailing comma");
        threw = false;
        try { Json.Parse(new string('[', 200) + new string(']', 200)); } catch (FormatException) { threw = true; }
        Check(threw, "rejects deep nesting");
    }

    sealed class FakeFs : IFileSystemSource
    {
        public readonly Dictionary<string, List<FsEntry>> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Denied = new(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<FsEntry> List(string directory)
        {
            if (Denied.Contains(directory)) throw new UnauthorizedAccessException(directory);
            return Dirs.TryGetValue(directory, out var l) ? l : throw new DirectoryNotFoundException(directory);
        }
        public FakeFs Dir(string path, params FsEntry[] entries) { Dirs[path] = entries.ToList(); return this; }
    }

    static readonly DateTime Now = new(2026, 12, 16, 0, 0, 0, DateTimeKind.Utc);
    const uint CloudTag = 0x9000601A;

    static FsEntry F(string name, long size = 10, int ageDays = 1, uint attrs = FileAttr.Archive, uint tag = 0) =>
        new() { Name = name, Size = size, Attributes = attrs, ReparseTag = tag, LastWriteUtc = Now.AddDays(-ageDays), LastAccessUtc = Now.AddDays(-ageDays) };

    static FsEntry D(string name, uint extra = 0, uint tag = 0) =>
        new() { Name = name, IsDirectory = true, Attributes = FileAttr.Directory | extra, ReparseTag = tag };

    static void ScannerTests()
    {
        var root = Path.Combine("R", "OneDrive");
        var fs = new FakeFs()
            .Dir(root,
                F("ok.txt"), F("bad:name.txt"), F("~$open.docx"), F("desktop.ini"),
                F("预算.xlsx", 100, 5), F("预算-TESTPC.xlsx", 120, 1),
                F("solo-DESKTOP-ABCDEFG.txt"),
                D("docs"), D("photos", FileAttr.ReparsePoint, CloudTag),
                D("venv", FileAttr.ReparsePoint, FileAttr.TagMountPoint),
                F("link.txt", 0, 1, FileAttr.ReparsePoint, FileAttr.TagSymlink),
                D("private"))
            .Dir(Path.Combine(root, "docs"),
                F("huge.vhdx", NameRules.MaxFileBytes + 1),
                F(new string('x', 395) + ".txt"))
            .Dir(Path.Combine(root, "photos"),
                F("old-local.jpg", 5000, 200, FileAttr.ReparsePoint, CloudTag),
                F("old-pinned.jpg", 7000, 200, FileAttr.ReparsePoint | FileAttr.Pinned, CloudTag),
                F("cloud-only.jpg", 9000, 200, FileAttr.ReparsePoint | FileAttr.RecallOnDataAccess | FileAttr.Offline, CloudTag),
                F("recent.jpg", 3000, 2, FileAttr.ReparsePoint, CloudTag),
                F("not-placeholder.jpg", 4000, 400));
        fs.Denied.Add(Path.Combine(root, "private"));

        var progress = 0;
        var result = new SyncScanner(fs, new ScanOptions { MachineName = "TESTPC", NowUtc = Now, FreeableAfterDays = 60, Progress = _ => progress++ })
            .Run(new[] { new ScanRoot { Path = root, Label = "个人" } });

        int Count(string kind) => result.IssueCounts.TryGetValue(kind, out var n) ? n : 0;
        Eq(Count("name"), 1, "one invalid name");
        Eq(result.Issues.First(i => i.Kind == "name").Suggested, "bad：name.txt", "name suggestion");
        Eq(Count("link"), 2, "symlink + junction");
        Check(result.Issues.Any(i => i.Kind == "link" && i.LinkType == "junction" && i.Name == "venv"), "junction typed");
        Eq(Count("size"), 1, "oversized file");
        Eq(Count("cloudPath"), 1, "cloud path over 400");
        Eq(result.Conflicts.Count, 1, "conflict pair only when original exists");
        Eq(result.Conflicts[0].Device, "TESTPC", "conflict device");
        Eq(Path.GetFileName(result.Conflicts[0].Original), "预算.xlsx", "conflict original");
        Eq(result.FreeableFiles, 1L, "only unpinned, local, old placeholder is freeable");
        Eq(result.Freeable.Single().Size, 5000L, "freeable entry");
        Eq(result.UnreadableFolders, 1, "denied folder counted");
        Eq(result.OfficeOwnerFiles.Count, 1, "office owner file noted");
        Check(!result.Issues.Any(i => i.Name == "desktop.ini" || i.Name.StartsWith("~$")), "ignored files not reported");
        var photos = result.TopFolders.First(f => f.Name == "photos");
        Eq(photos.TotalBytes, 28000L, "folder total bytes");
        Eq(photos.LocalBytes, 19000L, "folder local bytes exclude cloud-only");
        Eq(result.Roots[0].CloudOnlyFiles, 1L, "cloud-only count");
        Eq(result.Roots[0].PinnedFiles, 1L, "pinned count");
        Check(result.RecentLocalFiles.Any(f => f.Path.EndsWith("recent.jpg")), "recent files collected");
        Check(!result.RecentLocalFiles.Any(f => f.Path.EndsWith("cloud-only.jpg")), "cloud-only files not lock-checked");
        Check(progress > 0, "progress reported");

        var limited = new SyncScanner(fs, new ScanOptions { MachineName = "TESTPC", NowUtc = Now, MaxEntries = 3 }).Run(new[] { new ScanRoot { Path = root } });
        Check(limited.Truncated && limited.TruncatedReason != null, "entry limit truncates");

        var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = new SyncScanner(fs, new ScanOptions { Cancel = cts.Token }).Run(new[] { new ScanRoot { Path = root } });
        Check(cancelled.Cancelled && cancelled.Files == 0, "cancellation");

        var missing = new SyncScanner(fs, new ScanOptions()).Run(new[] { new ScanRoot { Path = "nope" } });
        Check(!missing.Roots[0].Exists, "missing root flagged");

        // Real directory on this machine (no tags): just make sure nothing throws on a normal tree.
        var tmp = Path.Combine(Path.GetTempPath(), "odfs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(tmp, "a", "b"));
        // Windows itself refuses "?", but creates a name with a leading space without complaint.
        File.WriteAllText(Path.Combine(tmp, "a", "b", " x.txt"), "1");
        File.WriteAllText(Path.Combine(tmp, "a", "x.txt"), "1");
        File.WriteAllText(Path.Combine(tmp, "a", "x-DESKTOP-QQQQQQQ.txt"), "1");
        try
        {
            var real = new SyncScanner(new DotNetFs(), new ScanOptions()).Run(new[] { new ScanRoot { Path = tmp } });
            Eq(real.Files, 3L, "real tree files");
            Eq(real.IssueCounts.TryGetValue("name", out var n) ? n : 0, 1, "real tree invalid name");
            Eq(real.Conflicts.Count, 1, "real tree conflict");
        }
        finally { Directory.Delete(tmp, true); }
    }

    sealed class DotNetFs : IFileSystemSource
    {
        public IEnumerable<FsEntry> List(string directory) =>
            new DirectoryInfo(directory).EnumerateFileSystemInfos().Select(i => new FsEntry
            {
                Name = i.Name, IsDirectory = i is DirectoryInfo, Attributes = (uint)i.Attributes,
                Size = i is FileInfo f ? f.Length : 0, LastWriteUtc = i.LastWriteTimeUtc, LastAccessUtc = i.LastAccessTimeUtc,
            }).ToList();
    }

    static void ScoreTests()
    {
        HealthCheck C(string s) => new() { Status = s };
        Eq(HealthScore.Compute(new[] { C("ok"), C("info") }), 100, "all ok");
        Eq(HealthScore.Compute(new[] { C("warn") }), 92, "one warning");
        Eq(HealthScore.Compute(new[] { C("error"), C("error") }), 56, "two errors");
        Eq(HealthScore.Compute(Enumerable.Repeat(C("error"), 10)), 5, "floor");
        Eq(Format.MaskEmail("lin@contoso.com"), "l••@contoso.com", "mask");
        Eq(Format.Bytes(1536), "1.5 KB", "bytes");
    }
}
