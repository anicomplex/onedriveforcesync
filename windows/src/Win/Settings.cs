using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

internal static class Settings
{
    static readonly object Gate = new();
    static Dictionary<string, object?>? _values;
    static string FilePath => Path.Combine(AppPaths.Data, "settings.json");

    static readonly Dictionary<string, object?> Defaults = new()
    {
        ["minimizeToTray"] = false,
        ["guard"] = false,
        ["freeableDays"] = 60.0,
        ["maskEmails"] = true,
        ["reduceMotion"] = false,
        ["notify"] = true,
        ["brakeMode"] = "stop",    // off | warn | stop
        ["brakeFiles"] = 200.0,
        ["theme"] = "system",      // system | dark | light
        ["webviewFolder"] = "WebView2",
        ["mini"] = false,
        ["miniTop"] = true,
        ["miniX"] = -1.0,
        ["miniY"] = -1.0,
    };

    public static Dictionary<string, object?> All
    {
        get
        {
            lock (Gate)
            {
                Load();
                var copy = new Dictionary<string, object?>(Defaults);
                foreach (var kv in _values!) copy[kv.Key] = kv.Value;
                return copy;
            }
        }
    }

    public static bool GetBool(string key) => All.TryGetValue(key, out var v) && v is bool b && b;
    public static string GetString(string key, string fallback) => All.TryGetValue(key, out var v) && v is string str ? str : fallback;
    public static double GetNumber(string key, double fallback) => All.TryGetValue(key, out var v) && v is double d ? d : fallback;

    public static void Set(string key, object? value)
    {
        if (!Defaults.TryGetValue(key, out var def)) throw new ArgumentException("未知设置项：" + key);
        if (value != null && def != null && value.GetType() != def.GetType()) throw new ArgumentException("设置项类型不正确：" + key);
        if (key == "brakeMode" && value is not ("off" or "warn" or "stop")) throw new ArgumentException("未知的刹车模式：" + value);
        if (key == "brakeFiles" && value is not (>= 20.0 and <= 100000.0)) throw new ArgumentException("刹车阈值超出范围");
        if (key == "theme" && value is not ("system" or "dark" or "light")) throw new ArgumentException("未知的外观：" + value);
        lock (Gate)
        {
            Load();
            _values![key] = value;
            try { File.WriteAllText(FilePath, Json.Serialize(_values), new UTF8Encoding(false)); }
            catch (IOException) { }
        }
    }

    static void Load()
    {
        if (_values != null) return;
        try
        {
            _values = File.Exists(FilePath) && Json.Parse(File.ReadAllText(FilePath, Encoding.UTF8)) is Dictionary<string, object?> d
                ? d : new Dictionary<string, object?>();
        }
        catch { _values = new Dictionary<string, object?>(); }
    }
}
