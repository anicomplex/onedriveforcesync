using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OneDriveForceSync.Core;

namespace OneDriveForceSync.Win;

internal static class HealthService
{
    static Dictionary<string, object?> A(params (string k, object? v)[] items) => items.ToDictionary(x => x.k, x => x.v);

    /// <summary>Fast checks (a second or two) – client, accounts, policy, disk, power, shell integration.</summary>
    public static List<HealthCheck> ClientChecks(ClientStatus s)
    {
        var list = new List<HealthCheck>();

        var install = new HealthCheck { Id = "client.installed", Category = "客户端", Title = "OneDrive 客户端" };
        if (!s.Installed)
        {
            install.Status = "error";
            install.Detail = "没有找到 OneDrive.exe。可能未安装或已被卸载。";
            install.Fix("openUrl", "下载 OneDrive", args: A(("url", "https://www.microsoft.com/microsoft-365/onedrive/download")));
        }
        else install.Detail = $"版本 {s.Version ?? "未知"} · {s.InstallScope}";
        list.Add(install);

        if (s.PolicyBlocked)
        {
            list.Add(new HealthCheck
            {
                Id = "policy.blocked", Category = "客户端", Status = "error", Title = "组策略禁止 OneDrive 同步",
                Detail = "注册表 Policies\\Microsoft\\Windows\\OneDrive 中设置了 DisableFileSyncNGSC。这通常由单位 IT 管理员配置，需要联系管理员解除。",
            });
        }

        if (s.Installed)
        {
            var run = new HealthCheck { Id = "client.running", Category = "客户端", Title = "运行状态" };
            if (!s.Running)
            {
                run.Status = "error";
                run.Detail = "OneDrive 没有运行，文件不会同步。";
                run.Fix("client.start", "启动 OneDrive");
            }
            else if (!s.Responding)
            {
                run.Status = "error";
                run.Detail = "OneDrive 进程未响应（界面卡死）。";
                run.Fix("client.restart", "强制重启", args: A(("force", true)));
            }
            else
            {
                var up = s.StartedAt.HasValue ? DateTime.Now - s.StartedAt.Value : TimeSpan.Zero;
                run.Detail = $"运行中 · 内存 {s.MemoryMB:0} MB" + (s.StartedAt.HasValue ? $" · 已运行 {Uptime(up)}" : "");
                if (s.MemoryMB > 1500)
                {
                    run.Status = "warn";
                    run.Detail += "。内存占用偏高，长时间“处理中”时重启通常可恢复。";
                    run.Fix("client.restart", "重启 OneDrive");
                }
            }
            list.Add(run);

            var auto = new HealthCheck { Id = "client.autostart", Category = "客户端", Title = "开机自动启动" };
            if (!s.Autostart)
            {
                auto.Status = "warn";
                auto.Detail = "OneDrive 不会随 Windows 启动，重启电脑后同步会停止。";
                auto.Fix("repair.autostart", "恢复自启");
            }
            else auto.Detail = "已启用";
            list.Add(auto);
        }

        var acc = new HealthCheck { Id = "accounts", Category = "账户", Title = "已登录账户" };
        if (s.Accounts.Count == 0)
        {
            acc.Status = s.Installed ? "error" : "info";
            acc.Detail = "没有找到已设置同步的账户。请在 OneDrive 中登录并选择同步文件夹。";
            if (s.Installed) acc.Fix("client.open", "打开 OneDrive 登录");
        }
        else acc.Detail = string.Join("；", s.Accounts.Select(a => (a.Type == "business" ? "工作/学校" : "个人") + (string.IsNullOrEmpty(a.Email) ? "" : " " + Format.MaskEmail(a.Email))));
        list.Add(acc);

        foreach (var a in s.Accounts.Where(a => !a.FolderExists))
        {
            list.Add(new HealthCheck
            {
                Id = "account.folderMissing." + a.Id, Category = "账户", Status = "error", Title = "同步文件夹丢失",
                Detail = $"{a.Folder} 不存在（磁盘被移除、改名或盘符变化）。OneDrive 会停止同步此账户，需要重新设置位置；重置 OneDrive 后可重新选择。",
            }.Fix("client.reset", "重置 OneDrive", danger: true));
        }

        foreach (var drive in s.Accounts.Where(a => a.FolderExists).Select(a => Path.GetPathRoot(a.Folder)).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var d = new DriveInfo(drive!);
                var free = d.AvailableFreeSpace;
                var pct = d.TotalSize > 0 ? free * 100.0 / d.TotalSize : 100;
                var c = new HealthCheck { Id = "disk." + drive, Category = "存储", Title = $"磁盘空间 {drive.TrimEnd('\\')}" };
                c.Detail = $"可用 {Format.Bytes(free)} / {Format.Bytes(d.TotalSize)}（{pct:0}%）";
                if (free < 1L << 30) { c.Status = "error"; c.Detail += "。空间严重不足，OneDrive 无法下载或处理文件。"; c.Fix("nav", "释放空间", args: A(("page", "space"))); }
                else if (free < 5L << 30 || pct < 5) { c.Status = "warn"; c.Detail += "。空间偏低。"; c.Fix("nav", "释放空间", args: A(("page", "space"))); }
                list.Add(c);
            }
            catch { }
        }

        var saver = SystemInfo.BatterySaverOn(out var onBattery, out var percent);
        var power = new HealthCheck { Id = "power", Category = "系统", Title = "节电模式" };
        if (saver)
        {
            power.Status = "warn";
            power.Detail = "Windows 节电模式已开启，OneDrive 会自动暂停同步" + (percent >= 0 ? $"（电量 {percent}%）" : "") + "。接上电源或关闭节电模式后恢复。";
            power.Fix("openUrl", "打开电源设置", args: A(("url", "ms-settings:batterysaver")));
        }
        else power.Detail = onBattery ? $"使用电池中（{percent}%），节电模式未开启" : "未开启";
        list.Add(power);

        var lp = SystemInfo.LongPathsEnabled();
        list.Add(new HealthCheck
        {
            Id = "system.longpaths", Category = "系统", Status = "info", Title = "长路径支持",
            Detail = lp ? "系统已启用长路径（LongPathsEnabled）" : "系统未启用长路径：超过 260 字符的路径在部分程序中无法打开。",
        });

        var (index, total, _) = SystemInfo.OverlayPosition();
        var overlay = new HealthCheck { Id = "shell.overlay", Category = "系统", Title = "资源管理器同步图标" };
        if (index < 0) { overlay.Status = s.Installed ? "info" : "ok"; overlay.Detail = "未发现 OneDrive 图标叠加程序注册项。"; }
        else if (index >= 15)
        {
            overlay.Status = "warn";
            overlay.Detail = $"OneDrive 的状态图标排在第 {index + 1} 位（共 {total} 个），Windows 只加载前 15 个，资源管理器中看不到同步状态图标。可卸载不用的网盘软件。";
            overlay.Fix("repair.restartExplorer", "重启资源管理器");
        }
        else overlay.Detail = $"排在第 {index + 1} 位（共 {total} 个），可正常显示";
        list.Add(overlay);

        foreach (var kf in SystemInfo.KnownFolders(s.Accounts).Where(k => k.InOneDrive))
        {
            list.Add(new HealthCheck
            {
                Id = "kfm." + kf.Key, Category = "文件夹备份", Status = kf.Exists ? "ok" : "error",
                Title = $"“{kf.Label}”备份到 OneDrive",
                Detail = kf.Exists ? kf.Path : $"“{kf.Label}”指向 {kf.Path}，但该文件夹不存在。请在 OneDrive 设置 → 同步和备份 → 管理备份 中重新设置。",
            });
        }

        int credCount = 0;
        try { credCount = Repairs.CachedCredentials().Count; } catch { }
        list.Add(new HealthCheck
        {
            Id = "credentials", Category = "账户", Status = "info", Title = "缓存登录凭据",
            Detail = credCount == 0 ? "凭据管理器中没有 OneDrive 缓存凭据" : $"凭据管理器中有 {credCount} 条 OneDrive 缓存凭据。反复要求登录或登录报错时可清除。",
        });
        return list;
    }

    public static List<HealthCheck> NetworkChecks(NetworkReport n)
    {
        var list = new List<HealthCheck>();
        var failed = n.Endpoints.Where(e => !e.Ok).ToList();
        var c = new HealthCheck { Id = "net.endpoints", Category = "网络", Title = "OneDrive 服务连通性" };
        if (failed.Count == n.Endpoints.Count)
        {
            c.Status = "error";
            c.Detail = "所有 OneDrive / Microsoft 账户服务都无法访问。请检查网络、代理或防火墙。";
            c.Fix("repair.flushDns", "刷新 DNS").Fix("nav", "查看网络详情", args: A(("page", "network")));
        }
        else if (failed.Count > 0)
        {
            c.Status = "warn";
            c.Detail = "无法访问：" + string.Join("、", failed.Select(f => f.Label));
            c.Fix("nav", "查看网络详情", args: A(("page", "network")));
        }
        else
        {
            var avg = n.Endpoints.Count > 0 ? n.Endpoints.Average(e => e.TotalMs) : 0;
            c.Detail = $"{n.Endpoints.Count} 个服务全部可达，平均响应 {avg:0} ms";
        }
        list.Add(c);

        if (n.Metered == true)
        {
            list.Add(new HealthCheck
            {
                Id = "net.metered", Category = "网络", Status = "warn", Title = "按流量计费的网络",
                Detail = $"当前网络为{n.CostDetail}。OneDrive 默认在按流量计费网络上暂停同步，可在 OneDrive 设置中允许或切换网络。",
            }.Fix("openUrl", "网络设置", args: A(("url", "ms-settings:network-status"))));
        }

        if (n.ClockSkewSeconds is double skew && Math.Abs(skew) > 300)
        {
            list.Add(new HealthCheck
            {
                Id = "net.clock", Category = "网络", Status = "error", Title = "系统时间不准确",
                Detail = $"本机时间与微软服务器相差约 {Math.Abs(skew) / 60:0} 分钟，会导致登录令牌失效、同步认证失败。",
            }.Fix("openUrl", "校准时间", args: A(("url", "ms-settings:dateandtime"))));
        }
        if (!string.IsNullOrEmpty(n.Proxy) || !string.IsNullOrEmpty(n.ProxyScript))
        {
            list.Add(new HealthCheck
            {
                Id = "net.proxy", Category = "网络", Status = "info", Title = "系统代理",
                Detail = "已配置代理：" + (n.Proxy ?? n.ProxyScript) + "。代理不稳定时，OneDrive 可能长时间“正在连接”。",
            });
        }
        return list;
    }

    public static List<HealthCheck> ScanChecks(ScanResult r, List<LockInfo>? locks)
    {
        var list = new List<HealthCheck>();
        int Count(string kind) => r.IssueCounts.TryGetValue(kind, out var n) ? n : 0;
        void Add(string id, string kind, string title, string okText, string badText, string status)
        {
            var n = Count(kind);
            var c = new HealthCheck { Id = id, Category = "文件", Title = title, Status = n > 0 ? status : "ok", Detail = n > 0 ? string.Format(badText, n) : okText };
            if (n > 0) c.Fix("nav", "查看并修复", args: A(("page", kind == "conflict" ? "conflicts" : "files"), ("filter", kind)));
            list.Add(c);
        }
        Add("files.names", "name", "文件名规则", "没有不合规的文件名", "{0} 个项目的名称不被 OneDrive 接受，无法上传", "error");
        Add("files.cloudPath", "cloudPath", "路径长度", "所有路径都在 400 字符以内", "{0} 个项目的路径超过 400 字符", "error");
        Add("files.links", "link", "符号链接 / 联接", "同步文件夹中没有链接", "发现 {0} 个符号链接或目录联接，OneDrive 无法同步，常导致“正在处理更改”卡住", "error");
        Add("files.size", "size", "超大文件", "没有超过 250 GB 的文件", "{0} 个文件超过 250 GB 上限", "error");
        Add("files.conflicts", "conflict", "冲突副本", "没有发现冲突副本", "发现 {0} 组冲突副本（同一文件在多处修改产生）", "warn");
        if (Count("localPath") > 0)
            list.Add(new HealthCheck { Id = "files.localPath", Category = "文件", Status = "warn", Title = "本地长路径", Detail = $"{Count("localPath")} 个项目本地路径超过 260 字符" }
                .Fix("nav", "查看", args: A(("page", "files"), ("filter", "localPath"))));
        if (locks != null)
        {
            var lc = new HealthCheck { Id = "files.locked", Category = "文件", Title = "被占用的文件", Status = locks.Count > 0 ? "warn" : "ok" };
            lc.Detail = locks.Count > 0
                ? $"{locks.Count} 个最近修改的文件正被其他程序占用，OneDrive 要等程序关闭后才能上传：" + string.Join("、", locks.SelectMany(l => l.Apps).Distinct().Take(4))
                : "最近修改的文件没有被其他程序占用";
            if (locks.Count > 0) lc.Fix("nav", "查看", args: A(("page", "files"), ("filter", "locked")));
            list.Add(lc);
        }
        if (r.UnreadableFolders > 0)
            list.Add(new HealthCheck { Id = "files.unreadable", Category = "文件", Status = "warn", Title = "无法访问的文件夹", Detail = $"{r.UnreadableFolders} 个文件夹拒绝访问，OneDrive 也可能无法同步其中的内容。例如：{r.UnreadableSamples.FirstOrDefault()}" });
        if (r.Truncated)
            list.Add(new HealthCheck { Id = "files.truncated", Category = "文件", Status = "info", Title = "部分扫描", Detail = r.TruncatedReason ?? "" });
        return list;
    }

    static string Uptime(TimeSpan t) => t.TotalDays >= 1 ? $"{(int)t.TotalDays} 天 {t.Hours} 小时" : t.TotalHours >= 1 ? $"{(int)t.TotalHours} 小时 {t.Minutes} 分" : $"{Math.Max(1, t.Minutes)} 分钟";
}
