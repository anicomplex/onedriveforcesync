using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

/// <summary>Watches the sync folders for mass deletion / encryption and reports it. Runs while the tool runs, window open or not.</summary>
internal sealed class DeleteGuard : IDisposable
{
    enum Kind { Created, Deleted, Renamed, Overflow }

    readonly BlockingCollection<(Kind kind, string path, string? old, DateTime time)> _queue = new(200_000);
    readonly List<FileSystemWatcher> _watchers = new();
    readonly Dictionary<string, TreeIndex> _index = new(StringComparer.OrdinalIgnoreCase);
    readonly WinFileSystem _fs = new();
    readonly ChangeGuard _guard = new();
    readonly Action<GuardVerdict> _onVerdict;
    readonly Action _onReady;
    readonly Thread _worker;
    volatile bool _stop;
    volatile bool _overflow;
    readonly int _threshold;
    volatile bool _following;
    long _snoozeUntil;

    public List<string> Roots { get; }
    public int Files { get; private set; }
    public bool Ready { get; private set; }

    public DeleteGuard(IEnumerable<string> roots, int deleteThreshold, Action<GuardVerdict> onVerdict, Action onReady)
    {
        Roots = roots.Select(r => r.TrimEnd('\\')).ToList();
        _onVerdict = onVerdict;
        _onReady = onReady;
        _threshold = deleteThreshold;
        foreach (var root in Roots)
        {
            try
            {
                var w = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 64 * 1024,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                };
                w.Created += (_, e) => Push(Kind.Created, e.FullPath, null);
                w.Deleted += (_, e) => Push(Kind.Deleted, e.FullPath, null);
                w.Renamed += (_, e) => Push(Kind.Renamed, e.FullPath, e.OldFullPath);
                w.Error += (_, _) => Push(Kind.Overflow, root, null);
                w.EnableRaisingEvents = true;
                _watchers.Add(w);
            }
            catch (Exception ex) { ActivityLog.Warn("误删刹车无法监视文件夹 " + root, ex.Message); }
        }
        _worker = new Thread(Work) { IsBackground = true, Name = "delete-guard" };
        _worker.Start();
    }

    /// <summary>The user confirmed the change; stay quiet for a while so the rest of it can finish.</summary>
    public void Snooze(TimeSpan time)
    {
        Interlocked.Exchange(ref _snoozeUntil, Math.Max(Interlocked.Read(ref _snoozeUntil), (DateTime.UtcNow + time).Ticks));
        _following = false;
    }

    /// <summary>The alarm was answered: back to the normal threshold.</summary>
    public void Rearm() => _following = false;

    void Push(Kind kind, string path, string? old)
    {
        if (_stop) return;
        // Never block the watcher thread: a full queue is handled like lost events, by recounting.
        try { if (!_queue.TryAdd((kind, path, old, DateTime.UtcNow))) _overflow = true; }
        catch (InvalidOperationException) { }
    }

    TreeIndex? IndexOf(string path)
    {
        foreach (var kv in _index)
            if (path.Length > kv.Key.Length && path[kv.Key.Length] == '\\' && path.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }

    void Work()
    {
        try
        {
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; // counting files must not slow the PC down
            foreach (var root in Roots) _index[root] = TreeIndex.Build(root, _fs, () => _stop);
            Files = _index.Values.Sum(i => i.TotalFiles);
            Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
            Ready = true;
            _onReady();
            while (!_stop)
            {
                if (_queue.TryTake(out var e, 400))
                {
                    var n = 0;
                    do Handle(e); while (++n < 5000 && !_stop && _queue.TryTake(out e));
                }
                if (_overflow) { _overflow = false; foreach (var r in Roots) Recount(r); }
                // After an alarm every further deletion is reported, so the count the user sees keeps up.
                _guard.DeleteThreshold = _following ? 1 : _threshold;
                if (_guard.Evaluate(DateTime.UtcNow) is { } verdict)
                {
                    _guard.Reset();
                    if (DateTime.UtcNow.Ticks < Interlocked.Read(ref _snoozeUntil)) continue;
                    _following = true;
                    _onVerdict(verdict);
                }
            }
        }
        catch (Exception ex) { if (!_stop) ActivityLog.Error("误删刹车已停止工作", ex.Message); }
    }

    void Handle((Kind kind, string path, string? old, DateTime time) e)
    {
        var index = IndexOf(e.path);
        switch (e.kind)
        {
            case Kind.Deleted when index != null:
            {
                var (dir, files) = index.Remove(e.path);
                _guard.OnDeleted(e.path, dir, files, e.time);
                break;
            }
            case Kind.Created when index != null:
            {
                var dir = (WinFileSystem.Stat(e.path)?.IsDirectory) ?? false;
                if (dir) { if (!index.IsDirectory(e.path)) index.Load(e.path, _fs, () => _stop); }
                else index.AddFile(e.path);
                _guard.OnCreated(e.path, dir, e.time);
                break;
            }
            case Kind.Renamed when index != null:
            {
                var dir = index.Rename(e.old!, e.path);
                _guard.OnRenamed(e.old!, e.path, dir, e.time);
                break;
            }
            case Kind.Overflow: Recount(e.path); break;
        }
    }

    /// <summary>Windows drops events when too much changes at once — exactly when it matters. Compare the counts instead.</summary>
    void Recount(string root)
    {
        if (!_index.TryGetValue(root, out var before)) return;
        var now = TreeIndex.Build(root, _fs, () => _stop);
        if (_stop) return;
        var lost = before.TotalFiles - now.TotalFiles;
        _index[root] = now;
        if (lost > 0) _guard.OnDeleted(root + "\\（变化过快，未能逐个记录）", false, lost, DateTime.UtcNow);
    }

    public void Dispose()
    {
        _stop = true;
        foreach (var w in _watchers) { try { w.EnableRaisingEvents = false; w.Dispose(); } catch { } }
        _queue.CompleteAdding();
    }
}
