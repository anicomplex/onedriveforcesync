using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OneDriveForceSync.Core;

static partial class Tests
{
    internal sealed class MapFs : IFileSystemSource
    {
        public readonly Dictionary<string, List<FsEntry>> Dirs = new(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<FsEntry> List(string d) => Dirs.TryGetValue(d, out var l) ? l : throw new DirectoryNotFoundException(d);
    }

    static FsEntry Fe(string name, uint tag = 0, DateTime? written = null, long size = 10) => new() { Name = name, ReparseTag = tag, Size = size, LastWriteUtc = written ?? DateTime.UtcNow.AddDays(-1) };
    static FsEntry De(string name) => new() { Name = name, IsDirectory = true, Attributes = FileAttr.Directory };

    static void TreeIndexTests()
    {
        var fs = new MapFs();
        fs.Dirs[@"C:\OD"] = new() { De("照片"), Fe("a.txt") };
        fs.Dirs[@"C:\OD\照片"] = new() { De("2024"), Fe("1.jpg"), Fe("2.jpg") };
        fs.Dirs[@"C:\OD\照片\2024"] = new() { Fe("3.jpg"), Fe("4.jpg"), Fe("5.jpg") };
        var t = TreeIndex.Build(@"C:\OD", fs, () => false);
        Eq(t.TotalFiles, 6, "index total");
        Check(t.IsDirectory(@"C:\od\照片\2024"), "index is case-insensitive");
        Check(t.Rename(@"C:\OD\照片\2024", @"C:\OD\旧\2024"), "rename folder");
        Eq(t.TotalFiles, 6, "rename keeps files");
        Eq(t.Remove(@"C:\OD\旧"), (true, 3), "removing a folder counts its files");
        Eq(t.Remove(@"C:\OD\旧\2024\3.jpg"), (false, 0), "child of removed folder is not counted again");
        Eq(t.Remove(@"C:\OD\a.txt"), (false, 1), "single file");
        Eq(t.Remove(@"C:\OD2\x.txt"), (false, 0), "outside root");
        Eq(t.TotalFiles, 2, "remaining");
        t.AddFile(@"C:\OD\new\b.txt");
        Eq(t.TotalFiles, 3, "add file");
    }

    static void GuardTests()
    {
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime At(double s) => t0.AddSeconds(s);

        var g = new ChangeGuard { DeleteThreshold = 100 };
        for (var i = 0; i < 99; i++) g.OnDeleted($@"C:\OD\{i}.docx", false, 1, At(i * 0.01));
        Check(g.Evaluate(At(4)) == null, "99 deletes stay quiet");
        g.OnDeleted(@"C:\OD\last.docx", false, 1, At(5));
        Check(g.Evaluate(At(5.5)) == null, "waits for the settle time");
        var v = g.Evaluate(At(7));
        Eq(v?.Kind, "delete", "100 deletes trip"); Eq(v?.Files ?? 0, 100, "count"); Eq(v?.Samples.Count ?? 0, 8, "samples");

        g = new ChangeGuard { DeleteThreshold = 100 };
        for (var i = 0; i < 300; i++) g.OnDeleted($@"C:\OD\{i}.docx", false, 1, At(i));
        Check(g.Evaluate(At(302)) == null, "one a second for five minutes is normal tidying");

        g = new ChangeGuard { DeleteThreshold = 100 };
        g.OnDeleted(@"C:\OD\照片", true, 5000, At(0));
        Eq(g.Evaluate(At(2))?.Files ?? 0, 5000, "one folder with 5000 files trips");

        g = new ChangeGuard { DeleteThreshold = 100 };
        g.OnDeleted(@"C:\OD\照片", true, 5000, At(0));
        g.OnCreated(@"C:\OD\归档\照片", true, At(0.2));
        Check(g.Evaluate(At(3)) == null, "moving a folder is not deleting");
        g.OnCreated(@"C:\OD\B\big", true, At(10));
        g.OnDeleted(@"C:\OD\big", true, 5000, At(11));
        Check(g.Evaluate(At(14)) == null, "copy then delete source is a move");
        for (var i = 0; i < 200; i++) { g.OnDeleted($@"C:\OD\s{i}.docx", false, 1, At(20)); g.OnRenamed($@"C:\OD\x{i}.tmp", $@"C:\OD\s{i}.docx", false, At(20.1)); }
        Check(g.Evaluate(At(23)) == null, "safe-save is not deleting");
        for (var i = 0; i < 200; i++) g.OnDeleted($@"C:\OD\~$d{i}.docx", false, 1, At(30));
        Check(g.Evaluate(At(33)) == null, "Office lock files ignored");

        g = new ChangeGuard();
        for (var i = 0; i < 20; i++) g.OnRenamed($@"C:\OD\{i}.docx", $@"C:\OD\{i}.docx.l0ckd", false, At(i * 0.1));
        v = g.Evaluate(At(3));
        Eq(v?.Kind, "encrypt", "mass rename to odd extension"); Eq(v?.Extension, "l0ckd", "extension reported");

        g = new ChangeGuard();
        for (var i = 0; i < 50; i++) g.OnRenamed($@"C:\OD\{i}.jpeg", $@"C:\OD\{i}.jpg", false, At(i * 0.1));
        for (var i = 0; i < 50; i++) g.OnRenamed($@"C:\OD\{i}.txt", $@"C:\OD\{i}.md", false, At(i * 0.1));
        for (var i = 0; i < 50; i++) g.OnRenamed($@"C:\OD\{i}.crdownload", $@"C:\OD\{i}.xyzq", false, At(i * 0.1));
        Check(g.Evaluate(At(6)) == null, "ordinary bulk renames are fine");

        g = new ChangeGuard();
        for (var i = 0; i < 25; i++) { g.OnCreated($@"C:\OD\{i}.pdf.crypz", false, At(i * 0.1)); g.OnDeleted($@"C:\OD\{i}.pdf", false, 1, At(i * 0.1 + 0.05)); }
        Eq(g.Evaluate(At(4))?.Kind, "encrypt", "encrypt to new file then delete original");
        g = new ChangeGuard();
        for (var i = 0; i < 25; i++) { g.OnDeleted($@"C:\OD\{i}.pdf", false, 1, At(i * 0.1)); g.OnCreated($@"C:\OD\{i}.pdf.crypz", false, At(i * 0.1 + 0.05)); }
        Eq(g.Evaluate(At(4))?.Kind, "encrypt", "delete original then write encrypted");
        g = new ChangeGuard();
        for (var i = 0; i < 60; i++) { g.OnCreated($@"C:\OD\{i}.log.gz", false, At(i * 0.1)); g.OnDeleted($@"C:\OD\{i}.log", false, 1, At(i * 0.1 + 0.05)); }
        Check(g.Evaluate(At(8)) == null, "compressing logs is fine");

        g = new ChangeGuard();
        for (var i = 0; i < 900; i++) { g.OnDeleted($@"C:\OD\app\node_modules\p{i}", true, 30, At(0)); g.OnDeleted($@"C:\OD\app\.git\objects\{i}", false, 1, At(0)); }
        Check(g.Evaluate(At(3)) == null, "rebuildable caches ignored");
        g.OnDeleted(@"C:\OD\node_modules_backup", true, 900, At(4));
        Check(g.Evaluate(At(7)) != null, "similar name is not a cache");

        g = new ChangeGuard();
        for (var i = 0; i < 8; i++) g.OnCreated($@"C:\OD\d{i}\HOW_TO_RECOVER_FILES.txt", false, At(i * 0.1));
        Eq(g.Evaluate(At(1))?.Kind, "note", "ransom note in many folders");
        g = new ChangeGuard();
        for (var i = 0; i < 50; i++) g.OnCreated($@"C:\OD\d{i}\README.txt", false, At(i * 0.1));
        Check(g.Evaluate(At(6)) == null, "README.txt everywhere is fine");
    }

    static void PendingTests()
    {
        const uint synced = 0x9000601A, dirty = 0x9000201A;
        int State(uint attr, uint tag) => tag == synced ? 9 : tag == dirty ? 1 : 0;
        var now = DateTime.UtcNow;
        var fs = new MapFs();
        fs.Dirs[@"C:\OD"] = new() { De("子"), Fe("ok.docx", synced), Fe("改过.xlsx", dirty, now.AddHours(-2)), Fe("~$改过.xlsx"), Fe("desktop.ini"), Fe("link", FileAttr.TagSymlink) };
        fs.Dirs[@"C:\OD\子"] = new() { Fe("刚建.txt", 0, now.AddMinutes(-1)), Fe("坏:名.txt", 0, now.AddMinutes(-1)), Fe("open.pptx", dirty, now.AddHours(-1)) };
        fs.Dirs[@"D:\Old"] = new() { Fe("1.txt"), Fe("2.txt") };
        var r = PendingScanner.Run(fs, new[] { new ScanRoot { Path = @"C:\OD" }, new ScanRoot { Path = @"D:\Old" } }, State, null, CancellationToken.None);
        Eq(r.Files, 7L, "pending: files seen"); Eq(r.Synced, 1L, "pending: synced"); Eq(r.Total, 4, "pending: total");
        Eq(string.Join(",", r.Unreadable), @"D:\Old", "folder without cloud state is unreadable, not stuck");
        PendingScanner.Classify(r, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [@"C:\OD\子\open.pptx"] = "PowerPoint" }, now);
        PendingFile Get(string n) => r.Items.Single(x => x.Name == n);
        Eq(Get("改过.xlsx").Kind, "modified", "modified"); Eq(Get("改过.xlsx").ReasonKind, "unknown", "old change without reason"); Check(Get("改过.xlsx").Stuck, "old change is stuck");
        Eq(Get("刚建.txt").Kind, "new", "new"); Check(!Get("刚建.txt").Stuck, "fresh file is only waiting");
        Eq(Get("坏:名.txt").ReasonKind, "name", "bad name is the reason"); Check(Get("坏:名.txt").Stuck, "bad name never uploads");
        Eq(Get("open.pptx").ReasonKind, "locked", "locked file");
        Eq(r.StuckCount, 3, "stuck count"); Check(r.Items[0].Stuck && !r.Items[r.Items.Count - 1].Stuck, "stuck first");
        // The listing hides the state (nothing looks synced): the per-file check decides.
        r = PendingScanner.Run(fs, new[] { new ScanRoot { Path = @"C:\OD" } }, (_, _) => 0, p => p.EndsWith("改过.xlsx") ? (false, now.AddMinutes(-3)) : p.EndsWith("刚建.txt") ? ((bool?)null, (DateTime?)null) : (true, null), CancellationToken.None);
        Eq(r.Synced, 3L, "confirmed as synced"); Eq(r.Total, 2, "confirmed as pending"); Eq(r.Unreadable.Count, 0, "state readable per file");
        Eq(Get("改过.xlsx").SinceUtc, now.AddMinutes(-3), "arrival time wins over the old modified date"); Eq(Get("改过.xlsx").Kind, "modified", "cloud file with local change");
        var deep = new PendingFile { Root = @"C:\OD", Name = "x.txt", Path = @"C:\OD\" + new string('a', 200) + @"\" + new string('b', 200) + @"\x.txt" };
        Eq(PendingScanner.RuleProblem(deep)?.kind, "path", "long path");
        Eq(PendingScanner.RuleProblem(new PendingFile { Root = @"C:\OD", Name = "a.txt", Path = @"C:\OD\CON\a.txt" })?.kind, "name", "bad parent folder");
    }
}
