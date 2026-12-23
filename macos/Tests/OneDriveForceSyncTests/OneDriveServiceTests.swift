import AppKit

@MainActor
enum CheckReport {
    static var failures: [String] = []
    static var currentTest = ""
}

@MainActor
func expectEqual<T: Equatable>(_ actual: T, _ expected: T, file: StaticString = #fileID, line: UInt = #line) {
    if actual != expected { fail("Expected \(expected), got \(actual)", file: file, line: line) }
}

@MainActor
func expectTrue(_ condition: Bool, file: StaticString = #fileID, line: UInt = #line) {
    if !condition { fail("Expected true", file: file, line: line) }
}

@MainActor
func expectFalse(_ condition: Bool, file: StaticString = #fileID, line: UInt = #line) {
    if condition { fail("Expected false", file: file, line: line) }
}

@MainActor
func expectNil<T>(_ value: T?, file: StaticString = #fileID, line: UInt = #line) {
    if value != nil { fail("Expected nil", file: file, line: line) }
}

@MainActor
func fail(_ message: String, file: StaticString = #fileID, line: UInt = #line) {
    CheckReport.failures.append("\(CheckReport.currentTest): \(message) (\(file):\(line))")
}

@MainActor
private final class FakeHost: OneDriveHost {
    let client = URL(fileURLWithPath: "/Applications/测试 空格/OneDrive.app")
    var installed = true
    var running = true
    var terminationAccepted = true
    var terminationWorks = true
    var launchWorks = true
    var resetAvailable = true
    var resetFails = false
    var launches: [URL] = []
    var terminations: [Bool] = []
    var resets: [URL] = []
    var pauses = 0

    func applicationCandidates() -> [URL] { [client] }
    func installation(at url: URL) -> ClientInstallation? {
        guard installed, url == client else { return nil }
        return ClientInstallation(url: client, version: "26.168", resetScript: resetAvailable ?
            client.appendingPathComponent("Contents/Resources/ResetOneDriveAppStandalone.command") : nil)
    }
    func isRunning() -> Bool { running }
    func syncFolders() -> [URL] { [URL(fileURLWithPath: "/Users/测试/Library/CloudStorage/OneDrive-个人")] }
    func requestTermination(force: Bool) -> Bool {
        terminations.append(force)
        if terminationAccepted && terminationWorks { running = false }
        return terminationAccepted
    }
    func launch(_ url: URL) async throws {
        launches.append(url)
        if launchWorks { running = true }
    }
    func openResetScript(_ url: URL) async throws {
        if resetFails { throw RepairError.terminalUnavailable }
        resets.append(url)
    }
    func pause() async throws { pauses += 1 }
}

final class OneDriveServiceTests {
    @MainActor func testSnapshotIsReadOnlyAndPreservesUnicodePaths() {
        let host = FakeHost()
        let snapshot = OneDriveService(host: host).snapshot()
        expectEqual(snapshot.status, "正在运行")
        expectEqual(snapshot.installation?.url.path, "/Applications/测试 空格/OneDrive.app")
        expectEqual(snapshot.folders.first?.lastPathComponent, "OneDrive-个人")
        expectTrue(host.launches.isEmpty)
        expectTrue(host.terminations.isEmpty)
        expectTrue(host.resets.isEmpty)
    }

    @MainActor func testNormalRestartStopsThenLaunches() async throws {
        let host = FakeHost()
        try await OneDriveService(host: host).restart()
        expectEqual(host.terminations, [false])
        expectEqual(host.launches, [host.client])
        expectTrue(host.running)
    }

    @MainActor func testStoppedClientCanRestartWithoutTermination() async throws {
        let host = FakeHost()
        host.running = false
        try await OneDriveService(host: host).restart()
        expectTrue(host.terminations.isEmpty)
        expectEqual(host.launches, [host.client])
    }

    @MainActor func testStartIsIdempotent() async throws {
        let host = FakeHost()
        try await OneDriveService(host: host).start()
        expectTrue(host.launches.isEmpty)
        expectTrue(host.terminations.isEmpty)
    }

    @MainActor func testMissingInstallationDoesNotStopRunningClient() async {
        let host = FakeHost()
        host.installed = false
        do {
            try await OneDriveService(host: host).restart()
            fail("Expected missing installation")
        } catch { expectEqual(error as? RepairError, .notInstalled) }
        expectTrue(host.terminations.isEmpty)
        expectTrue(host.running)
    }

    @MainActor func testTerminationFailureNeverAutoForcesOrLaunches() async {
        let host = FakeHost()
        host.terminationAccepted = false
        do {
            try await OneDriveService(host: host, attempts: 2).restart()
            fail("Expected termination failure")
        } catch { expectEqual(error as? RepairError, .stillRunning) }
        expectEqual(host.terminations, [false])
        expectTrue(host.launches.isEmpty)
    }

    @MainActor func testTerminationTimeoutDoesNotLaunchDuplicate() async {
        let host = FakeHost()
        host.terminationWorks = false
        do {
            try await OneDriveService(host: host, attempts: 2).restart()
            fail("Expected timeout")
        } catch { expectEqual(error as? RepairError, .stillRunning) }
        expectEqual(host.pauses, 2)
        expectTrue(host.launches.isEmpty)
        expectEqual(host.terminations, [false])
    }

    @MainActor func testForceRestartRequiresExplicitForceFlag() async throws {
        let host = FakeHost()
        try await OneDriveService(host: host).restart(force: true)
        expectEqual(host.terminations, [true])
        expectEqual(host.launches, [host.client])
    }

    @MainActor func testLaunchRequestIsNotProofOfRunning() async {
        let host = FakeHost()
        host.running = false
        host.launchWorks = false
        do {
            try await OneDriveService(host: host, attempts: 2).start()
            fail("Expected launch failure")
        } catch { expectEqual(error as? RepairError, .launchFailed) }
        expectEqual(host.pauses, 2)
    }

    @MainActor func testMissingResetScriptDoesNotStopClient() async {
        let host = FakeHost()
        host.resetAvailable = false
        do {
            try await OneDriveService(host: host).beginReset()
            fail("Expected missing reset script")
        } catch { expectEqual(error as? RepairError, .resetUnavailable) }
        expectTrue(host.terminations.isEmpty)
        expectTrue(host.resets.isEmpty)
    }

    @MainActor func testResetOpensExactOfficialScriptAndDoesNotAutoRestart() async throws {
        let host = FakeHost()
        try await OneDriveService(host: host).beginReset()
        expectEqual(host.terminations, [false])
        expectEqual(host.resets, [host.client.appendingPathComponent("Contents/Resources/ResetOneDriveAppStandalone.command")])
        expectTrue(host.launches.isEmpty)
        expectFalse(host.running)
    }

    @MainActor func testTerminalFailureIsReported() async {
        let host = FakeHost()
        host.resetFails = true
        do {
            try await OneDriveService(host: host).beginReset()
            fail("Expected Terminal failure")
        } catch { expectEqual(error as? RepairError, .terminalUnavailable) }
        expectTrue(host.launches.isEmpty)
    }

    @MainActor func testInstalledClientMustHaveMicrosoftBundleID() throws {
        let fixture = try makeFixture(bundleID: "example.unrelated", scripts: ["ResetOneDriveAppStandalone.command"])
        defer { try? FileManager.default.removeItem(at: fixture.deletingLastPathComponent()) }
        expectNil(MacOneDriveHost().installation(at: fixture))
    }

    @MainActor func testStandaloneAndAppStoreResetScriptSelection() throws {
        let scripts = ["ResetOneDriveAppStandalone.command", "ResetOneDriveApp.command"]
        let standalone = try makeFixture(bundleID: "com.microsoft.OneDrive", scripts: scripts)
        let store = try makeFixture(bundleID: "com.microsoft.OneDrive", scripts: scripts, store: true)
        defer {
            try? FileManager.default.removeItem(at: standalone.deletingLastPathComponent())
            try? FileManager.default.removeItem(at: store.deletingLastPathComponent())
        }
        expectEqual(MacOneDriveHost().installation(at: standalone)?.resetScript?.lastPathComponent,
                       "ResetOneDriveAppStandalone.command")
        expectEqual(MacOneDriveHost().installation(at: store)?.resetScript?.lastPathComponent,
                       "ResetOneDriveApp.command")
    }

    private func makeFixture(bundleID: String, scripts: [String], store: Bool = false) throws -> URL {
        let files = FileManager.default
        let root = files.temporaryDirectory.appendingPathComponent("OneDriveTests-\(UUID().uuidString)", isDirectory: true)
        let app = root.appendingPathComponent("测试 OneDrive.app", isDirectory: true)
        let contents = app.appendingPathComponent("Contents", isDirectory: true)
        try files.createDirectory(at: contents.appendingPathComponent("MacOS"), withIntermediateDirectories: true)
        try files.createDirectory(at: contents.appendingPathComponent("Resources"), withIntermediateDirectories: true)
        let plist: [String: String] = ["CFBundleIdentifier": bundleID, "CFBundleExecutable": "OneDrive",
                                     "CFBundlePackageType": "APPL", "CFBundleShortVersionString": "1.2.3"]
        try PropertyListSerialization.data(fromPropertyList: plist, format: .xml, options: 0)
            .write(to: contents.appendingPathComponent("Info.plist"))
        let executable = contents.appendingPathComponent("MacOS/OneDrive")
        try Data("#!/bin/sh\nexit 0\n".utf8).write(to: executable)
        try files.setAttributes([.posixPermissions: 0o755], ofItemAtPath: executable.path)
        for script in scripts {
            try Data("#!/bin/sh\nexit 0\n".utf8).write(to: contents.appendingPathComponent("Resources/\(script)"))
        }
        if store {
            try files.createDirectory(at: contents.appendingPathComponent("_MASReceipt"), withIntermediateDirectories: true)
            try Data().write(to: contents.appendingPathComponent("_MASReceipt/receipt"))
        }
        return app
    }
}

/// A framework-free runner: Apple Command Line Tools alone can run these checks.
@main
private struct ServiceChecks {
    @MainActor static func main() async {
        setbuf(stdout, nil)
        let tests = OneDriveServiceTests()
        let checks: [(String, @MainActor () async throws -> Void)] = [
            ("只读诊断与中文路径", { tests.testSnapshotIsReadOnlyAndPreservesUnicodePaths() }),
            ("正常重启", { try await tests.testNormalRestartStopsThenLaunches() }),
            ("已停止客户端重启", { try await tests.testStoppedClientCanRestartWithoutTermination() }),
            ("重复启动", { try await tests.testStartIsIdempotent() }),
            ("缺少安装包时保留运行客户端", { await tests.testMissingInstallationDoesNotStopRunningClient() }),
            ("退出拒绝时不强杀", { await tests.testTerminationFailureNeverAutoForcesOrLaunches() }),
            ("退出超时不重复启动", { await tests.testTerminationTimeoutDoesNotLaunchDuplicate() }),
            ("显式强制重启", { try await tests.testForceRestartRequiresExplicitForceFlag() }),
            ("启动请求后验证运行状态", { await tests.testLaunchRequestIsNotProofOfRunning() }),
            ("缺少重置程序时保留客户端", { await tests.testMissingResetScriptDoesNotStopClient() }),
            ("官方重置程序路径与手动重启", { try await tests.testResetOpensExactOfficialScriptAndDoesNotAutoRestart() }),
            ("终端失败报告", { await tests.testTerminalFailureIsReported() }),
            ("安装包标识验证", { try tests.testInstalledClientMustHaveMicrosoftBundleID() }),
            ("独立版与商店版脚本选择", { try tests.testStandaloneAndAppStoreResetScriptSelection() })
        ] + StalledItemChecks.all + MacCleanupChecks.all + CleanupAdviceChecks.all
        for (name, check) in checks {
            CheckReport.currentTest = name
            let previous = CheckReport.failures.count
            do { try await check() }
            catch { fail("Unexpected error: \(error)") }
            print("\(CheckReport.failures.count == previous ? "PASS" : "FAIL") \(name)")
        }
        if !CheckReport.failures.isEmpty {
            for failure in CheckReport.failures { print(failure) }
            exit(1)
        }
        print("\(checks.count) checks passed. No real OneDrive processes were modified.")
    }
}
