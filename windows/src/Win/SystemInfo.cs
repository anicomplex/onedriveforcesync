using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Principal;
using Microsoft.Win32;

namespace OneDriveForceSync.Win;

internal static class SystemInfo
{
    public static string WindowsName()
    {
        var product = OneDriveClient.ReadString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName") ?? "Windows";
        var display = OneDriveClient.ReadString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "DisplayVersion");
        var build = OneDriveClient.ReadString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild") ?? "";
        if (int.TryParse(build, out var b) && b >= 22000) product = product.Replace("Windows 10", "Windows 11");
        return $"{product} {display} (build {build})".Replace("  ", " ").Trim();
    }

    public static int Build()
    {
        var build = OneDriveClient.ReadString(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "CurrentBuild");
        return int.TryParse(build, out var b) ? b : 0;
    }

    public static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static bool LongPathsEnabled()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\FileSystem");
            return key?.GetValue("LongPathsEnabled") is int v && v == 1;
        }
        catch { return false; }
    }

    public static bool BatterySaverOn(out bool onBattery, out int percent)
    {
        onBattery = false;
        percent = -1;
        if (!Native.GetSystemPowerStatus(out var s)) return false;
        onBattery = s.ACLineStatus == 0;
        percent = s.BatteryLifePercent == 255 ? -1 : s.BatteryLifePercent;
        return s.SystemStatusFlag == 1;
    }

    /// <summary>Explorer only loads the first ~15 overlay handlers (sorted by name); later ones never show sync icons.</summary>
    public static (int index, int total, List<string> names) OverlayPosition()
    {
        var names = new List<string>();
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers");
            if (key != null) names.AddRange(key.GetSubKeyNames());
        }
        catch { }
        names.Sort(StringComparer.Ordinal);
        var index = names.FindIndex(n => n.IndexOf("OneDrive", StringComparison.OrdinalIgnoreCase) >= 0);
        return (index, names.Count, names);
    }

    public sealed class KnownFolder
    {
        public string Key { get; set; } = "";
        public string Label { get; set; } = "";
        public string Path { get; set; } = "";
        public bool Exists { get; set; }
        public bool InOneDrive { get; set; }
    }

    public static List<KnownFolder> KnownFolders(IEnumerable<AccountInfo> accounts)
    {
        var map = new (string key, string label)[]
        {
            ("Desktop", "桌面"), ("Personal", "文档"), ("My Pictures", "图片"), ("My Music", "音乐"), ("My Video", "视频"),
        };
        var roots = accounts.Select(a => a.Folder.TrimEnd('\\') + "\\").ToList();
        var list = new List<KnownFolder>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            foreach (var (k, label) in map)
            {
                if (key?.GetValue(k, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string raw) continue;
                var path = Environment.ExpandEnvironmentVariables(raw);
                list.Add(new KnownFolder
                {
                    Key = k, Label = label, Path = path, Exists = Directory.Exists(path),
                    InOneDrive = roots.Any(r => (path.TrimEnd('\\') + "\\").StartsWith(r, StringComparison.OrdinalIgnoreCase))
                                 || path.IndexOf("\\OneDrive", StringComparison.OrdinalIgnoreCase) >= 0,
                });
            }
        }
        catch { }
        return list;
    }
}
