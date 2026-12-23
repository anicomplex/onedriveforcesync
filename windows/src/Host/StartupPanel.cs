using System;
using System.Drawing;
using System.Windows.Forms;

namespace OneDriveForceSync.Host;

/// <summary>Native cover shown until the web UI reports it is alive. Works even when WebView2 does not.</summary>
internal sealed class StartupPanel : Panel
{
    readonly Label _title, _detail;
    readonly FlowLayoutPanel _buttons;
    readonly float _scale;

    public event Action? Retry;
    public event Action? OpenLog;

    public StartupPanel(float scale, Icon icon)
    {
        _scale = scale;
        Dock = DockStyle.Fill;
        var font = SystemFonts.MessageBoxFont;
        _title = new Label { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Font = new Font(font.FontFamily, 13f, FontStyle.Bold) };
        _detail = new Label { AutoSize = false, TextAlign = ContentAlignment.TopCenter, Font = new Font(font.FontFamily, 9.5f) };
        _buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Visible = false, BackColor = Color.Transparent };
        _buttons.Controls.Add(MakeButton("重试", () => Retry?.Invoke()));
        _buttons.Controls.Add(MakeButton("打开启动日志", () => OpenLog?.Invoke()));
        Controls.Add(_title);
        Controls.Add(_detail);
        Controls.Add(_buttons);
        Busy("正在启动…");
    }

    Button MakeButton(string text, Action click)
    {
        var b = new Button { Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, Padding = new Padding(S(10), S(4), S(10), S(4)), Margin = new Padding(S(6)), Font = new Font(SystemFonts.MessageBoxFont.FontFamily, 9.5f) };
        b.Click += (_, _) => click();
        return b;
    }

    int S(int v) => (int)(v * _scale);

    public void SetTheme(bool dark, Color background)
    {
        BackColor = background;
        _title.ForeColor = dark ? Color.FromArgb(238, 240, 255) : Color.FromArgb(27, 31, 42);
        _detail.ForeColor = dark ? Color.FromArgb(154, 163, 212) : Color.FromArgb(91, 100, 116);
        foreach (Control c in _buttons.Controls)
        {
            c.ForeColor = _title.ForeColor;
            ((Button)c).FlatAppearance.BorderColor = _detail.ForeColor;
        }
    }

    public void Busy(string detail)
    {
        _title.Text = "正在打开界面";
        _detail.Text = detail;
        _buttons.Visible = false;
        PerformLayout();
    }

    public void Trouble(string detail)
    {
        _title.Text = "界面没有正常打开";
        _detail.Text = detail;
        _buttons.Visible = true;
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_buttons == null) return; // base constructor
        var w = Math.Max(0, ClientSize.Width - S(40));
        var titleH = S(34);
        var detailH = _buttons.Visible ? S(110) : S(44);
        var total = titleH + detailH + (_buttons.Visible ? _buttons.Height : 0);
        var top = Math.Max(S(8), (ClientSize.Height - total) / 2);
        _title.SetBounds(S(20), top, w, titleH);
        _detail.SetBounds(S(20), top + titleH, w, detailH);
        _buttons.Location = new Point(Math.Max(0, (ClientSize.Width - _buttons.Width) / 2), top + titleH + detailH);
    }
}
