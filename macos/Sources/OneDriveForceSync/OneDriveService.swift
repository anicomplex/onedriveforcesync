import AppKit
import Foundation

struct ClientInstallation: Equatable {
    let url: URL
    let version: String
    let resetScript: URL?
}

struct ClientSnapshot: Equatable {
    let installation: ClientInstallation?
    let isRunning: Bool
    let folders: [URL]
    let checkedAt: Date

    var status: String {
        if installation == nil && !isRunning { return "未找到 OneDrive" }
        return isRunning ? "正在运行" : "已停止"
    }
}

enum RepairError: LocalizedError, Equatable {
    case notInstalled
    case stillRunning
    case launchFailed
    case resetUnavailable
    case terminalUnavailable
    case invalidApplication

    var errorDescription: String? {
        switch self {
        case .notInstalled: return "未找到 OneDrive。请安装 OneDrive，或选择已安装的 OneDrive.app。"
        case .stillRunning: return "OneDrive 未能退出。请先检查它的对话框；如果程序无响应，可使用高级修复中的「强制重启」。"
        case .launchFailed: return "已请求启动，但未检测到 OneDrive 运行。请在 Finder 中打开 OneDrive，检查是否有登录或系统提示。"
        case .resetUnavailable: return "这个 OneDrive 安装包没有微软重置程序。请更新 OneDrive 后重试。"
        case .terminalUnavailable: return "无法打开终端。请使用 Finder 打开 OneDrive 包内的重置程序。"
        case .invalidApplication: return "请选择微软的 OneDrive.app。所选应用的标识不匹配。"
        }
    }
}

/// The host interface keeps real process mutations out of tests.
@MainActor
protocol OneDriveHost {
    func applicationCandidates() -> [URL]
    func installation(at url: URL) -> ClientInstallation?
    func isRunning() -> Bool
    func syncFolders() -> [URL]
    func requestTermination(force: Bool) -> Bool
    func launch(_ url: URL) async throws
    func openResetScript(_ url: URL) async throws
    func pause() async throws
}

@MainActor
final class OneDriveService {
    private let host: OneDriveHost
    private let attempts: Int

    init(host: OneDriveHost? = nil, attempts: Int = 40) {
        self.host = host ?? MacOneDriveHost()
        self.attempts = attempts
    }

    func snapshot() -> ClientSnapshot {
        let installation = host.applicationCandidates().lazy.compactMap { self.host.installation(at: $0) }.first
        return ClientSnapshot(installation: installation, isRunning: host.isRunning(),
                              folders: host.syncFolders(), checkedAt: Date())
    }

    func validateApplication(_ url: URL) throws {
        guard host.installation(at: url) != nil else { throw RepairError.invalidApplication }
    }

    func start() async throws {
        guard let installation = snapshot().installation else { throw RepairError.notInstalled }
        if host.isRunning() { return }
        try await host.launch(installation.url)
        guard try await waitUntil(running: true) else { throw RepairError.launchFailed }
    }

    func restart(force: Bool = false) async throws {
        // Check the installation before stopping a working client.
        guard let installation = snapshot().installation else { throw RepairError.notInstalled }
        if host.isRunning() {
            guard host.requestTermination(force: force), try await waitUntil(running: false) else {
                throw RepairError.stillRunning
            }
        }
        try await host.launch(installation.url)
        guard try await waitUntil(running: true) else { throw RepairError.launchFailed }
    }

    func beginReset() async throws {
        guard let installation = snapshot().installation else { throw RepairError.notInstalled }
        guard let script = installation.resetScript else { throw RepairError.resetUnavailable }
        if host.isRunning() {
            guard host.requestTermination(force: false), try await waitUntil(running: false) else {
                throw RepairError.stillRunning
            }
        }
        // Microsoft's .command runs visibly in Terminal, including any Keychain prompts.
        // Opening Terminal is only initiation, never proof that reset has succeeded.
        try await host.openResetScript(script)
    }

    private func waitUntil(running: Bool) async throws -> Bool {
        for _ in 0..<attempts {
            if host.isRunning() == running { return true }
            try await host.pause()
        }
        return host.isRunning() == running
    }
}

@MainActor
final class MacOneDriveHost: OneDriveHost {
    static let bundleID = "com.microsoft.OneDrive"
    static let customPathKey = "OneDriveApplicationPath"
    private let files = FileManager.default

    private var clients: [NSRunningApplication] {
        NSRunningApplication.runningApplications(withBundleIdentifier: Self.bundleID).filter { !$0.isTerminated }
    }

    func applicationCandidates() -> [URL] {
        var candidates = clients.compactMap(\.bundleURL)
        if let custom = UserDefaults.standard.string(forKey: Self.customPathKey) {
            candidates.append(URL(fileURLWithPath: custom))
        }
        candidates += [URL(fileURLWithPath: "/Applications/OneDrive.app"),
                       files.homeDirectoryForCurrentUser.appendingPathComponent("Applications/OneDrive.app")]
        if let registered = NSWorkspace.shared.urlForApplication(withBundleIdentifier: Self.bundleID) {
            candidates.append(registered)
        }
        var seen = Set<String>()
        return candidates.filter { seen.insert($0.standardizedFileURL.path).inserted }
    }

    func installation(at url: URL) -> ClientInstallation? {
        guard url.pathExtension.lowercased() == "app", let bundle = Bundle(url: url),
              bundle.bundleIdentifier == Self.bundleID, let executable = bundle.executableURL,
              files.isExecutableFile(atPath: executable.path) else { return nil }
        let storeVersion = files.fileExists(atPath: url.appendingPathComponent("Contents/_MASReceipt/receipt").path)
        let names = storeVersion ? ["ResetOneDriveApp.command", "ResetOneDriveAppStandalone.command"]
                                 : ["ResetOneDriveAppStandalone.command", "ResetOneDriveApp.command"]
        let script = names.map { url.appendingPathComponent("Contents/Resources/\($0)") }
            .first { files.isReadableFile(atPath: $0.path) }
        let version = bundle.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "未知"
        return ClientInstallation(url: url, version: version, resetScript: script)
    }

    func isRunning() -> Bool { !clients.isEmpty }

    func syncFolders() -> [URL] {
        let home = files.homeDirectoryForCurrentUser
        let cloud = home.appendingPathComponent("Library/CloudStorage", isDirectory: true)
        let keys: Set<URLResourceKey> = [.isDirectoryKey]
        var folders = ((try? files.contentsOfDirectory(at: cloud, includingPropertiesForKeys: Array(keys),
                                                       options: [.skipsHiddenFiles])) ?? [])
            .filter { $0.lastPathComponent.hasPrefix("OneDrive") &&
                (try? $0.resourceValues(forKeys: keys).isDirectory) == true }
        // Older installations may expose a root or symlink directly in the home folder.
        if folders.isEmpty {
            folders = ((try? files.contentsOfDirectory(at: home, includingPropertiesForKeys: Array(keys),
                                                       options: [.skipsHiddenFiles])) ?? [])
                .filter { $0.lastPathComponent.hasPrefix("OneDrive") &&
                    (try? $0.resourceValues(forKeys: keys).isDirectory) == true }
        }
        return folders.sorted { $0.lastPathComponent.localizedStandardCompare($1.lastPathComponent) == .orderedAscending }
    }

    func requestTermination(force: Bool) -> Bool {
        // Restrict termination to the exact OneDrive application bundle identifier.
        // Do not terminate File Provider, Finder, or all processes with a name prefix.
        let running = clients
        var accepted = true
        for application in running {
            let result = force ? application.forceTerminate() : application.terminate()
            accepted = accepted && result
        }
        return accepted
    }

    func launch(_ url: URL) async throws {
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = false
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            NSWorkspace.shared.openApplication(at: url, configuration: configuration) { _, error in
                if let error { continuation.resume(throwing: error) }
                else { continuation.resume() }
            }
        }
    }

    func openResetScript(_ url: URL) async throws {
        guard let terminal = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.apple.Terminal") else {
            throw RepairError.terminalUnavailable
        }
        let configuration = NSWorkspace.OpenConfiguration()
        configuration.activates = true
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            NSWorkspace.shared.open([url], withApplicationAt: terminal, configuration: configuration) { _, error in
                if let error { continuation.resume(throwing: error) }
                else { continuation.resume() }
            }
        }
    }

    func pause() async throws { try await Task.sleep(nanoseconds: 250_000_000) }
}
