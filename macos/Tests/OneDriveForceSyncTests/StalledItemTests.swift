import Foundation
import SQLite3

private final class StalledFixture {
    let base: URL
    let root: URL
    let backup: URL
    let dbURL: URL
    var db: OpaquePointer?
    var account: SyncCheckAccount { SyncCheckAccount(root: root, database: dbURL) }

    init() throws {
        base = FileManager.default.temporaryDirectory.appendingPathComponent("StalledChecks-\(UUID().uuidString)")
        root = base.appendingPathComponent("OneDrive-个人")
        backup = base.appendingPathComponent("本机 备份")
        dbURL = base.appendingPathComponent("SyncEngineDatabase.db")
        try FileManager.default.createDirectory(at: root.appendingPathComponent("Apps"), withIntermediateDirectories: true)
        guard sqlite3_open(dbURL.path, &db) == SQLITE_OK else { throw StalledCheckError(message: "Fixture open failed") }
        try sql("""
            CREATE TABLE od_ClientFolder_Records(resourceID TEXT PRIMARY KEY,parentResourceID TEXT,folderName TEXT);
            CREATE TABLE od_ClientFile_Records(resourceID TEXT,parentResourceID TEXT,fileName TEXT,fileStatus INTEGER);
            CREATE TABLE od_ClientFilePostponedChange_Records(parentResourceID TEXT,fileName TEXT,postponedCount INTEGER);
            CREATE TABLE od_ClientFolderPostponedChange_Records(folderName TEXT);
            CREATE TABLE od_ScopeInfo_Records(lastKnownFolderPath TEXT);
            INSERT INTO od_ClientFolder_Records VALUES('APP','ROOT','Apps');
            """)
        try sql("INSERT INTO od_ScopeInfo_Records VALUES(\(quote(root.path)))")
    }
    deinit { if let db { sqlite3_close(db) }; try? FileManager.default.removeItem(at: base) }
    func quote(_ value: String) -> String { "'" + value.replacingOccurrences(of: "'", with: "''") + "'" }
    func sql(_ text: String) throws {
        guard sqlite3_exec(db, text, nil, nil, nil) == SQLITE_OK else {
            throw StalledCheckError(message: "Fixture SQL failed: \(String(cString: sqlite3_errmsg(db)))")
        }
    }
    func folder(_ id: String, name: String, parent: String = "APP") throws {
        try sql("INSERT INTO od_ClientFolder_Records VALUES(\(quote(id)),\(quote(parent)),\(quote(name)))")
    }
    func file(_ name: String, parent: String = "APP", status: Int? = 3, retries: Int? = nil) throws {
        if let status { try sql("INSERT INTO od_ClientFile_Records VALUES(\(quote(UUID().uuidString)),\(quote(parent)),\(quote(name)),\(status))") }
        if let retries { try sql("INSERT INTO od_ClientFilePostponedChange_Records VALUES(\(quote(parent)),\(quote(name)),\(retries))") }
    }
    func url(_ relative: String) -> URL { root.appendingPathComponent(relative) }
    func link(_ relative: String, target: String = "/nonexistent-stalled-fixture/python3") throws {
        let url = url(relative)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try FileManager.default.createSymbolicLink(atPath: url.path, withDestinationPath: target)
    }
    func write(_ relative: String, text: String) throws {
        let url = url(relative)
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(text.utf8).write(to: url)
    }
    func service(_ host: any LinkRepairHost = FixtureRepairHost()) -> StalledItemService {
        StalledItemService(backupRoot: backup, host: host)
    }
}

/// All removals stay inside disposable fixtures, never in the real Trash or OneDrive.
private final class FixtureRepairHost: LinkRepairHost, @unchecked Sendable {
    var failedPaths: Set<String> = []
    var beforeMove: ((URL) throws -> Void)?
    var afterRead: ((URL) throws -> Void)?
    var readError: Error?
    var moves = 0
    var trashes = 0
    func removeLink(_ item: StalledItem, root: URL, destination: URL) throws {
        _ = try LinkRepairFiles.requireSameBrokenLink(item, root: root)
        try beforeMove?(destination)
        if failedPaths.contains(item.id) { throw StalledCheckError(message: "模拟权限失败") }
        try FileManager.default.moveItem(at: root.appendingPathComponent(item.relativePath), to: destination)
        moves += 1
    }
    func readReplacement(_ url: URL, root: URL, limit: Int) throws -> SmallFilePayload {
        if let readError { throw readError }
        let (data, identity) = try LinkRepairFiles.readSmallFile(url, root: root, limit: limit)
        try afterRead?(url)
        return SmallFilePayload(data: data, identity: identity)
    }
    func trashReplacement(_ url: URL, root: URL, payload: SmallFilePayload) throws {
        let (data, identity) = try LinkRepairFiles.readSmallFile(url, root: root, limit: 4_096)
        guard data == payload.data, identity == payload.identity else { throw StalledCheckError(message: "文件已变化，已保留。") }
        let trash = root.deletingLastPathComponent().appendingPathComponent("fixture-trash-\(UUID().uuidString)")
        try FileManager.default.moveItem(at: url, to: trash)
        trashes += 1
    }
}

@MainActor
enum StalledItemChecks {
    static let all: [(String, @MainActor () async throws -> Void)] = [
        ("16 个失效链接：14 个候选与 2 个重试", {
            let f = try StalledFixture(), service = f.service()
            for n in 0..<14 { try f.file("库\(n).dylib"); try f.link("Apps/库\(n).dylib") }
            for name in ["python", "python3.9"] { try f.file(name, status: nil, retries: 210); try f.link("Apps/\(name)") }
            let result = try await service.inspect(f.account)
            expectEqual(result.candidateCount, 14); expectEqual(result.postponedFiles, 2)
            expectEqual(result.removable.count, 16)
            expectEqual(result.items.filter { $0.retries == 210 }.count, 2)
        }),
        ("队列读取不修改数据库", {
            let f = try StalledFixture(); try f.file("失效 链接"); try f.link("Apps/失效 链接")
            let before = try Data(contentsOf: f.dbURL)
            _ = try await f.service().inspect(f.account)
            expectEqual(try Data(contentsOf: f.dbURL), before)
        }),
        ("重复队列合并并保留重试次数", {
            let f = try StalledFixture(); try f.file("python", retries: 162); try f.link("Apps/python")
            let result = try await f.service().inspect(f.account)
            expectEqual(result.items.count, 1); expectEqual(result.items[0].retries, 162)
        }),
        ("普通文件不会进入移除名单", {
            let f = try StalledFixture(); try f.file("正文.md"); try f.write("Apps/正文.md", text: "用户的文件")
            let result = try await f.service().inspect(f.account)
            expectTrue(result.removable.isEmpty); expectEqual(result.items[0].kind, .ordinaryFile)
            do { _ = try await f.service().remove(result, selected: [result.items[0].id]); fail("Expected refusal") }
            catch { expectTrue(error.localizedDescription.contains("失效链接")) }
            expectEqual(try String(contentsOf: f.url("Apps/正文.md")), "用户的文件")
        }),
        ("目标存在的链接保留", {
            let f = try StalledFixture(); try f.file("有效链接")
            let target = f.base.appendingPathComponent("外部 文件")
            try Data("保留".utf8).write(to: target); try f.link("Apps/有效链接", target: target.path)
            let result = try await f.service().inspect(f.account)
            expectTrue(result.removable.isEmpty); expectEqual(result.items[0].kind, .supportedTargetLink)
            expectEqual(try String(contentsOf: target), "保留")
        }),
        ("缺失本机项目仅显示", {
            let f = try StalledFixture(); try f.file("已删除")
            let result = try await f.service().inspect(f.account)
            expectEqual(result.items[0].kind, .missing); expectTrue(result.removable.isEmpty)
        }),
        ("拒绝路径穿越及绝对文件名", {
            let f = try StalledFixture(); try f.file(".."); try f.file("/outside"); try f.file("a/b")
            let result = try await f.service().inspect(f.account)
            expectTrue(result.items.isEmpty); expectTrue(!result.warnings.isEmpty)
            expectFalse(LinkRepairFiles.safeComponent("a\0b"))
        }),
        ("符号链接上级路径不会越界", {
            let f = try StalledFixture(); try f.folder("SUB", name: "跳转")
            let outside = f.base.appendingPathComponent("outside")
            try FileManager.default.createDirectory(at: outside, withIntermediateDirectories: true)
            try f.link("Apps/跳转", target: outside.path)
            try FileManager.default.createSymbolicLink(atPath: outside.appendingPathComponent("python").path, withDestinationPath: "/missing")
            try f.file("python", parent: "SUB")
            let result = try await f.service().inspect(f.account)
            expectEqual(result.items[0].kind, .unsafe); expectTrue(result.removable.isEmpty)
        }),
        ("父目录循环不会生成猜测路径", {
            let f = try StalledFixture(); try f.folder("A", name: "a", parent: "B"); try f.folder("B", name: "b", parent: "A")
            try f.file("python", parent: "A")
            let result = try await f.service().inspect(f.account)
            expectTrue(result.items.isEmpty); expectTrue(!result.warnings.isEmpty)
        }),
        ("未知父目录不会截断成根目录", {
            let f = try StalledFixture(); try f.file("python", parent: "UNKNOWN")
            let result = try await f.service().inspect(f.account)
            expectTrue(result.items.isEmpty); expectTrue(!result.warnings.isEmpty)
        }),
        ("不兼容数据库格式安全失败", {
            let f = try StalledFixture(); try f.sql("DROP TABLE od_ClientFilePostponedChange_Records")
            do { _ = try await f.service().inspect(f.account); fail("Expected schema refusal") }
            catch { expectTrue(error.localizedDescription.contains("格式")) }
            expectFalse(FileManager.default.fileExists(atPath: f.backup.path))
        }),
        ("未选择项目不会创建备份或移除", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python")
            let service = f.service(), result = try await service.inspect(f.account)
            do { _ = try await service.remove(result, selected: []); fail("Expected empty selection refusal") } catch {}
            expectFalse(FileManager.default.fileExists(atPath: f.backup.path))
            expectEqual(try FileManager.default.destinationOfSymbolicLink(atPath: f.url("Apps/python").path), "/nonexistent-stalled-fixture/python3")
        }),
        ("检查后变为普通文件则整批停止", {
            let f = try StalledFixture(); try f.file("a"); try f.file("b"); try f.link("Apps/a"); try f.link("Apps/b")
            let service = f.service(), result = try await service.inspect(f.account)
            try FileManager.default.removeItem(at: f.url("Apps/b")); try f.write("Apps/b", text: "新正文")
            do { _ = try await service.remove(result, selected: Set(result.items.map(\.id))); fail("Expected change refusal") }
            catch { expectTrue(error.localizedDescription.contains("变化")) }
            expectFalse(FileManager.default.fileExists(atPath: f.backup.path))
            expectEqual(try FileManager.default.destinationOfSymbolicLink(atPath: f.url("Apps/a").path), "/nonexistent-stalled-fixture/python3")
            expectEqual(try String(contentsOf: f.url("Apps/b")), "新正文")
        }),
        ("备份完成后仅移除勾选的链接", {
            let f = try StalledFixture(); try f.file("中文 空格"); try f.file("保留"); try f.link("Apps/中文 空格"); try f.link("Apps/保留")
            let host = FixtureRepairHost()
            host.beforeMove = { destination in
                let batchRoot = destination.deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
                guard FileManager.default.fileExists(atPath: batchRoot.appendingPathComponent("inspection.json").path),
                      try FileManager.default.destinationOfSymbolicLink(atPath: batchRoot.appendingPathComponent("original-links/Apps/中文 空格").path) == "/nonexistent-stalled-fixture/python3" else {
                    throw StalledCheckError(message: "Backup was not completed first")
                }
            }
            let service = f.service(host), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: ["Apps/中文 空格"])
            expectEqual(batch.removedCount, 1); expectEqual(host.moves, 1)
            expectNil(try LinkRepairFiles.metadata(f.url("Apps/中文 空格")))
            expectTrue(try LinkRepairFiles.metadata(f.url("Apps/保留")) != nil)
            let permissions = try FileManager.default.attributesOfItem(atPath: batch.directory.appendingPathComponent("receipt.json").path)[.posixPermissions] as? NSNumber
            expectEqual(permissions?.intValue, 0o600)
        }),
        ("备份目录不可放在同步根目录内", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python")
            let service = StalledItemService(backupRoot: f.url("Backup"), host: FixtureRepairHost())
            let result = try await service.inspect(f.account)
            do { _ = try await service.remove(result, selected: ["Apps/python"]); fail("Expected unsafe backup refusal") } catch {}
            expectTrue(try LinkRepairFiles.metadata(f.url("Apps/python")) != nil)
        }),
        ("系统文件协调保留原链接到本机备份", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python", target: "/python3")
            let service = f.service(MacLinkRepairHost()), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: ["Apps/python"])
            expectEqual(batch.removedCount, 1)
            expectNil(try LinkRepairFiles.metadata(f.url("Apps/python")))
            expectEqual(try FileManager.default.destinationOfSymbolicLink(atPath: batch.directory.appendingPathComponent("removed-links/Apps/python").path), "/python3")
        }),
        ("部分移除失败保留备份与逐项结果", {
            let f = try StalledFixture(); try f.file("a"); try f.file("b"); try f.link("Apps/a"); try f.link("Apps/b")
            let host = FixtureRepairHost(); host.failedPaths = ["Apps/b"]
            let service = f.service(host), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: Set(result.items.map(\.id)))
            expectEqual(batch.removedCount, 1)
            expectTrue(batch.entries[1].note.contains("失败"))
            expectTrue(try LinkRepairFiles.metadata(f.url("Apps/b")) != nil)
            expectEqual(try FileManager.default.destinationOfSymbolicLink(atPath: batch.directory.appendingPathComponent("original-links/Apps/b").path), "/nonexistent-stalled-fixture/python3")
        }),
        ("云端恢复的链接内容文件核验备份后清理", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python", target: "/python3")
            let host = FixtureRepairHost(), service = f.service(host), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: ["Apps/python"])
            try f.write("Apps/python", text: "python3")
            let finished = await service.finish(batch, waitForClient: false)
            expectEqual(host.trashes, 1); expectTrue(finished.entries[0].replacementRemoved)
            expectTrue(finished.remainingPaths.isEmpty)
            expectEqual(try String(contentsOf: finished.directory.appendingPathComponent("cloud-copy-files/Apps/python")), "python3")
        }),
        ("重新出现的不同内容普通文件保留", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python", target: "/python3")
            let host = FixtureRepairHost(), service = f.service(host), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: ["Apps/python"])
            try f.write("Apps/python", text: "正文abc")
            let finished = await service.finish(batch, waitForClient: false)
            expectEqual(host.trashes, 0); expectEqual(finished.remainingPaths, ["Apps/python"])
            expectEqual(try String(contentsOf: f.url("Apps/python")), "正文abc")
        }),
        ("核验后内容变化则保留文件", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python", target: "/python3")
            let host = FixtureRepairHost(); host.afterRead = { try Data("changed".utf8).write(to: $0) }
            let service = f.service(host), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: ["Apps/python"])
            try f.write("Apps/python", text: "python3")
            let finished = await service.finish(batch, waitForClient: false)
            expectEqual(host.trashes, 0); expectTrue(!finished.remainingPaths.isEmpty)
            expectEqual(try String(contentsOf: f.url("Apps/python")), "changed")
        }),
        ("云端下载超时会保留同名文件", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python", target: "/python3")
            let host = FixtureRepairHost(); host.readError = StalledCheckError(message: "模拟下载超时")
            let service = f.service(host), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: ["Apps/python"])
            try f.write("Apps/python", text: "python3")
            let finished = await service.finish(batch, waitForClient: false)
            expectEqual(host.trashes, 0); expectTrue(finished.entries[0].note.contains("超时"))
            expectEqual(try String(contentsOf: f.url("Apps/python")), "python3")
        }),
        ("已消失的原路径复查不误报仍存在", {
            let f = try StalledFixture(); try f.file("python"); try f.link("Apps/python")
            let service = f.service(), result = try await service.inspect(f.account)
            let batch = try await service.remove(result, selected: ["Apps/python"])
            try f.sql("DELETE FROM od_ClientFile_Records")
            let finished = await service.finish(batch, waitForClient: false)
            expectTrue(finished.remainingPaths.isEmpty); expectEqual(finished.verification?.candidateCount, 0)
            expectTrue(finished.summary.contains("云端最终状态"))
        }),
        ("有界读取拒绝大文件和符号链接", {
            let f = try StalledFixture(); try f.write("Apps/big", text: String(repeating: "x", count: 5_000)); try f.link("Apps/link")
            for path in ["Apps/big", "Apps/link"] {
                do { _ = try LinkRepairFiles.readSmallFile(f.url(path), root: f.root, limit: 4_096); fail("Expected bounded read refusal") } catch {}
            }
            expectFalse(StalledItemService.matchesLinkPayload(Data("python3extra".utf8), target: "/python3"))
            expectTrue(StalledItemService.matchesLinkPayload(Data("PIL/.dylibs/libtiff.6.dylib".utf8), target: "/PIL/.dylibs/libtiff.6.dylib"))
        }),
        ("账户记录与根目录可靠匹配", {
            let f = try StalledFixture()
            let settings = f.base.appendingPathComponent("settings")
            let personal = settings.appendingPathComponent("Personal")
            try FileManager.default.createDirectory(at: personal, withIntermediateDirectories: true)
            try FileManager.default.copyItem(at: f.dbURL, to: personal.appendingPathComponent("SyncEngineDatabase.db"))
            let accounts = try await f.service().accounts(roots: [f.root], settingsDirectories: [settings])
            expectEqual(accounts.count, 1); expectEqual(accounts[0].root, f.root)
            let other = f.base.appendingPathComponent("OneDrive-其他")
            do { _ = try await f.service().accounts(roots: [other], settingsDirectories: [settings]); fail("Expected account mapping refusal") } catch {}
        })
    ]
}
