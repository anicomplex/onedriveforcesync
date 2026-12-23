using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OneDriveForceSync.Win;

internal sealed class LockInfo
{
    public string Path { get; set; } = "";
    public List<string> Apps { get; set; } = new();
    public List<int> Pids { get; set; } = new();
}

/// <summary>Uses the Windows Restart Manager to find apps holding files open (files are not opened by us).</summary>
internal static class LockDetector
{
    static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "OneDrive", "Microsoft OneDrive", "FileCoAuth", "SearchProtocolHost", "SearchIndexer", "MsMpEng", "explorer", "Windows 资源管理器", "Windows Explorer",
    };

    public static List<LockInfo> Find(IEnumerable<string> files, Func<bool>? cancelled = null)
    {
        var result = new List<LockInfo>();
        foreach (var batch in files.Where(f => f.Length < 260 && File.Exists(f)).Select((f, i) => (f, i)).GroupBy(x => x.i / 200, x => x.f))
        {
            if (cancelled?.Invoke() == true) break;
            var paths = batch.ToArray();
            var holders = Query(paths);
            if (holders.Count == 0) continue;
            // A batch is locked by someone: narrow down per file (only for batches that have hits).
            foreach (var path in paths)
            {
                var apps = Query(new[] { path });
                if (apps.Count == 0) continue;
                result.Add(new LockInfo
                {
                    Path = path,
                    Apps = apps.Select(a => a.name).Distinct().ToList(),
                    Pids = apps.Select(a => a.pid).Distinct().ToList(),
                });
                if (result.Count >= 300) return result;
            }
        }
        return result;
    }

    static List<(string name, int pid)> Query(string[] paths)
    {
        var list = new List<(string, int)>();
        if (Native.RmStartSession(out var session, 0, Guid.NewGuid().ToString("N")) != 0) return list;
        try
        {
            if (Native.RmRegisterResources(session, (uint)paths.Length, paths, 0, null, 0, null) != 0) return list;
            uint needed, count = 0, reasons = 0;
            var rc = Native.RmGetList(session, out needed, ref count, null, ref reasons);
            if (rc == Native.ERROR_MORE_DATA && needed > 0)
            {
                var info = new Native.RM_PROCESS_INFO[needed];
                count = needed;
                rc = Native.RmGetList(session, out needed, ref count, info, ref reasons);
                if (rc == 0)
                {
                    for (var i = 0; i < count; i++)
                    {
                        var name = info[i].strAppName ?? "";
                        string procName = "";
                        try { using var p = System.Diagnostics.Process.GetProcessById(info[i].Process.dwProcessId); procName = p.ProcessName; } catch { }
                        if (Ignored.Contains(name) || Ignored.Contains(procName)) continue;
                        list.Add((string.IsNullOrEmpty(name) ? procName : name, info[i].Process.dwProcessId));
                    }
                }
            }
        }
        finally { Native.RmEndSession(session); }
        return list;
    }
}
