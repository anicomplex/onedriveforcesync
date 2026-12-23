using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualBasic.FileIO;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

internal sealed class ActionResult
{
    public string Path { get; set; } = "";
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string? NewPath { get; set; }
}

internal static class FileActions
{
    const uint MOVEFILE_WRITE_THROUGH = 0x8;

    static void Ensure(bool ok, string what)
    {
        if (!ok) throw new IOException(what + "：" + new Win32Exception(Marshal.GetLastWin32Error()).Message);
    }

    /// <summary>Renames in place (same folder). Uses \\?\ paths so names ending in "." or " " can be fixed.</summary>
    public static ActionResult Rename(string path, string newName)
    {
        var r = new ActionResult { Path = path };
        try
        {
            if (string.IsNullOrWhiteSpace(newName) || newName.IndexOfAny(new[] { '\\', '/' }) >= 0) throw new ArgumentException("新名称无效");
            var problem = NameRules.Check(newName);
            if (problem != NameProblem.None) throw new ArgumentException("新名称仍不符合 OneDrive 规则：" + NameRules.Describe(problem));
            var parent = Path.GetDirectoryName(path.TrimEnd('\\')) ?? throw new ArgumentException("路径无效");
            var target = parent + "\\" + newName;
            if (WinFileSystem.Stat(target) != null && !string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) throw new IOException("同名项目已存在：" + newName);
            if (WinFileSystem.Stat(path) == null) throw new FileNotFoundException("项目已不存在（可能已被移动或重命名）");
            Ensure(Native.MoveFileExW(Native.Long(path), Native.Long(target), MOVEFILE_WRITE_THROUGH), "重命名失败");
            var tagged = ReleaseCloudTags(target);
            if (tagged > 0) ActivityLog.Warn($"移出后有 {tagged:N0} 个文件仍带 OneDrive 标记", "内容完整，可以正常打开；少数开发工具可能把它们当成链接。" + target);
            r.Ok = true;
            r.NewPath = target;
            r.Message = "已重命名为 " + newName;
        }
        catch (Exception ex) { r.Message = ex.Message; }
        return r;
    }

    /// <summary>Moves to the Windows Recycle Bin (recoverable). Cloud copies also go to the OneDrive online recycle bin.</summary>
    public static ActionResult Recycle(string path)
    {
        ActionResult? result = null;
        var t = new System.Threading.Thread(() => result = RecycleCore(path));
        t.SetApartmentState(System.Threading.ApartmentState.STA);
        t.Start();
        t.Join();
        return result!;
    }

    static ActionResult RecycleCore(string path)
    {
        var r = new ActionResult { Path = path };
        try
        {
            if (Directory.Exists(path)) FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
            else if (File.Exists(path)) FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
            else throw new FileNotFoundException("项目已不存在");
            r.Ok = true;
            r.Message = "已移到回收站";
        }
        catch (Exception ex) { r.Message = ex.Message; }
        return r;
    }

    /// <summary>
    /// Moves an item out of the sync folder through Windows' own file operation (progress window, other drives, recycle-safe on cancel).
    /// OneDrive then deletes the online copy, which stays in its online recycle bin for a while.
    /// </summary>
    public static ActionResult MoveOut(string path, string targetFolder, IEnumerable<string> syncRoots)
    {
        var r = new ActionResult { Path = path };
        try
        {
            path = path.TrimEnd('\\');
            var isDir = Directory.Exists(path);
            if (!isDir && !File.Exists(path)) throw new FileNotFoundException("项目已不存在");
            targetFolder = Path.GetFullPath(targetFolder).TrimEnd('\\');
            foreach (var root in syncRoots.Select(x => x.TrimEnd('\\')))
            {
                if (string.Equals(path, root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("不能移动整个同步文件夹");
                if ((targetFolder + "\\").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("目标位置也在 OneDrive 里，请选一个同步范围以外的文件夹");
            }
            Directory.CreateDirectory(targetFolder);
            var name = Path.GetFileName(path);
            var target = Path.Combine(targetFolder, name);
            for (var n = 2; File.Exists(target) || Directory.Exists(target); n++)
                target = Path.Combine(targetFolder, isDir ? $"{name} ({n})" : $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
            var expected = CountFiles(path);
            Exception? failure = null;
            var t = new System.Threading.Thread(() =>
            {
                try
                {
                    if (isDir) FileSystem.MoveDirectory(path, target, UIOption.AllDialogs, UICancelOption.ThrowException);
                    else FileSystem.MoveFile(path, target, UIOption.AllDialogs, UICancelOption.ThrowException);
                }
                catch (Exception ex) { failure = ex; }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.Start();
            t.Join();
            if (failure is OperationCanceledException) throw new IOException(Directory.Exists(target) ? "移动被取消，已移动的部分在 " + target : "移动已取消");
            if (failure != null) throw failure;
            // Never report success on the return value alone: count what arrived, giving Windows a moment to finish.
            var problem = JunkFinder.MoveProblem(expected, CountFiles(target), CountFiles(path));
            for (var wait = 0; problem != null && wait < 20; wait++)
            {
                System.Threading.Thread.Sleep(500);
                problem = JunkFinder.MoveProblem(expected, CountFiles(target), CountFiles(path));
            }
            if (problem != null) throw new IOException(problem + "。目标位置：" + target);
            r.Ok = true;
            r.NewPath = target;
            r.Message = "已移到 " + target;
        }
        catch (Exception ex) { r.Message = ex.Message; }
        return r;
    }

    /// <summary>Files in a folder and below, or 1 for a file. Null when it does not exist.</summary>
    static long? CountFiles(string path)
    {
        if (WinFileSystem.Stat(path) is not { } top) return null;
        if (!top.IsDirectory) return 1;
        var fs = new WinFileSystem();
        long n = 0;
        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<FsEntry> entries;
            try { entries = fs.List(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // still being moved, or not ours to read
            foreach (var e in entries)
                if (e.IsDirectory && !FileAttr.IsLinkTag(e.ReparseTag)) stack.Push(dir + "\\" + e.Name);
                else n++;
        }
        return n;
    }

    /// <summary>
    /// Windows sometimes leaves the cloud tag on files that were moved out of the sync folder, and tools like Node then take them
    /// for links. Makes them ordinary files. Returns how many still carry the tag.
    /// </summary>
    static int ReleaseCloudTags(string path)
    {
        var left = 0;
        void Release(string item, uint tag)
        {
            if (!FileAttr.IsCloudTag(tag)) return;
            try
            {
                // WRITE_DAC and not write access: git keeps its objects read-only.
                using var h = Native.CreateFileW(Native.Long(item), Native.FILE_READ_ATTRIBUTES | 0x40000, Native.FILE_SHARE_ALL, IntPtr.Zero,
                    Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
                if (h.IsInvalid || Native.CfRevertPlaceholder(h, 0, IntPtr.Zero) != 0) left++;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { left++; }
        }
        if (WinFileSystem.Stat(path) is not { } top) return 0;
        Release(path, top.ReparseTag);
        if (!top.IsDirectory) return left;
        var fs = new WinFileSystem();
        var stack = new Stack<string>();
        stack.Push(path);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<FsEntry> entries;
            try { entries = fs.List(dir); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                var item = dir + "\\" + e.Name;
                Release(item, e.ReparseTag);
                if (e.IsDirectory && !FileAttr.IsLinkTag(e.ReparseTag)) stack.Push(item);
            }
        }
        return left;
    }

    public static void Reveal(string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true })?.Dispose();
        else
        {
            var parent = Path.GetDirectoryName(path);
            if (parent != null && Directory.Exists(parent)) Process.Start(new ProcessStartInfo("explorer.exe", "\"" + parent + "\"") { UseShellExecute = true })?.Dispose();
            else throw new FileNotFoundException("位置已不存在：" + path);
        }
    }

    public static void Open(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }

    public static string? ReadLinkTarget(string path)
    {
        using var h = Native.CreateFileW(Native.Long(path), 0, Native.FILE_SHARE_ALL, IntPtr.Zero, Native.OPEN_EXISTING,
            Native.FILE_FLAG_BACKUP_SEMANTICS | Native.FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var buffer = new byte[16 * 1024];
        if (!Native.DeviceIoControl(h, Native.FSCTL_GET_REPARSE_POINT, IntPtr.Zero, 0, buffer, buffer.Length, out _, IntPtr.Zero)) return null;
        var tag = BitConverter.ToUInt32(buffer, 0);
        // REPARSE_DATA_BUFFER: tag(4) len(2) reserved(2) subOff(2) subLen(2) printOff(2) printLen(2) [flags(4) for symlink] pathBuffer
        int subOff = BitConverter.ToUInt16(buffer, 8), subLen = BitConverter.ToUInt16(buffer, 10);
        int printOff = BitConverter.ToUInt16(buffer, 12), printLen = BitConverter.ToUInt16(buffer, 14);
        var pathStart = tag == FileAttr.TagSymlink ? 20 : tag == FileAttr.TagMountPoint ? 16 : -1;
        if (pathStart < 0) return null;
        var target = printLen > 0
            ? Encoding.Unicode.GetString(buffer, pathStart + printOff, printLen)
            : Encoding.Unicode.GetString(buffer, pathStart + subOff, subLen);
        if (target.StartsWith(@"\??\", StringComparison.Ordinal)) target = target.Substring(4);
        return target;
    }

    /// <summary>
    /// Removes symbolic links / junctions from the sync folder. Only the link is removed — the target's content is untouched.
    /// A manifest and a restore script are written first.
    /// </summary>
    public static (List<ActionResult> results, string backupDir) RemoveLinks(IEnumerable<string> paths)
    {
        var results = new List<ActionResult>();
        var backup = Path.Combine(AppPaths.Sub("Backups"), "links-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(backup);
        var manifest = new List<Dictionary<string, object?>>();
        var restore = new StringBuilder("@echo off\r\nchcp 65001 >nul\r\nrem 运行本脚本可重新创建被移除的链接\r\n");
        var verified = new List<(string path, FsEntry entry, string? target)>();
        foreach (var path in paths)
        {
            var e = WinFileSystem.Stat(path);
            if (e == null || (e.Attributes & FileAttr.ReparsePoint) == 0 || !FileAttr.IsLinkTag(e.ReparseTag))
            {
                results.Add(new ActionResult { Path = path, Message = "已不是链接或已不存在，已跳过" });
                continue;
            }
            var target = ReadLinkTarget(path);
            var type = e.ReparseTag == FileAttr.TagMountPoint ? "junction" : e.IsDirectory ? "symlinkd" : "symlink";
            manifest.Add(new Dictionary<string, object?> { ["path"] = path, ["type"] = type, ["target"] = target });
            if (target != null)
            {
                var flag = type == "junction" ? "/J " : type == "symlinkd" ? "/D " : "";
                restore.Append($"mklink {flag}\"{path}\" \"{target}\"\r\n");
            }
            verified.Add((path, e, target));
        }
        File.WriteAllText(Path.Combine(backup, "manifest.json"), Json.Serialize(manifest), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(backup, "restore-links.cmd"), restore.ToString(), new UTF8Encoding(false));
        foreach (var (path, e, target) in verified)
        {
            var r = new ActionResult { Path = path };
            try
            {
                Ensure(e.IsDirectory ? Native.RemoveDirectoryW(Native.Long(path)) : Native.DeleteFileW(Native.Long(path)), "移除链接失败");
                r.Ok = true;
                r.Message = "已移除链接，目标未改动" + (target != null ? "：" + target : "");
            }
            catch (Exception ex) { r.Message = ex.Message; }
            results.Add(r);
        }
        return (results, backup);
    }

    /// <summary>keep = original | copy | both</summary>
    public static ActionResult ResolveConflict(string original, string copy, string keep)
    {
        var r = new ActionResult { Path = copy };
        try
        {
            if (!File.Exists(copy)) throw new FileNotFoundException("冲突副本已不存在");
            switch (keep)
            {
                case "original":
                {
                    var x = Recycle(copy);
                    if (!x.Ok) throw new IOException(x.Message);
                    r.Message = "保留原文件，副本已移到回收站";
                    break;
                }
                case "copy":
                {
                    if (File.Exists(original))
                    {
                        var x = Recycle(original);
                        if (!x.Ok) throw new IOException("原文件无法移到回收站：" + x.Message);
                    }
                    Ensure(Native.MoveFileExW(Native.Long(copy), Native.Long(original), MOVEFILE_WRITE_THROUGH), "副本改名失败");
                    r.NewPath = original;
                    r.Message = "已用副本替换原文件，旧版本在回收站中";
                    break;
                }
                case "both":
                {
                    var dir = Path.GetDirectoryName(copy)!;
                    var ext = Path.GetExtension(original);
                    var stem = Path.GetFileNameWithoutExtension(original);
                    var name = NameRules.Suggest($"{stem}（另一版本 {File.GetLastWriteTime(copy):yyyy-MM-dd HHmm}）{ext}", n => File.Exists(Path.Combine(dir, n)));
                    var target = Path.Combine(dir, name);
                    Ensure(Native.MoveFileExW(Native.Long(copy), Native.Long(target), MOVEFILE_WRITE_THROUGH), "改名失败");
                    r.NewPath = target;
                    r.Message = "两者都保留，副本已改名为 " + name;
                    break;
                }
                default: throw new ArgumentException("未知选项");
            }
            r.Ok = true;
        }
        catch (Exception ex) { r.Message = ex.Message; }
        return r;
    }

    /// <summary>Sets the Files On-Demand pin state. pinned = keep on device (downloads), unpinned = free up space.</summary>
    public static ActionResult SetPin(string path, bool keepOnDevice, bool recurse)
    {
        var r = new ActionResult { Path = path };
        try
        {
            var e = WinFileSystem.Stat(path) ?? throw new FileNotFoundException("项目已不存在");
            using var h = Native.CreateFileW(Native.Long(path), Native.FILE_READ_ATTRIBUTES, Native.FILE_SHARE_ALL, IntPtr.Zero,
                Native.OPEN_EXISTING, Native.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
            if (h.IsInvalid) throw new IOException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            var hr = Native.CfSetPinState(h, keepOnDevice ? Native.CF_PIN_STATE_PINNED : Native.CF_PIN_STATE_UNPINNED,
                recurse && e.IsDirectory ? Native.CF_SET_PIN_FLAG_RECURSE : Native.CF_SET_PIN_FLAG_NONE, IntPtr.Zero);
            if (hr != 0 && !FileAttr.IsCloudTag(e.ReparseTag))
                throw new IOException("该项目不受 OneDrive“按需文件”管理（不在 OneDrive 文件夹中，或未开启按需文件）。");
            if (hr != 0)
            {
                // Fallback: the same attribute change that "attrib +U -P" / "attrib +P -U" performs.
                const uint settable = FileAttr.ReadOnly | FileAttr.Hidden | FileAttr.System | FileAttr.Archive | FileAttr.Temporary
                                      | FileAttr.NotContentIndexed | FileAttr.Offline;
                var attrs = (e.Attributes & settable) | (keepOnDevice ? FileAttr.Pinned : FileAttr.Unpinned);
                if (!Native.SetFileAttributesW(Native.Long(path), attrs))
                    throw new IOException($"OneDrive 未接受此操作（0x{hr:X8}）。请确认该项目位于 OneDrive 中且已开启“按需文件”。");
            }
            r.Ok = true;
            r.Message = keepOnDevice ? "已设为“始终保留在此设备上”，OneDrive 将在后台下载" : "已设为“释放空间”，OneDrive 将只保留云端副本";
        }
        catch (Exception ex) { r.Message = ex.Message; }
        return r;
    }
}
