using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace OneDriveForceSync.Win;

internal sealed class EndpointResult
{
    public string Host { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Ok { get; set; }
    public double DnsMs { get; set; }
    public double TotalMs { get; set; }
    public string? Address { get; set; }
    public int? HttpStatus { get; set; }
    public string? Error { get; set; }
    public bool ViaProxy { get; set; }
}

internal sealed class NetworkReport
{
    public List<EndpointResult> Endpoints { get; set; } = new();
    public bool? Metered { get; set; }
    public string? CostDetail { get; set; }
    public string? Proxy { get; set; }
    public string? ProxyScript { get; set; }
    public double? ClockSkewSeconds { get; set; }
    public bool Online { get; set; }
}

internal static class NetworkProbe
{
    static NetworkProbe()
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
    }

    public static List<(string host, string label)> Endpoints(IEnumerable<AccountInfo>? accounts)
    {
        var list = new List<(string, string)>
        {
            ("login.live.com", "个人账户登录"),
            ("login.microsoftonline.com", "工作/学校账户登录"),
            ("onedrive.live.com", "OneDrive 网页"),
            ("api.onedrive.com", "OneDrive 同步接口"),
            ("graph.microsoft.com", "Microsoft Graph"),
            ("g.live.com", "客户端更新检查"),
            ("oneclient.sfx.ms", "客户端更新下载"),
        };
        if (accounts != null)
        {
            foreach (var a in accounts)
            {
                if (Uri.TryCreate(a.ServiceEndpoint ?? "", UriKind.Absolute, out var uri) && uri.Host.EndsWith(".sharepoint.com", StringComparison.OrdinalIgnoreCase)
                    && !list.Any(x => x.Item1 == uri.Host))
                    list.Add((uri.Host, "SharePoint 租户（" + (a.TenantName ?? a.Id) + "）"));
            }
        }
        return list;
    }

    public static NetworkReport Run(IEnumerable<AccountInfo>? accounts, int timeoutMs = 7000)
    {
        var report = new NetworkReport();
        var proxy = WebRequest.GetSystemWebProxy();
        var tasks = Endpoints(accounts).Select(e => Task.Run(() => Probe(e.host, e.label, timeoutMs, proxy, report))).ToArray();
        Task.WaitAll(tasks);
        report.Endpoints = tasks.Select(t => t.Result).ToList();
        report.Online = report.Endpoints.Any(e => e.Ok);
        (report.Metered, report.CostDetail) = GetCost();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key?.GetValue("ProxyEnable") is int enabled && enabled == 1) report.Proxy = key.GetValue("ProxyServer") as string;
            report.ProxyScript = key?.GetValue("AutoConfigURL") as string;
        }
        catch { }
        return report;
    }

    static EndpointResult Probe(string host, string label, int timeoutMs, IWebProxy proxy, NetworkReport report)
    {
        var r = new EndpointResult { Host = host, Label = label };
        var total = Stopwatch.StartNew();
        try
        {
            var dns = Stopwatch.StartNew();
            var addresses = Dns.GetHostAddresses(host);
            r.DnsMs = Math.Round(dns.Elapsed.TotalMilliseconds, 1);
            r.Address = addresses.FirstOrDefault()?.ToString();
        }
        catch (Exception ex)
        {
            r.Error = "DNS 解析失败：" + ex.Message;
            r.TotalMs = Math.Round(total.Elapsed.TotalMilliseconds, 1);
            return r;
        }
        var uri = new Uri("https://" + host + "/");
        try { r.ViaProxy = !proxy.IsBypassed(uri) && proxy.GetProxy(uri) != uri; } catch { }
        try
        {
            var req = (HttpWebRequest)WebRequest.Create(uri);
            req.Method = "HEAD";
            req.Timeout = timeoutMs;
            req.ReadWriteTimeout = timeoutMs;
            req.AllowAutoRedirect = false;
            req.UserAgent = "OneDriveForceSync-Diagnostics";
            req.Proxy = proxy;
            using var resp = (HttpWebResponse)req.GetResponse();
            Finish(r, resp, report);
        }
        catch (WebException ex) when (ex.Response is HttpWebResponse resp)
        {
            using (resp) Finish(r, resp, report);
        }
        catch (WebException ex)
        {
            r.Error = ex.Status switch
            {
                WebExceptionStatus.Timeout => "连接超时",
                WebExceptionStatus.TrustFailure => "证书校验失败（可能被代理/安全软件拦截）",
                WebExceptionStatus.SecureChannelFailure => "TLS 握手失败",
                WebExceptionStatus.ConnectFailure => "无法建立连接",
                WebExceptionStatus.ProxyNameResolutionFailure => "代理服务器无法解析",
                _ => ex.Message,
            };
        }
        catch (Exception ex) { r.Error = ex.Message; }
        r.TotalMs = Math.Round(total.Elapsed.TotalMilliseconds, 1);
        return r;
    }

    static void Finish(EndpointResult r, HttpWebResponse resp, NetworkReport report)
    {
        r.Ok = true;
        r.HttpStatus = (int)resp.StatusCode;
        var date = resp.Headers["Date"];
        if (date != null && DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var server))
        {
            var skew = (DateTime.UtcNow - server).TotalSeconds;
            lock (report)
            {
                if (report.ClockSkewSeconds == null || Math.Abs(skew) < Math.Abs(report.ClockSkewSeconds.Value)) report.ClockSkewSeconds = Math.Round(skew, 1);
            }
        }
    }

    /// <summary>Metered/roaming state via Network List Manager (OneDrive pauses on metered networks by default).</summary>
    public static (bool?, string?) GetCost()
    {
        try
        {
            var manager = (INetworkCostManager)new NetworkListManagerClass();
            manager.GetCost(out var cost, IntPtr.Zero);
            Marshal.ReleaseComObject(manager);
            const uint Fixed = 0x2, Variable = 0x4, OverLimit = 0x10000, Roaming = 0x40000, Approaching = 0x80000;
            var parts = new List<string>();
            if ((cost & Fixed) != 0) parts.Add("固定流量套餐");
            if ((cost & Variable) != 0) parts.Add("按流量计费");
            if ((cost & Roaming) != 0) parts.Add("漫游");
            if ((cost & OverLimit) != 0) parts.Add("已超出流量上限");
            else if ((cost & Approaching) != 0) parts.Add("接近流量上限");
            var metered = (cost & (Fixed | Variable | Roaming | OverLimit)) != 0;
            return (metered, parts.Count == 0 ? "不计流量" : string.Join("、", parts));
        }
        catch { return (null, null); }
    }
}
