using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using OneDriveForceSync.Win;

namespace OneDriveForceSync.Host;

/// <summary>
/// One window per session. A second start brings the first window up — and when that one is hung, or is a different
/// version left in the tray, offers to replace it instead of silently doing nothing.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    readonly Mutex _mutex;
    readonly EventWaitHandle _show = new(false, EventResetMode.AutoReset, @"Local\OneDriveForceSync.Show");
    readonly EventWaitHandle _shown = new(false, EventResetMode.AutoReset, @"Local\OneDriveForceSync.Shown");
    bool _owned;

    static string InfoPath => Path.Combine(AppPaths.Data, "instance.txt");

    public SingleInstance() => _mutex = new Mutex(true, @"Local\OneDriveForceSync.SingleInstance", out _owned);

    /// <summary>True when this process should open the window.</summary>
    /// <param name="quiet">Started at sign-in: when one is already running, leave without a question or a window.</param>
    public bool Acquire(bool quiet = false)
    {
        if (!_owned)
        {
            if (quiet) return false;
            var (pid, version) = Read();
            var same = version == Bridge.Version;
            if (same)
            {
                _shown.Reset();
                _show.Set();
                if (_shown.WaitOne(6000)) return false;
            }
            var question = same
                ? "工具已经在运行，但它的窗口没有响应。\n\n是否结束它并重新打开？"
                : $"另一个版本（{version ?? "较早版本"}）还在运行，可能在通知区域里。\n\n是否关闭它并打开当前版本 {Bridge.Version}？";
            if (MessageBox.Show(question, "OneDrive 强制同步工具", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                _show.Set();
                return false;
            }
            Close(pid);
            try { _owned = _mutex.WaitOne(8000); }
            catch (AbandonedMutexException) { _owned = true; }
            if (!_owned)
            {
                MessageBox.Show("无法关闭正在运行的工具，请在任务管理器中结束 OneDriveForceSync 后再打开。", "OneDrive 强制同步工具", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
        try
        {
            using var self = Process.GetCurrentProcess();
            File.WriteAllText(InfoPath, self.Id + "\n" + Bridge.Version + "\n" + self.ProcessName);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return true;
    }

    /// <summary>Answers later starts. The reply is sent from the UI thread, so a hung window does not answer.</summary>
    public void Listen(MainForm form)
    {
        new Thread(() =>
        {
            while (true)
            {
                try
                {
                    _show.WaitOne();
                    if (form.IsDisposed) return;
                    form.BeginInvoke(new Action(() => { form.ShowFromTray(); _shown.Set(); }));
                }
                catch (ObjectDisposedException) { return; }
                catch (InvalidOperationException) { }
            }
        }) { IsBackground = true, Name = "single-instance" }.Start();
    }

    static (int pid, string? version) Read()
    {
        try
        {
            var lines = File.ReadAllText(InfoPath).Split('\n');
            if (!int.TryParse(lines[0], out var pid)) return (0, null);
            using var p = Process.GetProcessById(pid);
            // The id may have been reused by an unrelated program since.
            return p.ProcessName == lines[2] ? (pid, lines[1]) : (0, null);
        }
        catch { return (0, null); }
    }

    static void Close(int pid)
    {
        using var self = Process.GetCurrentProcess();
        // Versions before 2.2 left no instance file; they can only be found by the exe's own name.
        var targets = pid != 0 ? new[] { Process.GetProcessById(pid) } : Process.GetProcessesByName("OneDriveForceSync");
        foreach (var p in targets)
        {
            using (p)
            {
                try
                {
                    if (p.Id == self.Id || p.SessionId != self.SessionId) continue;
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception ex) { ActivityLog.Warn("无法关闭旧窗口", ex.Message); }
            }
        }
    }

    public void Dispose()
    {
        if (_owned) { try { _mutex.ReleaseMutex(); } catch (ApplicationException) { } }
        _mutex.Dispose();
    }
}
