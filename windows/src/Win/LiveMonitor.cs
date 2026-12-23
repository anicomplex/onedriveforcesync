using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace OneDriveForceSync.Win;

internal sealed class MonitorSample
{
    public DateTime Time { get; set; }
    public bool Running { get; set; }
    public int Processes { get; set; }
    public double Cpu { get; set; }
    public double MemoryMB { get; set; }
    public double ReadKBs { get; set; }
    public double WriteKBs { get; set; }
    public double OtherKBs { get; set; }
}

/// <summary>Samples OneDrive CPU / memory / I/O once per second and watches the sync folders for changes.</summary>
internal sealed class LiveMonitor : IDisposable
{
    readonly Action<MonitorSample> _onSample;
    readonly Action<List<Dictionary<string, object?>>> _onFileEvents;
    readonly Timer _timer;
    readonly List<FileSystemWatcher> _watchers = new();
    readonly List<Dictionary<string, object?>> _pending = new();
    readonly Dictionary<int, (long cpu, ulong read, ulong write, ulong other)> _last = new();
    DateTime _lastTime = DateTime.UtcNow;
    readonly object _gate = new();
    int _ticks;
    int _inTick;

    public LiveMonitor(IEnumerable<string> roots, Action<MonitorSample> onSample, Action<List<Dictionary<string, object?>>> onFileEvents)
    {
        _onSample = onSample;
        _onFileEvents = onFileEvents;
        foreach (var root in roots.Where(Directory.Exists))
        {
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
                };
                w.Created += (_, e) => Queue("新建", e.FullPath);
                w.Deleted += (_, e) => Queue("删除", e.FullPath);
                w.Changed += (_, e) => Queue("变更", e.FullPath);
                w.Renamed += (_, e) => Queue("重命名", e.FullPath, e.OldFullPath);
                w.Error += (_, e) => Queue("溢出", root, "变化过多，部分事件未显示");
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { ActivityLog.Warn("无法监视文件夹 " + root, ex.Message); }
        }
        _timer = new Timer(_ => Tick(), null, 0, 1000);
    }

    void Queue(string kind, string path, string? extra = null)
    {
        var name = Path.GetFileName(path);
        if (Core.NameRules.IsIgnoredByClient(name)) return;
        lock (_gate)
        {
            // Collapse bursts of "changed" on the same file.
            if (kind == "变更" && _pending.Count > 0 && (string?)_pending[_pending.Count - 1]["path"] == path) return;
            if (_pending.Count < 400) _pending.Add(new Dictionary<string, object?> { ["time"] = DateTime.Now, ["kind"] = kind, ["path"] = path, ["extra"] = extra });
        }
    }

    void Tick()
    {
        if (System.Threading.Interlocked.Exchange(ref _inTick, 1) == 1) return;
        try
        {
            var now = DateTime.UtcNow;
            var seconds = Math.Max(0.2, (now - _lastTime).TotalSeconds);
            _lastTime = now;
            var sample = new MonitorSample { Time = DateTime.Now };
            var seen = new HashSet<int>();
            foreach (var p in OneDriveClient.Processes())
            {
                try
                {
                    seen.Add(p.Id);
                    sample.Processes++;
                    sample.MemoryMB += p.WorkingSet64 / 1048576.0;
                    using var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, p.Id);
                    if (h.IsInvalid) continue;
                    Native.GetProcessTimes(h, out _, out _, out var kernel, out var user);
                    Native.GetProcessIoCounters(h, out var io);
                    var cur = (kernel + user, io.ReadTransferCount, io.WriteTransferCount, io.OtherTransferCount);
                    if (_last.TryGetValue(p.Id, out var prev))
                    {
                        sample.Cpu += (cur.Item1 - prev.cpu) / 10_000_000.0 / seconds / Environment.ProcessorCount * 100;
                        sample.ReadKBs += (cur.ReadTransferCount - prev.read) / 1024.0 / seconds;
                        sample.WriteKBs += (cur.WriteTransferCount - prev.write) / 1024.0 / seconds;
                        sample.OtherKBs += (cur.OtherTransferCount - prev.other) / 1024.0 / seconds;
                    }
                    _last[p.Id] = cur;
                }
                catch { }
                finally { p.Dispose(); }
            }
            foreach (var gone in _last.Keys.Where(k => !seen.Contains(k)).ToList()) _last.Remove(gone);
            sample.Running = sample.Processes > 0;
            sample.Cpu = Math.Round(Math.Max(0, sample.Cpu), 1);
            sample.MemoryMB = Math.Round(sample.MemoryMB, 1);
            sample.ReadKBs = Math.Round(Math.Max(0, sample.ReadKBs), 1);
            sample.WriteKBs = Math.Round(Math.Max(0, sample.WriteKBs), 1);
            sample.OtherKBs = Math.Round(Math.Max(0, sample.OtherKBs), 1);
            _onSample(sample);

            List<Dictionary<string, object?>>? batch = null;
            lock (_gate)
            {
                if (_pending.Count > 0)
                {
                    batch = new List<Dictionary<string, object?>>(_pending);
                    _pending.Clear();
                }
            }
            if (batch != null) _onFileEvents(batch);
            _ticks++;
        }
        catch { }
        finally { System.Threading.Interlocked.Exchange(ref _inTick, 0); }
    }

    public void Dispose()
    {
        _timer.Dispose();
        foreach (var w in _watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
        }
    }
}
