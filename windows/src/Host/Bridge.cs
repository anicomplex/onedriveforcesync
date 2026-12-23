using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using OneDriveForceSync.Core;
using OneDriveForceSync.Win;

namespace OneDriveForceSync.Host;

/// <summary>Window-level operations the UI may request (theme, mini mode, always-on-top).</summary>
internal interface IWindowHost
{
    void SetTheme(bool dark);
    void SetMini(bool on);
    void SetTopMost(bool on);
    void BeginDrag();
    void Minimize();
    void CloseWindow();
    void UiReady();
    void Attention();
}

/// <summary>Request/response + event channel between the web UI and the native services.</summary>
internal sealed class Bridge : IDisposable
{
    public static readonly string Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "2.0.0";

    readonly Action<string> _post;
    readonly Func<Func<object?>, object?> _onUi;
    readonly Action<string, string> _notify;
    readonly IWindowHost? _window;
    readonly SemaphoreSlim _opGate = new(1, 1);
    readonly object _stateGate = new();
    CancellationTokenSource? _scanCts;
    ScanResult? _scan;
    List<LockInfo>? _locks;
    NetworkReport? _net;
    List<HealthCheck>? _checks;
    int? _score;
    ClientStatus? _status;
    LiveMonitor? _monitor;
    readonly Timer _poll;
    string _lastLight = "";
    bool _wasRunning;
    DateTime _guardCooldown = DateTime.MinValue;
    int _pollCount;
    int _inPoll;
    readonly Brake _brake;
    CancellationTokenSource? _pendingCts;
    CancellationTokenSource? _junkCts;
    JunkResult? _junk;
    readonly Recorder _recorder = new();
    bool? _metered;

    public Bridge(Action<string> post, Func<Func<object?>, object?> onUi, Action<string, string> notify, IWindowHost? window = null)
    {
        _window = window;
        _post = post;
        _onUi = onUi;
        _notify = notify;
        ActivityLog.Added += e => Emit("log", e);
        _wasRunning = OneDriveClient.IsRunning();
        _brake = new Brake(this);
        Task.Run(_brake.SyncRoots);
        _poll = new Timer(_ => Poll(), null, 3000, 3000);
    }

    public bool Busy => _opGate.CurrentCount == 0;

    public void Emit(string evt, object? data) =>
        _post(Json.Serialize(new Dictionary<string, object?> { ["type"] = "event", ["event"] = evt, ["data"] = data }));

    public void Handle(string json)
    {
        if (Json.Parse(json) is not Dictionary<string, object?> msg) return;
        var id = msg.Str("id");
        var cmd = msg.Str("cmd") ?? "";
        var args = msg.Obj("args") as Dictionary<string, object?> ?? new Dictionary<string, object?>();
        Task.Run(() =>
        {
            object? data = null;
            string? error = null;
            try { data = Dispatch(cmd, args); }
            catch (Exception ex)
            {
                error = (ex is AggregateException ae ? ae.InnerException ?? ex : ex).Message;
                if (cmd != "status.get") ActivityLog.Error("操作失败：" + Describe(cmd), error);
            }
            _post(Json.Serialize(new Dictionary<string, object?> { ["type"] = "reply", ["id"] = id, ["ok"] = error == null, ["data"] = data, ["error"] = error }));
        });
    }

    static string ResourceText(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new FileNotFoundException("程序中缺少 " + name);
        using var r = new StreamReader(s, System.Text.Encoding.UTF8);
        return r.ReadToEnd();
    }

    static string Describe(string cmd) => cmd switch
    {
        "client.restart" => "重启 OneDrive",
        "client.reset" => "重置 OneDrive",
        "client.start" => "启动 OneDrive",
        "forcesync.run" => "一键强制同步",
        "scan.start" => "扫描同步文件夹",
        _ => cmd,
    };

    object? Dispatch(string cmd, Dictionary<string, object?> a)
    {
        switch (cmd)
        {
            case "app.init":
                return new Dictionary<string, object?>
                {
                    ["version"] = Version,
                    ["machine"] = Environment.MachineName,
                    ["user"] = Environment.UserName,
                    ["windows"] = SystemInfo.WindowsName(),
                    ["admin"] = SystemInfo.IsAdmin(),
                    ["settings"] = Settings.All,
                    ["log"] = ActivityLog.Snapshot(),
                };
            // OneDrive's own state is fetched separately: a hung client or an offline drive must not hold up the window.
            case "ui.ready": _window?.UiReady(); return true;
            case "ui.error":
                StartupLog.Step("界面脚本错误：" + a.Str("message"));
                ActivityLog.Error("界面脚本错误", a.Str("message"));
                return true;
            case "status.get": return StatusPayload(RefreshStatus());
            case "window.theme": _window?.SetTheme(a.Bool("dark", true)); return true;
            case "window.mini":
            {
                var on = a.Bool("on", false);
                Settings.Set("mini", on);
                _window?.SetMini(on);
                return Settings.All;
            }
            case "window.drag": _window?.BeginDrag(); return true;
            case "window.minimize": _window?.Minimize(); return true;
            case "window.close": _window?.CloseWindow(); return true;
            case "window.top":
            {
                var on = a.Bool("on", true);
                Settings.Set("miniTop", on);
                _window?.SetTopMost(on);
                return Settings.All;
            }
            case "settings.set":
                Settings.Set(a.Str("key") ?? "", a.TryGetValue("value", out var v) ? v : null);
                if ((a.Str("key") ?? "").StartsWith("brake", StringComparison.Ordinal)) _brake.SyncRoots(restart: true);
                return Settings.All;

            case "health.run": return RunHealth(a.Bool("scan", true));
            case "net.probe":
            {
                var n = NetworkProbe.Run(RefreshStatus().Accounts);
                lock (_stateGate) _net = n;
                ActivityLog.Info($"网络诊断完成：{n.Endpoints.Count(e => e.Ok)}/{n.Endpoints.Count} 个服务可达");
                return n;
            }

            case "scan.start": return ScanSummary(RunScan((int)a.Num("days", Settings.GetNumber("freeableDays", 60))));
            case "scan.cancel": _scanCts?.Cancel(); return true;
            case "scan.details": return ScanDetails();
            case "locks.check": return CheckLocks();

            case "files.rename":
                _brake.Expect();
                return Batch(a.List("items").OfType<Dictionary<string, object?>>(), i => FileActions.Rename(i.Str("path") ?? "", i.Str("newName") ?? ""), "重命名");
            case "files.recycle":
                _brake.Expect();
                return Batch(a.Strings("paths"), FileActions.Recycle, "移到回收站");
            case "files.reveal": FileActions.Reveal(a.Str("path") ?? ""); return true;
            case "files.open": FileActions.Open(a.Str("path") ?? ""); return true;
            case "links.remove":
                _brake.Expect();
            {
                var (results, backup) = FileActions.RemoveLinks(a.Strings("paths"));
                var ok = results.Count(r => r.Ok);
                ActivityLog.Ok($"已移除 {ok} 个链接（目标内容未改动），清单与恢复脚本：{backup}");
                ForgetIssues(results.Where(r => r.Ok).Select(r => r.Path));
                return new Dictionary<string, object?> { ["results"] = results, ["backup"] = backup };
            }
            case "conflicts.resolve":
                _brake.Expect();
            {
                var results = Batch(a.List("items").OfType<Dictionary<string, object?>>(),
                    i => FileActions.ResolveConflict(i.Str("original") ?? "", i.Str("copy") ?? "", i.Str("keep") ?? ""), "处理冲突副本");
                lock (_stateGate)
                {
                    var done = new HashSet<string>(results.Where(r => r.Ok).Select(r => r.Path), StringComparer.OrdinalIgnoreCase);
                    _scan?.Conflicts.RemoveAll(c => done.Contains(c.Copy));
                }
                return results;
            }

            case "space.free": return Batch(a.Strings("paths"), p => FileActions.SetPin(p, false, true), "释放空间");
            case "space.freeOlder": return FreeOlder((int)a.Num("days", 60));
            case "space.pin":
            {
                var r = FileActions.SetPin(a.Str("path") ?? "", a.Bool("keep"), true);
                if (r.Ok) ActivityLog.Ok(r.Message, r.Path); else ActivityLog.Error("设置按需文件状态失败", r.Message);
                return r;
            }
            case "dialog.pickFolder":
                return _onUi(() =>
                {
                    using var dlg = new System.Windows.Forms.FolderBrowserDialog { Description = a.Str("title") ?? "选择 OneDrive 中的文件夹", ShowNewFolderButton = false };
                    var start = a.Str("start");
                    if (!string.IsNullOrEmpty(start) && Directory.Exists(start)) dlg.SelectedPath = start;
                    return dlg.ShowDialog(System.Windows.Forms.Form.ActiveForm) == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
                });

            case "client.start": return Exclusive("启动 OneDrive", () => OneDriveClient.Start() ? "OneDrive 已启动" : throw new InvalidOperationException("25 秒内没有检测到 OneDrive 进程"));
            case "client.open":
            {
                OneDriveClient.ThrowIfHeld();
                var exe = OneDriveClient.FindExe() ?? throw new InvalidOperationException("未找到 OneDrive 客户端。");
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })?.Dispose();
                return "已打开 OneDrive，请按提示登录并设置同步文件夹。";
            }
            case "client.stop": return Exclusive("退出 OneDrive", () =>
            {
                if (!OneDriveClient.Shutdown(TimeSpan.FromSeconds(20))) { if (a.Bool("force")) OneDriveClient.Kill(); else throw new InvalidOperationException("OneDrive 没有在 20 秒内退出"); }
                return "OneDrive 已退出";
            });
            case "client.restart":
            {
                var force = a.Bool("force");
                return Exclusive(force ? "强制重启 OneDrive" : "重启 OneDrive", () =>
                {
                    var p = new Pipeline(this, "restart", ("stop", "关闭 OneDrive"), ("start", "重新启动"));
                    p.Run("stop", () =>
                    {
                        if (OneDriveClient.Shutdown(TimeSpan.FromSeconds(force ? 10 : 25))) return "已正常退出";
                        if (!force) throw new InvalidOperationException("OneDrive 没有在 25 秒内退出，可改用强制重启");
                        OneDriveClient.Kill();
                        return OneDriveClient.IsRunning() ? throw new InvalidOperationException("无法结束 OneDrive 进程") : "正常退出超时，已强制结束";
                    });
                    Thread.Sleep(1000);
                    p.Run("start", () => OneDriveClient.Start() ? "OneDrive 已启动" : throw new InvalidOperationException("25 秒内没有检测到 OneDrive 进程"));
                    return "OneDrive 已重启";
                });
            }
            case "client.reset":
                return Exclusive("重置 OneDrive", () =>
                {
                    var p = new Pipeline(this, "reset", ("reset", "执行官方重置"));
                    string msg = "";
                    p.Run("reset", () => msg = OneDriveClient.Reset(s => p.Detail("reset", s)));
                    return msg;
                });
            case "forcesync.run": return Exclusive("一键强制同步", ForceSync);

            case "repair.autostart": return Exclusive("恢复开机自启", OneDriveClient.FixAutostart);
            case "repair.flushDns": return Exclusive("刷新 DNS", Repairs.FlushDns);
            case "repair.restartExplorer": return Exclusive("重启资源管理器", Repairs.RestartExplorer);
            case "repair.clearCredentials": return Exclusive("清除缓存凭据", () => Repairs.ClearCredentials(s => Emit("progress", s)));
            case "repair.collectLogs": return Repairs.CollectOfficialLogs();
            case "repair.openLogs":
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\OneDrive\logs");
                FileActions.Open(Directory.Exists(dir) ? dir : AppPaths.Sub("logs"));
                return true;
            }
            case "app.openData": FileActions.Open(AppPaths.Data); return true;
            case "app.licenses":
                return new Dictionary<string, object?> { ["license"] = ResourceText("LICENSE.md"), ["thirdParty"] = ResourceText("THIRD-PARTY-NOTICES.txt") };
            case "openUrl":
            {
                var url = a.Str("url") ?? "";
                if (!(url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("不支持的链接");
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                return true;
            }
            case "openFolder": FileActions.Open(a.Str("path") ?? ""); return true;

            case "monitor.start":
            {
                _monitor?.Dispose();
                var roots = RefreshStatus().Accounts.Where(x => x.FolderExists).Select(x => x.Folder).ToList();
                _monitor = new LiveMonitor(roots, s => Emit("monitor.sample", s), e => Emit("monitor.files", e));
                return roots;
            }
            case "monitor.stop": _monitor?.Dispose(); _monitor = null; return true;

            case "brake.get": return _brake.State();
            case "brake.resume": return Exclusive("恢复同步", () => _brake.Resume(a.Bool("confirmed")));
            case "brake.recycleBin": Process.Start(new ProcessStartInfo("explorer.exe", "shell:RecycleBinFolder") { UseShellExecute = true })?.Dispose(); return true;

            case "pending.scan": return FindPending();
            case "pending.cancel": _pendingCts?.Cancel(); return true;
            case "error.explain":
            {
                var text = a.Str("text") ?? "";
                return ErrorCodes.Extract(text).Select(c => ErrorCodes.Explain(c, SystemText)).ToList();
            }
            case "blackbox.get": return _recorder.Timeline(TimeSpan.FromHours(Math.Min(24 * 30, Math.Max(1, a.Num("hours", 24)))));
            case "junk.scan": return FindJunk();
            case "junk.cancel": _junkCts?.Cancel(); return true;
            case "junk.target": return DefaultMoveTarget();
            case "junk.move": return MoveJunk(a.Strings("paths").ToList(), a.Str("target") ?? "");
            case "junk.recycle": return RecycleJunk(a.Strings("paths").ToList());
            case "autostart.get": return ToolAutostart.Enabled;
            case "autostart.set":
                ToolAutostart.Set(a.Bool("on"));
                ActivityLog.Info(a.Bool("on") ? "已设为登录后在后台启动" : "已取消登录后启动");
                return ToolAutostart.Enabled;
            case "synctest.run": return Exclusive("真实同步测试", () => SyncTest(a.Str("account")));

            case "report.export":
            {
                ScanResult? scan; List<LockInfo>? locks; NetworkReport? net; List<HealthCheck>? checks; int? score;
                lock (_stateGate) { scan = _scan; locks = _locks; net = _net; checks = _checks; score = _score; }
                var path = ReportBuilder.Save(ReportBuilder.Build(RefreshStatus(), checks, score, net, scan, locks, Settings.GetBool("maskEmails")));
                ActivityLog.Ok("诊断报告已导出", path);
                FileActions.Open(path);
                return path;
            }
            default: throw new InvalidOperationException("未知命令：" + cmd);
        }
    }

    // ---------------- status ----------------

    ClientStatus RefreshStatus()
    {
        var s = OneDriveClient.GetStatus();
        lock (_stateGate) _status = s;
        return s;
    }

    static Dictionary<string, object?> StatusPayload(ClientStatus s)
    {
        var mask = Settings.GetBool("maskEmails");
        return new Dictionary<string, object?>
        {
            ["installed"] = s.Installed, ["exePath"] = s.ExePath, ["version"] = s.Version, ["running"] = s.Running,
            ["processes"] = s.Pids.Count, ["responding"] = s.Responding, ["memoryMB"] = s.MemoryMB, ["startedAt"] = s.StartedAt,
            ["autostart"] = s.Autostart, ["policyBlocked"] = s.PolicyBlocked, ["installScope"] = s.InstallScope,
            ["accounts"] = s.Accounts.Select(x => new Dictionary<string, object?>
            {
                ["id"] = x.Id, ["type"] = x.Type, ["email"] = mask ? Format.MaskEmail(x.Email) : x.Email, ["displayName"] = x.DisplayName,
                ["folder"] = x.Folder, ["folderExists"] = x.FolderExists, ["tenant"] = x.TenantName, ["libraries"] = x.Libraries,
                ["disk"] = DiskOf(x.Folder),
            }).ToList(),
        };
    }

    static Dictionary<string, object?>? DiskOf(string folder)
    {
        try
        {
            var root = Path.GetPathRoot(folder);
            if (string.IsNullOrEmpty(root)) return null;
            var d = new DriveInfo(root);
            if (!d.IsReady) return null;
            return new Dictionary<string, object?> { ["root"] = root, ["free"] = d.AvailableFreeSpace, ["total"] = d.TotalSize };
        }
        catch { return null; }
    }

    void Poll()
    {
        if (Interlocked.Exchange(ref _inPoll, 1) == 1) return;
        try
        {
            _pollCount++;
            if (_pollCount % 10 == 0) _brake.SyncRoots();
            var running = OneDriveClient.IsRunning();
            _brake.OnPoll(running);
            Observe(running);
            var light = running.ToString();
            if (light != _lastLight || _pollCount % 10 == 0)
            {
                _lastLight = light;
                Emit("status", StatusPayload(RefreshStatus()));
            }
            if (_wasRunning && !running && !Busy && !OneDriveClient.Held)
            {
                ActivityLog.Warn("检测到 OneDrive 已退出");
                if (Settings.GetBool("guard") && DateTime.UtcNow > _guardCooldown)
                {
                    _guardCooldown = DateTime.UtcNow.AddMinutes(2);
                    Task.Run(() =>
                    {
                        Thread.Sleep(8000);
                        if (OneDriveClient.IsRunning() || Busy) return;
                        try
                        {
                            OneDriveClient.Start();
                            ActivityLog.Ok("守护模式：已自动重新启动 OneDrive");
                            _notify("OneDrive 已自动恢复", "检测到 OneDrive 意外退出，已自动重新启动。");
                        }
                        catch (Exception ex) { ActivityLog.Error("守护模式：自动启动失败", ex.Message); }
                    });
                }
                else if (Settings.GetBool("notify")) _notify("OneDrive 已停止运行", "文件将不会同步。打开工具可一键恢复。");
            }
            _wasRunning = running;
        }
        catch { }
        finally { Interlocked.Exchange(ref _inPoll, 0); }
    }

    // ---------------- operations ----------------

    object? Exclusive(string name, Func<object?> work)
    {
        if (!_opGate.Wait(0)) throw new InvalidOperationException("另一个维护操作正在进行，请稍候。");
        Emit("busy", new Dictionary<string, object?> { ["busy"] = true, ["name"] = name });
        ActivityLog.Info("开始：" + name);
        if (name is "启动 OneDrive" or "退出 OneDrive" or "重启 OneDrive" or "强制重启 OneDrive" or "重置 OneDrive" or "一键强制同步" or "清除缓存凭据" or "恢复同步") _recorder.Operation(name);
        try
        {
            var result = work();
            ActivityLog.Ok(name + "完成", result as string);
            return result;
        }
        finally
        {
            _opGate.Release();
            Emit("busy", new Dictionary<string, object?> { ["busy"] = false, ["name"] = name });
            Emit("status", StatusPayload(RefreshStatus()));
        }
    }

    List<ActionResult> Batch<T>(IEnumerable<T> items, Func<T, ActionResult> action, string label)
    {
        var list = items.ToList();
        var results = new List<ActionResult>();
        for (var i = 0; i < list.Count; i++)
        {
            results.Add(action(list[i]));
            if (list.Count > 3) Emit("progress", new Dictionary<string, object?> { ["label"] = label, ["done"] = i + 1, ["total"] = list.Count });
        }
        var ok = results.Count(r => r.Ok);
        if (ok > 0) ActivityLog.Ok($"{label}：成功 {ok} 项" + (ok < results.Count ? $"，失败 {results.Count - ok} 项" : ""));
        foreach (var f in results.Where(r => !r.Ok).Take(5)) ActivityLog.Warn($"{label}失败：{Path.GetFileName(f.Path)}", f.Message);
        if (label is "重命名" or "移到回收站") ForgetIssues(results.Where(r => r.Ok).Select(r => r.Path));
        return results;
    }

    void ForgetIssues(IEnumerable<string> paths)
    {
        var set = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        lock (_stateGate) _scan?.Issues.RemoveAll(i => set.Contains(i.Path));
    }

    static List<ScanRoot> SyncRoots(ClientStatus status)
    {
        var roots = new List<ScanRoot>();
        foreach (var acc in status.Accounts.Where(x => x.FolderExists))
        {
            roots.Add(new ScanRoot { Path = acc.Folder, Label = acc.Type == "business" ? "OneDrive 工作/学校" : "OneDrive 个人", Kind = acc.Type });
            foreach (var lib in acc.Libraries.Where(Directory.Exists))
            {
                if (!roots.Any(r => lib.StartsWith(r.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
                    roots.Add(new ScanRoot { Path = lib, Label = "SharePoint · " + Path.GetFileName(lib), Kind = "library" });
            }
        }
        return roots;
    }

    PendingResult FindPending()
    {
        var status = RefreshStatus();
        var roots = SyncRoots(status);
        if (roots.Count == 0) throw new InvalidOperationException("没有可检查的同步文件夹：请先在 OneDrive 中登录并设置同步。");
        _pendingCts?.Cancel();
        var cts = new CancellationTokenSource();
        _pendingCts = cts;
        var r = CloudState.FindPending(roots, cts.Token, (n, dir) => Emit("pending.progress", new Dictionary<string, object?> { ["files"] = n, ["current"] = dir }));
        if (OneDriveClient.Held) r.Blockers.Add("误删刹车正在生效，OneDrive 已暂停");
        else if (status.PolicyBlocked) r.Blockers.Add("组策略禁止了 OneDrive 同步");
        else if (!status.Running) r.Blockers.Add("OneDrive 没有运行，所有文件都在等它");
        else if (!status.Responding) r.Blockers.Add("OneDrive 没有响应");
        if (SystemInfo.BatterySaverOn(out _, out _)) r.Blockers.Add("节电模式已开启，OneDrive 会暂停同步");
        var (metered, detail) = NetworkProbe.GetCost();
        if (metered == true) r.Blockers.Add("当前网络" + detail + "，OneDrive 默认暂停");
        if (!System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) r.Blockers.Add("电脑没有连接网络");
        ActivityLog.Add(r.StuckCount > 0 ? "warn" : "ok", $"同步状态检查：{r.Files} 个文件，{r.Total} 个未同步，其中 {r.StuckCount} 个卡住");
        return r;
    }

    /// <summary>Windows' own wording for a system error; null when it only knows the number.</summary>
    static string? SystemText(int win32)
    {
        var text = new System.ComponentModel.Win32Exception(win32).Message.Trim();
        // Without a text .NET answers "Unknown error (0x…)", in the language of the framework.
        return text.Length == 0 || text.IndexOf("0x" + win32.ToString("x"), StringComparison.OrdinalIgnoreCase) >= 0 ? null : text;
    }

    void Observe(bool running)
    {
        // The cost query is a COM call into the network service: every 30 s is plenty.
        if (_metered == null || _pollCount % 10 == 0) _metered = NetworkProbe.GetCost().Item1 == true;
        _recorder.Observe(new BoxState
        {
            Running = running, Held = OneDriveClient.Held, Metered = _metered == true,
            Online = System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(), Saver = SystemInfo.BatterySaverOn(out _, out _),
        });
    }

    JunkResult FindJunk()
    {
        var roots = SyncRoots(RefreshStatus());
        if (roots.Count == 0) throw new InvalidOperationException("没有可检查的同步文件夹：请先在 OneDrive 中登录并设置同步。");
        _junkCts?.Cancel();
        var cts = new CancellationTokenSource();
        _junkCts = cts;
        var last = 0L;
        var r = new JunkFinder(new WinFileSystem(), DateTime.UtcNow, cts.Token, (n, dir) =>
        {
            if (n - last < 2000) return;
            last = n;
            Emit("junk.progress", new Dictionary<string, object?> { ["files"] = n, ["current"] = dir });
        }).Run(roots);
        lock (_stateGate) _junk = r;
        if (!r.Cancelled) ActivityLog.Add(r.Groups.Count > 0 ? "warn" : "ok", $"拖慢同步的文件夹：{r.Groups.Count} 处，共 {r.JunkFiles:N0} 个文件", Format.Bytes(r.JunkBytes));
        return r;
    }

    static string DefaultMoveTarget() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "已移出 OneDrive");

    /// <summary>Only what the last scan listed may be moved or deleted, never an arbitrary path.</summary>
    List<JunkGroup> KnownJunk()
    {
        lock (_stateGate) return _junk?.Groups.ToList() ?? throw new InvalidOperationException("请先扫描");
    }

    object MoveJunk(List<string> paths, string target)
    {
        if (string.IsNullOrWhiteSpace(target)) target = DefaultMoveTarget();
        var groups = KnownJunk().Where(g => g.CanMove && paths.Contains(g.Path, StringComparer.OrdinalIgnoreCase)).ToList();
        var roots = SyncRoots(RefreshStatus()).Select(x => x.Path).ToList();
        return Exclusive("移出 OneDrive", () =>
        {
            _brake.Expect();
            var results = Batch(groups, g => g.CloudOnly > 0
                ? new ActionResult { Path = g.Path, Message = $"有 {g.CloudOnly:N0} 个文件只在云端，移出前要先下载：在“空间管理”页把它设为始终保留，同步完再移" }
                : FileActions.MoveOut(g.Path, target, roots), "移出 OneDrive");
            foreach (var r in results.Where(r => r.Ok)) ActivityLog.Info("已移出 OneDrive：" + Path.GetFileName(r.Path), $"{r.Path} → {r.NewPath}");
            lock (_stateGate) _junk?.Groups.RemoveAll(g => results.Any(r => r.Ok && r.Path == g.Path));
            return results;
        })!;
    }

    object RecycleJunk(List<string> paths)
    {
        var parts = KnownJunk().SelectMany(g => g.Parts).Where(p => p.Rebuild != null && paths.Contains(p.Path, StringComparer.OrdinalIgnoreCase)).Select(p => p.Path).ToList();
        _brake.Expect();
        var results = Batch(parts, FileActions.Recycle, "移到回收站");
        lock (_stateGate)
        {
            if (_junk != null)
            {
                foreach (var g in _junk.Groups) g.Parts.RemoveAll(p => results.Any(r => r.Ok && r.Path == p.Path));
                _junk.Groups.RemoveAll(g => g.Parts.Count == 0);
            }
        }
        return results;
    }

    object SyncTest(string? accountId)
    {
        var status = RefreshStatus();
        if (!status.Running) throw new InvalidOperationException("OneDrive 没有运行，请先启动它");
        var accounts = status.Accounts.Where(x => x.FolderExists && (accountId == null || x.Id == accountId)).ToList();
        if (accounts.Count == 0) throw new InvalidOperationException("没有可测试的同步文件夹");
        var results = new List<Dictionary<string, object?>>();
        foreach (var acc in accounts)
        {
            var row = new Dictionary<string, object?> { ["account"] = acc.Type == "business" ? "工作/学校" : "个人", ["folder"] = acc.Folder };
            try
            {
                row["seconds"] = Math.Round(CloudState.RoundTrip(acc.Folder, TimeSpan.FromSeconds(90), s => Emit("synctest.progress", acc.Folder + "：" + s)), 1);
                row["ok"] = true;
            }
            catch (Exception ex) { row["ok"] = false; row["error"] = ex.Message; }
            results.Add(row);
        }
        return results;
    }

    ScanResult RunScan(int days)
    {
        var roots = SyncRoots(RefreshStatus());
        if (roots.Count == 0) throw new InvalidOperationException("没有可扫描的同步文件夹：请先在 OneDrive 中登录并设置同步。");
        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        ActivityLog.Info($"开始扫描 {roots.Count} 个同步文件夹");
        var scanner = new SyncScanner(new WinFileSystem(), new ScanOptions
        {
            FreeableAfterDays = days,
            LongPathsEnabled = SystemInfo.LongPathsEnabled(),
            Cancel = cts.Token,
            Progress = p => Emit("scan.progress", p),
        });
        var result = scanner.Run(roots);
        lock (_stateGate) { _scan = result; _locks = null; }
        ActivityLog.Add(result.Cancelled ? "warn" : "ok",
            result.Cancelled ? "扫描已取消" : $"扫描完成：{result.Files:N0} 个文件，发现 {result.Issues.Count + result.Conflicts.Count} 个问题",
            $"用时 {result.ElapsedMs / 1000:0.0} 秒");
        return result;
    }

    static Dictionary<string, object?> ScanSummary(ScanResult r) => new()
    {
        ["files"] = r.Files, ["folders"] = r.Folders, ["entries"] = r.Entries, ["totalBytes"] = r.TotalBytes, ["localBytes"] = r.LocalBytes,
        ["freeableBytes"] = r.FreeableBytes, ["freeableFiles"] = r.FreeableFiles, ["counts"] = r.IssueCounts, ["roots"] = r.Roots,
        ["truncated"] = r.Truncated, ["truncatedReason"] = r.TruncatedReason, ["cancelled"] = r.Cancelled, ["elapsedMs"] = r.ElapsedMs,
        ["unreadable"] = r.UnreadableFolders, ["officeOpen"] = r.OfficeOwnerFiles.Count,
    };

    object? ScanDetails()
    {
        lock (_stateGate)
        {
            var r = _scan;
            if (r == null) return null;
            var summary = ScanSummary(r);
            summary["issues"] = r.Issues.ToList();
            summary["conflicts"] = r.Conflicts.ToList();
            summary["topFolders"] = r.TopFolders.ToList();
            summary["freeable"] = r.Freeable.ToList();
            summary["locks"] = _locks?.ToList();
            // Serialize now, inside the lock, so later edits cannot race the JSON writer.
            return Json.Parse(Json.Serialize(summary));
        }
    }

    List<LockInfo> CheckLocks()
    {
        ScanResult? r;
        lock (_stateGate) r = _scan;
        var files = r?.RecentLocalFiles.Select(f => f.Path).ToList() ?? new List<string>();
        // Office keeps "~$name.docx" owner files next to open documents.
        if (r != null)
        {
            foreach (var owner in r.OfficeOwnerFiles)
            {
                var dir = Path.GetDirectoryName(owner)!;
                var tail = Path.GetFileName(owner).Substring(2);
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*" + tail)) if (!Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal)) files.Add(f);
                }
                catch { }
            }
        }
        var locks = LockDetector.Find(files.Distinct(StringComparer.OrdinalIgnoreCase));
        lock (_stateGate) _locks = locks;
        return locks;
    }

    object FreeOlder(int days)
    {
        ScanResult? r;
        lock (_stateGate) r = _scan;
        if (r == null) throw new InvalidOperationException("请先扫描同步文件夹。");
        var cutoff = DateTime.UtcNow.AddDays(-days);
        var targets = r.Freeable.Where(f => f.LastUsed < cutoff).ToList();
        var results = Batch(targets.Select(t => t.Path), p => FileActions.SetPin(p, false, false), "释放空间");
        var done = new HashSet<string>(results.Where(x => x.Ok).Select(x => x.Path), StringComparer.OrdinalIgnoreCase);
        var freed = targets.Where(t => done.Contains(t.Path)).Sum(t => t.Size);
        lock (_stateGate) r.Freeable.RemoveAll(f => done.Contains(f.Path));
        return new Dictionary<string, object?> { ["files"] = results.Count(x => x.Ok), ["failed"] = results.Count(x => !x.Ok), ["bytes"] = freed };
    }

    object RunHealth(bool withScan)
    {
        void Phase(string key, string label, string state) =>
            Emit("health.phase", new Dictionary<string, object?> { ["key"] = key, ["label"] = label, ["state"] = state });

        var checks = new List<HealthCheck>();
        Phase("client", "检查客户端与账户", "running");
        var status = RefreshStatus();
        checks.AddRange(HealthService.ClientChecks(status));
        Phase("client", "检查客户端与账户", "done");

        Phase("network", "测试网络与服务连通性", "running");
        var netTask = Task.Run(() => NetworkProbe.Run(status.Accounts));
        ScanResult? scan = null;
        List<LockInfo>? locks = null;
        if (withScan && status.Accounts.Any(x => x.FolderExists))
        {
            Phase("scan", "扫描同步文件夹", "running");
            try
            {
                scan = RunScan((int)Settings.GetNumber("freeableDays", 60));
                Phase("scan", "扫描同步文件夹", "done");
                Phase("locks", "检测被占用的文件", "running");
                locks = CheckLocks();
                Phase("locks", "检测被占用的文件", "done");
            }
            catch (Exception ex) { ActivityLog.Warn("扫描未完成", ex.Message); Phase("scan", "扫描同步文件夹", "fail"); }
        }
        var net = netTask.Result;
        lock (_stateGate) _net = net;
        checks.AddRange(HealthService.NetworkChecks(net));
        Phase("network", "测试网络与服务连通性", "done");
        if (scan != null) checks.AddRange(HealthService.ScanChecks(scan, locks));

        var score = HealthScore.Compute(checks);
        lock (_stateGate) { _checks = checks; _score = score; }
        var problems = checks.Count(c => c.Status is "error" or "warn");
        ActivityLog.Add(problems == 0 ? "ok" : "warn", $"体检完成：{score} 分，{problems} 项需要处理");
        return new Dictionary<string, object?>
        {
            ["score"] = score, ["grade"] = HealthScore.Grade(score), ["checks"] = checks, ["network"] = net,
            ["scan"] = scan == null ? null : ScanSummary(scan), ["time"] = DateTime.Now,
        };
    }

    object ForceSync()
    {
        var p = new Pipeline(this, "forcesync",
            ("env", "检查客户端环境"), ("net", "测试云端连通性"), ("power", "检查暂停条件"), ("dns", "刷新 DNS 缓存"),
            ("autostart", "确认开机自启"), ("stop", "关闭 OneDrive"), ("start", "重新启动 OneDrive"), ("watch", "观察同步活动"));
        var status = RefreshStatus();
        p.Run("env", () =>
        {
            if (!status.Installed) throw new InvalidOperationException("未找到 OneDrive 客户端");
            if (status.PolicyBlocked) throw new InvalidOperationException("组策略禁止了 OneDrive 同步，需要联系管理员");
            if (status.Accounts.Count == 0) p.Warn("env", "没有已登录的账户，重启后请在 OneDrive 中登录");
            return $"OneDrive {status.Version} · {status.Accounts.Count} 个账户";
        });
        p.Run("net", () =>
        {
            var n = NetworkProbe.Run(status.Accounts, 5000);
            lock (_stateGate) _net = n;
            var ok = n.Endpoints.Count(e => e.Ok);
            if (ok == 0) { p.Warn("net", "所有服务都无法访问，同步可能无法恢复，请检查网络"); return null; }
            if (n.ClockSkewSeconds is double s && Math.Abs(s) > 300) { p.Warn("net", $"系统时间偏差 {Math.Abs(s) / 60:0} 分钟，可能导致登录失败"); return null; }
            return $"{ok}/{n.Endpoints.Count} 个服务可达";
        });
        p.Run("power", () =>
        {
            var hints = new List<string>();
            if (SystemInfo.BatterySaverOn(out _, out _)) hints.Add("节电模式已开启（OneDrive 会暂停）");
            var (metered, detail) = NetworkProbe.GetCost();
            if (metered == true) hints.Add("当前网络" + detail + "（OneDrive 默认暂停）");
            if (hints.Count > 0) { p.Warn("power", string.Join("；", hints)); return null; }
            return "未发现自动暂停条件";
        });
        p.Run("dns", () => { try { return Repairs.FlushDns(); } catch (Exception ex) { p.Warn("dns", ex.Message); return null; } });
        p.Run("autostart", () => status.Autostart ? "已启用" : OneDriveClient.FixAutostart());
        p.Run("stop", () =>
        {
            if (!OneDriveClient.IsRunning()) return "OneDrive 当前未运行";
            if (OneDriveClient.Shutdown(TimeSpan.FromSeconds(15))) return "已正常退出";
            OneDriveClient.Kill();
            if (OneDriveClient.IsRunning()) throw new InvalidOperationException("无法结束 OneDrive 进程");
            return "正常退出超时，已强制结束";
        });
        Thread.Sleep(1200);
        p.Run("start", () => OneDriveClient.Start() ? "OneDrive 已启动并开始重新扫描" : throw new InvalidOperationException("OneDrive 没有启动"));
        p.Run("watch", () =>
        {
            double cpu = 0, io = 0;
            using var mon = new LiveMonitor(Array.Empty<string>(), s =>
            {
                cpu = Math.Max(cpu, s.Cpu);
                io += s.ReadKBs + s.WriteKBs + s.OtherKBs;
                Emit("monitor.sample", s);
            }, _ => { });
            for (var i = 15; i > 0; i--)
            {
                p.Detail("watch", $"正在观察 OneDrive 活动… {i} 秒");
                Thread.Sleep(1000);
            }
            return io > 256 || cpu > 2
                ? $"检测到同步活动：峰值 CPU {cpu:0.#}%，I/O {Format.Bytes((long)(io * 1024))}"
                : "OneDrive 已在线，暂未观察到明显活动（可能已全部同步）";
        });
        return p.Summary();
    }

    public void Dispose()
    {
        _poll.Dispose();
        _monitor?.Dispose();
        _scanCts?.Cancel();
        _pendingCts?.Cancel();
        _junkCts?.Cancel();
        _brake.Dispose();
        _recorder.Dispose();
    }

    /// <summary>Delete guard: watches, stops OneDrive when something looks wrong, and keeps it stopped until the user answers.</summary>
    sealed class Brake : IDisposable
    {
        readonly Bridge _b;
        readonly object _gate = new();
        DeleteGuard? _guard;
        GuardVerdict? _verdict;
        bool _stopped;
        bool _disposed;
        DateTime _since;
        static string FilePath => Path.Combine(AppPaths.Data, "brake.json");

        public Brake(Bridge b)
        {
            _b = b;
            try
            {
                if (!File.Exists(FilePath)) return;
                // The tool was closed while holding. If OneDrive has been started since, the hold is over.
                if (OneDriveClient.IsRunning() || Json.Parse(File.ReadAllText(FilePath)) is not Dictionary<string, object?> d) { File.Delete(FilePath); return; }
                _verdict = new GuardVerdict
                {
                    Kind = d.Str("kind") ?? "delete", Files = (int)d.Num("files", 0), Seconds = (int)d.Num("seconds", 1), Extension = d.Str("extension"),
                    TimeUtc = DateTime.TryParse(d.Str("timeUtc"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) ? t : DateTime.UtcNow,
                    Samples = d.Strings("samples").ToList(), Folders = d.Strings("folders").ToList(),
                };
                _stopped = OneDriveClient.Held = true;
            }
            catch (Exception ex) { ActivityLog.Warn("无法读取误删刹车状态", ex.Message); }
        }

        /// <summary>Starts, restarts or stops watching to match the settings and the signed-in accounts.</summary>
        public void SyncRoots() => SyncRoots(false);

        public void SyncRoots(bool restart)
        {
            var roots = Settings.GetString("brakeMode", "stop") == "off"
                ? new List<string>()
                : Bridge.SyncRoots(new ClientStatus { Accounts = OneDriveClient.GetAccounts() }).Select(r => r.Path.TrimEnd('\\')).ToList();
            lock (_gate)
            {
                if (_disposed) return;
                if (!restart && roots.SequenceEqual(_guard?.Roots ?? new List<string>(), StringComparer.OrdinalIgnoreCase)) return;
                _guard?.Dispose();
                _guard = roots.Count == 0 ? null : new DeleteGuard(roots, (int)Settings.GetNumber("brakeFiles", 200), OnVerdict, () => _b.Emit("brake", State()));
            }
            _b.Emit("brake", State());
        }

        public Dictionary<string, object?> State()
        {
            lock (_gate)
                return new Dictionary<string, object?>
                {
                    ["watching"] = _guard != null, ["ready"] = _guard?.Ready ?? false, ["files"] = _guard?.Files ?? 0,
                    ["active"] = _verdict != null, ["stopped"] = _stopped, ["verdict"] = _verdict,
                };
        }

        void OnVerdict(GuardVerdict v)
        {
            var stop = Settings.GetString("brakeMode", "stop") == "stop";
            lock (_gate)
            {
                if (_verdict is { } old)
                {
                    // Same incident, still going on: update the numbers, do not alarm twice.
                    if (old.Kind == v.Kind)
                    {
                        old.Files += v.Files;
                        old.Seconds = Math.Max(old.Seconds, (int)(v.TimeUtc - old.TimeUtc).TotalSeconds + old.Seconds);
                        old.Samples = old.Samples.Concat(v.Samples).Take(8).ToList();
                    }
                    else if (old.Kind == "delete") { v.Files = Math.Max(v.Files, 1); _verdict = v; }
                }
            }
            if (_verdict != null) { Save(); _b.Emit("brake", State()); return; }
            lock (_gate) { _verdict = v; _stopped = stop; _since = DateTime.UtcNow; if (stop) OneDriveClient.Held = true; }
            var what = Describe(v);
            var wasRunning = OneDriveClient.IsRunning();
            if (stop && wasRunning)
            {
                // Every second counts here, so the polite exit gets very little time.
                if (!OneDriveClient.Shutdown(TimeSpan.FromSeconds(1.5))) OneDriveClient.Kill();
            }
            Save();
            ActivityLog.Warn(stop ? "误删刹车：已停止 OneDrive" : "误删刹车：发现异常改动（仅提醒）", what);
            lock (_gate) _since = DateTime.UtcNow;
            _b.Emit("brake", State());
            _b._notify(stop ? "已暂停 OneDrive 同步" : "发现大量异常改动", what + "。请打开工具确认。");
            _b._window?.Attention();
        }

        void Save()
        {
            lock (_gate)
            {
                if (!_stopped || _verdict == null) return;
                try { File.WriteAllText(FilePath, Json.Serialize(_verdict), new System.Text.UTF8Encoding(false)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>This tool is about to delete files on the user's request.</summary>
        public void Expect() { lock (_gate) { if (_verdict == null) _guard?.Snooze(TimeSpan.FromMinutes(1)); } }

        static string Describe(GuardVerdict v) => v.Kind switch
        {
            "encrypt" => $"{v.Seconds} 秒内有 {v.Files} 个文件被改成陌生的扩展名" + (v.Extension == null ? "" : $"（.{v.Extension}）"),
            "note" => $"{v.Files} 个文件夹里同时出现了疑似勒索信",
            _ => $"{v.Seconds} 秒内有 {v.Files} 个文件被删除",
        };

        /// <summary>Someone started OneDrive outside this tool: the hold no longer holds, so stop claiming it does.</summary>
        public void OnPoll(bool running)
        {
            lock (_gate)
            {
                if (!_stopped || !running || DateTime.UtcNow - _since < TimeSpan.FromSeconds(6)) return;
                _guard?.Rearm();
                Clear();
            }
            ActivityLog.Warn("误删刹车已解除：OneDrive 被重新启动了");
            _b.Emit("brake", State());
        }

        void Clear()
        {
            _verdict = null;
            _stopped = false;
            OneDriveClient.Held = false;
            try { File.Delete(FilePath); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        public string Resume(bool confirmed)
        {
            bool start;
            lock (_gate)
            {
                start = _stopped;
                // "It was me": let the rest of a long clean-up finish without asking again.
                if (confirmed) _guard?.Snooze(TimeSpan.FromMinutes(10)); else _guard?.Rearm();
                Clear();
            }
            _b.Emit("brake", State());
            if (!start) return "已忽略这次提醒";
            return OneDriveClient.Start() ? "OneDrive 已恢复同步" : throw new InvalidOperationException("25 秒内没有检测到 OneDrive 进程，请手动启动");
        }

        public void Dispose() { lock (_gate) { _disposed = true; _guard?.Dispose(); _guard = null; } }
    }

    /// <summary>Visual step list for long multi-step operations ("pipeline" events).</summary>
    sealed class Pipeline
    {
        readonly Bridge _b;
        readonly string _name;
        readonly List<Dictionary<string, object?>> _steps;

        public Pipeline(Bridge b, string name, params (string key, string label)[] steps)
        {
            _b = b;
            _name = name;
            _steps = steps.Select(s => new Dictionary<string, object?> { ["key"] = s.key, ["label"] = s.label, ["state"] = "pending", ["detail"] = null }).ToList();
            Push();
        }

        Dictionary<string, object?> Step(string key) => _steps.First(s => (string?)s["key"] == key);

        void Push() => _b.Emit("pipeline", new Dictionary<string, object?> { ["name"] = _name, ["steps"] = _steps.Select(s => new Dictionary<string, object?>(s)).ToList() });

        public void Detail(string key, string detail) { Step(key)["detail"] = detail; Push(); }
        public void Warn(string key, string detail) { var s = Step(key); s["state"] = "warn"; s["detail"] = detail; Push(); }

        public void Run(string key, Func<string?> work)
        {
            var s = Step(key);
            s["state"] = "running";
            Push();
            try
            {
                var detail = work();
                if ((string?)s["state"] != "warn") { s["state"] = "ok"; s["detail"] = detail; }
                Push();
            }
            catch (Exception ex)
            {
                s["state"] = "fail";
                s["detail"] = ex.Message;
                foreach (var rest in _steps.Where(x => (string?)x["state"] == "pending")) rest["state"] = "skip";
                Push();
                throw;
            }
        }

        public object Summary() => new Dictionary<string, object?>
        {
            ["steps"] = _steps,
            ["warnings"] = _steps.Count(s => (string?)s["state"] == "warn"),
        };
    }
}
