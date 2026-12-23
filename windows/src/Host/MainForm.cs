using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using OneDriveForceSync.Win;

namespace OneDriveForceSync.Host;

internal sealed class MainForm : Form, IWindowHost
{
    // ".example" is reserved, so the name can never resolve; ".local" can trigger slow mDNS lookups.
    const string Origin = "https://onedriveforcesync.example/";
    const int StageTimeoutMs = 35_000, PageTimeoutMs = 15_000;
    static readonly Color DarkBackground = Color.FromArgb(7, 9, 26);
    static readonly Color LightBackground = Color.FromArgb(245, 246, 248);
    // Mini window client size in 96-dpi pixels; must match `body.mini` layout in app.css.
    const int MiniWidth = 380, MiniHeight = 188;
    WebView2 _web;
    readonly StartupPanel _splash;
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _miniItem;
    readonly float _scale;
    readonly Size _minNormal;
    Bridge? _bridge;
    bool _exiting;
    bool _ready;            // the page has rendered and can receive events
    int _attempt;           // 1 = normal, 2 = fresh profile folder + inline page, 3+ = user pressed retry
    int _generation;        // invalidates callbacks of a discarded WebView2
    static bool _loaderSet;
    int _crashes;
    bool _dark;
    bool _mini;
    Rectangle _normalBounds;
    bool _normalMaximized;
    readonly bool _dev;
    bool _startHidden;

    /// <param name="tray">Started at sign-in: brake and black box run, the window (and its browser) stay unloaded until opened.</param>
    public MainForm(bool dev, bool tray = false)
    {
        _dev = dev;
        _startHidden = tray;
        Text = "OneDrive 强制同步工具";
        _dark = InitialDark();
        BackColor = _dark ? DarkBackground : LightBackground;
        Icon = LoadIcon();
        StartPosition = FormStartPosition.CenterScreen;
        using (var g = Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f;
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 1000);
        ClientSize = new Size(Math.Min((int)(1280 * _scale), area.Width - 40), Math.Min((int)(820 * _scale), area.Height - 40));
        _minNormal = new Size((int)(980 * _scale), (int)(660 * _scale));
        MinimumSize = _minNormal;

        _web = NewWebView();
        _splash = new StartupPanel(_scale, Icon);
        _splash.SetTheme(_dark, BackColor);
        _splash.Retry += () => _ = StartUiAsync();
        _splash.OpenLog += () => { try { System.Diagnostics.Process.Start("notepad.exe", "\"" + StartupLog.FilePath + "\""); } catch { } };
        Controls.Add(_splash);
        Controls.Add(_web);
        _splash.BringToFront();

        _tray = new NotifyIcon { Icon = Icon, Text = "OneDrive 强制同步工具", Visible = true };
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主界面", null, (_, _) => { if (_mini) ToggleMiniFromHost(false); ShowFromTray(); });
        _miniItem = new ToolStripMenuItem("迷你模式", null, (_, _) => { ToggleMiniFromHost(!_mini); ShowFromTray(); });
        menu.Items.Add(_miniItem);
        menu.Items.Add("一键强制同步", null, (_, _) => { ShowFromTray(); Send("forcesync"); });
        menu.Items.Add("重启 OneDrive", null, (_, _) => { ShowFromTray(); Send("restart"); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => { _exiting = true; Close(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowFromTray();

        Load += (_, _) => { if (Settings.GetBool("mini")) SetMiniCore(true); };
        // Shown, not Load: the window is on screen before anything that can wait or ask a question.
        Shown += async (_, _) => await StartUiAsync();
        LocationChanged += (_, _) => { if (_mini && WindowState == FormWindowState.Normal) _miniLocation = Location; };
        FormClosing += OnClosing;
    }

    protected override void SetVisibleCore(bool value)
    {
        if (_startHidden && value)
        {
            _startHidden = false; // only the first show, which Application.Run asks for
            if (!IsHandleCreated) CreateHandle();
            EnsureBridge();
            StartupLog.Step("在通知区域后台运行");
            value = false;
        }
        base.SetVisibleCore(value);
    }

    Bridge EnsureBridge() => _bridge ??= new Bridge(Post, RunOnUi, Notify, this);

    static Icon LoadIcon()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
        return s != null ? new Icon(s) : SystemIcons.Application;
    }

    /// <summary>Theme before the page loads, so the first frame already has the right colours.</summary>
    static bool InitialDark()
    {
        switch (Settings.GetString("theme", "system"))
        {
            case "dark": return true;
            case "light": return false;
        }
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int light || light == 0;
        }
        catch { return true; }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyTitleBar();
    }

    void ApplyTitleBar()
    {
        try
        {
            var on = _dark ? 1 : 0;
            if (Native.DwmSetWindowAttribute(Handle, 20, ref on, 4) != 0) Native.DwmSetWindowAttribute(Handle, 19, ref on, 4);
            var bg = _dark ? DarkBackground : LightBackground;
            var caption = bg.R | (bg.G << 8) | (bg.B << 16);
            Native.DwmSetWindowAttribute(Handle, 35, ref caption, 4);   // Windows 11: caption colour
            var text = _dark ? 0x00F0E6E6 : 0x002A1F1B;
            Native.DwmSetWindowAttribute(Handle, 36, ref text, 4);
        }
        catch { }
        ApplyMiniFrame();
    }

    // ------------------------------------------------------------------ IWindowHost (called from worker threads)

    public void SetTheme(bool dark) => OnUi(() =>
    {
        if (_dark == dark) return;
        _dark = dark;
        BackColor = dark ? DarkBackground : LightBackground;
        _web.DefaultBackgroundColor = BackColor;
        _splash.SetTheme(dark, BackColor);
        ApplyTitleBar();
        // Windows 10 only repaints the non-client area on activation changes.
        if (IsHandleCreated) Native.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0010 | 0x0020);
    });

    public void SetMini(bool on) => OnUi(() => SetMiniCore(on));

    public void SetTopMost(bool on) => OnUi(() => { if (_mini) TopMost = on; });

    /// <summary>Fallback drag for the borderless mini window when the runtime has no app-region support.</summary>
    public void BeginDrag() => OnUi(() =>
    {
        if (!_mini || (MouseButtons & MouseButtons.Left) == 0) return;
        Native.ReleaseCapture();
        Native.SendMessage(Handle, 0x00A1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
    });

    /// <summary>Something needs an answer now: come up even from the tray.</summary>
    public void Attention() => OnUi(ShowFromTray);

    public void Minimize() => OnUi(() => WindowState = FormWindowState.Minimized);

    public void CloseWindow() => OnUi(Close);

    protected override void WndProc(ref Message m)
    {
        // The mini window's drag area acts as a caption: never let a double-click or SC_MAXIMIZE maximize it.
        if (_mini && (m.Msg == 0x00A3 /* WM_NCLBUTTONDBLCLK */ || (m.Msg == 0x0112 /* WM_SYSCOMMAND */ && ((int)m.WParam & 0xFFF0) == 0xF030)))
            return;
        base.WndProc(ref m);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            if (_mini) cp.Style |= 0x00020000; // WS_MINIMIZEBOX: taskbar click still minimizes the borderless mini window
            return cp;
        }
    }

    /// <summary>Windows 11 rounds and outlines the borderless mini window; Windows 10 ignores these attributes.</summary>
    void ApplyMiniFrame()
    {
        if (!IsHandleCreated) return;
        try
        {
            var corner = _mini ? 2 : 0;           // DWMWCP_ROUND : DWMWCP_DEFAULT
            Native.DwmSetWindowAttribute(Handle, 33, ref corner, 4);
            var border = !_mini ? unchecked((int)0xFFFFFFFF) : _dark ? 0x00502E2A : 0x00E0DAD6;
            Native.DwmSetWindowAttribute(Handle, 34, ref border, 4);
        }
        catch { }
    }

    void OnUi(Action work)
    {
        if (IsDisposed) return;
        if (InvokeRequired) { try { BeginInvoke(work); } catch (InvalidOperationException) { } }
        else work();
    }

    /// <summary>Tray menu path: change mode here and tell the page.</summary>
    void ToggleMiniFromHost(bool on)
    {
        if (on == _mini) return;
        Settings.Set("mini", on);
        SetMiniCore(on);
        if (_ready) _bridge?.Emit("mini", on);
    }

    Point? _miniLocation;

    void SetMiniCore(bool on)
    {
        if (on == _mini) return;
        SuspendLayout();
        if (on)
        {
            _normalMaximized = WindowState == FormWindowState.Maximized;
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            _normalBounds = Bounds;
            _mini = true;
            MinimumSize = Size.Empty;
            MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.None;
            ClientSize = new Size((int)(MiniWidth * _scale), (int)(MiniHeight * _scale));
            Location = MiniLocation();
            TopMost = Settings.GetBool("miniTop");
        }
        else
        {
            SaveMiniLocation();
            _mini = false;
            TopMost = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimumSize = _minNormal;
            if (_normalBounds.Width > 0) Bounds = _normalBounds;
            if (_normalMaximized) WindowState = FormWindowState.Maximized;
        }
        _miniItem.Text = _mini ? "完整界面" : "迷你模式";
        ResumeLayout(true);
        UpdateStyles();
        ApplyMiniFrame();
    }

    Point MiniLocation()
    {
        var x = (int)Settings.GetNumber("miniX", -1);
        var y = (int)Settings.GetNumber("miniY", -1);
        var saved = new Rectangle(x, y, Width, Height);
        foreach (var screen in Screen.AllScreens)
            if (x >= 0 && y >= 0 && screen.WorkingArea.Contains(saved)) return saved.Location;
        var area = Screen.FromRectangle(_normalBounds.Width > 0 ? _normalBounds : Bounds).WorkingArea;
        var margin = (int)(16 * _scale);
        return new Point(area.Right - Width - margin, area.Bottom - Height - margin);
    }

    void SaveMiniLocation()
    {
        if (_miniLocation is not { } p) return;
        try
        {
            Settings.Set("miniX", (double)p.X);
            Settings.Set("miniY", (double)p.Y);
        }
        catch { }
    }

    WebView2 NewWebView() => new() { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };

    static async Task<T> Within<T>(Task<T> task, int ms, string stage)
    {
        if (await Task.WhenAny(task, Task.Delay(ms)) == task) return await task;
        _ = task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        throw new TimeoutException($"{stage}超过 {ms / 1000} 秒没有响应");
    }

    /// <summary>Brings the UI up. A failed or silent first attempt is retried once by itself with a fresh profile and an inline page.</summary>
    async Task StartUiAsync()
    {
        _ready = false;
        _splash.Visible = true;
        _splash.BringToFront();
        while (!IsDisposed)
        {
            _attempt++;
            var generation = ++_generation;
            _splash.Busy(_attempt == 1 ? "首次启动较慢，请稍等…" : "正在用干净的缓存重新加载…");
            string problem;
            try
            {
                await InitWebAsync(generation, fresh: _attempt > 1);
                for (var waited = 0; waited < PageTimeoutMs && !_ready && generation == _generation && !IsDisposed; waited += 100) await Task.Delay(100);
                if (_ready || generation != _generation || IsDisposed) return;
                problem = $"页面在 {PageTimeoutMs / 1000} 秒内没有完成加载";
                StartupLog.Step("超时：" + problem);
            }
            catch (Exception ex) when (ex is WebView2RuntimeNotFoundException || ex.InnerException is WebView2RuntimeNotFoundException)
            {
                StartupLog.Fail("没有 WebView2 运行时", ex);
                _splash.Trouble("缺少 Microsoft Edge WebView2 运行时。安装后点“重试”即可。");
                if (MessageBox.Show(this, "本工具的界面需要 Microsoft Edge WebView2 运行时（Windows 11 自带，Windows 10 通常已随 Edge 安装）。\n\n是否打开微软官方下载页面？",
                        "缺少 WebView2 运行时", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) == DialogResult.Yes)
                    System.Diagnostics.Process.Start("https://developer.microsoft.com/microsoft-edge/webview2/");
                return;
            }
            catch (Exception ex)
            {
                if (generation != _generation || IsDisposed) return;
                StartupLog.Fail("界面初始化", ex);
                problem = (string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message.TrimEnd('。', '.')) + $"（0x{ex.HResult:X8}）";
            }
            if (_attempt == 1) { ActivityLog.Warn("界面首次加载失败，正在自动重试", problem); continue; }
            ActivityLog.Error("界面加载失败", problem);
            if (_mini) SetMiniCore(false); // the borderless window has no controls of its own yet
            _splash.Trouble(problem + "。\n\n可以点“重试”；如果仍然不行，把启动日志发给开发者就能定位。\n托盘图标仍可使用，右键可退出。");
            return;
        }
    }

    async Task InitWebAsync(int generation, bool fresh)
    {
        if (fresh)
        {
            // A half-initialised control cannot be reused; replace it.
            var old = _web;
            _web = NewWebView();
            Controls.Add(_web);
            _splash.BringToFront();
            Controls.Remove(old);
            try { old.Dispose(); } catch (Exception ex) { StartupLog.Fail("释放旧界面", ex); }
        }
        if (!_loaderSet)
        {
            var loader = EmbeddedAssemblies.ExtractNativeLoader();
            CoreWebView2Environment.SetLoaderDllFolderPath(loader);
            _loaderSet = true;
            StartupLog.Step("WebView2 加载器：" + loader);
        }
        StartupLog.Step("WebView2 运行时版本：" + CoreWebView2Environment.GetAvailableBrowserVersionString());

        var folder = fresh ? "WebView2-" + DateTime.Now.ToString("yyyyMMddHHmmss") : Settings.GetString("webviewFolder", "WebView2");
        StartupLog.Step($"第 {_attempt} 次尝试，缓存目录 {folder}");
        var env = await Within(CoreWebView2Environment.CreateAsync(null, AppPaths.Sub(folder), DevOptions()), StageTimeoutMs, "创建 WebView2 环境");
        StartupLog.Step("WebView2 环境已创建");
        await Within(EnsureCore(_web, env), StageTimeoutMs, "创建 WebView2 控件");
        if (generation != _generation || IsDisposed) return;
        StartupLog.Step("WebView2 控件已就绪");
        ConfigureWeb(_web.CoreWebView2, generation, inline: fresh);
        if (fresh) Settings.Set("webviewFolder", folder); // keep using the one that worked
        CleanOldProfiles(folder);
    }

    /// <summary>Automated tests drive the page through this port. Only with --dev.</summary>
    CoreWebView2EnvironmentOptions? DevOptions() =>
        _dev && int.TryParse(Environment.GetEnvironmentVariable("ODFS_DEBUG_PORT"), out var port) ? new CoreWebView2EnvironmentOptions("--remote-debugging-port=" + port) : null;

    static async Task<bool> EnsureCore(WebView2 web, CoreWebView2Environment env)
    {
        await web.EnsureCoreWebView2Async(env);
        return true;
    }

    static void CleanOldProfiles(string keep) => Task.Run(() =>
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(AppPaths.Data, "WebView2*"))
                if (!string.Equals(Path.GetFileName(dir), keep, StringComparison.OrdinalIgnoreCase))
                    try { Directory.Delete(dir, true); } catch { /* still in use */ }
        }
        catch { }
    });

    static string? UiText(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui/" + name);
        if (s == null) return null;
        using var r = new StreamReader(s, System.Text.Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>The whole UI as one document: does not depend on request interception.</summary>
    static string InlinePage(string query)
    {
        var logo = "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(UiText("logo.svg") ?? ""));
        return UiText("index.html")!
            .Replace("<link rel=\"stylesheet\" href=\"app.css\">", "<style>" + UiText("app.css") + "</style>")
            .Replace("<script src=\"app.js\"></script>", "<script>window.__BOOT_QUERY__='" + query + "';window.__LOGO__='" + logo + "'</script><script>" + UiText("app.js") + "</script>")
            .Replace("src=\"logo.svg\"", "src=\"" + logo + "\"");
    }

    void ConfigureWeb(CoreWebView2 core, int generation, bool inline)
    {
        core.Settings.AreDevToolsEnabled = _dev;
        core.Settings.AreDefaultContextMenusEnabled = _dev;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = _dev;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        // Lets CSS `app-region: drag` move the borderless mini window (WebView2 runtime 123+); older runtimes use window.drag.
        try { core.Settings.IsNonClientRegionSupportEnabled = true; } catch { }
        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => ServeResource(core, e);
        core.ProcessFailed += (_, e) => OnProcessFailed(core, generation, e);
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri) { UseShellExecute = true });
        };
        core.NavigationStarting += (_, e) =>
        {
            var allowed = e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)
                || (inline && !_ready && (e.Uri.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase) || e.Uri == "about:blank"));
            if (!allowed) e.Cancel = true;
        };
        core.NavigationCompleted += (_, e) => StartupLog.Step(e.IsSuccess ? "页面已加载，等待界面就绪" : "页面加载失败：" + e.WebErrorStatus);

        var bridge = EnsureBridge();
        core.WebMessageReceived += (_, e) =>
        {
            try { bridge.Handle(e.WebMessageAsJson); }
            catch (Exception ex) { ActivityLog.Error("界面消息无法处理", ex.Message); }
        };
        // Theme/mode go along so the page's first frame matches the window (the resource handler ignores the query).
        var query = "?theme=" + (_dark ? "dark" : "light") + "&mini=" + (_mini ? "1" : "0") + "&win11=" + (SystemInfo.Build() >= 22000 ? "1" : "0");
        StartupLog.Step(inline ? "加载内联页面" : "加载页面");
        if (inline) core.NavigateToString(InlinePage(query));
        else core.Navigate(Origin + "index.html" + query);
    }

    static void ServeResource(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
            if (path.Length == 0) path = "index.html";
            using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("ui/" + path);
            if (resource == null)
            {
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
                return;
            }
            var type = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".html" => "text/html; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".svg" => "image/svg+xml",
                ".png" => "image/png",
                _ => "application/octet-stream",
            };
            var stream = new MemoryStream();
            resource.CopyTo(stream);
            stream.Position = 0;
            e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK",
                "Content-Type: " + type + "\r\nCache-Control: no-store\r\nContent-Security-Policy: default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'");
        }
        catch (Exception ex) { StartupLog.Fail("读取界面资源 " + e.Request.Uri, ex); }
    }

    void OnProcessFailed(CoreWebView2 core, int generation, CoreWebView2ProcessFailedEventArgs e)
    {
        StartupLog.Step($"WebView2 进程异常：{e.ProcessFailedKind} / {e.Reason}");
        if (generation != _generation || _exiting) return;
        var fatal = e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited;
        var page = e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive;
        if (!fatal && !page) return; // GPU/utility processes restart by themselves
        if (!_ready) return;         // the start-up wait already covers it
        ActivityLog.Warn("界面进程意外退出，正在恢复", e.ProcessFailedKind.ToString());
        if (++_crashes > 3)
        {
            _ready = false;
            _generation++;
            if (_mini) SetMiniCore(false);
            _splash.Trouble("界面进程多次意外退出。可以点“重试”，或把启动日志发给开发者。");
            _splash.Visible = true;
            _splash.BringToFront();
            return;
        }
        // Recreating the control from inside its own event is not allowed.
        BeginInvoke(new Action(() => _ = StartUiAsync()));
    }

    /// <summary>First sign of life from the page.</summary>
    public void UiReady() => OnUi(() =>
    {
        if (_ready) return;
        _ready = true;
        _splash.Visible = false;
        StartupLog.Step("界面就绪");
        if (_web.CanFocus) _web.Focus();
    });

    void Post(string json)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                try { _web.CoreWebView2?.PostWebMessageAsJson(json); }
                catch (Exception ex) { StartupLog.Fail("向界面发送消息", ex); }
            }));
        }
        catch (Exception) { /* window is closing */ }
    }

    object? RunOnUi(Func<object?> work) => Invoke(work);

    void Send(string action)
    {
        if (_ready) _bridge?.Emit("tray", action);
    }

    void Notify(string title, string text)
    {
        if (IsDisposed) return;
        BeginInvoke(new Action(() =>
        {
            if (!Visible || WindowState == FormWindowState.Minimized || !ContainsFocus)
                _tray.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);
            _bridge?.Emit("toast", new System.Collections.Generic.Dictionary<string, object?> { ["title"] = title, ["text"] = text });
        }));
    }

    public void ShowFromTray()
    {
        if (InvokeRequired) { BeginInvoke(new Action(ShowFromTray)); return; }
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        Native.SetForegroundWindow(Handle);
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing && Settings.GetBool("minimizeToTray"))
        {
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(3000, "仍在后台运行", "OneDrive 强制同步工具已最小化到通知区域。右键图标可退出。", ToolTipIcon.Info);
            return;
        }
        if (!_exiting && _bridge?.Busy == true && e.CloseReason == CloseReason.UserClosing)
        {
            if (MessageBox.Show(this, "维护操作仍在进行，现在退出可能让 OneDrive 停在未启动状态。确定退出吗？", "确认退出",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
        }
        if (_mini) SaveMiniLocation();
        _bridge?.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
    }
}
