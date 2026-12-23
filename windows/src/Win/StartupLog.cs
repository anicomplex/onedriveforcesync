using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace OneDriveForceSync.Win;

/// <summary>Plain-text trace of the last start (logs\startup.log). Every stage is flushed at once, so a hang shows where it stopped.</summary>
internal static class StartupLog
{
    static readonly object Gate = new();
    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static bool _open;

    public static string FilePath => Path.Combine(AppPaths.Sub("logs"), "startup.log");

    public static void Begin(string version)
    {
        lock (Gate)
        {
            try
            {
                var old = FilePath + ".1";
                if (File.Exists(FilePath))
                {
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(FilePath, old);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            _open = true;
        }
        Step($"启动 {version}，{DateTime.Now:yyyy-MM-dd HH:mm:ss}，{Environment.OSVersion.Version}，{(Environment.Is64BitProcess ? "64" : "32")} 位进程，CLR {Environment.Version}");
    }

    public static void Step(string text)
    {
        lock (Gate)
        {
            if (!_open) return;
            try { File.AppendAllText(FilePath, $"[{Clock.ElapsedMilliseconds,7} ms] {text}\r\n", new UTF8Encoding(false)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static void Fail(string stage, Exception ex) => Step($"失败：{stage}\r\n{ex}");

    public static string Tail(int maxChars = 1200)
    {
        try
        {
            var text = File.ReadAllText(FilePath, Encoding.UTF8);
            return text.Length <= maxChars ? text : text.Substring(text.Length - maxChars);
        }
        catch { return ""; }
    }
}
