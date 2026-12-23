using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

/// <summary>Self-contained HTML diagnostic report (no scripts, no external resources).</summary>
internal static class ReportBuilder
{
    static string H(string? s) => WebUtility.HtmlEncode(s ?? "");

    public static string Build(ClientStatus status, List<HealthCheck>? checks, int? score, NetworkReport? net, ScanResult? scan, List<LockInfo>? locks, bool mask)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><title>OneDrive 诊断报告</title><style>")
          .Append("body{font-family:'Segoe UI','Microsoft YaHei UI',sans-serif;background:#0b0f24;color:#e6e9ff;margin:0;padding:40px}")
          .Append("main{max-width:1000px;margin:auto}h1{font-size:28px;margin:0 0 4px}h2{margin-top:36px;font-size:18px;color:#9fb0ff;border-bottom:1px solid #263066;padding-bottom:8px}")
          .Append(".muted{color:#8d96c8}.score{font-size:56px;font-weight:700;background:linear-gradient(90deg,#22e4ff,#9b6cff,#ff4fd8);-webkit-background-clip:text;color:transparent}")
          .Append("table{width:100%;border-collapse:collapse;font-size:13px}td,th{padding:8px 10px;border-bottom:1px solid #1d2450;text-align:left;vertical-align:top}th{color:#8d96c8;font-weight:600}")
          .Append(".tag{display:inline-block;padding:2px 8px;border-radius:999px;font-size:12px;font-weight:600}.ok{background:#0f3d2e;color:#4ade80}.info{background:#16245a;color:#93c5fd}.warn{background:#4a3410;color:#fbbf24}.error{background:#4c1424;color:#fb7185}")
          .Append("code{font-family:Consolas,monospace;font-size:12px;color:#c7d2fe;word-break:break-all}</style></head><body><main>");
        sb.Append("<h1>OneDrive 诊断报告</h1><div class=\"muted\">生成时间 ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"))
          .Append(" · ").Append(H(Environment.MachineName)).Append(" · ").Append(H(SystemInfo.WindowsName())).Append("</div>");
        if (score.HasValue) sb.Append("<p><span class=\"score\">").Append(score.Value).Append("</span> <span class=\"muted\">/ 100 · ").Append(HealthScore.Grade(score.Value)).Append("</span></p>");

        sb.Append("<h2>客户端</h2><table>");
        Row(sb, "安装位置", status.ExePath ?? "未找到");
        Row(sb, "版本", status.Version ?? "未知");
        Row(sb, "运行状态", status.Running ? $"运行中（{status.Pids.Count} 个进程，{status.MemoryMB:0} MB）" : "未运行");
        Row(sb, "开机自启", status.Autostart ? "是" : "否");
        Row(sb, "组策略禁用", status.PolicyBlocked ? "是" : "否");
        sb.Append("</table>");

        sb.Append("<h2>账户</h2><table><tr><th>类型</th><th>账户</th><th>同步文件夹</th></tr>");
        foreach (var a in status.Accounts)
        {
            sb.Append("<tr><td>").Append(a.Type == "business" ? "工作/学校" : "个人").Append("</td><td>")
              .Append(H(mask ? Format.MaskEmail(a.Email) : a.Email)).Append("</td><td><code>").Append(H(a.Folder)).Append("</code>")
              .Append(a.FolderExists ? "" : " <span class=\"tag error\">不存在</span>").Append("</td></tr>");
        }
        sb.Append("</table>");

        if (checks != null)
        {
            sb.Append("<h2>检查结果</h2><table><tr><th>状态</th><th>项目</th><th>详情</th></tr>");
            foreach (var c in checks.OrderBy(c => c.Status switch { "error" => 0, "warn" => 1, "info" => 2, _ => 3 }))
            {
                sb.Append("<tr><td><span class=\"tag ").Append(c.Status).Append("\">")
                  .Append(c.Status switch { "error" => "问题", "warn" => "注意", "info" => "信息", _ => "正常" })
                  .Append("</span></td><td>").Append(H(c.Title)).Append("</td><td>").Append(H(mask ? MaskText(c.Detail, status) : c.Detail)).Append("</td></tr>");
            }
            sb.Append("</table>");
        }

        if (net != null)
        {
            sb.Append("<h2>网络</h2><table><tr><th>服务</th><th>主机</th><th>结果</th><th>耗时</th></tr>");
            foreach (var e in net.Endpoints)
            {
                sb.Append("<tr><td>").Append(H(e.Label)).Append("</td><td><code>").Append(H(e.Host)).Append("</code></td><td>")
                  .Append(e.Ok ? $"<span class=\"tag ok\">可达 {e.HttpStatus}</span>" : $"<span class=\"tag error\">{H(e.Error)}</span>")
                  .Append("</td><td>").Append(e.TotalMs.ToString("0")).Append(" ms</td></tr>");
            }
            sb.Append("</table><p class=\"muted\">计费状态：").Append(H(net.CostDetail ?? "未知"))
              .Append(" · 代理：").Append(H(net.Proxy ?? net.ProxyScript ?? "无"))
              .Append(net.ClockSkewSeconds.HasValue ? $" · 时间偏差：{net.ClockSkewSeconds:0} 秒" : "").Append("</p>");
        }

        if (scan != null)
        {
            sb.Append("<h2>文件扫描</h2><p class=\"muted\">").Append($"{scan.Files:N0} 个文件 · {scan.Folders:N0} 个文件夹 · 总计 {Format.Bytes(scan.TotalBytes)}，本机占用 {Format.Bytes(scan.LocalBytes)} · 用时 {scan.ElapsedMs / 1000:0.0} 秒")
              .Append(scan.Truncated ? " · " + H(scan.TruncatedReason) : "").Append("</p>");
            var labels = new Dictionary<string, string> { ["name"] = "文件名不合规", ["cloudPath"] = "路径超长", ["localPath"] = "本地长路径", ["link"] = "链接/联接", ["size"] = "超大文件" };
            foreach (var group in scan.Issues.GroupBy(i => i.Kind))
            {
                sb.Append("<h3>").Append(H(labels.TryGetValue(group.Key, out var l) ? l : group.Key)).Append("（").Append(scan.IssueCounts.TryGetValue(group.Key, out var n) ? n : group.Count()).Append("）</h3><table>");
                foreach (var i in group.Take(200)) sb.Append("<tr><td><code>").Append(H(i.Path)).Append("</code></td><td>").Append(H(i.Detail)).Append("</td></tr>");
                sb.Append("</table>");
            }
            if (scan.Conflicts.Count > 0)
            {
                sb.Append("<h3>冲突副本（").Append(scan.Conflicts.Count).Append("）</h3><table>");
                foreach (var c in scan.Conflicts.Take(200)) sb.Append("<tr><td><code>").Append(H(c.Copy)).Append("</code></td><td>原文件 <code>").Append(H(Path.GetFileName(c.Original))).Append("</code></td></tr>");
                sb.Append("</table>");
            }
        }
        if (locks != null && locks.Count > 0)
        {
            sb.Append("<h2>被占用的文件</h2><table>");
            foreach (var l in locks) sb.Append("<tr><td><code>").Append(H(l.Path)).Append("</code></td><td>").Append(H(string.Join("、", l.Apps))).Append("</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("<p class=\"muted\" style=\"margin-top:40px\">由 OneDrive 强制同步工具生成。本工具为独立的第三方辅助工具，非 Microsoft 官方产品。</p></main></body></html>");
        return sb.ToString();
    }

    static string MaskText(string text, ClientStatus status)
    {
        foreach (var a in status.Accounts)
            if (!string.IsNullOrEmpty(a.Email)) text = text.Replace(a.Email, Format.MaskEmail(a.Email));
        return text;
    }

    static void Row(StringBuilder sb, string k, string v) => sb.Append("<tr><th style=\"width:160px\">").Append(H(k)).Append("</th><td>").Append(H(v)).Append("</td></tr>");

    public static string Save(string html)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dir = Directory.Exists(desktop) ? desktop : AppPaths.Sub("Reports");
        var path = Path.Combine(dir, $"OneDrive诊断报告-{DateTime.Now:yyyyMMdd-HHmmss}.html");
        File.WriteAllText(path, html, new UTF8Encoding(false));
        return path;
    }
}
