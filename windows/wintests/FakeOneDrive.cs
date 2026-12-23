using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// Test stand-in for OneDrive.exe. Registers %FAKE_ONEDRIVE% as a real cloud sync root and marks new files "in sync" after
/// a moment, the way OneDrive does after an upload. Files whose name contains "卡住" are never taken over.
/// A path ending listed in hold.txt is not touched any more, so a local change to that file stays "not synced".
///   OneDrive.exe [/background]   run      OneDrive.exe /shutdown   ask the running one to exit      OneDrive.exe /crash   crash, for the event log
/// </summary>
static class FakeOneDrive
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CF_SYNC_REGISTRATION
    {
        public uint StructSize;
        [MarshalAs(UnmanagedType.LPWStr)] public string ProviderName;
        [MarshalAs(UnmanagedType.LPWStr)] public string ProviderVersion;
        public IntPtr SyncRootIdentity;
        public uint SyncRootIdentityLength;
        public IntPtr FileIdentity;
        public uint FileIdentityLength;
        public Guid ProviderId;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct CF_SYNC_POLICIES
    {
        public uint StructSize;
        public ushort HydrationPrimary, HydrationModifier, PopulationPrimary, PopulationModifier;
        public int InSync, HardLink, PlaceholderManagement;
    }

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    static extern int CfRegisterSyncRoot(string path, ref CF_SYNC_REGISTRATION registration, ref CF_SYNC_POLICIES policies, int flags);

    [DllImport("cldapi.dll")]
    static extern int CfConvertToPlaceholder(SafeFileHandle file, IntPtr identity, uint identityLength, int flags, IntPtr usn, IntPtr overlapped);

    [DllImport("cldapi.dll")]
    static extern int CfSetInSyncState(SafeFileHandle file, int state, int flags, IntPtr usn);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    static string _log = "";
    static void Log(string s) { try { File.AppendAllText(_log, s + "\r\n"); } catch (IOException) { } }

    [DllImport("kernel32.dll")] static extern IntPtr CreateThread(IntPtr security, UIntPtr stack, IntPtr start, IntPtr parameter, uint flags, out uint id);
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);

    /// <summary>A native access violation, which Windows records as "Application Error" 1000.</summary>
    static void Crash()
    {
        SetErrorMode(0); // Node starts its children with error reporting off
        CreateThread(IntPtr.Zero, UIntPtr.Zero, new IntPtr(0x1000), IntPtr.Zero, 0, out _);
        Thread.Sleep(20000);
    }

    static int Main(string[] args)
    {
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, "fake-onedrive-stop");
        if (args.Length > 0 && args[0] == "/shutdown") { stop.Set(); Thread.Sleep(200); return 0; }
        if (args.Length > 0 && args[0] == "/crash") Crash();
        var root = Environment.GetEnvironmentVariable("FAKE_ONEDRIVE") ?? File.ReadAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "root.txt")).Trim();
        _log = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "fake.log");
        stop.Reset();

        var identity = Marshal.StringToHGlobalUni("fake");
        var reg = new CF_SYNC_REGISTRATION { ProviderName = "FakeOneDrive", ProviderVersion = "1.0", SyncRootIdentity = identity, SyncRootIdentityLength = 8, ProviderId = new Guid("6f1f6f0e-55a5-4c0c-9d0b-2f6d5f0a1b11") };
        reg.StructSize = (uint)Marshal.SizeOf(reg);
        var pol = new CF_SYNC_POLICIES { HydrationPrimary = 2, PopulationPrimary = 3 };
        pol.StructSize = (uint)Marshal.SizeOf(pol);
        Log($"register 0x{CfRegisterSyncRoot(root, ref reg, ref pol, 1 /* UPDATE */):X8}");

        var holdFile = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "hold.txt");
        while (!stop.WaitOne(500))
        {
            var hold = File.Exists(holdFile) ? File.ReadAllText(holdFile).Trim() : "";
            foreach (var path in Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    if (hold.Length > 0 && path.EndsWith(hold, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Path.GetFileName(path).Contains("卡住") || DateTime.UtcNow - File.GetCreationTimeUtc(path) < TimeSpan.FromSeconds(1.5)) continue;
                    using var h = CreateFileW(@"\\?\" + path, 0x40000000 | 0x80, 7, IntPtr.Zero, 3, 0x02000000 | 0x00200000, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    var hr = CfConvertToPlaceholder(h, identity, 8, 1 /* MARK_IN_SYNC */, IntPtr.Zero, IntPtr.Zero);
                    if (hr == unchecked((int)0x8007017C)) hr = 0; // already a placeholder
                    if (hr != 0) Log($"convert 0x{hr:X8} {path}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return 0;
    }
}
