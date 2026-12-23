using System;
using System.Text.RegularExpressions;

namespace OneDriveForceSync.Core;

/// <summary>
/// Recognises the copies OneDrive keeps when a file changed in two places, e.g.
/// "预算-DESKTOP-AB12CDE.xlsx" or "预算-MYPC-2.xlsx" next to "预算.xlsx".
/// </summary>
public static class ConflictRules
{
    // Default Windows device names (DESKTOP-XXXXXXX / LAPTOP-XXXXXXX) are recognised for any machine.
    static readonly Regex DefaultDevice = new(@"^(?<stem>.+?)-(?<device>(?:DESKTOP|LAPTOP)-[A-Z0-9]{5,8})(?:-(?<n>\d{1,3}))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Returns the original file name this item is a conflict copy of, or null.</summary>
    public static string? OriginalNameFor(string name, string machineName)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var ext = System.IO.Path.GetExtension(name);
        var stem = name.Substring(0, name.Length - ext.Length);
        if (stem.Length == 0) return null;
        if (!string.IsNullOrEmpty(machineName))
        {
            var own = new Regex("^(?<stem>.+?)-" + Regex.Escape(machineName) + @"(?:-(?<n>\d{1,3}))?$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            var m = own.Match(stem);
            if (m.Success) return m.Groups["stem"].Value + ext;
        }
        var d = DefaultDevice.Match(stem);
        return d.Success ? d.Groups["stem"].Value + ext : null;
    }

    public static string? DeviceOf(string name, string machineName)
    {
        var original = OriginalNameFor(name, machineName);
        if (original == null) return null;
        var ext = System.IO.Path.GetExtension(name);
        var stem = name.Substring(0, name.Length - ext.Length);
        var origStem = original.Substring(0, original.Length - ext.Length);
        return stem.Length > origStem.Length + 1 ? stem.Substring(origStem.Length + 1) : null;
    }
}
