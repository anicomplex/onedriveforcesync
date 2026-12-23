using System;
using System.Collections.Generic;

namespace OneDriveForceSync.Core;

/// <summary>
/// File count per folder. Windows reports the deletion of a whole folder as one event, so without this
/// index "folder with 5,000 photos deleted" would look like a single deleted item.
/// </summary>
public sealed class TreeIndex
{
    sealed class Node
    {
        public Dictionary<string, Node>? Children;
        public int Files;
        public int Total() { var n = Files; if (Children != null) foreach (var c in Children.Values) n += c.Total(); return n; }
    }

    readonly string _root;
    Node _top = new();

    public TreeIndex(string root) => _root = root.TrimEnd('\\', '/');

    public int TotalFiles => _top.Total();

    string[]? Parts(string path)
    {
        if (path.Length <= _root.Length || !path.StartsWith(_root, StringComparison.OrdinalIgnoreCase)) return null;
        if (path[_root.Length] is not ('\\' or '/')) return null;
        return path.Substring(_root.Length + 1).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
    }

    Node? Find(string[] parts, int count, bool create)
    {
        var n = _top;
        for (var i = 0; i < count; i++)
        {
            if (n.Children == null)
            {
                if (!create) return null;
                n.Children = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
            }
            if (!n.Children.TryGetValue(parts[i], out var next))
            {
                if (!create) return null;
                n.Children[parts[i]] = next = new Node();
            }
            n = next;
        }
        return n;
    }

    public void AddDirectory(string path) { if (Parts(path) is { } p) Find(p, p.Length, true); }

    public void AddFile(string path) { if (Parts(path) is { Length: > 0 } p) Find(p, p.Length - 1, true)!.Files++; }

    public bool IsDirectory(string path) => Parts(path) is { } p && Find(p, p.Length, false) != null;

    /// <summary>Removes a file or a whole folder; returns whether it was a folder and how many files went with it.</summary>
    public (bool isDirectory, int files) Remove(string path)
    {
        if (Parts(path) is not { Length: > 0 } p) return (false, 0);
        var parent = Find(p, p.Length - 1, false);
        if (parent == null) return (false, 0); // already gone with its folder
        var name = p[p.Length - 1];
        if (parent.Children != null && parent.Children.TryGetValue(name, out var dir))
        {
            parent.Children.Remove(name);
            return (true, dir.Total());
        }
        if (parent.Files > 0) parent.Files--;
        return (false, 1);
    }

    public bool Rename(string from, string to)
    {
        if (Parts(from) is not { Length: > 0 } a || Parts(to) is not { Length: > 0 } b) return false;
        var parent = Find(a, a.Length - 1, false);
        if (parent?.Children == null || !parent.Children.TryGetValue(a[a.Length - 1], out var node)) return false;
        parent.Children.Remove(a[a.Length - 1]);
        var target = Find(b, b.Length - 1, true)!;
        (target.Children ??= new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase))[b[b.Length - 1]] = node;
        return true;
    }

    /// <summary>Counts a folder tree. Links are not followed.</summary>
    public static TreeIndex Build(string root, IFileSystemSource source, Func<bool> cancelled) 
    {
        var index = new TreeIndex(root);
        index.Load(root, source, cancelled);
        return index;
    }

    public int Load(string start, IFileSystemSource source, Func<bool> cancelled)
    {
        var added = 0;
        var stack = new Stack<string>();
        stack.Push(start.TrimEnd('\\', '/'));
        while (stack.Count > 0 && !cancelled())
        {
            var dir = stack.Pop();
            var node = dir.Length <= _root.Length ? _top : Parts(dir) is { } p ? Find(p, p.Length, true)! : null;
            if (node == null) continue;
            IEnumerable<FsEntry> entries;
            try { entries = source.List(dir); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                if (FileAttr.IsLinkTag(e.ReparseTag)) continue;
                if (e.IsDirectory) stack.Push(dir + "\\" + e.Name);
                else { node.Files++; added++; }
            }
        }
        return added;
    }
}
