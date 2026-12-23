using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace OneDriveForceSync.Win;

internal static class Repairs
{
    const string CredentialPrefix = "OneDrive Cached Credential";

    public static List<string> CachedCredentials()
    {
        var list = new List<string>();
        if (!Native.CredEnumerateW(null, 0, out var count, out var ptr)) return list;
        try
        {
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.ReadIntPtr(ptr, i * IntPtr.Size);
                var cred = (Native.CREDENTIAL)Marshal.PtrToStructure(item, typeof(Native.CREDENTIAL))!;
                if (cred.TargetName != null && cred.TargetName.IndexOf(CredentialPrefix, StringComparison.OrdinalIgnoreCase) >= 0)
                    list.Add(cred.TargetName + "\u0001" + cred.Type);
            }
        }
        finally { Native.CredFree(ptr); }
        return list;
    }

    /// <summary>Clears OneDrive's cached sign-in tokens from Credential Manager (fixes many sign-in loops). OneDrive asks to sign in again.</summary>
    public static string ClearCredentials(Action<string>? step = null)
    {
        var creds = CachedCredentials();
        if (creds.Count == 0) return "凭据管理器中没有 OneDrive 缓存凭据，无需清除。";
        step?.Invoke("正在关闭 OneDrive…");
        if (!OneDriveClient.Shutdown(TimeSpan.FromSeconds(15))) OneDriveClient.Kill();
        var removed = 0;
        foreach (var c in creds)
        {
            var parts = c.Split('\u0001');
            if (Native.CredDeleteW(parts[0], uint.Parse(parts[1]), 0)) removed++;
        }
        step?.Invoke("正在重新启动 OneDrive…");
        try { OneDriveClient.Start(); } catch (Exception ex) { ActivityLog.Warn("重新启动 OneDrive 失败", ex.Message); }
        return $"已清除 {removed}/{creds.Count} 条 OneDrive 缓存凭据。OneDrive 会提示重新登录。";
    }

    public static string FlushDns()
    {
        var (code, output) = RunHidden("ipconfig.exe", "/flushdns", 15000);
        if (code != 0) throw new InvalidOperationException("刷新 DNS 缓存失败：" + output.Trim());
        return "已刷新 DNS 解析缓存。";
    }

    public static string RestartExplorer()
    {
        var session = Process.GetCurrentProcess().SessionId;
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try { if (p.SessionId == session) { p.Kill(); p.WaitForExit(5000); } }
            catch { }
            finally { p.Dispose(); }
        }
        // Windows normally restarts the shell itself; start it if it did not.
        Thread.Sleep(2500);
        var running = false;
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try { running |= p.SessionId == session; } catch { }
            p.Dispose();
        }
        if (!running) Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true })?.Dispose();
        return "资源管理器已重启，同步状态图标会重新加载。";
    }

    public static string CollectOfficialLogs()
    {
        var script = OneDriveClient.FindCollectLogsScript() ?? throw new FileNotFoundException("当前 OneDrive 版本中没有找到 CollectSyncLogs.bat。");
        Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + script + "\"") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(script)! })?.Dispose();
        return "已启动微软官方日志收集脚本。完成后会在桌面生成 OneDriveLogs_*.cab，可提供给微软支持。";
    }

    public static (int code, string output) RunHidden(string file, string args, int timeoutMs)
    {
        var psi = new ProcessStartInfo(file, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return (-1, "超时"); }
        return (p.ExitCode, stdout.Result + stderr.Result);
    }
}
