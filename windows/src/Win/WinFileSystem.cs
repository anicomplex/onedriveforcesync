using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

/// <summary>FindFirstFileEx-based listing: exposes reparse tags and never hydrates cloud placeholders.</summary>
internal sealed class WinFileSystem : IFileSystemSource
{
    const int FindExInfoBasic = 1, FindExSearchNameMatch = 0, FIND_FIRST_EX_LARGE_FETCH = 2;

    public IEnumerable<FsEntry> List(string directory)
    {
        var pattern = Native.Long(directory.TrimEnd('\\')) + "\\*";
        var handle = Native.FindFirstFileExW(pattern, FindExInfoBasic, out var data, FindExSearchNameMatch, IntPtr.Zero, FIND_FIRST_EX_LARGE_FETCH);
        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (err == Native.ERROR_ACCESS_DENIED) throw new UnauthorizedAccessException(directory);
            if (err == Native.ERROR_PATH_NOT_FOUND || err == Native.ERROR_FILE_NOT_FOUND) throw new DirectoryNotFoundException(directory);
            throw new IOException(new Win32Exception(err).Message + ": " + directory);
        }
        var list = new List<FsEntry>();
        using (handle)
        {
            do
            {
                if (data.cFileName == "." || data.cFileName == "..") continue;
                var isReparse = (data.dwFileAttributes & FileAttr.ReparsePoint) != 0;
                list.Add(new FsEntry
                {
                    Name = data.cFileName,
                    IsDirectory = (data.dwFileAttributes & FileAttr.Directory) != 0,
                    Attributes = data.dwFileAttributes,
                    Size = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow,
                    LastWriteUtc = ToDate(data.ftLastWriteTime),
                    LastAccessUtc = ToDate(data.ftLastAccessTime),
                    ReparseTag = isReparse ? data.dwReserved0 : 0,
                });
            } while (Native.FindNextFileW(handle, out data));
        }
        return list;
    }

    static DateTime ToDate(System.Runtime.InteropServices.ComTypes.FILETIME ft)
    {
        var ticks = ((long)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
        try { return ticks <= 0 ? DateTime.MinValue : DateTime.FromFileTimeUtc(ticks); }
        catch (ArgumentOutOfRangeException) { return DateTime.MinValue; }
    }

    /// <summary>Reads one item's metadata (no content access).</summary>
    public static FsEntry? Stat(string path)
    {
        var handle = Native.FindFirstFileExW(Native.Long(path.TrimEnd('\\')), FindExInfoBasic, out var data, FindExSearchNameMatch, IntPtr.Zero, 0);
        if (handle.IsInvalid) { handle.Dispose(); return null; }
        using (handle)
        {
            var isReparse = (data.dwFileAttributes & FileAttr.ReparsePoint) != 0;
            return new FsEntry
            {
                Name = data.cFileName,
                IsDirectory = (data.dwFileAttributes & FileAttr.Directory) != 0,
                Attributes = data.dwFileAttributes,
                Size = ((long)data.nFileSizeHigh << 32) | data.nFileSizeLow,
                LastWriteUtc = ToDate(data.ftLastWriteTime),
                LastAccessUtc = ToDate(data.ftLastAccessTime),
                ReparseTag = isReparse ? data.dwReserved0 : 0,
            };
        }
    }
}
