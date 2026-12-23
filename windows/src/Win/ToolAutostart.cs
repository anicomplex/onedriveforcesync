using System;
using Microsoft.Win32;

namespace OneDriveForceSync.Win;

/// <summary>Starts this tool quietly in the notification area after sign-in, so the brake and the black box are always on. Off unless the user turns it on.</summary>
internal static class ToolAutostart
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "OneDriveForceSync";
    static string Command => $"\"{AppPaths.ExePath}\" --tray";

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key);
            return key?.GetValue(Name) is string s && s.Length > 0;
        }
    }

    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key) ?? throw new InvalidOperationException("无法写入开机启动项");
        if (on) key.SetValue(Name, Command);
        else key.DeleteValue(Name, false);
    }

    /// <summary>The program was moved or replaced by a newer copy: point the entry at the one that is running.</summary>
    public static void Refresh()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Key, true);
            if (key?.GetValue(Name) is string s && s.Length > 0 && s != Command) key.SetValue(Name, Command);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { }
    }
}
