using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace OneDriveForceSync.Host;

/// <summary>Makes the exe self-contained: WebView2 managed DLLs load from resources, the native loader is unpacked once.</summary>
internal static class EmbeddedAssemblies
{
    static readonly Dictionary<string, Assembly> Loaded = new(StringComparer.OrdinalIgnoreCase);

    public static void Install()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            lock (Loaded)
            {
                if (Loaded.TryGetValue(name, out var cached)) return cached;
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("lib/" + name + ".dll");
                if (s == null) return null;
                var bytes = new byte[s.Length];
                var read = 0;
                while (read < bytes.Length) read += s.Read(bytes, read, bytes.Length - read);
                var asm = Assembly.Load(bytes);
                Loaded[name] = asm;
                return asm;
            }
        };
    }

    /// <summary>Extracts WebView2Loader.dll for the current architecture and returns its folder.</summary>
    public static string ExtractNativeLoader()
    {
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            _ => "x64",
        };
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("native/" + arch + "/WebView2Loader.dll")
                      ?? throw new FileNotFoundException("缺少内置组件 WebView2Loader.dll (" + arch + ")");
        var bytes = new byte[s.Length];
        var read = 0;
        while (read < bytes.Length) read += s.Read(bytes, read, bytes.Length - read);
        string hash;
        using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").Substring(0, 16);
        var dir = Path.Combine(Win.AppPaths.Sub("runtime"), arch + "-" + hash);
        var file = Path.Combine(dir, "WebView2Loader.dll");
        if (!File.Exists(file) || new FileInfo(file).Length != bytes.Length)
        {
            Directory.CreateDirectory(dir);
            var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(tmp, bytes);
            try { File.Move(tmp, file); }
            catch (IOException) { File.Delete(tmp); } // another instance won the race
        }
        return dir;
    }
}
