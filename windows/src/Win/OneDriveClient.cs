using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Win32;

namespace OneDriveForceSync.Win;

internal sealed class AccountInfo
{
    public string Id { get; set; } = "";
    public string Type { get; set; } = "personal";
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Folder { get; set; } = "";
    public bool FolderExists { get; set; }
    public string? TenantName { get; set; }
    public string? ServiceEndpoint { get; set; }
    public List<string> Libraries { get; } = new();
}

internal sealed class ClientStatus
{
    public bool Installed { get; set; }
    public string? ExePath { get; set; }
    public string? Version { get; set; }
    public bool Running { get; set; }
    public List<int> Pids { get; set; } = new();
    public bool Responding { get; set; } = true;
    public double MemoryMB { get; set; }
    public DateTime? StartedAt { get; set; }
    public bool Autostart { get; set; }
    public bool PolicyBlocked { get; set; }
    public string InstallScope { get; set; } = "";
    public List<AccountInfo> Accounts { get; set; } = new();
}

/// <summary>Finds, inspects and controls the OneDrive desktop client of the current user session.</summary>
internal static class OneDriveClient
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string OneDriveKey = @"Software\Microsoft\OneDrive";
    static readonly int Session = Process.GetCurrentProcess().SessionId;

    /// <summary>While the delete guard holds sync, nothing in this tool may start OneDrive again.</summary>
    public static volatile bool Held;

    public static void ThrowIfHeld()
    {
        if (Held) throw new InvalidOperationException("误删刹车正在生效，OneDrive 已暂停。请先在页面顶部确认那些改动，再恢复同步。");
    }

    public static string? FindExe()
    {
        var candidates = new List<string?>
        {
            ReadString(Registry.CurrentUser, OneDriveKey, "OneDriveTrigger"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft OneDrive\OneDrive.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft OneDrive\OneDrive.exe"),
            ReadString(Registry.LocalMachine, @"SOFTWARE\Microsoft\OneDrive", "OneDriveTrigger"),
            ExeFromCommand(ReadString(Registry.CurrentUser, RunKey, "OneDrive")),
        };
        foreach (var p in candidates)
        {
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
        }
        foreach (var proc in Processes())
        {
            try
            {
                var path = proc.MainModule?.FileName;
                if (!string.IsNullOrEmpty(path) && File.Exists(path)) return path;
            }
            catch { }
            finally { proc.Dispose(); }
        }
        return null;
    }

    static string? ExeFromCommand(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        command = command!.Trim();
        if (command.StartsWith("\"", StringComparison.Ordinal))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? command.Substring(1, end - 1) : null;
        }
        var idx = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? command.Substring(0, idx + 4) : command;
    }

    public static string? ReadString(RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue(name) as string;
        }
        catch { return null; }
    }

    /// <summary>OneDrive.exe processes of this Windows session only (other signed-in users are left alone).</summary>
    public static List<Process> Processes()
    {
        var list = new List<Process>();
        foreach (var p in Process.GetProcessesByName("OneDrive"))
        {
            try
            {
                if (p.SessionId == Session) { list.Add(p); continue; }
            }
            catch { }
            p.Dispose();
        }
        return list;
    }

    public static bool IsRunning()
    {
        var procs = Processes();
        var running = procs.Count > 0;
        foreach (var p in procs) p.Dispose();
        return running;
    }

    public static ClientStatus GetStatus()
    {
        var exe = FindExe();
        var status = new ClientStatus { ExePath = exe, Installed = exe != null };
        if (exe != null)
        {
            try { status.Version = FileVersionInfo.GetVersionInfo(exe).FileVersion; } catch { }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            status.InstallScope = exe.StartsWith(local, StringComparison.OrdinalIgnoreCase) ? "当前用户" : "所有用户（计算机级）";
        }
        status.Version ??= ReadString(Registry.CurrentUser, OneDriveKey, "Version");
        var procs = Processes();
        status.Running = procs.Count > 0;
        foreach (var p in procs)
        {
            try
            {
                status.Pids.Add(p.Id);
                status.MemoryMB += p.WorkingSet64 / 1048576.0;
                if (!p.Responding) status.Responding = false;
                var started = p.StartTime;
                if (status.StartedAt == null || started < status.StartedAt) status.StartedAt = started;
            }
            catch { }
            finally { p.Dispose(); }
        }
        status.MemoryMB = Math.Round(status.MemoryMB, 1);
        status.Autostart = !string.IsNullOrWhiteSpace(ReadString(Registry.CurrentUser, RunKey, "OneDrive"));
        status.PolicyBlocked = IsPolicyBlocked();
        status.Accounts = GetAccounts();
        return status;
    }

    public static bool IsPolicyBlocked()
    {
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var key = hive.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\OneDrive");
                if (key == null) continue;
                foreach (var name in new[] { "DisableFileSyncNGSC", "DisableFileSync" })
                {
                    if (key.GetValue(name) is int v && v == 1) return true;
                }
            }
            catch { }
        }
        return false;
    }

    public static List<AccountInfo> GetAccounts()
    {
        var result = new List<AccountInfo>();
        try
        {
            using var accounts = Registry.CurrentUser.OpenSubKey(OneDriveKey + @"\Accounts");
            if (accounts == null) return result;
            foreach (var id in accounts.GetSubKeyNames())
            {
                using var key = accounts.OpenSubKey(id);
                if (key == null) continue;
                var folder = key.GetValue("UserFolder") as string;
                if (string.IsNullOrWhiteSpace(folder)) continue;
                var info = new AccountInfo
                {
                    Id = id,
                    Type = id.StartsWith("Business", StringComparison.OrdinalIgnoreCase) ? "business" : "personal",
                    Email = key.GetValue("UserEmail") as string ?? "",
                    DisplayName = key.GetValue("DisplayName") as string ?? "",
                    Folder = folder!,
                    FolderExists = Directory.Exists(folder),
                    ServiceEndpoint = key.GetValue("ServiceEndpointUri") as string,
                };
                try
                {
                    using var tenants = key.OpenSubKey("Tenants");
                    if (tenants != null)
                    {
                        foreach (var tenant in tenants.GetSubKeyNames())
                        {
                            info.TenantName ??= tenant;
                            using var t = tenants.OpenSubKey(tenant);
                            if (t == null) continue;
                            foreach (var path in t.GetValueNames())
                            {
                                if (path.Length > 3 && Path.IsPathRooted(path) && !string.Equals(path.TrimEnd('\\'), folder!.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                                    && !info.Libraries.Contains(path, StringComparer.OrdinalIgnoreCase))
                                    info.Libraries.Add(path);
                            }
                        }
                    }
                }
                catch { }
                result.Add(info);
            }
        }
        catch { }
        result.Sort((a, b) => string.CompareOrdinal(a.Id == "Personal" ? "0" : a.Id, b.Id == "Personal" ? "0" : b.Id));
        return result;
    }

    public static bool Start()
    {
        ThrowIfHeld();
        var exe = FindExe() ?? throw new InvalidOperationException("未找到 OneDrive 客户端（OneDrive.exe）。");
        if (IsRunning()) return true;
        Process.Start(new ProcessStartInfo(exe, "/background") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
        return WaitFor(() => IsRunning(), TimeSpan.FromSeconds(25));
    }

    /// <summary>Asks OneDrive to exit (/shutdown). Returns true once no OneDrive process is left.</summary>
    public static bool Shutdown(TimeSpan timeout)
    {
        if (!IsRunning()) return true;
        var exe = FindExe();
        if (exe != null)
        {
            try { Process.Start(new ProcessStartInfo(exe, "/shutdown") { UseShellExecute = false, CreateNoWindow = true })?.Dispose(); }
            catch (Exception ex) { ActivityLog.Warn("发送正常退出指令失败", ex.Message); }
        }
        return WaitFor(() => !IsRunning(), timeout);
    }

    public static int Kill()
    {
        var killed = 0;
        foreach (var p in Processes())
        {
            try { p.Kill(); p.WaitForExit(5000); killed++; }
            catch (Exception ex) { ActivityLog.Warn($"无法结束进程 {p.Id}", ex.Message); }
            finally { p.Dispose(); }
        }
        WaitFor(() => !IsRunning(), TimeSpan.FromSeconds(8));
        return killed;
    }

    /// <summary>Graceful stop, then (optionally) force stop, then start again.</summary>
    public static void Restart(bool force, Action<string>? step = null)
    {
        ThrowIfHeld();
        step?.Invoke("正在请求 OneDrive 正常退出…");
        var stopped = Shutdown(TimeSpan.FromSeconds(force ? 12 : 25));
        if (!stopped)
        {
            if (!force) throw new InvalidOperationException("OneDrive 没有在 25 秒内退出。可改用“强制重启”。");
            step?.Invoke("正常退出超时，正在强制结束进程…");
            Kill();
            if (IsRunning()) throw new InvalidOperationException("无法结束 OneDrive 进程（可能权限不足）。");
        }
        Thread.Sleep(1200);
        step?.Invoke("正在启动 OneDrive…");
        if (!Start()) throw new InvalidOperationException("OneDrive 已启动但 25 秒内没有检测到进程。");
    }

    /// <summary>Runs the official "OneDrive.exe /reset" and makes sure the client comes back.</summary>
    public static string Reset(Action<string>? step = null)
    {
        ThrowIfHeld();
        var exe = FindExe() ?? throw new InvalidOperationException("未找到 OneDrive 客户端（OneDrive.exe）。");
        step?.Invoke("正在关闭 OneDrive…");
        if (!Shutdown(TimeSpan.FromSeconds(15))) Kill();
        step?.Invoke("正在执行官方重置命令 /reset…");
        using (var p = Process.Start(new ProcessStartInfo(exe, "/reset") { UseShellExecute = false, CreateNoWindow = true }))
        {
            p?.WaitForExit(120_000);
        }
        step?.Invoke("等待 OneDrive 自动重新启动（最长 2 分钟）…");
        if (WaitFor(IsRunning, TimeSpan.FromSeconds(120))) return "OneDrive 已在重置后自动启动，请按提示重新登录或确认同步位置。";
        step?.Invoke("未自动启动，正在手动启动…");
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
        return WaitFor(IsRunning, TimeSpan.FromSeconds(30))
            ? "已手动启动 OneDrive，请按提示重新登录或确认同步位置。"
            : throw new InvalidOperationException("重置已执行，但 OneDrive 未能启动。请从开始菜单手动打开 OneDrive。");
    }

    public static string FixAutostart()
    {
        var exe = FindExe() ?? throw new InvalidOperationException("未找到 OneDrive 客户端。");
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key!.SetValue("OneDrive", $"\"{exe}\" /background");
        return "已恢复 OneDrive 开机自动启动。";
    }

    public static bool WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (condition()) return true;
            Thread.Sleep(500);
        }
        return condition();
    }

    /// <summary>OneDrive ships CollectSyncLogs.bat in its versioned install folder; it builds a .cab for Microsoft support.</summary>
    public static string? FindCollectLogsScript()
    {
        var exe = FindExe();
        if (exe == null) return null;
        var dir = Path.GetDirectoryName(exe)!;
        try
        {
            return Directory.GetFiles(dir, "CollectSyncLogs.bat", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        catch { return null; }
    }
}
