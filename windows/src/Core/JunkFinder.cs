using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace OneDriveForceSync.Core;

public sealed class JunkPart
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>repo | deps | build | cache | vm | mail | small</summary>
    public string Kind { get; set; } = "";
    public string Why { get; set; } = "";
    public long Files { get; set; }
    public long Bytes { get; set; }
    /// <summary>How to get it back after deleting it; null when it cannot be regenerated.</summary>
    public string? Rebuild { get; set; }
}

/// <summary>Something worth taking out of the sync folder: a project folder, a disk image, a cache.</summary>
public sealed class JunkGroup
{
    /// <summary>What to move. A project is moved as a whole: .git or node_modules alone would break it.</summary>
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Root { get; set; } = "";
    public bool IsProject { get; set; }
    public bool IsDirectory { get; set; } = true;
    /// <summary>False when the project is the sync folder itself.</summary>
    public bool CanMove { get; set; } = true;
    public List<JunkPart> Parts { get; } = new();
    public long Files { get; set; }
    public long Bytes { get; set; }
    /// <summary>Everything that a move would take along (for a project this includes your own files).</summary>
    public long MoveFiles { get; set; }
    public long MoveBytes { get; set; }
    public long CloudOnly { get; set; }
    public DateTime LastChangeUtc { get; set; }
    public long ChangedToday { get; set; }
}

public sealed class JunkResult
{
    public List<JunkGroup> Groups { get; } = new();
    public long TotalFiles { get; set; }
    public long TotalBytes { get; set; }
    public long JunkFiles { get; set; }
    public long JunkBytes { get; set; }
    public bool Cancelled { get; set; }
    public double ElapsedMs { get; set; }
}

/// <summary>Finds folders and files that slow OneDrive down: thousands of tiny generated files, or big files that change all the time.</summary>
public sealed class JunkFinder
{
    const long BigImage = 200L * 1024 * 1024;
    const int ManySmall = 5000;
    const long SmallAverage = 32 * 1024;

    readonly IFileSystemSource _fs;
    readonly DateTime _now;
    readonly CancellationToken _cancel;
    readonly Action<long, string>? _progress;

    /// <summary>What is wrong after moving a project, judged by file counts. Null: everything arrived and no file is left behind (an empty folder does no harm).</summary>
    public static string? MoveProblem(long? expected, long? arrived, long? left)
    {
        if (arrived >= expected && (left ?? 0) == 0) return null;
        var text = $"没有全部移完：应有 {expected ?? 0:N0} 个文件，移到了 {arrived ?? 0:N0} 个，原处还有 {left ?? 0:N0} 个";
        var missing = (expected ?? 0) - (arrived ?? 0) - (left ?? 0);
        return missing > 0 ? text + $"，另外 {missing:N0} 个两处都没有，请到 OneDrive 网页版的回收站查找" : text;
    }

    public JunkFinder(IFileSystemSource fs, DateTime nowUtc, CancellationToken cancel = default, Action<long, string>? progress = null)
    {
        _fs = fs;
        _now = nowUtc;
        _cancel = cancel;
        _progress = progress;
    }

    sealed class Tally
    {
        public long Files, Bytes, CloudOnly, Today;
        public DateTime Last;
        public void Add(Tally t) { Files += t.Files; Bytes += t.Bytes; CloudOnly += t.CloudOnly; Today += t.Today; if (t.Last > Last) Last = t.Last; }
    }

    static readonly Dictionary<string, (string kind, string why, string rebuild)> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["node_modules"] = ("deps", "npm 依赖包，动辄几万个小文件", "在项目里运行 npm install"),
        ["bower_components"] = ("deps", "前端依赖包", "在项目里运行 bower install"),
        ["__pycache__"] = ("cache", "Python 编译缓存", "运行程序时自动生成"),
        [".mypy_cache"] = ("cache", "Python 检查缓存", "自动生成"),
        [".pytest_cache"] = ("cache", "Python 测试缓存", "自动生成"),
        [".ruff_cache"] = ("cache", "Python 检查缓存", "自动生成"),
        [".tox"] = ("cache", "Python 测试环境", "运行 tox 时自动生成"),
        [".gradle"] = ("cache", "Gradle 缓存", "构建时自动生成"),
        [".vs"] = ("cache", "Visual Studio 缓存，打开项目时一直在变", "打开项目时自动生成"),
        [".next"] = ("build", "Next.js 构建输出", "重新构建即可"),
        [".nuxt"] = ("build", "Nuxt 构建输出", "重新构建即可"),
        [".parcel-cache"] = ("cache", "Parcel 缓存", "自动生成"),
        [".cache"] = ("cache", "程序缓存", "自动生成"),
        ["GPUCache"] = ("cache", "浏览器内核缓存", "自动生成"),
        ["Code Cache"] = ("cache", "浏览器内核缓存", "自动生成"),
    };

    static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".vhd", ".vhdx", ".avhdx", ".vmdk", ".vdi", ".qcow2", ".hdd" };

    /// <summary>Decides whether a folder is generated content, looking at its neighbours for ambiguous names.</summary>
    static (string kind, string why, string? rebuild)? Classify(string name, List<FsEntry> siblings, Func<List<FsEntry>> children)
    {
        if (string.Equals(name, ".git", StringComparison.OrdinalIgnoreCase)) return ("repo", "Git 仓库数据，每次提交都会改动许多小文件；同步到一半的仓库可能损坏", null);
        if (Folders.TryGetValue(name, out var f)) return f;
        bool Has(Func<FsEntry, bool> test) => siblings.Any(test);
        bool File(string n) => Has(s => !s.IsDirectory && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase));
        bool Dir(string n) => Has(s => s.IsDirectory && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase));
        switch (name.ToLowerInvariant())
        {
            case "venv": case ".venv": case "env":
                return children().Any(c => string.Equals(c.Name, "pyvenv.cfg", StringComparison.OrdinalIgnoreCase)) ? ("deps", "Python 虚拟环境，不能在电脑之间共用", "重新创建虚拟环境并安装依赖") : null;
            case "target":
                return File("Cargo.toml") || File("pom.xml") ? ("build", "编译输出", "重新构建即可") : null;
            case "build":
                return File("build.gradle") || File("build.gradle.kts") || File("CMakeLists.txt") ? ("build", "编译输出", "重新构建即可") : null;
            case "obj":
                return Has(s => !s.IsDirectory && s.Name.EndsWith("proj", StringComparison.OrdinalIgnoreCase) && s.Name.Contains('.')) ? ("build", "编译中间文件", "重新构建即可") : null;
            case "library":
                return Dir("Assets") && Dir("ProjectSettings") ? ("cache", "Unity 导入缓存，常有几十 GB", "打开项目时自动生成") : null;
            case "intermediate": case "deriveddatacache":
                return Has(s => !s.IsDirectory && s.Name.EndsWith(".uproject", StringComparison.OrdinalIgnoreCase)) ? ("cache", "Unreal 缓存", "打开项目时自动生成") : null;
        }
        return null;
    }

    public JunkResult Run(IEnumerable<ScanRoot> roots)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var r = new JunkResult();
        foreach (var root in roots)
        {
            var groups = new Dictionary<string, JunkGroup>(StringComparer.OrdinalIgnoreCase);
            var all = Walk(root.Path.TrimEnd('\\', '/'), root.Path.TrimEnd('\\', '/'), null, groups, r);
            r.TotalFiles += all.Files;
            r.TotalBytes += all.Bytes;
            r.Groups.AddRange(groups.Values);
        }
        foreach (var g in r.Groups)
        {
            g.Files = g.Parts.Sum(p => p.Files);
            g.Bytes = g.Parts.Sum(p => p.Bytes);
            // Many parts of the same sort (a monorepo has dozens of node_modules) read better as the biggest few.
            g.Parts.Sort((a, b) => b.Files != a.Files ? b.Files.CompareTo(a.Files) : b.Bytes.CompareTo(a.Bytes));
        }
        r.Groups.RemoveAll(g => g.Files < 100 && g.Bytes < 50L * 1024 * 1024 && g.Parts.All(p => p.Kind != "mail"));
        r.Groups.Sort((a, b) => Weight(b).CompareTo(Weight(a)));
        r.JunkFiles = r.Groups.Sum(g => g.Files);
        r.JunkBytes = r.Groups.Sum(g => g.Bytes);
        r.Cancelled = _cancel.IsCancellationRequested;
        r.ElapsedMs = clock.Elapsed.TotalMilliseconds;
        return r;
    }

    /// <summary>One file costs OneDrive about as much bookkeeping as a megabyte costs transfer; only used for sorting.</summary>
    static double Weight(JunkGroup g) => g.Files + g.Bytes / 1048576.0;

    long _seen;

    List<FsEntry> List(string dir)
    {
        try { return _fs.List(dir).ToList(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return new List<FsEntry>(); }
    }

    static string Join(string dir, string name) => dir + (dir.IndexOf('/') >= 0 && dir.IndexOf('\\') < 0 ? "/" : "\\") + name;

    static string NameOf(string path) => path.Substring(path.LastIndexOfAny(new[] { '\\', '/' }) + 1);

    /// <param name="project">Topmost folder above with a .git of its own.</param>
    Tally Walk(string root, string dir, string? project, Dictionary<string, JunkGroup> groups, JunkResult r)
    {
        var t = new Tally();
        if (_cancel.IsCancellationRequested) return t;
        var entries = List(dir);
        if (project == null && dir != root && entries.Any(e => e.IsDirectory && string.Equals(e.Name, ".git", StringComparison.OrdinalIgnoreCase))) project = dir;
        long direct = 0, directBytes = 0;
        foreach (var e in entries)
        {
            if ((e.Attributes & FileAttr.ReparsePoint) != 0 && FileAttr.IsLinkTag(e.ReparseTag)) continue;
            var path = Join(dir, e.Name);
            if (e.IsDirectory)
            {
                if (Classify(e.Name, entries, () => List(path)) is { } hit)
                {
                    var sub = Count(path);
                    t.Add(sub);
                    // Caches such as .cache can stand on their own; everything else belongs to the project around it.
                    var owner = project ?? (hit.kind == "cache" && !e.Name.StartsWith("__", StringComparison.Ordinal) && !LooksLikeProject(entries) ? path : dir);
                    var g = Group(groups, owner, root, isProject: owner != path);
                    if (owner == path) Fill(g, sub);
                    g.Parts.Add(new JunkPart { Path = path, Name = e.Name, Kind = hit.kind, Why = hit.why, Files = sub.Files, Bytes = sub.Bytes, Rebuild = hit.rebuild });
                    continue;
                }
                t.Add(Walk(root, path, project, groups, r));
                continue;
            }
            var own = One(e);
            t.Add(own);
            direct++;
            directBytes += e.Size;
            var ext = System.IO.Path.GetExtension(e.Name);
            if (Images.Contains(ext) && e.Size >= BigImage || string.Equals(ext, ".pst", StringComparison.OrdinalIgnoreCase) || string.Equals(ext, ".ost", StringComparison.OrdinalIgnoreCase))
            {
                var mail = !Images.Contains(ext);
                var g = Group(groups, path, root, isProject: false);
                g.IsDirectory = false;
                g.Parts.Add(new JunkPart
                {
                    Path = path, Name = e.Name, Kind = mail ? "mail" : "vm", Files = 1, Bytes = e.Size,
                    Why = mail ? "Outlook 数据文件：Outlook 开着就一直占用它，OneDrive 传不完" : "虚拟磁盘：虚拟机一开机就在变，每次都要重新比对和上传",
                });
                Fill(g, own);
            }
        }
        if (project == null && dir != root && direct >= ManySmall && directBytes / direct <= SmallAverage)
        {
            var g = Group(groups, dir, root, isProject: false);
            g.Parts.Add(new JunkPart { Path = dir, Name = NameOf(dir), Kind = "small", Files = direct, Bytes = directBytes, Why = "一个文件夹里堆了大量小文件，可以先打包成一个压缩文件" });
        }
        if (groups.TryGetValue(dir, out var mine)) Fill(mine, t);
        _seen += direct;
        if (direct > 0) _progress?.Invoke(_seen, dir);
        return t;
    }

    static bool LooksLikeProject(List<FsEntry> entries) =>
        entries.Any(e => !e.IsDirectory && (e.Name.EndsWith("proj", StringComparison.OrdinalIgnoreCase) || e.Name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
            || e.Name is "package.json" or "pyproject.toml" or "setup.py" or "requirements.txt" or "Cargo.toml" or "pom.xml" or "build.gradle" or "build.gradle.kts"));

    static void Fill(JunkGroup g, Tally t)
    {
        g.MoveFiles = t.Files;
        g.MoveBytes = t.Bytes;
        g.CloudOnly = t.CloudOnly;
        g.LastChangeUtc = t.Last;
        g.ChangedToday = t.Today;
    }

    static JunkGroup Group(Dictionary<string, JunkGroup> groups, string path, string root, bool isProject)
    {
        if (groups.TryGetValue(path, out var g)) { g.IsProject |= isProject; return g; }
        return groups[path] = new JunkGroup { Path = path, Name = NameOf(path), Root = root, IsProject = isProject, CanMove = !string.Equals(path, root, StringComparison.OrdinalIgnoreCase) };
    }

    Tally One(FsEntry e) => new()
    {
        Files = 1, Bytes = e.Size, Last = e.LastWriteUtc,
        CloudOnly = FileAttr.IsCloudOnly(e.Attributes) ? 1 : 0,
        Today = _now - e.LastWriteUtc < TimeSpan.FromDays(1) ? 1 : 0,
    };

    Tally Count(string top)
    {
        var t = new Tally();
        var stack = new Stack<string>();
        stack.Push(top);
        while (stack.Count > 0 && !_cancel.IsCancellationRequested)
        {
            var dir = stack.Pop();
            long n = 0;
            foreach (var e in List(dir))
            {
                if ((e.Attributes & FileAttr.ReparsePoint) != 0 && FileAttr.IsLinkTag(e.ReparseTag)) continue;
                if (e.IsDirectory) stack.Push(Join(dir, e.Name));
                else { t.Add(One(e)); n++; }
            }
            _seen += n;
            if (n > 0) _progress?.Invoke(_seen, dir);
        }
        return t;
    }
}
