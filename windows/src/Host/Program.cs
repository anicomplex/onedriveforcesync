using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using OneDriveForceSync.Core;
using OneDriveForceSync.Win;

namespace OneDriveForceSync.Host;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        EmbeddedAssemblies.Install();
        try { Native.RtlSetProcessPlaceholderCompatibilityMode(Native.PHCM_EXPOSE_PLACEHOLDERS); } catch (EntryPointNotFoundException) { }
        ThreadPool.SetMinThreads(Math.Max(16, Environment.ProcessorCount * 2), 16);
        return Run(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(string[] args)
    {
        if (args.Length > 0 && args[0].StartsWith("--", StringComparison.Ordinal) && args[0] is not ("--dev" or "--tray")) return Cli(args);
        var tray = args.Contains("--tray");

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var instance = new SingleInstance();
        if (!instance.Acquire(quiet: tray)) return 0;
        StartupLog.Begin(Bridge.Version);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => StartupLog.Step("未处理的异常：\r\n" + e.ExceptionObject);
        ActivityLog.LoadPrevious();
        ActivityLog.Info("工具已启动", $"版本 {Bridge.Version}");
        Application.ThreadException += (_, e) =>
        {
            StartupLog.Fail("界面线程", e.Exception);
            ActivityLog.Error("界面异常", e.Exception.Message);
        };
        var form = new MainForm(args.Contains("--dev"), tray);
        ToolAutostart.Refresh();
        StartupLog.Step("窗口已创建");
        instance.Listen(form);
        Application.Run(form);
        return 0;
    }

    /// <summary>
    /// --diagnose [out.json]   read-only JSON report (client, accounts, checks, network)
    /// --restart [--force]     restart OneDrive and exit
    /// --report                export the HTML report to the desktop
    /// --tray                  start in the notification area without a window (used by "start after sign-in")
    /// </summary>
    static int Cli(string[] args)
    {
        Native.AttachConsole(-1);
        var output = Console.Out;
        try
        {
            switch (args[0])
            {
                case "--diagnose":
                {
                    var status = OneDriveClient.GetStatus();
                    var checks = HealthService.ClientChecks(status);
                    var net = NetworkProbe.Run(status.Accounts);
                    checks.AddRange(HealthService.NetworkChecks(net));
                    var json = Json.Serialize(new Dictionary<string, object?>
                    {
                        ["tool"] = "OneDriveForceSync " + Bridge.Version, ["time"] = DateTime.Now, ["windows"] = SystemInfo.WindowsName(),
                        ["status"] = status, ["score"] = HealthScore.Compute(checks), ["checks"] = checks, ["network"] = net,
                    });
                    if (args.Length > 1) File.WriteAllText(args[1], json, new UTF8Encoding(false));
                    else output.WriteLine(json);
                    return 0;
                }
                case "--restart":
                    OneDriveClient.Restart(args.Contains("--force"), s => output.WriteLine(s));
                    output.WriteLine("OneDrive 已重启");
                    return 0;
                case "--report":
                {
                    var status = OneDriveClient.GetStatus();
                    var checks = HealthService.ClientChecks(status);
                    var net = NetworkProbe.Run(status.Accounts);
                    checks.AddRange(HealthService.NetworkChecks(net));
                    var path = ReportBuilder.Save(ReportBuilder.Build(status, checks, HealthScore.Compute(checks), net, null, null, true));
                    output.WriteLine(path);
                    return 0;
                }
                default:
                    output.WriteLine("用法: OneDriveForceSync.exe [--diagnose [文件.json]] [--restart [--force]] [--report] [--tray]");
                    return 2;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
