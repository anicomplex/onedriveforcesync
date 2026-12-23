import Foundation
import Darwin

private final class CleanupFixture {
    let base = FileManager.default.temporaryDirectory.appendingPathComponent("MacCleanupChecks-\(UUID().uuidString)")
    let roots: [CleanupRoot]
    init() throws {
        let directory = base
        roots = CleanupCategory.allCases.map { CleanupRoot(url: directory.appendingPathComponent($0 == .caches ? "Caches" : $0 == .logs ? "Logs" : "Temporary"), category: $0, system: false) }
        for root in roots { try FileManager.default.createDirectory(at: root.url, withIntermediateDirectories: true) }
    }
    deinit { try? FileManager.default.removeItem(at: base) }
    var service: MacCleanupService { MacCleanupService(roots: roots) }
    func file(_ name: String, category: CleanupCategory = .caches, days: Int = 40, text: String = "discardable cache") throws -> URL {
        let url = roots.first { $0.category == category }!.url.appendingPathComponent(name)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(text.utf8).write(to: url)
        let stamp = Int(Date().timeIntervalSince1970) - days * 86_400
        let times = [timeval(tv_sec: stamp, tv_usec: 0), timeval(tv_sec: stamp, tv_usec: 0)]
        guard times.withUnsafeBufferPointer({ utimes(url.path, $0.baseAddress) }) == 0 else { throw CleanupError(message: "Fixture timestamp failed") }
        return url
    }
    func scan(apps: [String] = [], paths: [String] = [], open: Set<String> = []) async throws -> CleanupScan {
        try await service.scan(runningApps: apps, protectedPaths: paths, cancellation: CleanupCancellation(), openPaths: open)
    }
    func clean(_ scan: CleanupScan, mode: CleanupMode = .delete, open: Set<String> = [], token: CleanupCancellation = CleanupCancellation()) async throws -> CleanupReceipt {
        try await service.clean(scan, selectedGroups: Set(scan.groups.map(\.id)), mode: mode, runningApps: [], protectedPaths: [], cancellation: token,
                                directory: base.appendingPathComponent("Receipt"), openPaths: open)
    }
}

@MainActor
enum MacCleanupChecks {
    static let all: [(String, @MainActor () async throws -> Void)] = [
        ("全机清理包含用户和系统目录", {
            let roots = MacCleanupFiles.roots()
            expectTrue(roots.count >= 7)
            expectTrue(roots.contains { $0.url.path == "/Library/Caches" && $0.system })
            expectTrue(roots.contains { $0.url.path == "/private/var/log" && $0.system })
            expectFalse(roots.contains { $0.url.path.contains("CloudStorage") })
        }),
        ("终端参数中的空格与命令字符不会执行", {
            let value = "spaces ' quote $((9+1)) `false`\nnext line"
            let process = Process(), output = Pipe()
            process.executableURL = URL(fileURLWithPath: "/bin/zsh")
            process.arguments = ["-c", "printf %s " + CleanupAdministrator.shellQuote(value)]
            process.standardOutput = output; try process.run(); process.waitUntilExit()
            expectEqual(process.terminationStatus, 0)
            expectEqual(String(data: output.fileHandleForReading.readDataToEndOfFile(), encoding: .utf8), value)
        }),
        ("缓存、日志、临时文件各自保留期限", {
            let f = try CleanupFixture()
            _ = try f.file("old.bin", days: 8); _ = try f.file("new.bin", days: 6)
            _ = try f.file("old.log", category: .logs, days: 31); _ = try f.file("recent.log", category: .logs, days: 29)
            _ = try f.file("old.tmp", category: .temporary, days: 8)
            let scan = try await f.scan()
            expectEqual(scan.files.count, 3); expectTrue(scan.bytes > 0)
        }),
        ("扫描只读且不自动选择或删除", {
            let f = try CleanupFixture(), url = try f.file("old.bin")
            let scan = try await f.scan()
            expectEqual(scan.files.count, 1); expectTrue(FileManager.default.fileExists(atPath: url.path))
            expectFalse(FileManager.default.fileExists(atPath: f.base.appendingPathComponent("Receipt").path))
        }),
        ("扫描跳过命名管道等特殊文件且能继续读取目录", {
            let f = try CleanupFixture()
            let pipe = f.roots[0].url.appendingPathComponent("waiting-pipe")
            expectEqual(mkfifo(pipe.path, 0o600), 0)
            _ = try f.file("App/old.bin")
            let started = Date(), scan = try await f.scan()
            expectEqual(scan.files.count, 1)
            expectEqual(scan.files[0].relative, "App/old.bin")
            expectTrue(Date().timeIntervalSince(started) < 5)
        }),
        ("OneDrive 和云同步数据不纳入垃圾", {
            let f = try CleanupFixture()
            _ = try f.file("com.microsoft.OneDrive/cache.bin"); _ = try f.file("com.apple.FileProvider/cache.bin")
            _ = try f.file("app/Clouddocs/file.bin"); _ = try f.file("app/autorecovery/draft.bin")
            expectTrue(try await f.scan().files.isEmpty)
        }),
        ("保留正在运行应用的缓存", {
            let f = try CleanupFixture(); _ = try f.file("com.apple.Safari/cache.bin"); _ = try f.file("Other/cache.bin")
            let scan = try await f.scan(apps: ["com.apple.Safari"])
            expectEqual(scan.files.count, 1); expectTrue(scan.files.first?.relative.hasPrefix("Other/") == true)
        }),
        ("助手构建缓存可清理而诊断与同步缓存保留", {
            let f = try CleanupFixture()
            _ = try f.file("OneDriveForceSync/swift-build/old.o")
            _ = try f.file("OneDriveForceSync/checks/module-cache/old.pcm")
            _ = try f.file("OneDriveForceSync/pending-items.json")
            _ = try f.file("com.microsoft.OneDrive/old.bin")
            let scan = try await f.scan()
            expectEqual(scan.files.count, 2)
            expectTrue(scan.files.allSatisfy { $0.relative.contains("swift-build") || $0.relative.contains("module-cache") })
        }),
        ("保留打开的文件及目录", {
            let f = try CleanupFixture(), a = try f.file("App/a"), b = try f.file("Other/b")
            let scan = try await f.scan(open: [a.deletingLastPathComponent().path, b.path])
            expectTrue(scan.files.isEmpty)
        }),
        ("目录外的工作路径不会阻止整个缓存扫描", {
            let f = try CleanupFixture(); _ = try f.file("old.bin")
            let scan = try await f.scan(open: [f.base.path, "/private/var", "/"])
            expectEqual(scan.files.count, 1)
        }),
        ("不跟随链接读取或清理外部文件", {
            let f = try CleanupFixture(), outside = f.base.appendingPathComponent("External")
            try FileManager.default.createDirectory(at: outside, withIntermediateDirectories: true)
            let file = outside.appendingPathComponent("keep")
            try Data("keep".utf8).write(to: file)
            try FileManager.default.createSymbolicLink(atPath: f.roots[0].url.appendingPathComponent("Link").path, withDestinationPath: outside.path)
            expectTrue(try await f.scan().files.isEmpty)
            expectEqual(try String(contentsOf: file), "keep")
        }),
        ("保留数据库、配置、应用包与硬链接", {
            let f = try CleanupFixture()
            for name in ["a.db", "a.sqlite", "a.plist", "a.sqlite-wal", "App.app/file.bin"] { _ = try f.file(name) }
            let a = try f.file("hardlink.bin")
            try FileManager.default.linkItem(at: a, to: f.roots[0].url.appendingPathComponent("hardlink-copy.bin"))
            expectTrue(try await f.scan().files.isEmpty)
        }),
        ("保留云端占位与不可修改文件", {
            let f = try CleanupFixture(), url = try f.file("old.bin")
            var info = try LinkRepairFiles.metadata(url)!
            info.st_flags = 0x40000000
            expectFalse(MacCleanupFiles.oldRegular(info, root: f.roots[0], now: Date(), userID: getuid()))
            info.st_flags = UInt32(UF_IMMUTABLE)
            expectFalse(MacCleanupFiles.oldRegular(info, root: f.roots[0], now: Date(), userID: getuid()))
        }),
        ("只删除选中旧文件并保留目录与新文件", {
            let f = try CleanupFixture(), old = try f.file("App/old.bin"), recent = try f.file("App/new.bin", days: 1)
            let scan = try await f.scan(), result = try await f.clean(scan)
            expectEqual(result.count, 1); expectFalse(FileManager.default.fileExists(atPath: old.path))
            expectTrue(FileManager.default.fileExists(atPath: recent.path))
            expectTrue(FileManager.default.fileExists(atPath: old.deletingLastPathComponent().path))
            expectTrue(FileManager.default.fileExists(atPath: f.base.appendingPathComponent("Receipt/user-plan.json").path))
        }),
        ("检查后变化的文件保留并记录原因", {
            let f = try CleanupFixture(), file = try f.file("old.bin"), scan = try await f.scan()
            try Data("new contents".utf8).write(to: file)
            let result = try await f.clean(scan)
            expectEqual(result.count, 0); expectTrue(result.entries[0].note.contains("变化"))
            expectEqual(try String(contentsOf: file), "new contents")
        }),
        ("清理前新打开的文件保留", {
            let f = try CleanupFixture(), file = try f.file("old.bin"), scan = try await f.scan()
            let result = try await f.clean(scan, open: [file.path])
            expectEqual(result.count, 0); expectTrue(FileManager.default.fileExists(atPath: file.path))
        }),
        ("上级目录被换成链接后停止清理", {
            let f = try CleanupFixture(), original = try f.file("App/old.bin"), scan = try await f.scan()
            let moved = f.base.appendingPathComponent("Moved")
            try FileManager.default.moveItem(at: original.deletingLastPathComponent(), to: moved)
            try FileManager.default.createSymbolicLink(atPath: original.deletingLastPathComponent().path, withDestinationPath: moved.path)
            let result = try await f.clean(scan)
            expectEqual(result.count, 0); expectTrue(FileManager.default.fileExists(atPath: moved.appendingPathComponent("old.bin").path))
        }),
        ("路径穿越不能进入删除流程", {
            let f = try CleanupFixture(), url = try f.file("old.bin"), info = try LinkRepairFiles.metadata(url)!
            let invalid = CleanupFile(root: f.roots[0], relative: "../keep", identity: CleanupIdentity(info), allocated: 1, modifiedAt: Date())
            do { let (fd, _) = try MacCleanupFiles.parentDescriptor(invalid); close(fd); fail("Expected path refusal") } catch {}
            expectTrue(FileManager.default.fileExists(atPath: url.path))
        }),
        ("扫描和清理均可停止", {
            let f = try CleanupFixture(), url = try f.file("old.bin"), token = CleanupCancellation()
            let scan = try await f.scan(); token.cancel()
            let stopped = try await f.service.scan(runningApps: [], protectedPaths: [], cancellation: token, openPaths: [])
            expectTrue(stopped.files.isEmpty); expectTrue(stopped.warnings.contains { $0.contains("停止") })
            let result = try await f.clean(scan, token: token)
            expectEqual(result.count, 0); expectTrue(FileManager.default.fileExists(atPath: url.path))
        }),
        ("空选择不能清理", {
            let f = try CleanupFixture(), file = try f.file("old.bin"), scan = try await f.scan()
            do {
                _ = try await f.service.clean(scan, selectedGroups: [], mode: .delete, runningApps: [], protectedPaths: [], cancellation: CleanupCancellation(), directory: f.base.appendingPathComponent("Receipt"), openPaths: [])
                fail("Expected selection refusal")
            } catch {}
            expectTrue(FileManager.default.fileExists(atPath: file.path))
        }),
        ("废纸篓结果可恢复且不声称已释放空间", {
            let f = try CleanupFixture(), url = try f.file("old.bin"), scan = try await f.scan()
            let result = try await f.clean(scan, mode: .trash)
            expectEqual(result.count, 1); expectTrue(result.summary.contains("清空废纸篓后"))
            if let trashPath = result.entries[0].trashPath {
                try FileManager.default.moveItem(at: URL(fileURLWithPath: trashPath), to: url)
                expectTrue(FileManager.default.fileExists(atPath: url.path))
            } else { fail("Missing recovery path") }
        }),
        ("系统项目与用户清理严格分开", {
            let f = try CleanupFixture(), url = try f.file("old.bin")
            let systemRoot = CleanupRoot(url: f.roots[0].url, category: .caches, system: true)
            let service = MacCleanupService(roots: [systemRoot])
            let scan = try await service.scan(runningApps: [], protectedPaths: [], cancellation: CleanupCancellation(), openPaths: [])
            expectEqual(scan.files.count, 1)
            do {
                _ = try await service.clean(scan, selectedGroups: Set(scan.groups.map(\.id)), mode: .delete, runningApps: [], protectedPaths: [], cancellation: CleanupCancellation(), directory: f.base.appendingPathComponent("Receipt"), openPaths: [])
                fail("Expected system separation")
            } catch {}
            let plan = try await service.prepareSystemPlan(scan, selectedGroups: Set(scan.groups.map(\.id)), runningApps: [], protectedPaths: [], directory: f.base.appendingPathComponent("Receipt"))
            let decoded = try JSONDecoder().decode(CleanupPlan.self, from: Data(contentsOf: plan))
            expectEqual(decoded.mode, .delete); expectEqual(decoded.files.count, 1)
            expectTrue(FileManager.default.fileExists(atPath: url.path))
        }),
        ("管理员扫描请求无删除计划且结果可回读", {
            let f = try CleanupFixture(); _ = try f.file("old.bin")
            let directory = f.base.appendingPathComponent("ScanRequest")
            let requestURL = try await f.service.prepareSystemScan(runningApps: ["com.apple.Safari"], directory: directory)
            let request = try JSONDecoder().decode(CleanupSystemScanRequest.self, from: Data(contentsOf: requestURL))
            expectEqual(request.userID, getuid()); expectEqual(request.runningApps, ["com.apple.Safari"])
            let scan = try await f.scan(), data = try JSONEncoder().encode(scan)
            let decoded = try JSONDecoder().decode(CleanupScan.self, from: data)
            expectEqual(decoded.files.count, 1); expectEqual(decoded.groups.count, 1); expectEqual(decoded.bytes, scan.bytes)
            expectTrue(FileManager.default.fileExists(atPath: f.roots[0].url.appendingPathComponent("old.bin").path))
        })
    ]
}
