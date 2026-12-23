using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

/// <summary>In-memory ring of recent events plus a local JSONL file (rotated at ~1 MB).</summary>
internal static class ActivityLog
{
    static readonly object Gate = new();
    static readonly List<Dictionary<string, object?>> Recent = new();
    public static event Action<Dictionary<string, object?>>? Added;

    public static string FilePath => Path.Combine(AppPaths.Sub("logs"), "activity.jsonl");

    public static void Info(string message, string? detail = null) => Add("info", message, detail);
    public static void Ok(string message, string? detail = null) => Add("ok", message, detail);
    public static void Warn(string message, string? detail = null) => Add("warn", message, detail);
    public static void Error(string message, string? detail = null) => Add("error", message, detail);

    public static void Add(string level, string message, string? detail = null)
    {
        var entry = new Dictionary<string, object?>
        {
            ["time"] = DateTime.Now,
            ["level"] = level,
            ["message"] = message,
            ["detail"] = detail,
        };
        lock (Gate)
        {
            Recent.Add(entry);
            if (Recent.Count > 500) Recent.RemoveRange(0, Recent.Count - 500);
            try
            {
                var file = FilePath;
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 1024 * 1024)
                {
                    var old = file + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(file, old);
                }
                File.AppendAllText(file, Json.Serialize(entry) + "\n", new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        try { Added?.Invoke(entry); } catch { /* UI may be closing */ }
    }

    public static List<Dictionary<string, object?>> Snapshot()
    {
        lock (Gate) return new List<Dictionary<string, object?>>(Recent);
    }

    public static void LoadPrevious()
    {
        try
        {
            if (!File.Exists(FilePath)) return;
            var lines = File.ReadAllLines(FilePath, Encoding.UTF8);
            lock (Gate)
            {
                for (var i = Math.Max(0, lines.Length - 200); i < lines.Length; i++)
                {
                    if (Json.Parse(lines[i]) is Dictionary<string, object?> d) Recent.Add(d);
                }
            }
        }
        catch { /* a damaged log should not stop the app */ }
    }
}
