import AppKit
import Combine
import Foundation

enum Page: String, CaseIterable {
    case overview = "同步概览"
    case inspection = "卡住项目"
    case cleanup = "macOS 清理"
    case activity = "活动记录"
    case help = "使用说明"

    var symbol: String {
        switch self {
        case .overview: return "cloud"
        case .inspection: return "list.bullet.clipboard"
        case .cleanup: return "sparkles"
        case .activity: return "clock.arrow.circlepath"
        case .help: return "questionmark.circle"
        }
    }
}

enum LogLevel: String, Codable { case info, success, warning, error }

struct Activity: Identifiable, Codable {
    var id = UUID()
    let date: Date
    let level: LogLevel
    let message: String
}

@MainActor
final class AppModel: ObservableObject {
    @Published var page: Page = .overview
    @Published private(set) var snapshot: ClientSnapshot
    @Published private(set) var isBusy = false
    @Published private(set) var operation = ""
    @Published private(set) var activities: [Activity] = []
    @Published private(set) var resetPending: Bool
    @Published var notice: String?
    @Published private(set) var checkAccounts: [SyncCheckAccount] = []
    @Published var selectedCheckAccount = ""
    @Published private(set) var inspection: StalledInspection?
    @Published var selectedStalledItems: Set<String> = []
    @Published private(set) var lastLinkRepair: LinkRepairBatch?
    @Published private(set) var checkError: String?
    @Published private(set) var cleanupScan: CleanupScan?
    @Published var selectedCleanupGroups: Set<String> = []
    @Published var cleanupMode: CleanupMode = .trash
    @Published var cleanupAdviceFilter: CleanupAdviceFilter = .all
    @Published private(set) var cleanupReceipt: CleanupReceipt?
    @Published private(set) var cleanupRecordURL: URL?
    @Published private(set) var cleanupError: String?
    @Published private(set) var pendingSystemCleanup: URL?
    @Published private(set) var pendingSystemScan = false
    var onStatusChange: (() -> Void)?

    static let resetPendingKey = "ResetPendingInTerminal"
    private let service: OneDriveService
    private let stalledService = StalledItemService()
    private let cleanupService = MacCleanupService()
    private var cleanupCancellation: CleanupCancellation?
    private var monitor: Task<Void, Never>?
    let logURL: URL

    init(service: OneDriveService? = nil, monitoring: Bool = true) {
        let resolvedService = service ?? OneDriveService()
        self.service = resolvedService
        snapshot = resolvedService.snapshot()
        resetPending = UserDefaults.standard.bool(forKey: Self.resetPendingKey)
        logURL = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Logs/OneDriveForceSync/activity.jsonl")
        loadActivities()
        loadLastLinkRepair()
        if let path = UserDefaults.standard.string(forKey: "PendingSystemCleanup") {
            let url = URL(fileURLWithPath: path)
            let root = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Application Support/OneDriveForceSync/CleanupRecords")
            if url.path.hasPrefix(root.path + "/") {
                pendingSystemCleanup = url
                pendingSystemScan = UserDefaults.standard.bool(forKey: "PendingSystemScan")
            }
        }
        log("同步助手已打开 · OneDrive \(snapshot.status)")
        if monitoring {
            monitor = Task { [weak self] in
                while !Task.isCancelled {
                    try? await Task.sleep(nanoseconds: 3_000_000_000)
                    guard !Task.isCancelled, let self else { return }
                    self.refresh()
                }
            }
        }
    }

    var canRepair: Bool { snapshot.installation != nil && !isBusy && !resetPending }
    var statusTitle: String { resetPending ? "等待完成重置" : snapshot.status }
    var canCheck: Bool { !isBusy && !resetPending && !snapshot.folders.isEmpty }
    var canScanCleanup: Bool { !isBusy && !resetPending && pendingSystemCleanup == nil }
    var selectedCleanup: [CleanupGroup] { cleanupScan?.groups.filter { selectedCleanupGroups.contains($0.id) } ?? [] }
    var cleanupBytes: Int64 { selectedCleanup.reduce(0) { $0 + $1.bytes } }
    var canRemoveStalledItems: Bool {
        canRepair && inspection != nil && !selectedStalledItems.isEmpty &&
        inspection?.account.id == selectedCheckAccount
    }
    var logText: String {
        activities.map { "[\($0.date.formatted(date: .numeric, time: .standard))] [\($0.level.rawValue)] \($0.message)" }
            .joined(separator: "\n")
    }

    func refresh() {
        let previous = snapshot
        snapshot = service.snapshot()
        if previous.isRunning != snapshot.isRunning && !isBusy {
            log("OneDrive \(snapshot.status)", level: snapshot.isRunning ? .success : .warning)
        }
        onStatusChange?()
    }

    func primaryAction() {
        guard !resetPending else { return }
        if snapshot.isRunning { restart() } else { start() }
    }

    private var cleanupContext: (apps: [String], paths: [String]) {
        let apps = NSWorkspace.shared.runningApplications.flatMap { app in
            [app.bundleIdentifier, app.localizedName, app.bundleURL?.deletingPathExtension().lastPathComponent].compactMap { $0 }
        }
        let home = FileManager.default.homeDirectoryForCurrentUser
        let paths = snapshot.folders.map(\.path) + [home.appendingPathComponent("Library/CloudStorage").path,
            home.appendingPathComponent("Library/Application Support/OneDrive").path, logURL.path]
        return (apps, paths)
    }

    func scanMacCleanup() {
        guard canScanCleanup else { return }
        page = .cleanup
        cleanupScan = nil; cleanupError = nil; selectedCleanupGroups = []
        cleanupAdviceFilter = .all
        let cancellation = CleanupCancellation(), context = cleanupContext
        cleanupCancellation = cancellation
        perform("正在扫描整台 Mac 的缓存、旧日志和临时文件…") { [weak self, cleanupService] in
            do {
                let result = try await cleanupService.scan(runningApps: context.apps, protectedPaths: context.paths, cancellation: cancellation)
                self?.cleanupScan = result; self?.cleanupCancellation = nil
                return "扫描完成：\(result.files.count) 个候选文件，估算占用 \(ByteCountFormatter.string(fromByteCount: result.bytes, countStyle: .file))。请选择要清理的类别与项目。"
            } catch {
                self?.cleanupError = error.localizedDescription; self?.cleanupCancellation = nil
                throw error
            }
        }
    }

    func stopCleanup() { cleanupCancellation?.cancel() }

    func confirmSystemScan() {
        guard canScanCleanup else { return }
        let alert = NSAlert()
        alert.messageText = "补充扫描需要权限的系统目录？"
        alert.informativeText = "将在终端请求管理员密码，只读取 /Library/Caches、/Library/Logs、/private/var/log 和 /private/var/tmp 的文件元数据，不删除文件。完成后回到助手读取结果，再决定是否勾选清理。"
        alert.addButton(withTitle: "取消"); alert.addButton(withTitle: "在终端扫描")
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        let directory = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/OneDriveForceSync/CleanupRecords/\(UUID().uuidString)")
        let context = cleanupContext
        perform("正在打开管理员系统扫描…") { [weak self, cleanupService] in
            let request = try await cleanupService.prepareSystemScan(runningApps: context.apps, directory: directory)
            try await CleanupAdministrator.open(plan: request, scanning: true)
            self?.pendingSystemCleanup = directory; self?.pendingSystemScan = true
            UserDefaults.standard.set(directory.path, forKey: "PendingSystemCleanup")
            UserDefaults.standard.set(true, forKey: "PendingSystemScan")
            return "已在终端打开只读系统扫描。完成后点击「读取终端结果」，扫描本身不会删除文件。"
        }
    }

    func confirmMacCleanup(system: Bool = false) {
        guard canScanCleanup, let scan = cleanupScan else { return }
        let groups = selectedCleanup.filter { $0.root.system == system }
        guard !groups.isEmpty else { return }
        let selected = Set(groups.map(\.id)), context = cleanupContext, mode: CleanupMode = system ? .delete : cleanupMode
        let count = groups.reduce(0) { $0 + $1.files.count }
        let bytes = ByteCountFormatter.string(fromByteCount: groups.reduce(0) { $0 + $1.bytes }, countStyle: .file)
        let alert = NSAlert()
        alert.messageText = system ? "以管理员权限清理 \(count) 个系统项目？" : "清理 \(count) 个用户项目？"
        alert.informativeText = groups.prefix(6).map { $0.root.url.path + "/" + $0.name }.joined(separator: "\n") +
            "\n\n估算占用：\(bytes)。\n" +
            (mode == .trash ? "将移到废纸篓，可恢复；清空废纸篓后才能释放空间。" : "将直接删除所选旧文件，无法从废纸篓恢复。") +
            (system ? "\n将在 macOS 终端请求管理员密码。仅处理已扫描并勾选的系统缓存、日志和临时文件。完成后回到助手读取结果。" : "") +
            "\n\n文件若已变化、正在使用或权限不足，将跳过并记入清理记录。"
        alert.alertStyle = mode == .delete ? .warning : .informational
        alert.addButton(withTitle: "取消")
        alert.addButton(withTitle: system ? "申请授权并清理" : mode == .trash ? "移到废纸篓" : "直接删除")
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        let home = FileManager.default.homeDirectoryForCurrentUser
        let directory = home.appendingPathComponent("Library/Application Support/OneDriveForceSync/CleanupRecords/\(UUID().uuidString)")
        let cancellation = CleanupCancellation()
        cleanupCancellation = cancellation; cleanupError = nil
        perform(system ? "正在申请管理员授权并清理系统项目…" : "正在清理用户项目…", successLevel: .info) { [weak self, cleanupService] in
            defer { self?.cleanupCancellation = nil }
            self?.cleanupRecordURL = directory
            self?.log("清理记录：\(directory.path)")
            do {
                let receipt: CleanupReceipt
                if system {
                    let plan = try await cleanupService.prepareSystemPlan(scan, selectedGroups: selected, runningApps: context.apps, protectedPaths: context.paths, directory: directory)
                    try await CleanupAdministrator.open(plan: plan)
                    self?.pendingSystemCleanup = directory
                    self?.pendingSystemScan = false
                    UserDefaults.standard.set(directory.path, forKey: "PendingSystemCleanup")
                    UserDefaults.standard.set(false, forKey: "PendingSystemScan")
                    return "已在终端打开系统清理。输入管理员密码并等待完成，再点击「读取终端结果」。"
                } else {
                    receipt = try await cleanupService.clean(scan, selectedGroups: selected, mode: mode, runningApps: context.apps,
                        protectedPaths: context.paths, cancellation: cancellation, directory: directory)
                }
                self?.cleanupReceipt = receipt
                self?.selectedCleanupGroups.subtract(selected)
                self?.cleanupScan = nil
                return receipt.summary
            } catch { self?.cleanupError = error.localizedDescription; throw error }
        }
    }

    func readSystemCleanupResult() {
        guard !isBusy, let directory = pendingSystemCleanup else { return }
        guard let status = try? String(contentsOf: directory.appendingPathComponent("system-status.txt")), let exitStatus = Int(status.trimmingCharacters(in: .whitespacesAndNewlines)) else {
            notice = "终端程序尚未返回结果，请查看终端；若要取消，请在终端按 Control+C。"; return
        }
        do {
            guard exitStatus == 0 else { throw CleanupError(message: "终端程序未成功完成（\(exitStatus)），请查看终端输出并重新扫描。") }
            let url = directory.appendingPathComponent("system-result.json")
            guard let size = (try FileManager.default.attributesOfItem(atPath: url.path)[.size]) as? NSNumber, size.intValue <= 32_000_000 else {
                throw CleanupError(message: "系统清理结果无效，请重新扫描。")
            }
            let data = try Data(contentsOf: url)
            if pendingSystemScan {
                let system = try JSONDecoder().decode(CleanupScan.self, from: data)
                let current = cleanupScan
                let systemPaths = MacCleanupFiles.roots().filter(\.system).map { $0.url.path }
                let userWarnings = (current?.warnings ?? []).filter { text in !systemPaths.contains { text.contains($0) } }
                cleanupScan = CleanupScan(date: system.date, files: (current?.files.filter { !$0.root.system } ?? []) + system.files,
                                          warnings: userWarnings + system.warnings, visited: (current?.visited ?? 0) + system.visited)
                selectedCleanupGroups = []
                notice = "系统扫描完成：\(system.files.count) 个候选文件。尚未清理，请查看明细后选择。"
                log(notice!)
            } else {
                let receipt = try JSONDecoder().decode(CleanupReceipt.self, from: data)
                cleanupReceipt = receipt; cleanupRecordURL = directory; cleanupScan = nil; selectedCleanupGroups = []
                notice = receipt.summary; log(receipt.summary)
            }
        } catch { cleanupError = error.localizedDescription; notice = error.localizedDescription; log(error.localizedDescription, level: .warning) }
        pendingSystemCleanup = nil; pendingSystemScan = false
        UserDefaults.standard.removeObject(forKey: "PendingSystemCleanup"); UserDefaults.standard.removeObject(forKey: "PendingSystemScan")
    }

    func cancelSystemCleanupWait() {
        guard !isBusy, pendingSystemCleanup != nil else { return }
        let alert = NSAlert()
        alert.messageText = "终端中的程序已停止？"
        alert.informativeText = "请先在终端按 Control+C，并确认程序已返回命令提示符。此按钮只清除助手的等待状态，不会终止终端程序。"
        alert.addButton(withTitle: "继续等待"); alert.addButton(withTitle: "已停止，清除等待")
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        pendingSystemCleanup = nil; pendingSystemScan = false
        UserDefaults.standard.removeObject(forKey: "PendingSystemCleanup"); UserDefaults.standard.removeObject(forKey: "PendingSystemScan")
        cleanupScan = nil; selectedCleanupGroups = []
        notice = "已清除等待状态，请重新扫描确认本机情况。"
    }

    func showCleanupDetails(_ group: CleanupGroup) {
        let panel = NSAlert()
        panel.messageText = "\(group.name) · \(group.files.count) 个候选文件"
        let scroll = NSScrollView(frame: NSRect(x: 0, y: 0, width: 500, height: 260))
        let text = NSTextView(frame: scroll.bounds)
        text.isEditable = false; text.isSelectable = true; text.font = .monospacedSystemFont(ofSize: 10, weight: .regular)
        text.string = group.advice.explanation + "\n\n——逐文件明细——\n\n" + group.files.map { file in
            let advice = CleanupAdvisor.fileAdvice(file)
            return "[\(advice.recommendation.rawValue)] \(ByteCountFormatter.string(fromByteCount: file.allocated, countStyle: .file))  \(file.id)\n是什么：\(advice.purpose)\n影响：\(advice.impact)\n依据：\(advice.evidence)\n"
        }.joined(separator: "\n")
        text.isVerticallyResizable = true; text.isHorizontallyResizable = false
        text.layoutManager?.allowsNonContiguousLayout = true
        text.textContainer?.widthTracksTextView = true
        scroll.documentView = text; scroll.hasVerticalScroller = true
        panel.accessoryView = scroll
        panel.informativeText = "\(group.advice.recommendation.rawValue) · 路径与类型规则判断，未读取文件内容。下面可查看解读、影响和每个文件的建议。"
        panel.addButton(withTitle: "关闭")
        panel.runModal()
    }

    func checkStalledItems() {
        guard canCheck else { return }
        page = .inspection
        checkError = nil
        inspection = nil
        selectedStalledItems = []
        perform("正在检查卡住项目…") { [weak self, stalledService] in
            guard let self else { return "检查已结束。" }
            do {
                let accounts = try await stalledService.accounts(roots: self.snapshot.folders)
                self.checkAccounts = accounts
                let account = accounts.first { $0.id == self.selectedCheckAccount } ?? accounts[0]
                self.selectedCheckAccount = account.id
                let result = try await stalledService.inspect(account)
                self.inspection = result
                self.selectedStalledItems = Set(result.removable.map(\.id))
                return "检查完成：\(result.removable.count) 个失效链接，\(result.postponedFiles) 条文件重试记录。"
            } catch {
                self.checkError = error.localizedDescription
                throw error
            }
        }
    }

    func changeCheckAccount(_ id: String) {
        guard !isBusy else { return }
        selectedCheckAccount = id
        inspection = nil
        selectedStalledItems = []
        checkError = nil
    }

    func confirmRemoveStalledItems() {
        guard canRemoveStalledItems, let inspection else { return }
        let selected = selectedStalledItems
        let names = inspection.items.filter { selected.contains($0.id) }.prefix(6).map(\.relativePath).joined(separator: "\n")
        let alert = NSAlert()
        alert.messageText = "备份并移除 \(selected.count) 个失效链接？"
        alert.informativeText = "\(names)\(selected.count > 6 ? "\n…共 \(selected.count) 个" : "")\n\n原链接会保存在本机“资源库 → Application Support → OneDriveForceSync → Backups”，随后正常重启 OneDrive 并复查。\n\n若 OneDrive 恢复出同名链接内容文件，会核验完整内容、备份后移至废纸篓。移除可能同步到云端及其他设备；普通文件或检查后发生变化的项目会保留。"
        alert.alertStyle = .warning
        alert.addButton(withTitle: "取消")
        alert.addButton(withTitle: "备份并移除")
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        perform("正在备份并移除失效链接…", successLevel: .info) { [weak self, service, stalledService] in
            guard let self else { return "操作已结束。" }
            var batch = try await stalledService.remove(inspection, selected: selected)
            self.rememberLinkRepair(batch)
            self.selectedStalledItems = []
            var restarted = false
            if batch.removedCount > 0 {
                self.operation = "正在重启 OneDrive 并复查…"
                do { try await service.restart(); restarted = true }
                catch { batch.notes.append("OneDrive 重启未完成：\(error.localizedDescription)") }
            }
            batch = await stalledService.finish(batch, waitForClient: restarted, progress: { [weak self] text in
                self?.operation = text
            })
            self.rememberLinkRepair(batch)
            self.inspection = batch.verification
            return batch.summary
        }
    }

    func confirmRecheckLastRepair() {
        guard !isBusy && !resetPending, let batch = lastLinkRepair,
              snapshot.folders.contains(batch.account.root) else { return }
        let alert = NSAlert()
        alert.messageText = "复查本次修复的 \(batch.removedCount) 个原路径？"
        alert.informativeText = "只复查上次已备份移除的项目。如出现与原链接内容完全一致的同名文件，会备份后移至废纸篓，移除可能同步到云端。内容发生变化的文件会保留。"
        alert.addButton(withTitle: "取消")
        alert.addButton(withTitle: "复查并清理")
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        perform("正在复查本次修复…", successLevel: .info) { [weak self, stalledService] in
            let result = await stalledService.finish(batch, waitForClient: false, progress: { [weak self] text in
                self?.operation = text
            })
            self?.rememberLinkRepair(result)
            self?.selectedCheckAccount = result.account.id
            self?.inspection = result.verification
            return result.summary
        }
    }

    private func rememberLinkRepair(_ batch: LinkRepairBatch) {
        lastLinkRepair = batch
        UserDefaults.standard.set(batch.directory.path, forKey: "LastLinkRepairBackup")
        log("修复备份：\(batch.directory.path)")
    }

    private func loadLastLinkRepair() {
        guard let path = UserDefaults.standard.string(forKey: "LastLinkRepairBackup") else { return }
        let directory = URL(fileURLWithPath: path)
        let backupRoot = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/OneDriveForceSync/Backups").resolvingSymlinksInPath()
        guard directory.resolvingSymlinksInPath().path.hasPrefix(backupRoot.path + "/") else { return }
        let receipt = directory.appendingPathComponent("receipt.json")
        guard let size = (try? FileManager.default.attributesOfItem(atPath: receipt.path)[.size]) as? NSNumber,
              size.intValue < 2_000_000, let data = try? Data(contentsOf: receipt) else { return }
        let decoder = JSONDecoder(); decoder.dateDecodingStrategy = .iso8601
        if let batch = try? decoder.decode(LinkRepairBatch.self, from: data), batch.directory == directory {
            lastLinkRepair = batch
        }
    }

    func start() {
        guard !resetPending else { return }
        perform("正在启动 OneDrive…") { [service] in
            try await service.start()
            return "已检测到 OneDrive 运行。文件同步进度请查看 OneDrive 菜单栏图标。"
        }
    }

    func restart(force: Bool = false) {
        guard !resetPending else { return }
        perform(force ? "正在强制重启 OneDrive…" : "正在重启 OneDrive…") { [service] in
            try await service.restart(force: force)
            return "OneDrive 已重新启动。它会继续处理待同步文件。"
        }
    }

    func confirmForceRestart() {
        guard canRepair else { return }
        let alert = NSAlert()
        alert.messageText = "强制重启 OneDrive？"
        alert.informativeText = "适用于 OneDrive 无响应的情况。将强制结束 OneDrive，再重新启动；正在进行的传输会被中断。"
        alert.alertStyle = .warning
        alert.addButton(withTitle: "取消")
        alert.addButton(withTitle: "强制重启")
        if alert.runModal() == .alertSecondButtonReturn { restart(force: true) }
    }

    func confirmReset() {
        guard canRepair else { return }
        let alert = NSAlert()
        alert.messageText = "重置这台 Mac 上的 OneDrive？"
        alert.informativeText = "将退出 OneDrive，并在终端打开微软的重置程序。\n\n重置会断开所有个人与工作/学校账户的同步连接，清除本机设置和缓存的登录信息，随后需要重新登录、设置同步文件夹并进行完整同步检查。\n\n微软说明重置不会丢失文件或数据。重新设置时，请选择原来的同步位置。"
        alert.alertStyle = .warning
        alert.addButton(withTitle: "取消")
        alert.addButton(withTitle: "打开重置程序")
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        perform("正在打开微软重置程序…", successLevel: .warning) { [weak self, service] in
            try await service.beginReset()
            self?.setResetPending(true)
            return "已在终端打开微软重置程序。请等它执行完成；本工具无法判定重置是否成功。"
        }
    }

    func finishReset() {
        guard resetPending && !isBusy else { return }
        let alert = NSAlert()
        alert.messageText = "终端中的重置程序已执行完成？"
        alert.informativeText = "请确认终端已返回命令提示符或显示进程已完成。如果有报错，请先处理。确认后将启动 OneDrive，继续登录与设置。\n\n设置同步位置时，请选择原来的 OneDrive 文件夹。"
        alert.addButton(withTitle: "继续等待")
        alert.addButton(withTitle: "已完成，启动 OneDrive")
        guard alert.runModal() == .alertSecondButtonReturn else { return }
        setResetPending(false)
        log("用户确认终端中的重置程序已完成；准备启动 OneDrive。", level: .warning)
        start()
    }

    private func setResetPending(_ value: Bool) {
        resetPending = value
        UserDefaults.standard.set(value, forKey: Self.resetPendingKey)
        onStatusChange?()
    }

    private func perform(_ title: String, successLevel: LogLevel = .success,
                         action: @escaping @MainActor () async throws -> String) {
        guard !isBusy else { return }
        isBusy = true
        operation = title
        log(title)
        onStatusChange?()
        Task { [weak self] in
            guard let self else { return }
            defer {
                self.isBusy = false
                self.operation = ""
                self.refresh()
            }
            do {
                let result = try await action()
                self.log(result, level: successLevel)
                self.notice = result
            } catch {
                self.log(error.localizedDescription, level: .error)
                self.notice = error.localizedDescription
            }
        }
    }

    func selectApplication() {
        guard !isBusy && !resetPending else { return }
        let panel = NSOpenPanel()
        panel.title = "选择已安装的 OneDrive"
        panel.prompt = "选择 OneDrive"
        panel.directoryURL = URL(fileURLWithPath: "/Applications")
        panel.canChooseDirectories = false
        panel.canChooseFiles = true
        panel.treatsFilePackagesAsDirectories = false
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        do {
            try service.validateApplication(url)
            UserDefaults.standard.set(url.path, forKey: MacOneDriveHost.customPathKey)
            log("已选择 OneDrive：\(url.path)")
            refresh()
        } catch { notice = error.localizedDescription }
    }

    func openFolder(_ url: URL) {
        if !NSWorkspace.shared.open(url) { notice = "无法打开文件夹：\(url.path)" }
    }

    func copyLogs() {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(logText, forType: .string)
        notice = "活动记录已复制。"
    }

    func exportLogs() {
        let panel = NSSavePanel()
        panel.title = "导出活动记录"
        panel.nameFieldStringValue = "OneDrive-同步助手-\(Date().formatted(.iso8601.year().month().day().dateSeparator(.dash))).txt"
        guard panel.runModal() == .OK, let url = panel.url else { return }
        let installation = snapshot.installation
        let diagnostic = "OneDrive 同步助手 1.3\n系统：\(ProcessInfo.processInfo.operatingSystemVersionString)\n客户端：\(installation?.url.path ?? "未找到")\n版本：\(installation?.version ?? "—")\n状态：\(statusTitle)\n同步文件夹：\(snapshot.folders.map(\.path).joined(separator: ", "))\n\n\(logText)\n"
        do {
            try diagnostic.write(to: url, atomically: true, encoding: .utf8)
            notice = "活动记录已导出。"
        } catch { notice = "导出失败：\(error.localizedDescription)" }
    }

    func log(_ message: String, level: LogLevel = .info) {
        let activity = Activity(date: Date(), level: level, message: message)
        activities.append(activity)
        if activities.count > 300 { activities.removeFirst(activities.count - 300) }
        do {
            let files = FileManager.default
            try files.createDirectory(at: logURL.deletingLastPathComponent(), withIntermediateDirectories: true)
            if let size = (try? files.attributesOfItem(atPath: logURL.path)[.size]) as? NSNumber,
               size.intValue > 1_000_000 {
                let previous = logURL.appendingPathExtension("previous")
                if files.fileExists(atPath: previous.path) { try files.removeItem(at: previous) }
                try files.moveItem(at: logURL, to: previous)
            }
            if !files.fileExists(atPath: logURL.path) {
                guard files.createFile(atPath: logURL.path, contents: nil) else { return }
            }
            let encoder = JSONEncoder()
            encoder.dateEncodingStrategy = .iso8601
            var data = try encoder.encode(activity)
            data.append(0x0A)
            let handle = try FileHandle(forWritingTo: logURL)
            defer { try? handle.close() }
            try handle.seekToEnd()
            try handle.write(contentsOf: data)
        } catch {
            // Keep the UI log usable when a disk write fails.
            NSLog("OneDriveForceSync log write failed: %@", error.localizedDescription)
        }
    }

    private func loadActivities() {
        guard let content = try? String(contentsOf: logURL, encoding: .utf8) else { return }
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = .iso8601
        activities = content.split(separator: "\n").suffix(299).compactMap {
            try? decoder.decode(Activity.self, from: Data($0.utf8))
        }
    }
}
