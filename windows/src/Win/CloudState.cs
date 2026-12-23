using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

/// <summary>Per-file sync state through the official Cloud Files API (the one OneDrive itself reports to).</summary>
internal static class CloudState
{
    static bool _missing;

    public static int FromListing(uint attributes, uint tag)
    {
        if (_missing) return 0;
        try { return CfState(attributes, tag); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { _missing = true; return 0; }
    }

    static int CfState(uint attributes, uint tag)
    {
        var s = Native.CfGetPlaceholderStateFromAttributeTag(attributes, tag);
        return s == -1 ? 0 : s; // CF_PLACEHOLDER_STATE_INVALID
    }

    static SafeFileHandle Open(string path) => Native.CreateFileW(Native.Long(path), Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero,
        Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);

    /// <summary>Authoritative check of one file. null: not a cloud file (yet) or not readable.</summary>
    public static (bool? inSync, DateTime? changedUtc) Query(string path)
    {
        using var h = Open(path);
        if (h.IsInvalid) return (null, null);
        DateTime? changed = null;
        if (Native.GetFileInformationByHandleEx(h, 0, out var basic, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.FILE_BASIC_INFO))) && basic.ChangeTime > 0)
        {
            try { changed = DateTime.FromFileTimeUtc(basic.ChangeTime); } catch (ArgumentOutOfRangeException) { }
        }
        try
        {
            var buffer = new byte[8192];
            var hr = Native.CfGetPlaceholderInfo(h, 0, buffer, buffer.Length, out _);
            return hr == 0 ? (BitConverter.ToInt32(buffer, 4) == 1, changed) : (null, changed);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return (null, changed); }
    }

    /// <summary>Asks the file itself, and falls back to the listing where the direct query is refused.</summary>
    public static bool IsSynced(string path)
    {
        if (Query(path).inSync is { } known) return known;
        if (WinFileSystem.Stat(path) is not { } e) return false;
        var s = FromListing(e.Attributes, e.ReparseTag);
        return (s & PendingScanner.Placeholder) != 0 && (s & PendingScanner.InSync) != 0;
    }

    public static PendingResult FindPending(IEnumerable<ScanRoot> roots, CancellationToken cancel, Action<long, string> progress)
    {
        var r = PendingScanner.Run(new WinFileSystem(), roots, FromListing, Query, cancel, progress);
        var locked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var l in LockDetector.Find(r.Items.OrderBy(i => i.SinceUtc).Take(400).Select(i => i.Path), () => cancel.IsCancellationRequested))
                locked[l.Path] = string.Join("、", l.Apps);
        }
        catch (Exception ex) { ActivityLog.Warn("占用检测未完成", ex.Message); }
        PendingScanner.Classify(r, locked, DateTime.UtcNow);
        return r;
    }

    /// <summary>false: nothing in this folder carries a cloud state (Files On-Demand is off), so uploads cannot be observed. null: empty folder.</summary>
    static bool? ReportsState(string folder)
    {
        var any = false;
        var seen = 0;
        foreach (var e in new WinFileSystem().List(folder))
        {
            if (NameRules.IsIgnoredByClient(e.Name) || FileAttr.IsLinkTag(e.ReparseTag)) continue;
            any = true;
            if ((FromListing(e.Attributes, e.ReparseTag) & PendingScanner.Placeholder) != 0 || Query(Path.Combine(folder, e.Name)).inSync != null) return true;
            if (++seen >= 300) break;
        }
        return any ? false : null;
    }

    /// <summary>
    /// End-to-end proof: writes a small file into the sync folder and waits until OneDrive marks it "in sync".
    /// Returns the seconds it took. The file is removed again either way.
    /// </summary>
    public static double RoundTrip(string folder, TimeSpan timeout, Action<string> step, Func<string, bool>? isSynced = null)
    {
        if (isSynced == null && ReportsState(folder) == false)
            throw new NotSupportedException("这个文件夹没有启用“文件随选”，Windows 不提供单个文件的同步状态，无法用这种方式测试");
        isSynced ??= IsSynced;
        var path = Path.Combine(folder, $"同步测试-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        File.WriteAllText(path, $"OneDrive 强制同步工具的测试文件，会自动删除。\r\n{Guid.NewGuid()}");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            while (clock.Elapsed < timeout)
            {
                if (!OneDriveClient.IsRunning()) throw new InvalidOperationException("OneDrive 在测试途中退出了");
                if (isSynced(path)) return clock.Elapsed.TotalSeconds;
                step($"测试文件已写入，等待 OneDrive 上传… {clock.Elapsed.TotalSeconds:0} 秒");
                Thread.Sleep(400);
            }
            throw new TimeoutException($"{timeout.TotalSeconds:0} 秒内测试文件没有上传完成：OneDrive 虽然在运行，但可能卡住了，或正忙于处理大量其他文件");
        }
        finally
        {
            try { File.Delete(path); } catch (Exception ex) { ActivityLog.Warn("测试文件未能删除", path + "：" + ex.Message); }
        }
    }
}
