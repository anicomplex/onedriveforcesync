# OneDrive 强制同步工具 2.3 · Sync Doctor

专注于 **OneDrive 同步问题诊断与修复** 的 Windows 桌面工具。一个 exe，双击即用，不需要安装 Python 或任何运行库。

> 2.0 用 C# 完全重写了原来的 wxPython 版本：界面换成全新的深色玻璃风格，功能从“重启 / 重置”扩展为完整的诊断修复套件；跨电脑键鼠（Mouse without Borders）相关的状态、设置和重启功能已全部移除；应用图标重新设计。

![icon](branding/png/icon-128.png)

![总览](docs/dashboard.jpg)

| 全面体检 | 一键强制同步 |
|---|---|
| ![](docs/health.jpg) | ![](docs/forcesync.jpg) |
| 问题文件 | 空间管理 |
| ![](docs/files.jpg) | ![](docs/space.jpg) |

| 误删刹车 | 卡住的文件 |
|---|---|
| ![](docs/brake.jpg) | ![](docs/pending.jpg) |

| 同步黑匣子 | 拖慢同步的文件夹 |
|---|---|
| ![](docs/blackbox.jpg) | ![](docs/slow.jpg) |

| 错误码翻译 | |
|---|---|
| ![](docs/errors.jpg) | 粘贴 `0x8004de40` 这样的代码或整段报错，直接看到原因和修复按钮。每条说明都标出依据：微软文档、Windows 系统说明，或用户经验。查不到依据的代码会直说“没有查到”，不猜。 |

| 浅色模式 | 迷你模式（深色 / 浅色） |
|---|---|
| ![](docs/light.jpg) | ![](docs/mini-dark.png) ![](docs/mini-light.png) |

> 截图来自界面的模拟数据预览（`windows/dev/preview.html`），账户与路径均为示例。

## 运行

下载 [`dist/OneDriveForceSync.exe`](dist/OneDriveForceSync.exe) 后双击。也可以按下面的[构建](#构建)自己生成。

- 系统要求：Windows 10 1903+ 或 Windows 11（自带 .NET Framework 4.8 与 Edge WebView2 运行时）。若极少数精简系统缺少 WebView2，程序会提示并打开微软官方下载页。
- 以普通用户身份运行即可（OneDrive 本身不能以管理员身份运行，本工具也不要求管理员权限）。
- 只允许单实例运行；再次双击会唤出已打开的窗口。旧窗口没有响应，或正在运行的是另一个版本时，会询问是否结束它并重新打开。

### 打不开或停在启动画面

- 很慢的电脑首次启动可能要半分钟。超时后会自动换一个干净的缓存目录重试一次；仍然失败会显示原因、“重试”和“打开启动日志”按钮，不会一直停在启动画面。
- 启动日志：`%LOCALAPPDATA%\OneDriveForceSync\logs\startup.log`（上一次的保存在 `startup.log.1`），记录每一步的耗时和完整错误。

## 功能

| 页面 | 能做什么 |
| --- | --- |
| **总览** | 健康评分环、OneDrive 版本/内存/自启状态、每个账户的同步文件夹与磁盘余量、实时活动曲线、最近操作 |
| **一键强制同步** | 检查客户端 → 测试云端连通性 → 检查节电模式/按流量计费等“自动暂停”条件 → 刷新 DNS → 确认开机自启 → 正常退出（超时再强制）→ 重新启动 → 观察 15 秒同步活动，每一步实时显示 |
| **全面体检** | 20 多项检查，每个问题都附带一键修复按钮：客户端是否安装/运行/卡死、组策略禁用、开机自启、账户与同步文件夹是否丢失、磁盘空间、节电模式、长路径支持、资源管理器同步图标是否被挤出前 15 位、文件夹备份（桌面/文档/图片）是否失效、缓存凭据、各项服务连通性、按流量计费、系统时间偏差、代理，以及下面的文件扫描结果 |
| **问题文件** | 扫描所有同步文件夹（含同步的 SharePoint 库）：不合规文件名（自动生成外观相同的全角替代名，可批量重命名）、超过 400 字符的路径、符号链接/目录联接（备份清单与恢复脚本后安全移除，目标内容不动）、超过 250 GB 的文件、正被其他程序占用而无法上传的文件（Restart Manager 检测，显示占用程序） |
| **卡住的文件** | 通过官方 Cloud Files API 逐个读取文件的同步状态，列出还没上传的文件、等待时间和原因：名称不合规、路径过长、超过大小上限、被哪个程序占用、刚修改正在排队，或 OneDrive 没有处理；同时列出影响所有文件的原因（未运行、节电、按流量计费、断网）。未启用“文件随选”的文件夹没有这种状态，会明确标为“无法判断”。个别程序只往文件末尾追加内容（例如写日志），Windows 不会把这种改动标为未同步，这里也就看不到 |
| **真实同步测试** | 在每个同步文件夹放一个很小的测试文件，计时到 OneDrive 报告“已同步”为止，然后删除（最长等 90 秒）。只在点击时执行 |
| **误删刹车** | 监视同步文件夹：1 分钟内删除的文件达到阈值（默认 200 个，可选 50–1000）、大量文件被改成同一个陌生扩展名、或许多文件夹同时出现勒索信时，立即停下 OneDrive 并弹窗说明，确认后才恢复。移动、重命名、临时文件、`node_modules` 等可重建的缓存不计入。可改为“只提醒”或关闭 |
| **同步黑匣子** | 记录 OneDrive 是否在运行、断网、节电模式、按流量计费网络和电脑睡眠，画成 24 小时 / 7 天 / 30 天的时间线，并逐条写明同步什么时候断过、断了多久、因为什么。崩溃和睡眠取自 Windows 事件日志，安装本工具之前的也能看到。只保存在本机 |
| **拖慢同步** | 找出不该放在 OneDrive 里的内容：`node_modules`、`.git`、Python 虚拟环境、编译输出、程序缓存、虚拟机磁盘、Outlook 数据文件、堆了几千个小文件的文件夹。可以整个移到 OneDrive 外面（项目会整体移动，不会只搬走一半），或把能重新生成的部分移到回收站 |
| **错误码翻译** | 在工具箱里输入，或在任何页面直接 `Ctrl+V` 粘贴报错。`0x8007xxxx` 这类代码同时显示 Windows 自己的原文说明 |
| **冲突副本** | 识别“文件名-电脑名”冲突副本，并排比较大小和时间，保留原文件 / 保留副本 / 两者都保留，或一键全部保留较新版本（旧版本进回收站） |
| **空间管理** | 本机占用与仅云端占比、占用最多的文件夹；按“未使用天数”一键把旧文件设为仅在线释放空间；任意文件夹“释放空间”或“始终保留在此设备上”（官方 Cloud Files API） |
| **实时监控** | OneDrive 进程 CPU / I/O 吞吐 / 内存的实时曲线，同步文件夹新建、修改、重命名、删除事件流——一眼看出“正在处理”到底有没有在干活 |
| **网络诊断** | 逐个测试个人/工作账户登录、同步接口、Graph、客户端更新以及你自己的 SharePoint 租户：DNS 耗时、HTTPS 延迟、是否走代理；同时显示计费状态和与微软服务器的时间偏差 |
| **修复工具箱** | 一键强制同步、重启、强制重启、官方重置（/reset，自动确保重新启动）、清除 OneDrive 缓存凭据、恢复开机自启、刷新 DNS、重启资源管理器、收集微软官方同步日志（CollectSyncLogs）、导出 HTML 诊断报告、打开日志文件夹 |
| **守护模式** | 可选：OneDrive 意外退出时 8 秒后自动拉起；OneDrive 停止时发送通知；可最小化到通知区域，右键菜单可直接强制同步 |
| **外观** | 深色（默认的炫酷风格）/ 浅色（白底、细边框、单一蓝色强调，没有流光和发光）/ 跟随系统（随 Windows 应用颜色模式自动切换），标题栏颜色同步切换 |
| **迷你模式** | 380×188 的无边框小窗口（没有 Windows 标题栏，拖动任意空白处移动，Windows 11 下为圆角），默认停在屏幕右下角、可置顶：运行状态、健康分、CPU/I/O 实时曲线、待处理问题数，以及一键强制同步和重启（进度在小窗里直接显示）。Ctrl+M、顶栏“迷你”按钮或托盘菜单切换，会记住位置和上次的模式 |

其他：`Ctrl+K` 快速操作面板、`Ctrl+1…9` 切换页面、`F5` 刷新；所有操作写入活动日志（`%LOCALAPPDATA%\OneDriveForceSync\logs`）；报告与界面默认隐藏邮箱。

### 误删刹车的边界

- 只在本工具运行时有效，同步黑匣子也一样。想让它们一直生效，请在设置中打开“登录 Windows 后自动启动”和“关闭时最小化到通知区域”。自动启动时只在通知区域运行，不弹窗口，也不加载界面。
- 从发现到停下需要几秒，这几秒内已经传到云端的删除拦不住，可在 OneDrive 网页版回收站找回。
- 在其他设备上删除，或在 OneDrive 设置中取消选择文件夹，在本机看来也是大量删除，同样会触发。
- 选择“是我做的”之后 10 分钟内不再触发。
- 刹车期间本工具不会启动 OneDrive；但重启电脑或手动打开 OneDrive 会让它恢复同步，此时刹车自动解除并写入日志。

### 安全原则

- 扫描只读取文件名、大小、属性和时间，**不打开、不下载**任何文件内容（不会触发按需文件下载）。
- 不读取、不修改 OneDrive 的内部数据库。
- 所有会改变文件的操作都需要确认：重命名同步到云端；删除一律进回收站（云端副本也可在 OneDrive 网页回收站找回）；移除链接前先写 `manifest.json` 与 `restore-links.cmd`（位于 `%LOCALAPPDATA%\OneDriveForceSync\Backups`）。
- 移出 OneDrive 之后，那些文件不再有云端备份，其他电脑上的副本也会随同步删除；移出前会说明并确认。只在云端的文件要先下载，否则不允许移出。移完会核对文件数，对不上就不会报成功，并写明各处还有多少。
- 重置使用微软官方的 `OneDrive.exe /reset`，不会删除文件，但需要重新登录并检查同步设置。

### 命令行

```
OneDriveForceSync.exe --diagnose [结果.json]   只读诊断，输出 JSON
OneDriveForceSync.exe --restart [--force]      重启 OneDrive
OneDriveForceSync.exe --report                 在桌面生成 HTML 诊断报告
OneDriveForceSync.exe --tray                   只在通知区域启动，不打开窗口
```

## 构建

需要 [.NET SDK 8+](https://dotnet.microsoft.com/download)（Windows、Linux、macOS 均可构建）：

```powershell
.\build.ps1        # Windows
./build.sh         # Linux / macOS
```

会先运行核心规则测试（文件名规则、冲突识别、扫描器、误删判定、同步状态判定、错误码、黑匣子时间线、拖慢同步的内容、JSON、评分），再生成 `dist\OneDriveForceSync.exe`。WebView2 组件和图标都内嵌在 exe 中。

界面可以脱离 Windows 预览：用浏览器打开 `windows/dev/preview.html`（使用模拟数据，不会操作任何真实文件）。

### 测试

每次改动 Windows 版并推送到 `main`，[GitHub Actions](../../actions) 都会在真实的 Windows 上构建并运行这个 exe（`windows/wintests/`）：启动、托盘启动、每个页面、体检、卡住的文件、真实同步测试、误删刹车、黑匣子、移出项目、迷你模式。

测试机上没有登录真正的 OneDrive，用一个模拟客户端代替。它调用的是同一套 Windows 云文件接口，但不连接微软的服务器，所以登录和真实上传不在测试范围内。

## 目录

```
dist/OneDriveForceSync.exe     构建好的程序
windows/
  OneDriveForceSync.csproj     项目文件（net48，单文件输出）
  src/Core/                    与平台无关的规则：文件名、冲突、扫描器、误删判定、同步状态、错误码、黑匣子、评分、JSON
  src/Win/                     Windows 实现：OneDrive 控制、体检、网络、占用检测、文件操作、监控、报告
  src/Host/                    窗口、WebView2 宿主、界面消息桥、托盘
  ui/                          界面（HTML / CSS / JS，内嵌进 exe）
  dev/                         界面预览与模拟数据
  tests/                       核心规则测试
  wintests/                    真实 Windows 上的端到端测试（只在 CI 上运行）
.github/workflows/             自动构建与测试
LICENSE.md                     许可协议（PolyForm Noncommercial 1.0.0）
THIRD-PARTY-NOTICES.txt        第三方组件的协议
branding/                      新图标源文件（SVG）、PNG、app.ico 与生成脚本
macos/                         macOS 原生版（SwiftUI），已换用新图标
```

## 许可

Copyright © 2026 **Dragon Jiang**。源码公开，采用 [PolyForm Noncommercial 1.0.0](LICENSE.md) 协议，仅限非商业用途。

- **可以**：下载、使用、自行编译、修改，以及转发原版或修改版，只要用途是非商业的。
- **必须**：转发时附上协议（或其网址）和 `LICENSE.md` 开头的 `Required Notice:` 署名行，不得删除。
- **不可以**：用于商业用途。需要商用，请先通过 [GitHub Issues](https://github.com/anicomplex/onedriveforcesync/issues) 联系作者，取得单独许可。

以上是方便阅读的说明，以 `LICENSE.md` 的英文原文为准。内嵌的 Microsoft WebView2 组件和界面使用的 Material 图标按各自的协议授权，见 [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。

本工具为独立的第三方辅助工具，非 Microsoft 官方产品；“OneDrive”是 Microsoft 的商标。
