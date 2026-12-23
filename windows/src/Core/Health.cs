using System;
using System.Collections.Generic;
using System.Linq;

namespace OneDriveForceSync.Core;

public sealed class HealthFix
{
    public string Action { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Danger { get; set; }
    public Dictionary<string, object?>? Args { get; set; }
}

public sealed class HealthCheck
{
    public string Id { get; set; } = "";
    public string Category { get; set; } = "";
    public string Status { get; set; } = "ok";   // ok | info | warn | error
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public List<HealthFix> Fixes { get; } = new();

    public HealthCheck Fix(string action, string label, bool danger = false, Dictionary<string, object?>? args = null)
    {
        Fixes.Add(new HealthFix { Action = action, Label = label, Danger = danger, Args = args });
        return this;
    }
}

public static class HealthScore
{
    /// <summary>100 = nothing found. Errors weigh more; the score never drops below 5 so the gauge stays readable.</summary>
    public static int Compute(IEnumerable<HealthCheck> checks)
    {
        double penalty = 0;
        foreach (var c in checks)
        {
            penalty += c.Status switch { "error" => 22, "warn" => 8, "info" => 0, _ => 0 };
        }
        return (int)Math.Max(5, Math.Round(100 - penalty));
    }

    public static string Grade(int score) => score switch
    {
        >= 90 => "极佳",
        >= 75 => "良好",
        >= 50 => "需要关注",
        _ => "需要修复",
    };
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return u == 0 ? $"{bytes} B" : $"{v:0.#} {units[u]}";
    }

    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrEmpty(email)) return "";
        var at = email!.IndexOf('@');
        if (at <= 1) return email;
        return email.Substring(0, 1) + new string('•', Math.Min(6, at - 1)) + email.Substring(at);
    }
}
