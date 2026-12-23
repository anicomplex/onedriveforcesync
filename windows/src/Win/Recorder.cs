using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

/// <summary>
/// The "black box": remembers when OneDrive, the network, battery saver and sleep changed (logs\blackbox.jsonl, local only),
/// and adds what Windows itself has logged about crashes and sleep, which reaches back to before this tool was installed.
/// </summary>
internal sealed class Recorder : IDisposable
{
    const int MaxBytes = 2 * 1024 * 1024;
    static readonly TimeSpan BeatEvery = TimeSpan.FromSeconds(30);
    readonly object _gate = new();
    BoxState? _last;
    DateTime _beat;
    bool _closed;

    static string FilePath => Path.Combine(AppPaths.Sub("logs"), "blackbox.jsonl");
    static string BeatPath => Path.Combine(AppPaths.Sub("logs"), "blackbox.beat");

    public Recorder()
    {
        // The last session may have ended without a word (power cut, sign-out): its heartbeat says until when it was watching.
        try
        {
            if (File.Exists(BeatPath) && DateTime.TryParse(File.ReadAllText(BeatPath), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var alive))
                Append(new BoxRecord { Time = alive.ToLocalTime(), Kind = "end" });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Called every few seconds with the current state.</summary>
    public void Observe(BoxState now)
    {
        lock (_gate)
        {
            if (_closed) return;
            var time = DateTime.Now;
            // A long silence means the PC slept or the process was frozen; whatever happened then was not observed.
            if (_last != null && time - _beat > TimeSpan.FromMinutes(3))
            {
                Append(new BoxRecord { Time = _beat, Kind = "end" });
                _last = null;
            }
            if (!now.Equals(_last))
            {
                Append(new BoxRecord { Time = time, Kind = "state", State = now });
                _last = now;
                _beat = DateTime.MinValue;
            }
            if (time - _beat >= BeatEvery)
            {
                _beat = time;
                try { File.WriteAllText(BeatPath, time.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>This tool is about to stop or restart OneDrive.</summary>
    public void Operation(string what) { lock (_gate) if (!_closed) Append(new BoxRecord { Time = DateTime.Now, Kind = "op", Text = what }); }

    static void Append(BoxRecord r)
    {
        var d = new Dictionary<string, object?> { ["t"] = r.Time.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture), ["k"] = r.Kind };
        if (r.Text != null) d["x"] = r.Text;
        if (r.State is { } s) { d["run"] = s.Running; d["net"] = s.Online; d["meter"] = s.Metered; d["saver"] = s.Saver; d["held"] = s.Held; }
        try
        {
            var info = new FileInfo(FilePath);
            if (info.Exists && info.Length > MaxBytes)
            {
                var old = FilePath + ".1";
                if (File.Exists(old)) File.Delete(old);
                File.Move(FilePath, old);
            }
            File.AppendAllText(FilePath, Json.Serialize(d) + "\n", new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static IEnumerable<BoxRecord> ReadFile(string path)
    {
        if (!File.Exists(path)) yield break;
        foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
        {
            BoxRecord? r = null;
            try
            {
                if (Json.Parse(line) is Dictionary<string, object?> d && DateTime.TryParse(d.Str("t"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time))
                    r = new BoxRecord
                    {
                        Time = time.ToLocalTime(), Kind = d.Str("k") ?? "", Text = d.Str("x"),
                        State = d.Str("k") != "state" ? null : new BoxState { Running = d.Bool("run"), Online = d.Bool("net"), Metered = d.Bool("meter"), Saver = d.Bool("saver"), Held = d.Bool("held") },
                    };
            }
            catch (FormatException) { /* a half-written line after a power cut */ }
            if (r != null) yield return r;
        }
    }

    public BoxTimeline Timeline(TimeSpan window)
    {
        var to = DateTime.Now;
        var from = to - window;
        List<BoxRecord> records;
        lock (_gate)
        {
            records = ReadFile(FilePath + ".1").Concat(ReadFile(FilePath)).ToList();
        }
        records.AddRange(WindowsEvents(from));
        return BlackBox.Build(records, from, to, _last != null);
    }

    /// <summary>Crashes and hangs of OneDrive, sleep and wake, from the Windows event log. Readable without admin rights.</summary>
    static List<BoxRecord> WindowsEvents(DateTime from)
    {
        from = from.AddDays(-1); // the PC may have gone to sleep before the window begins
        var list = new List<BoxRecord>();
        var ms = (long)Math.Max(1, (DateTime.Now - from).TotalMilliseconds);
        Query("Application", $"*[System[(Provider[@Name='Application Error'] and EventID=1000 or Provider[@Name='Application Hang'] and EventID=1002) and TimeCreated[timediff(@SystemTime) <= {ms}]]]", e =>
        {
            var p = e.Properties.Select(x => x.Value?.ToString() ?? "").ToList();
            if (p.Count == 0 || !string.Equals(Path.GetFileName(p[0]), "OneDrive.exe", StringComparison.OrdinalIgnoreCase)) return;
            var hang = e.Id == 1002;
            string? detail = null;
            // Application Error: app, version, stamp, module, version, stamp, exception code, …
            if (!hang && p.Count > 6) detail = $"出错模块 {p[3]}，异常代码 0x{p[6].Replace("0x", "")}";
            list.Add(new BoxRecord { Time = e.TimeCreated!.Value, Kind = hang ? "hang" : "crash", Text = detail ?? (hang ? "Windows 记录：OneDrive 停止响应" : null) });
        });
        Query("System", $"*[System[(Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=42 or EventID=506 or EventID=507) or Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and EventID=1 or Provider[@Name='Microsoft-Windows-Kernel-General'] and EventID=12) and TimeCreated[timediff(@SystemTime) <= {ms}]]]", e =>
        {
            // 506/507: Modern Standby
            list.Add(new BoxRecord { Time = e.TimeCreated!.Value, Kind = e.Id switch { 42 or 506 => "sleep", 1 or 507 => "wake", _ => "boot" } });
        });
        return list;
    }

    static void Query(string log, string xpath, Action<EventRecord> add)
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true });
            for (var n = 0; n < 500; n++)
            {
                using var e = reader.ReadEvent();
                if (e == null) break;
                if (e.TimeCreated != null) add(e);
            }
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException) { ActivityLog.Info("读取 Windows 事件日志失败：" + log, ex.Message); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_closed) return;
            _closed = true;
            if (_last != null) Append(new BoxRecord { Time = DateTime.Now, Kind = "end" });
            try { File.Delete(BeatPath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
