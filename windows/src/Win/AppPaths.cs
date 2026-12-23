using System;
using System.IO;

namespace OneDriveForceSync.Win;

internal static class AppPaths
{
    public static string Data
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OneDriveForceSync");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string Sub(string name)
    {
        var dir = Path.Combine(Data, name);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string ExePath => System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName
                                    ?? System.Reflection.Assembly.GetEntryAssembly()!.Location;
}
