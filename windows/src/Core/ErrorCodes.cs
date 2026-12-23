using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace OneDriveForceSync.Core;

public sealed class ErrorFix
{
    /// <summary>An action id of the UI, or "url:…" / "copy:…".</summary>
    public string Act { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class ErrorInfo
{
    public string Code { get; set; } = "";
    public string Title { get; set; } = "";
    public string Cause { get; set; } = "";
    /// <summary>microsoft: documented by Microsoft · windows: Windows' own text · community: reported by users · unknown</summary>
    public string Source { get; set; } = "unknown";
    public string? Url { get; set; }
    /// <summary>Windows' own wording for system errors, in the language of this PC.</summary>
    public string? SystemText { get; set; }
    public string? Constant { get; set; }
    public List<ErrorFix> Fixes { get; } = new();
}

/// <summary>
/// Explains OneDrive error codes. Only codes with a traceable meaning are listed; everything else is reported as unknown
/// instead of guessed. 0x8007xxxx codes wrap a Windows error, which the PC itself can put into words.
/// </summary>
public static class ErrorCodes
{
    public const string OfficialList = "https://support.microsoft.com/office/what-do-the-onedrive-error-codes-mean-f7a68338-e540-4ebf-ad5d-56c5633acded";
    const string Learn = "https://learn.microsoft.com/troubleshoot/sharepoint/sync/";

    sealed class Entry
    {
        public string Title = "", Cause = "", Source = "", Url = OfficialList;
        public string? Constant;
        public string[] Fixes = Array.Empty<string>();
    }

    static readonly Dictionary<string, string> Labels = new()
    {
        ["netProbe"] = "测试网络",
        ["clientStart"] = "启动 OneDrive",
        ["clientRestart"] = "重启 OneDrive",
        ["clientReset"] = "重置 OneDrive",
        ["clientOpen"] = "打开 OneDrive 登录",
        ["clearCredentials"] = "清除缓存凭据",
        ["scanFiles"] = "扫描文件问题",
        ["pendingScan"] = "找出卡住的文件",
        ["openSpace"] = "分析空间占用",
        ["url:ms-settings:workplace"] = "打开“访问工作或学校”",
        ["url:ms-settings:windowsupdate"] = "检查 Windows 更新",
        ["url:ms-settings:network-proxy"] = "打开代理设置",
        ["url:https://account.microsoft.com/"] = "打开 Microsoft 账户",
        ["copy:sfc /scannow"] = "复制命令 sfc /scannow",
    };

    static readonly Dictionary<uint, Entry> Known = Build();

    static Dictionary<uint, Entry> Build()
    {
        var d = new Dictionary<uint, Entry>();
        void Add(Entry e, params uint[] codes) { foreach (var c in codes) d[c] = e; }
        void Win(uint win32, string constant, string title, string cause, params string[] fixes) =>
            d[0x80070000 | win32] = new Entry { Title = title, Cause = cause, Source = "windows", Constant = constant, Fixes = fixes };

        Add(new Entry
        {
            Title = "OneDrive 连不上云端", Source = "microsoft", Url = Learn + "error-0x8004de40-in-onedrive",
            Cause = "通常是网络不通，或代理、防火墙、VPN 拦住了连接；TLS 设置过旧也会这样。",
            Fixes = new[] { "netProbe", "url:ms-settings:network-proxy", "clientReset" },
        }, 0x8004de40, 0x8004de88);
        Add(new Entry
        {
            Title = "登录的账户不对", Source = "microsoft", Url = Learn + "sign-into-onedrive-error-0x8004de85-or-0x8004de8a",
            Cause = "找不到这个账户，或把个人账户和工作/学校账户弄混了。工作账户还需要管理员分配 OneDrive 许可证。",
            Fixes = new[] { "clientOpen", "clientReset" },
        }, 0x8004de85, 0x8004de8a);
        Add(new Entry
        {
            Title = "本机缓存了多个身份，登录冲突", Source = "microsoft", Url = Learn + "sign-into-onedrive-error-0x8004dec5",
            Cause = "旧的登录信息和现在的账户冲突。先清除 OneDrive 缓存凭据再登录；仍然不行时，按微软文档清理 Office 的身份缓存。",
            Fixes = new[] { "clearCredentials", "clientOpen" },
        }, 0x8004dec5);
        Add(new Entry
        {
            Title = "登录时文件夹或笔记本冲突", Source = "microsoft", Url = Learn + "sign-into-onedrive-error-0x8004def4",
            Cause = "文件夹重名，或 OneNote 笔记本没有经过 OneNote 就直接被同步。",
            Fixes = new[] { "scanFiles", "clientReset" },
        }, 0x8004def4);
        Add(new Entry
        {
            Title = "OneDrive 还没有设置完成", Source = "microsoft",
            Cause = "设置中途停下了，或工作账户的 OneDrive 尚未开通。打开 OneDrive 把设置走完。",
            Fixes = new[] { "clientOpen", "clientReset" },
        }, 0x8004de90);
        Add(new Entry
        {
            Title = "Microsoft 账户密码最近改过", Source = "microsoft",
            Cause = "本机还在用旧的登录信息，需要用新密码重新登录。",
            Fixes = new[] { "clearCredentials", "clientOpen", "url:https://account.microsoft.com/" },
        }, 0x8004de96);
        Add(new Entry
        {
            Title = "Windows 系统文件可能损坏", Source = "microsoft",
            Cause = "微软建议用系统文件检查器修复：以管理员身份打开终端，运行 sfc /scannow。",
            Fixes = new[] { "copy:sfc /scannow", "url:ms-settings:windowsupdate" },
        }, 0x8004dea3);
        Add(new Entry
        {
            Title = "代理要求登录", Source = "community",
            Cause = "OneDrive 不支持需要用户名和密码的代理。换一个网络，或让 OneDrive 绕过代理。",
            Fixes = new[] { "url:ms-settings:network-proxy", "netProbe", "clientReset" },
        }, 0x8004de44);
        Add(new Entry
        {
            Title = "登录信息冲突", Source = "community",
            Cause = "多见于 Windows 里绑定了另一个工作或学校账户，或缓存的凭据已失效。",
            Fixes = new[] { "clearCredentials", "url:ms-settings:workplace", "clientOpen" },
        }, 0x8004de69);
        Add(new Entry
        {
            Title = "登录组件异常", Source = "community",
            Cause = "用户反馈的有效做法：取消链接后用正确的账户重新登录，仍不行就重装 OneDrive。",
            Fixes = new[] { "clientOpen", "clientReset" },
        }, 0x8004de80, 0x8004de86);

        Add(new Entry
        {
            Title = "OneDrive 没有运行，打不开云端文件", Source = "microsoft", Url = Learn + "copy-files-error-0x8007016a", Constant = "ERROR_CLOUD_FILE_PROVIDER_NOT_RUNNING",
            Cause = "文件内容还在云端，需要 OneDrive 运行才能下载。启动它再试；仍出错就重置，并安装待处理的 Windows 更新。",
            Fixes = new[] { "clientStart", "clientReset", "url:ms-settings:windowsupdate" },
        }, 0x8007016a);
        Add(new Entry
        {
            Title = "OneDrive 意外退出了", Source = "microsoft", Constant = "ERROR_CLOUD_FILE_PROVIDER_TERMINATED",
            Cause = "下载或打开云端文件的过程中 OneDrive 停止了。微软建议重置，不会丢失数据。",
            Fixes = new[] { "clientRestart", "clientReset" },
        }, 0x80070194);

        Win(377, "ERROR_CLOUD_FILE_NOT_IN_SYNC", "文件还没有同步完", "本地有改动没上传，所以现在不能释放空间。", "pendingScan", "clientRestart");
        Win(386, "ERROR_CLOUD_FILE_AUTHENTICATION_FAILED", "云端拒绝了登录信息", "登录已过期或失效，需要重新登录 OneDrive。", "clientOpen", "clearCredentials");
        Win(387, "ERROR_CLOUD_FILE_INSUFFICIENT_RESOURCES", "系统资源不足", "内存或磁盘空间不够，无法完成云端文件操作。", "openSpace", "clientRestart");
        Win(388, "ERROR_CLOUD_FILE_NETWORK_UNAVAILABLE", "网络不可用", "下载云端文件时没有网络。", "netProbe");
        Win(389, "ERROR_CLOUD_FILE_UNSUCCESSFUL", "云端操作没有成功", "OneDrive 没能完成这次下载或上传，但没有给出具体原因。先测试网络，再重启 OneDrive 重试。", "netProbe", "clientRestart", "clientReset");
        Win(390, "ERROR_CLOUD_FILE_NOT_UNDER_SYNC_ROOT", "文件不在同步文件夹里", "这个操作只对 OneDrive 文件夹里的文件有效。");
        Win(391, "ERROR_CLOUD_FILE_IN_USE", "云端文件正在使用", "另一个程序正开着它，关闭后重试。", "pendingScan");
        Win(392, "ERROR_CLOUD_FILE_PINNED", "文件设为“始终保留在此设备上”", "要释放空间，先取消“始终保留”。", "openSpace");
        Win(395, "ERROR_CLOUD_FILE_ACCESS_DENIED", "没有访问权限", "云端文件拒绝访问。可能是共享权限变了，或登录的不是有权限的账户。", "clientOpen");
        Win(396, "ERROR_CLOUD_FILE_INCOMPATIBLE_HARDLINKS", "文件有硬链接", "OneDrive 文件夹里的硬链接文件不能按需下载。把它复制成普通文件再同步。", "scanFiles");
        Win(398, "ERROR_CLOUD_FILE_REQUEST_CANCELED", "操作被取消", "通常是下载被手动取消，重新打开文件即可。");
        Win(426, "ERROR_CLOUD_FILE_REQUEST_TIMEOUT", "云端没有及时响应", "网络太慢，或 OneDrive 卡住了。", "netProbe", "clientRestart");
        Win(5, "ERROR_ACCESS_DENIED", "没有权限", "文件是只读的，或当前用户没有权限。", "pendingScan");
        Win(32, "ERROR_SHARING_VIOLATION", "文件正被另一个程序使用", "关闭正在使用它的程序后，OneDrive 会自动继续。", "pendingScan");
        Win(33, "ERROR_LOCK_VIOLATION", "文件的一部分被锁住", "关闭正在使用它的程序后重试。", "pendingScan");
        Win(112, "ERROR_DISK_FULL", "磁盘满了", "本机空间不足，OneDrive 无法下载。释放一些空间后会继续。", "openSpace");
        Win(123, "ERROR_INVALID_NAME", "文件名不合规", "名称里有不允许的字符，改名后才能同步。", "scanFiles");
        Win(206, "ERROR_FILENAME_EXCED_RANGE", "路径太长", "文件夹层级太深或名称太长，缩短后才能同步。", "scanFiles");
        return d;
    }

    static readonly Regex Hex = new(@"(?<![0-9a-z])(?:0x)?([0-9a-f]{8})(?![0-9a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Signed = new(@"(?<![\w.-])-(\d{9,10})(?![\w.])", RegexOptions.CultureInvariant);

    /// <summary>Finds every code in the pasted text: 0x8004de40, 8004DE40 or the signed decimal form -2147164608.</summary>
    public static List<uint> Extract(string text)
    {
        var found = new List<(int at, uint code)>();
        foreach (Match m in Hex.Matches(text ?? ""))
        {
            var code = uint.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            // Without 0x an 8-digit number may be a date or an id; failure codes start with 8, C or 0xE.
            var prefixed = m.Value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            if (prefixed ? code != 0 : (code & 0xFFF00000) is 0x80000000 or 0x80100000 or 0x80200000 || (code & 0xF0000000) == 0xC0000000 && m.Value.Any(char.IsLetter)) found.Add((m.Index, code));
        }
        foreach (Match m in Signed.Matches(text ?? ""))
            if (long.TryParse("-" + m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= int.MinValue) found.Add((m.Index, unchecked((uint)(int)n)));
        return found.OrderBy(f => f.at).Select(f => f.code).Distinct().Take(10).ToList();
    }

    /// <param name="systemText">Asks Windows to describe a Win32 error; null when it has no text for it.</param>
    public static ErrorInfo Explain(uint code, Func<int, string?>? systemText = null)
    {
        var info = new ErrorInfo { Code = "0x" + code.ToString("x8", CultureInfo.InvariantCulture) };
        var isWin32 = (code & 0xFFFF0000) == 0x80070000;
        if (isWin32) info.SystemText = systemText?.Invoke((int)(code & 0xFFFF));
        if (Known.TryGetValue(code, out var e))
        {
            info.Title = e.Title;
            info.Cause = e.Cause;
            info.Source = e.Source;
            info.Constant = e.Constant;
            info.Url = e.Source == "windows" ? null : e.Url;
            foreach (var f in e.Fixes) info.Fixes.Add(new ErrorFix { Act = f, Label = Labels[f] });
            return info;
        }
        if (isWin32 && !string.IsNullOrWhiteSpace(info.SystemText))
        {
            info.Title = info.SystemText!.Trim();
            info.Cause = $"这是 Windows 的 {code & 0xFFFF} 号错误，上面是系统自己的说明。";
            info.Source = "windows";
            info.SystemText = null;
        }
        else
        {
            info.Title = "没有查到可靠的说明";
            info.Cause = (code & 0xFFFF0000) == 0x80040000
                ? "这类代码由 OneDrive 自己定义，多数出现在登录或连接时。可以先测试网络，再重启 OneDrive；微软的官方列表里可能有它。"
                : "这个代码不在本工具的列表里，也不是 Windows 的常见错误。可以查看微软的官方列表。";
            info.Url = OfficialList;
        }
        foreach (var f in new[] { "netProbe", "clientRestart" }) info.Fixes.Add(new ErrorFix { Act = f, Label = Labels[f] });
        return info;
    }

    public static IEnumerable<uint> AllKnown => Known.Keys;
}
