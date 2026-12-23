import AppKit
import SwiftUI

@main
struct OneDriveForceSyncMain {
    @MainActor static func main() {
        let arguments = CommandLine.arguments
        if arguments.count == 3 && arguments[1] == "--scan-macos-system" {
            do { try MacCleanupFiles.runElevatedScan(arguments[2]) }
            catch { fputs(error.localizedDescription + "\n", stderr); exit(1) }
            return
        }
        if arguments.count == 3 && arguments[1] == "--clean-macos-system" {
            do { try MacCleanupFiles.runElevatedPlan(arguments[2]) }
            catch { fputs(error.localizedDescription + "\n", stderr); exit(1) }
            return
        }
        if arguments.count == 5 && arguments[1] == "--read-link-payload" {
            do {
                let (data, identity) = try LinkRepairFiles.readSmallFile(URL(fileURLWithPath: arguments[3]),
                    root: URL(fileURLWithPath: arguments[2]), limit: Int(arguments[4]) ?? 0)
                let json = try JSONEncoder().encode(SmallFilePayload(data: data, identity: identity))
                FileHandle.standardOutput.write(json)
            } catch { exit(1) }
            return
        }
        if arguments.count == 4 && arguments[1] == "--inspect-stalled" {
            do {
                let account = SyncCheckAccount(root: URL(fileURLWithPath: arguments[2]), database: URL(fileURLWithPath: arguments[3]))
                let result = try StalledItemService.readOnlyInspection(account)
                let encoder = JSONEncoder(); encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
                encoder.dateEncodingStrategy = .iso8601
                FileHandle.standardOutput.write(try encoder.encode(result))
            } catch { fputs(error.localizedDescription + "\n", stderr); exit(1) }
            return
        }
        if CommandLine.arguments.contains("--diagnose") {
            let snapshot = OneDriveService().snapshot()
            let diagnostic: [String: Any] = [
                "app": "OneDrive 同步助手", "version": "1.3.0",
                "system": ProcessInfo.processInfo.operatingSystemVersionString,
                "clientPath": snapshot.installation?.url.path ?? NSNull(),
                "clientVersion": snapshot.installation?.version ?? NSNull(),
                "resetScript": snapshot.installation?.resetScript?.path ?? NSNull(),
                "running": snapshot.isRunning,
                "folders": snapshot.folders.map(\.path),
                "note": "运行状态不代表文件同步完成。诊断不会重启或重置 OneDrive。"
            ]
            if let data = try? JSONSerialization.data(withJSONObject: diagnostic, options: [.prettyPrinted, .sortedKeys]),
               let json = String(data: data, encoding: .utf8) { print(json) }
            return
        }
        let app = NSApplication.shared
        let delegate = AppDelegate()
        app.delegate = delegate
        app.setActivationPolicy(.regular)
        withExtendedLifetime(delegate) { app.run() }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private var model: AppModel!
    private var window: NSWindow!
    private var statusItem: NSStatusItem!
    private var statusMenuIsOpen = false

    func applicationDidFinishLaunching(_ notification: Notification) {
        model = AppModel()
        model.onStatusChange = { [weak self] in self?.updateStatusMenu() }
        createMainMenu()
        createWindow()
        createStatusItem()
        showWindow()
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showWindow()
        return true
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { false }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        if model?.isBusy == true {
            model.notice = "正在执行操作，请完成后再退出。"
            showWindow()
            return .terminateCancel
        }
        return .terminateNow
    }

    private func createWindow() {
        window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 720, height: 570),
                          styleMask: [.titled, .closable, .miniaturizable, .resizable], backing: .buffered, defer: false)
        window.title = "OneDrive 同步助手"
        window.titlebarAppearsTransparent = true
        window.minSize = NSSize(width: 660, height: 520)
        window.contentView = NSHostingView(rootView: MainView(model: model))
        window.isReleasedWhenClosed = false
        window.setFrameAutosaveName("OneDriveForceSyncCompactWindow")
        window.center()
    }

    private func createStatusItem() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        statusItem.button?.image = NSImage(systemSymbolName: "arrow.triangle.2.circlepath", accessibilityDescription: "OneDrive 同步助手")
        statusItem.button?.image?.isTemplate = true
        updateStatusMenu()
    }

    func menuWillOpen(_ menu: NSMenu) { statusMenuIsOpen = true }
    func menuDidClose(_ menu: NSMenu) {
        statusMenuIsOpen = false
        updateStatusMenu()
    }

    private func updateStatusMenu() {
        guard statusItem != nil, model != nil, !statusMenuIsOpen else { return }
        statusItem.button?.toolTip = "OneDrive 同步助手 · \(model.statusTitle)"
        let menu = NSMenu()
        menu.autoenablesItems = false
        menu.delegate = self
        let status = NSMenuItem(title: "OneDrive · \(model.isBusy ? model.operation : model.statusTitle)", action: nil, keyEquivalent: "")
        status.isEnabled = false
        menu.addItem(status)
        menu.addItem(.separator())
        menu.addItem(item("打开同步助手", action: #selector(showWindow)))
        let primary = item(model.snapshot.isRunning ? "重启 OneDrive" : "启动 OneDrive", action: #selector(primaryAction))
        primary.isEnabled = model.canRepair
        menu.addItem(primary)
        let check = item("检查卡住项目", action: #selector(checkStalledItems))
        check.isEnabled = model.canCheck
        menu.addItem(check)
        let cleanup = item("macOS 清理", action: #selector(openCleanup))
        cleanup.isEnabled = !model.isBusy
        menu.addItem(cleanup)
        if model.resetPending {
            let finish = item("重置已完成，启动 OneDrive…", action: #selector(finishReset))
            finish.isEnabled = !model.isBusy
            menu.addItem(finish)
        }
        for folder in model.snapshot.folders {
            let folderItem = item("打开 \(folder.lastPathComponent)", action: #selector(openFolder(_:)))
            folderItem.representedObject = folder
            menu.addItem(folderItem)
        }
        let advanced = NSMenuItem(title: "高级修复", action: nil, keyEquivalent: "")
        let submenu = NSMenu()
        submenu.autoenablesItems = false
        let force = item("强制重启…", action: #selector(forceRestart))
        force.isEnabled = model.canRepair
        submenu.addItem(force)
        let reset = item("重置 OneDrive…", action: #selector(reset))
        reset.isEnabled = model.canRepair && model.snapshot.installation?.resetScript != nil
        submenu.addItem(reset)
        advanced.submenu = submenu
        menu.addItem(advanced)
        menu.addItem(.separator())
        let quit = item("退出同步助手", action: #selector(quit), key: "q")
        quit.isEnabled = !model.isBusy
        menu.addItem(quit)
        statusItem.menu = menu
    }

    private func createMainMenu() {
        let menu = NSMenu()
        let application = NSMenuItem(title: "同步助手", action: nil, keyEquivalent: "")
        application.submenu = NSMenu(title: "同步助手")
        application.submenu?.addItem(item("关于 OneDrive 同步助手", action: #selector(about)))
        application.submenu?.addItem(.separator())
        application.submenu?.addItem(item("选择 OneDrive.app…", action: #selector(selectApplication)))
        application.submenu?.addItem(.separator())
        let hide = NSMenuItem(title: "隐藏同步助手", action: #selector(NSApplication.hide(_:)), keyEquivalent: "h")
        application.submenu?.addItem(hide)
        application.submenu?.addItem(item("退出同步助手", action: #selector(quit), key: "q"))
        menu.addItem(application)
        let edit = NSMenuItem(title: "编辑", action: nil, keyEquivalent: "")
        edit.submenu = NSMenu(title: "编辑")
        edit.submenu?.addItem(NSMenuItem(title: "复制", action: #selector(NSText.copy(_:)), keyEquivalent: "c"))
        edit.submenu?.addItem(NSMenuItem(title: "全选", action: #selector(NSText.selectAll(_:)), keyEquivalent: "a"))
        menu.addItem(edit)
        let view = NSMenuItem(title: "窗口", action: nil, keyEquivalent: "")
        view.submenu = NSMenu(title: "窗口")
        view.submenu?.addItem(item("显示同步助手", action: #selector(showWindow), key: "1"))
        view.submenu?.addItem(item("刷新运行状态", action: #selector(refresh), key: "r"))
        view.submenu?.addItem(item("检查卡住项目", action: #selector(checkStalledItems), key: "i"))
        view.submenu?.addItem(item("macOS 清理", action: #selector(openCleanup)))
        menu.addItem(view)
        NSApplication.shared.mainMenu = menu
    }

    private func item(_ title: String, action: Selector, key: String = "") -> NSMenuItem {
        let item = NSMenuItem(title: title, action: action, keyEquivalent: key)
        item.target = self
        return item
    }

    @objc private func showWindow() {
        window.makeKeyAndOrderFront(nil)
        NSApplication.shared.activate(ignoringOtherApps: true)
    }
    @objc private func primaryAction() { model.primaryAction() }
    @objc private func refresh() { model.refresh() }
    @objc private func checkStalledItems() { showWindow(); model.checkStalledItems() }
    @objc private func openCleanup() { showWindow(); model.page = .cleanup }
    @objc private func forceRestart() { showWindow(); model.confirmForceRestart() }
    @objc private func reset() { showWindow(); model.confirmReset() }
    @objc private func finishReset() { showWindow(); model.finishReset() }
    @objc private func selectApplication() { showWindow(); model.selectApplication() }
    @objc private func openFolder(_ sender: NSMenuItem) {
        if let folder = sender.representedObject as? URL { model.openFolder(folder) }
    }
    @objc private func quit() { NSApplication.shared.terminate(nil) }
    @objc private func about() {
        NSApplication.shared.orderFrontStandardAboutPanel(options: [
            .applicationName: "OneDrive 同步助手", .applicationVersion: "1.3.0",
            .credits: NSAttributedString(string: "OneDrive 重启、修复与 macOS 缓存、旧日志、临时文件清理。\n独立工具，非 Microsoft 官方产品。")
        ])
    }
}
