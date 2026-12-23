using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OneDriveForceSync.Core;

static partial class Tests
{
    static FsEntry Jf(string name, long size, uint attributes = 0) => new() { Name = name, Size = size, Attributes = attributes, LastWriteUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) };

    static MapFs Dir(this MapFs fs, string path, params FsEntry[] entries) { fs.Dirs[path] = entries.ToList(); return fs; }

    static void ErrorCodeTests()
    {
        string Codes(string s) => string.Join(",", ErrorCodes.Extract(s).Select(c => c.ToString("x8")));
        Eq(Codes("登录时出错（错误代码：0x8004de40）"), "8004de40", "code in Chinese text");
        Eq(Codes("0x8004DE40"), "8004de40", "upper case");
        Eq(Codes("8004de40"), "8004de40", "no prefix");
        Eq(Codes("80070194"), "80070194", "no prefix, digits only");
        Eq(Codes("-2147164608"), "8004de40", "signed decimal");
        Eq(Codes("20261223 13800138000 12345678"), "", "dates and phone numbers are not codes");
        Eq(Codes("6f1f6f0e-55a5-4c0c-9d0b-2f6d5f0a1b11"), "", "guid is not a code");
        Eq(Codes("0x8004de40 然后 0x80070194 又 0x8004de40"), "8004de40,80070194", "several, once each");
        Eq(Codes(""), "", "empty");
        Eq(Codes(null!), "", "null");

        var a = ErrorCodes.Explain(0x8004de40);
        Check(a.Source == "microsoft" && a.Url!.StartsWith("https://learn.microsoft.com/") && a.Fixes[0].Act == "netProbe", "documented code");
        var b = ErrorCodes.Explain(0x80070185, n => n == 389 ? "云操作失败。" : null);
        Check(b.Source == "windows" && b.SystemText == "云操作失败。" && b.Constant == "ERROR_CLOUD_FILE_UNSUCCESSFUL", "wrapped Windows error");
        var c = ErrorCodes.Explain(0x80070057, n => n == 87 ? "参数错误。\r\n" : null);
        Check(c.Title == "参数错误。" && c.Source == "windows" && c.SystemText == null, "other Windows error uses the system text");
        var d = ErrorCodes.Explain(0x8004dead);
        Check(d.Source == "unknown" && d.Url == ErrorCodes.OfficialList && d.Fixes.Count > 0, "unknown code says so");
        foreach (var code in ErrorCodes.AllKnown)
        {
            var e = ErrorCodes.Explain(code);
            Check(e.Title.Length > 0 && e.Cause.Length > 0 && e.Source != "unknown" && e.Fixes.All(f => f.Label.Length > 0), "entry complete " + e.Code);
        }
    }

    static void JunkTests()
    {
        var now = new DateTime(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
        IEnumerable<FsEntry> Many(int n, long size) => Enumerable.Range(0, n).Select(i => Jf("f" + i + ".js", size));
        var fs = new MapFs()
            .Dir(@"C:\OD", De("web"), De("docs"), De("vm"), De("mono"), De("env"), De("target"), De(".cache"), De("notes"), Jf("mail.pst", 1000))
            .Dir(@"C:\OD\web", De(".git"), De("node_modules"), De("src"), Jf("package.json", 10))
            .Dir(@"C:\OD\web\.git", Many(300, 100).ToArray())
            .Dir(@"C:\OD\web\node_modules", De("react"), Jf("a.js", 5))
            .Dir(@"C:\OD\web\node_modules\react", Many(4000, 1000).ToArray())
            .Dir(@"C:\OD\web\src", Jf("app.js", 50), Jf("cloud.js", 70, FileAttr.RecallOnDataAccess))
            .Dir(@"C:\OD\docs", Many(200, 100000).ToArray())
            .Dir(@"C:\OD\vm", Jf("win.vhdx", 900L << 20), Jf("small.vhdx", 1 << 20), Jf("readme.txt", 1))
            .Dir(@"C:\OD\mono", De(".git"), De("packages"))
            .Dir(@"C:\OD\mono\.git", Many(150, 10).ToArray())
            .Dir(@"C:\OD\mono\packages", De("a"))
            .Dir(@"C:\OD\mono\packages\a", De("node_modules"), Jf("package.json", 1))
            .Dir(@"C:\OD\mono\packages\a\node_modules", Many(900, 10).ToArray())
            .Dir(@"C:\OD\env", Many(150, 10).ToArray())       // no pyvenv.cfg: somebody's own folder
            .Dir(@"C:\OD\target", Many(150, 10).ToArray())    // no Cargo.toml next to it
            .Dir(@"C:\OD\.cache", Many(500, 10).ToArray())
            .Dir(@"C:\OD\notes", Many(6000, 200).ToArray());
        var r = new JunkFinder(fs, now).Run(new[] { new ScanRoot { Path = @"C:\OD\" } });
        JunkGroup? G(string p) => r.Groups.FirstOrDefault(g => g.Path == p);

        var web = G(@"C:\OD\web");
        Check(web is { IsProject: true, CanMove: true }, "project moved as a whole");
        Eq(web?.Files ?? 0, 4301L, "generated files counted");
        Eq(web?.MoveFiles ?? 0, 4304L, "move takes the project's own files along");
        Eq(web?.CloudOnly ?? 0, 1L, "online-only files counted before a move");
        Check(web!.Parts[0].Name == "node_modules" && web.Parts[0].Rebuild != null && web.Parts.Single(p => p.Name == ".git").Rebuild == null, ".git is never offered for deletion");
        var mono = G(@"C:\OD\mono");
        Check(mono?.Parts.Count == 2 && G(@"C:\OD\mono\packages\a") == null, "nested packages belong to the repository");
        Eq(mono?.MoveFiles ?? 0, 1051L, "repository total");
        var vm = G(@"C:\OD\vm\win.vhdx");
        Check(vm is { IsDirectory: false, IsProject: false } && vm.MoveFiles == 1 && vm.MoveBytes == 900L << 20, "disk image");
        Check(G(@"C:\OD\vm\small.vhdx") == null, "small image ignored");
        Check(G(@"C:\OD\mail.pst")?.Parts[0].Kind == "mail", "Outlook file");
        Check(G(@"C:\OD\env") == null && G(@"C:\OD\target") == null && G(@"C:\OD\docs") == null, "ordinary folders left alone");
        Check(G(@"C:\OD\.cache") is { IsProject: false, MoveFiles: 500 }, "stand-alone cache");
        Check(G(@"C:\OD\notes")?.Parts[0].Kind == "small", "folder full of tiny files");
        Eq(r.TotalFiles, 4304L + 200 + 3 + 1051 + 150 + 150 + 500 + 6000 + 1, "every file counted once");
        Eq(r.Groups[0].Path, @"C:\OD\notes", "heaviest first");

        var top = new JunkFinder(new MapFs().Dir(@"C:\OD", De(".git"), De("node_modules")).Dir(@"C:\OD\.git", Many(300, 1).ToArray()).Dir(@"C:\OD\node_modules", Many(300, 1).ToArray()), now)
            .Run(new[] { new ScanRoot { Path = @"C:\OD" } });
        Check(top.Groups.Count == 1 && !top.Groups[0].CanMove, "the sync folder itself is never moved");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Check(new JunkFinder(fs, now, cts.Token).Run(new[] { new ScanRoot { Path = @"C:\OD" } }).Cancelled, "junk scan cancels");
        Check(JunkFinder.MoveProblem(701, 701, null) == null && JunkFinder.MoveProblem(701, 701, 0) == null, "complete move");
        Check(JunkFinder.MoveProblem(701, 455, 246)!.Contains("原处还有 246 个") && !JunkFinder.MoveProblem(701, 455, 246)!.Contains("回收站"), "rest still at the source");
        Check(JunkFinder.MoveProblem(701, 455, null)!.Contains("另外 246 个两处都没有"), "missing files are named, never reported as success");
        Check(JunkFinder.MoveProblem(1, null, 1) != null, "nothing moved");
    }

    static void BlackBoxTests()
    {
        var d = new DateTime(2026, 12, 22, 20, 0, 0);
        DateTime T(double h) => d.AddHours(h);
        BoxRecord S(double h, bool run = true, bool net = true, bool saver = false, bool held = false, bool metered = false) =>
            new() { Time = T(h), Kind = "state", State = new BoxState { Running = run, Online = net, Saver = saver, Held = held, Metered = metered } };
        BoxRecord E(double h, string kind, string? text = null) => new() { Time = T(h), Kind = kind, Text = text };
        string Story(BoxTimeline t) => string.Join("; ", t.Stories.Select(s => $"{s.Kind} {s.From:HH:mm}-{s.To:HH:mm}"));

        var night = BlackBox.Build(new[] { S(0), S(3.25, saver: true), S(12) }, T(-1), T(14), true);
        Eq(Story(night), "saver 23:15-08:00", "battery saver overnight");
        Check(night.Stories[0].Detail.Contains("8 小时 45 分后恢复"), "recovery time in words");
        Eq(night.Spans[0].State, "unknown", "before the first record nothing is known");
        Eq((int)night.KnownMinutes, 14 * 60, "known minutes");
        Eq(night.Spans.Sum(s => (s.To - s.From).TotalMinutes), 15 * 60.0, "spans cover the window without gaps");

        var crash = BlackBox.Build(new[] { S(0), E(1, "crash", "错误模块 ntdll.dll"), S(1.005, run: false), S(1.5) }, T(0), T(2), true);
        Check(crash.Stories.Count == 1 && crash.Stories[0].Kind == "crash" && crash.Stories[0].Detail.Contains("ntdll"), "crash explains the exit");
        var restart = BlackBox.Build(new[] { S(0), E(1, "op", "重启 OneDrive"), S(1.001, run: false), S(1.01) }, T(0), T(2), true);
        Eq(restart.Stories.Count, 0, "a restart by this tool is not a story");
        var blip = BlackBox.Build(new[] { S(0), S(1, net: false), S(1.01) }, T(0), T(2), true);
        Eq(blip.Stories.Count, 0, "a 36-second blip is ignored");
        var still = BlackBox.Build(new[] { S(0), S(1, run: false) }, T(0), T(2), true);
        Check(still.Stories.Single().Ongoing && still.Stories[0].Detail.Contains("已持续 1 小时"), "ongoing outage");
        var closed = BlackBox.Build(new[] { S(0), S(1, run: false), E(1.5, "end") }, T(0), T(4), false);
        Check(!closed.Stories.Single().Ongoing && closed.Stories[0].Detail.Contains("之后没有记录") && closed.Spans.Last().State == "unknown", "recorder closed");
        var sleep = BlackBox.Build(new[] { S(0), E(1, "sleep"), E(5, "wake"), S(5.01) }, T(0), T(6), true);
        Eq(Story(sleep), "sleep 21:00-01:00", "sleep");
        var asleepOff = BlackBox.Build(new[] { S(0), E(1, "sleep"), E(1.2, "end"), E(3, "boot"), S(3.1) }, T(0), T(4), true);
        Eq(string.Join(",", asleepOff.Spans.Select(s => s.State)), "ok,sleep,unknown,ok", "sleep, then shut down");
        var woke = BlackBox.Build(new[] { S(0), E(0.995, "end"), E(1, "sleep"), E(8, "wake"), S(8.002) }, T(0), T(9), true);
        Eq(string.Join(",", woke.Spans.Select(s => s.State)), "ok,sleep,ok", "seconds around sleep are not a gap");
        Check(woke.Stories.Single().Detail.Contains("7 小时后恢复"), "sleep ends with a recovery");
        var reopened = BlackBox.Build(new[] { S(0), E(1, "end"), S(1.01), E(2, "end"), S(2.5) }, T(0), T(3), true);
        Eq(string.Join(",", reopened.Spans.Select(s => s.State)), "ok,unknown,ok", "short restart of the tool bridged, long one shown");
        var priority = BlackBox.Build(new[] { S(0, run: false, net: false, saver: true) }, T(0), T(1), true);
        Eq(priority.Spans[0].State, "off", "the most direct reason wins");
        var clipped = BlackBox.Build(new[] { S(-30, run: false), S(1) }, T(0), T(2), true);
        Check(clipped.Spans[0].From == T(0) && clipped.Spans[0].State == "off", "state before the window carries in");
        var lone = BlackBox.Build(new[] { E(1, "crash", "x") }, T(0), T(2), false);
        Check(lone.Stories.Count == 1 && lone.Spans.Single().State == "unknown", "crash from the event log without a recording");
        Eq(BlackBox.Build(Array.Empty<BoxRecord>(), T(0), T(1), false).Spans.Count, 1, "no data");
    }
}
