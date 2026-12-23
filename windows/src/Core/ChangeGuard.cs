using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OneDriveForceSync.Core;

public sealed class GuardVerdict
{
    public string Kind { get; set; } = "";          // delete | encrypt | note
    public int Files { get; set; }
    public int Seconds { get; set; }
    public string? Extension { get; set; }
    public DateTime TimeUtc { get; set; }
    public List<string> Samples { get; set; } = new();
    public List<string> Folders { get; set; } = new();
}

/// <summary>
/// Decides whether a burst of file changes looks like an accident or ransomware. Pure logic: the caller feeds events with
/// their time. Moves (delete + create of the same name), safe-saves and temporary files are not counted.
/// </summary>
public sealed class ChangeGuard
{
    static readonly TimeSpan PairWindow = TimeSpan.FromSeconds(8);
    /// <summary>A delete counts only after this delay, so the "create" half of a move can arrive.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(1.5);

    public int DeleteThreshold { get; set; } = 200;
    public int EncryptThreshold { get; set; } = 20;
    public int NoteFolders { get; set; } = 8;
    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(60);

    sealed class Deleted { public DateTime Time; public string Path = ""; public int Files; public bool IsDirectory; public bool Moved; }

    readonly List<Deleted> _deleted = new();
    readonly Dictionary<string, List<Deleted>> _byName = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (DateTime time, string path)> _created = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (DateTime time, string ext)> _appended = new(StringComparer.OrdinalIgnoreCase); // full path without last extension
    readonly List<(DateTime time, string path, string ext)> _suspicious = new();
    readonly List<(DateTime time, string path)> _notes = new();

    // Extensions people and programs use every day; changing to one of these is never "encryption".
    static readonly HashSet<string> Usual = new((
        "doc docx docm dot dotx xls xlsx xlsm xlsb csv tsv ppt pptx pptm pps ppsx pdf rtf txt md odt ods odp one onetoc2 msg eml pst ost vsd vsdx pub mpp accdb mdb wps et dps pages numbers key " +
        "jpg jpeg jpe jfif png gif bmp tif tiff webp heic heif avif svg ico psd ai eps raw cr2 cr3 nef arw dng orf rw2 raf xmp lrcat indd sketch fig xd " +
        "mp3 wav flac aac m4a ogg wma opus mid mp4 mov avi mkv wmv m4v webm flv mpg mpeg 3gp ts srt ass vtt aup aup3 prproj aep " +
        "zip rar 7z gz tgz tar bz2 xz zst cab iso dmg img vhd vhdx vmdk apk ipa exe dll msi msix bat cmd ps1 sh vbs lnk url ttf otf woff woff2 " +
        "html htm xhtml css scss less js mjs cjs jsx tsx json json5 jsonl xml yml yaml toml ini cfg conf env log sql db sqlite sqlite3 lock map vue svelte " +
        "py pyc pyo ipynb java class jar kt c cc cpp cxx h hpp cs csproj sln vb fs go rs rb php pl lua r m swift dart scala o obj lib a so pdb bin dat pak res rc " +
        "dwg dxf stl step stp obj fbx blend skp 3ds rvt epub mobi azw3 cbz bak old orig tmp temp part partial crdownload download new swp gdoc gsheet gslides sav").Split(' '),
        StringComparer.OrdinalIgnoreCase);

    static readonly Regex Note = new(@"decrypt|recover|restore|ransom|unlock|your[\W_]*(files|data)|how[\W_]*to|解密|赎金|勒索", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static string NameOf(string path) { var i = path.LastIndexOfAny(new[] { '\\', '/' }); return i < 0 ? path : path.Substring(i + 1); }
    static string DirOf(string path) { var i = path.LastIndexOfAny(new[] { '\\', '/' }); return i <= 0 ? "" : path.Substring(0, i); }
    static string ExtOf(string name) { var i = name.LastIndexOf('.'); return i <= 0 || i == name.Length - 1 ? "" : name.Substring(i + 1); }
    static bool Odd(string ext) => ext.Length is > 0 and <= 40 && !Usual.Contains(ext) && !ext.All(char.IsDigit) && ext.IndexOf(' ') < 0;

    /// <summary>Caches that tools delete and rebuild by the thousand; losing them is not losing data.</summary>
    static readonly Regex Rebuildable = new(@"[\\/](node_modules|__pycache__|\.git[\\/]objects)([\\/]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public void OnDeleted(string path, bool isDirectory, int files, DateTime now)
    {
        var name = NameOf(path);
        if (files <= 0 || NameRules.IsIgnoredByClient(name) || Rebuildable.IsMatch(path)) return;
        // "copy, then delete the source" and encrypt-to-new-file both show the create first.
        if (_created.TryGetValue(name, out var c) && now - c.time < PairWindow && !string.Equals(c.path, path, StringComparison.OrdinalIgnoreCase)) { _created.Remove(name); return; }
        if (!isDirectory && _appended.TryGetValue(path, out var a) && now - a.time < PairWindow) { _suspicious.Add((now, path + "." + a.ext, a.ext)); _appended.Remove(path); return; }
        var d = new Deleted { Time = now, Path = path, Files = files, IsDirectory = isDirectory };
        _deleted.Add(d);
        if (!_byName.TryGetValue(name, out var list)) _byName[name] = list = new List<Deleted>();
        list.Add(d);
    }

    public void OnCreated(string path, bool isDirectory, DateTime now)
    {
        var name = NameOf(path);
        if (NameRules.IsIgnoredByClient(name)) return;
        if (Match(name, path, now)) return;
        _created[name] = (now, path);
        if (isDirectory) return;
        var ext = ExtOf(name);
        if (Odd(ext))
        {
            var original = path.Substring(0, path.Length - ext.Length - 1);
            if (ExtOf(NameOf(original)).Length > 0)
            {
                var hit = Unmatched(NameOf(original), now).FirstOrDefault(d => string.Equals(d.Path, original, StringComparison.OrdinalIgnoreCase));
                if (hit != null) { hit.Moved = true; _suspicious.Add((now, path, ext)); }
                else _appended[original] = (now, ext);
            }
        }
        if (ext.ToLowerInvariant() is "txt" or "html" or "htm" or "hta" or "url" && Note.IsMatch(name)) _notes.Add((now, path));
    }

    public void OnRenamed(string from, string to, bool isDirectory, DateTime now)
    {
        // Editors save by deleting the original and renaming a temporary file into its place.
        Match(NameOf(to), to, now);
        if (isDirectory) return;
        string oldExt = ExtOf(NameOf(from)), newExt = ExtOf(NameOf(to));
        if (oldExt.Length > 0 && Usual.Contains(oldExt) && oldExt.ToLowerInvariant() is not ("tmp" or "temp" or "part" or "partial" or "crdownload" or "download" or "new")
            && !string.Equals(oldExt, newExt, StringComparison.OrdinalIgnoreCase) && Odd(newExt))
            _suspicious.Add((now, to, newExt));
    }

    IEnumerable<Deleted> Unmatched(string name, DateTime now) =>
        _byName.TryGetValue(name, out var list) ? list.Where(d => !d.Moved && now - d.Time < PairWindow) : Enumerable.Empty<Deleted>();

    bool Match(string name, string path, DateTime now)
    {
        var d = Unmatched(name, now).FirstOrDefault();
        if (d == null) return false;
        d.Moved = true;
        return true;
    }

    /// <summary>Null while everything looks normal.</summary>
    public GuardVerdict? Evaluate(DateTime now)
    {
        Trim(now);
        var gone = _deleted.Where(d => !d.Moved && now - d.Time >= Settle).ToList();
        var total = gone.Sum(d => (long)d.Files);
        if (total >= DeleteThreshold)
            return Verdict("delete", (int)Math.Min(int.MaxValue, total), gone[0].Time, now, gone.OrderByDescending(d => d.Files).Select(d => d.Path), null);

        var worst = _suspicious.GroupBy(s => s.ext, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (worst != null && worst.Count() >= EncryptThreshold)
            return Verdict("encrypt", worst.Count(), worst.First().time, now, worst.Select(s => s.path), worst.Key);
        // Random extension per file is another ransomware habit.
        if (_suspicious.Count >= EncryptThreshold * 2)
            return Verdict("encrypt", _suspicious.Count, _suspicious[0].time, now, _suspicious.Select(s => s.path), null);

        var note = _notes.GroupBy(n => NameOf(n.path), StringComparer.OrdinalIgnoreCase)
            .Select(g => (list: g.ToList(), dirs: g.Select(x => DirOf(x.path)).Distinct(StringComparer.OrdinalIgnoreCase).Count()))
            .OrderByDescending(g => g.dirs).FirstOrDefault();
        if (note.list != null && note.dirs >= NoteFolders)
            return Verdict("note", note.dirs, note.list[0].time, now, note.list.Select(n => n.path), null);
        return null;
    }

    static GuardVerdict Verdict(string kind, int files, DateTime since, DateTime now, IEnumerable<string> paths, string? ext)
    {
        var all = paths.ToList();
        return new GuardVerdict
        {
            Kind = kind, Files = files, Seconds = Math.Max(1, (int)Math.Ceiling((now - since).TotalSeconds)), Extension = ext, TimeUtc = now,
            Samples = all.Take(8).ToList(),
            Folders = all.GroupBy(DirOf, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).Take(3).Select(g => g.Key).ToList(),
        };
    }

    void Trim(DateTime now)
    {
        if (_deleted.RemoveAll(d => d.Moved || now - d.Time > Window) > 0)
        {
            _byName.Clear();
            foreach (var d in _deleted)
            {
                var name = NameOf(d.Path);
                if (!_byName.TryGetValue(name, out var list)) _byName[name] = list = new List<Deleted>();
                list.Add(d);
            }
        }
        foreach (var k in _created.Where(x => now - x.Value.time > PairWindow).Select(x => x.Key).ToList()) _created.Remove(k);
        foreach (var k in _appended.Where(x => now - x.Value.time > PairWindow).Select(x => x.Key).ToList()) _appended.Remove(k);
        _suspicious.RemoveAll(s => now - s.time > Window);
        _notes.RemoveAll(s => now - s.time > Window);
    }

    public void Reset()
    {
        _deleted.Clear(); _byName.Clear(); _created.Clear(); _appended.Clear(); _suspicious.Clear(); _notes.Clear();
    }
}
