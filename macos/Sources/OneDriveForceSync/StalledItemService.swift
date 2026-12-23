import Foundation
import SQLite3
import Darwin

struct SyncCheckAccount: Identifiable, Hashable, Codable, Sendable {
    let root: URL
    let database: URL
    var id: String { database.path + "|" + root.path }
    var label: String { root.lastPathComponent }
}

enum StalledItemKind: String, Codable, Sendable {
    case brokenLink, supportedTargetLink, ordinaryFile, missing, unsafe
    var title: String {
        switch self {
        case .brokenLink: return "失效链接 · 可备份移除"
        case .supportedTargetLink: return "符号链接 · 需人工确认"
        case .ordinaryFile: return "普通项目 · 保留"
        case .missing: return "本机已不存在"
        case .unsafe: return "路径无法确认 · 保留"
        }
    }
}

struct FileIdentity: Codable, Equatable, Sendable {
    let device: Int32
    let inode: UInt64
    let modifiedSeconds: Int64
    let modifiedNanoseconds: Int64
    init(_ info: stat) {
        device = info.st_dev; inode = info.st_ino
        modifiedSeconds = Int64(info.st_mtimespec.tv_sec)
        modifiedNanoseconds = Int64(info.st_mtimespec.tv_nsec)
    }
}

struct StalledItem: Identifiable, Codable, Sendable {
    let relativePath: String
    let kind: StalledItemKind
    let target: String?
    let identity: FileIdentity?
    let retries: Int
    let reason: String
    var id: String { relativePath }
    var canRemove: Bool { kind == .brokenLink && target != nil && identity != nil }
}

struct StalledInspection: Codable, Sendable {
    let account: SyncCheckAccount
    let checkedAt: Date
    let candidateCount: Int
    let postponedFiles: Int
    let postponedFolders: Int
    let items: [StalledItem]
    let warnings: [String]
    var removable: [StalledItem] { items.filter(\.canRemove) }
}

struct LinkRemovalEntry: Codable, Sendable {
    let item: StalledItem
    var removed = false
    var replacementRemoved = false
    var note = ""
}

struct LinkRepairBatch: Codable, Sendable {
    let account: SyncCheckAccount
    let directory: URL
    let createdAt: Date
    var entries: [LinkRemovalEntry]
    var notes: [String] = []
    var removedCount: Int { entries.filter(\.removed).count }
    var verification: StalledInspection?
    var remainingPaths: [String] = []
    var summary: String {
        let failures = entries.filter { !$0.removed }.count
        var text = "已备份并移除 \(removedCount) 个失效链接。"
        let replacements = entries.filter(\.replacementRemoved).count
        if replacements > 0 { text += "已核验并清理 \(replacements) 个重新出现的链接内容文件。" }
        if failures > 0 { text += "\(failures) 个项目未移除，请查看结果。" }
        if !remainingPaths.isEmpty { text += "\(remainingPaths.count) 个原路径仍存在，请再次检查。" }
        if let verification {
            text += "复查发现 \(verification.candidateCount) 条候选记录、\(verification.postponedFiles) 条文件重试记录。"
        }
        if !notes.isEmpty { text += notes.joined(separator: " ") }
        return text + "云端最终状态请在 OneDrive 中确认。"
    }
}

struct StalledCheckError: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

/// Read only: these are private client tables, so a new schema must fail closed.
private final class SyncQueueReader {
    private var db: OpaquePointer?
    private var parents: [String: (String, String)] = [:]

    init(_ url: URL) throws {
        guard sqlite3_open_v2(url.path, &db, SQLITE_OPEN_READONLY | SQLITE_OPEN_NOMUTEX, nil) == SQLITE_OK else {
            if db != nil { sqlite3_close(db); db = nil }
            throw StalledCheckError(message: "无法读取 OneDrive 的本机记录。请先完成登录，再重试。")
        }
        sqlite3_busy_timeout(db, 1_000)
        do {
            try execute("PRAGMA query_only=ON")
            try execute("BEGIN")
        } catch { sqlite3_close(db); db = nil; throw error }
    }

    deinit {
        if let db { sqlite3_exec(db, "ROLLBACK", nil, nil, nil); sqlite3_close(db) }
    }

    private func execute(_ sql: String) throws {
        guard sqlite3_exec(db, sql, nil, nil, nil) == SQLITE_OK else { throw schemaError() }
    }

    private func schemaError() -> StalledCheckError {
        StalledCheckError(message: "当前 OneDrive 的记录格式无法读取，或正被占用。未改动同步记录或文件，请稍后重试。")
    }

    func rows(_ sql: String, argument: String? = nil) throws -> [[String]] {
        var statement: OpaquePointer?
        guard sqlite3_prepare_v2(db, sql, -1, &statement, nil) == SQLITE_OK else { throw schemaError() }
        defer { sqlite3_finalize(statement) }
        if let argument {
            let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
            guard sqlite3_bind_text(statement, 1, argument, -1, transient) == SQLITE_OK else { throw schemaError() }
        }
        var result: [[String]] = []
        while true {
            switch sqlite3_step(statement) {
            case SQLITE_ROW:
                result.append((0..<sqlite3_column_count(statement)).map { column in
                    sqlite3_column_text(statement, column).map { String(cString: $0) } ?? ""
                })
            case SQLITE_DONE: return result
            default: throw schemaError()
            }
        }
    }

    func count(_ sql: String) throws -> Int { Int(try rows(sql).first?.first ?? "") ?? 0 }

    func inspect(_ account: SyncCheckAccount) throws -> StalledInspection {
        // Missing parent IDs shared by top-level folders identify a root sentinel.
        // Multiple roots/shortcuts cannot safely be mapped, so their paths are skipped.
        let roots = try rows("SELECT DISTINCT f.parentResourceID FROM od_ClientFolder_Records f LEFT JOIN od_ClientFolder_Records p ON f.parentResourceID=p.resourceID WHERE p.resourceID IS NULL")
        let sentinels = Set(roots.compactMap(\.first))
        let candidates = try count("SELECT count(*) FROM od_ClientFile_Records WHERE fileStatus=3")
        let postponed = try count("SELECT count(*) FROM od_ClientFilePostponedChange_Records")
        let folders = try count("SELECT count(*) FROM od_ClientFolderPostponedChange_Records")
        let records = try rows("SELECT parentResourceID,fileName,0 FROM od_ClientFile_Records WHERE fileStatus=3 ORDER BY fileName LIMIT 500")
            + rows("SELECT parentResourceID,fileName,postponedCount FROM od_ClientFilePostponedChange_Records ORDER BY postponedCount DESC LIMIT 500")
        var warnings: [String] = []
        if candidates > 500 || postponed > 500 { warnings.append("记录较多，本次每类最多检查 500 条。请处理后重新检查。") }
        if folders > 0 { warnings.append("还有 \(folders) 条文件夹重试记录，需要在 OneDrive 中查看原因。") }
        var items: [String: StalledItem] = [:]
        var unresolved = 0
        for record in records {
            guard let relative = try relativePath(parent: record[0], name: record[1], roots: sentinels) else {
                unresolved += 1; continue
            }
            let retries = max(Int(record[2]) ?? 0, items[relative]?.retries ?? 0)
            items[relative] = LinkRepairFiles.inspect(relative, root: account.root, retries: retries)
        }
        if unresolved > 0 { warnings.append("\(unresolved) 条记录无法可靠对应到本机路径，已跳过。") }
        return StalledInspection(account: account, checkedAt: Date(), candidateCount: candidates,
            postponedFiles: postponed, postponedFolders: folders,
            items: items.values.sorted { $0.relativePath < $1.relativePath }, warnings: warnings)
    }

    private func relativePath(parent: String, name: String, roots: Set<String>) throws -> String? {
        guard LinkRepairFiles.safeComponent(name), roots.count == 1 else { return nil }
        var pieces = [name], cursor = parent, seen = Set<String>()
        for _ in 0..<60 {
            if roots.contains(cursor) { return pieces.reversed().joined(separator: "/") }
            guard !cursor.isEmpty, seen.insert(cursor).inserted else { return nil }
            let folder: (String, String)
            if let cached = parents[cursor] { folder = cached }
            else {
                let found = try rows("SELECT folderName,parentResourceID FROM od_ClientFolder_Records WHERE resourceID=? LIMIT 2", argument: cursor)
                guard found.count == 1, LinkRepairFiles.safeComponent(found[0][0]) else { return nil }
                folder = (found[0][0], found[0][1]); parents[cursor] = folder
            }
            pieces.append(folder.0); cursor = folder.1
        }
        return nil
    }
}

enum LinkRepairFiles {
    static func safeComponent(_ name: String) -> Bool {
        !name.isEmpty && name != "." && name != ".." && !name.contains("/") && !name.contains("\0")
    }

    static func metadata(_ url: URL) throws -> stat? {
        var info = stat()
        if lstat(url.path, &info) == 0 { return info }
        if errno == ENOENT || errno == ENOTDIR { return nil }
        throw StalledCheckError(message: "无法读取项目：\(url.lastPathComponent)")
    }

    static func safeURL(_ relative: String, root: URL) throws -> URL {
        let pieces = relative.components(separatedBy: "/")
        guard !pieces.isEmpty, pieces.allSatisfy(safeComponent), root.isFileURL,
              let rootInfo = try metadata(root), rootInfo.st_mode & S_IFMT == S_IFDIR else {
            throw StalledCheckError(message: "同步根目录或项目路径无法确认。")
        }
        var current = root.standardizedFileURL
        for piece in pieces.dropLast() {
            current.appendPathComponent(piece)
            guard let info = try metadata(current), info.st_mode & S_IFMT == S_IFDIR else {
                throw StalledCheckError(message: "项目的上级路径不存在或含有符号链接，已保留。")
            }
        }
        return current.appendingPathComponent(pieces.last!)
    }

    static func inspect(_ relative: String, root: URL, retries: Int = 0) -> StalledItem {
        var kind: StalledItemKind = .unsafe, target: String?, identity: FileIdentity?
        var reason = "无法确认本机路径。"
        do {
            let url = try safeURL(relative, root: root)
            if let info = try metadata(url) {
                identity = FileIdentity(info)
                if info.st_mode & S_IFMT == S_IFLNK {
                    target = try FileManager.default.destinationOfSymbolicLink(atPath: url.path)
                    var targetInfo = stat()
                    if stat(url.path, &targetInfo) == 0 {
                        kind = .supportedTargetLink; reason = "目标存在，但 OneDrive 不支持同步符号链接。"
                    } else if errno == ENOENT || errno == ENOTDIR {
                        kind = .brokenLink; reason = "链接目标不存在，可能造成反复处理。"
                    } else {
                        kind = .supportedTargetLink; reason = "无法确认链接目标状态，需人工检查。"
                    }
                } else {
                    kind = .ordinaryFile; reason = "此记录对应普通文件或文件夹，自动修复会保留。"
                }
            } else { kind = .missing; reason = "记录仍存在，本机项目已不存在。" }
        } catch { reason = error.localizedDescription }
        return StalledItem(relativePath: relative, kind: kind, target: target, identity: identity, retries: retries, reason: reason)
    }

    static func requireSameBrokenLink(_ item: StalledItem, root: URL) throws -> URL {
        let current = inspect(item.relativePath, root: root)
        guard item.canRemove, current.canRemove, current.target == item.target, current.identity == item.identity else {
            throw StalledCheckError(message: "项目已变化，未移除：\(item.relativePath)。请重新检查。")
        }
        return try safeURL(item.relativePath, root: root)
    }

    static func writeJSON<T: Encodable>(_ value: T, to url: URL) throws {
        let encoder = JSONEncoder(); encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        encoder.dateEncodingStrategy = .iso8601
        try encoder.encode(value).write(to: url, options: .atomic)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
    }

    static func coordinateDelete(_ url: URL, operation: (URL) throws -> Void) throws {
        var coordinationError: NSError?, operationError: Error?
        NSFileCoordinator(filePresenter: nil).coordinate(writingItemAt: url, options: .forDeleting, error: &coordinationError) { coordinated in
            do { try operation(coordinated) } catch { operationError = error }
        }
        if let error = coordinationError ?? operationError as NSError? { throw error }
    }

    /// O_NOFOLLOW and a hard bound prevent reading a replaced link or large document.
    /// In production this runs in a disposable worker because cloud hydration may block.
    static func readSmallFile(_ url: URL, root: URL, limit: Int) throws -> (Data, FileIdentity) {
        guard limit > 0, limit <= 4_096, url.path.hasPrefix(root.path + "/") else {
            throw StalledCheckError(message: "文件读取范围无效。")
        }
        let relative = String(url.path.dropFirst(root.path.count + 1))
        let safe = try safeURL(relative, root: root)
        let descriptor = open(safe.path, O_RDONLY | O_NOFOLLOW)
        guard descriptor >= 0 else { throw StalledCheckError(message: "同名文件暂时无法读取。") }
        defer { close(descriptor) }
        var info = stat()
        guard fstat(descriptor, &info) == 0, info.st_mode & S_IFMT == S_IFREG,
              info.st_size >= 0, info.st_size <= limit else {
            throw StalledCheckError(message: "同名文件不是链接内容文件，已保留。")
        }
        var buffer = [UInt8](repeating: 0, count: limit + 1)
        var total = 0
        while total < buffer.count {
            let amount = buffer.withUnsafeMutableBytes { bytes in
                read(descriptor, bytes.baseAddress!.advanced(by: total), bytes.count - total)
            }
            if amount < 0 { if errno == EINTR { continue }; throw StalledCheckError(message: "读取同名文件失败。") }
            if amount == 0 { break }
            total += amount
        }
        var after = stat()
        guard total <= limit, fstat(descriptor, &after) == 0, FileIdentity(after) == FileIdentity(info) else {
            throw StalledCheckError(message: "同名文件已变化，已保留。")
        }
        return (Data(buffer.prefix(total)), FileIdentity(after))
    }
}

struct SmallFilePayload: Codable, Sendable {
    let data: Data
    let identity: FileIdentity
}

protocol LinkRepairHost: Sendable {
    func removeLink(_ item: StalledItem, root: URL, destination: URL) throws
    func readReplacement(_ url: URL, root: URL, limit: Int) throws -> SmallFilePayload
    func trashReplacement(_ url: URL, root: URL, payload: SmallFilePayload) throws
}

struct MacLinkRepairHost: LinkRepairHost {
    func removeLink(_ item: StalledItem, root: URL, destination: URL) throws {
        let url = try LinkRepairFiles.requireSameBrokenLink(item, root: root)
        try LinkRepairFiles.coordinateDelete(url) { coordinated in
            guard coordinated.standardizedFileURL == url.standardizedFileURL else {
                throw StalledCheckError(message: "协调后的文件路径发生变化，已保留。")
            }
            _ = try LinkRepairFiles.requireSameBrokenLink(item, root: root)
            try FileManager.default.moveItem(at: coordinated, to: destination)
        }
    }

    func readReplacement(_ url: URL, root: URL, limit: Int) throws -> SmallFilePayload {
        guard let executable = Bundle.main.executableURL else { throw StalledCheckError(message: "无法启动文件核验。") }
        let process = Process(), output = Pipe()
        process.executableURL = executable
        process.arguments = ["--read-link-payload", root.path, url.path, String(limit)]
        process.standardOutput = output; process.standardError = FileHandle.nullDevice
        try process.run()
        let deadline = Date().addingTimeInterval(15)
        while process.isRunning && Date() < deadline { usleep(20_000) }
        if process.isRunning {
            process.terminate(); usleep(100_000)
            if process.isRunning { kill(process.processIdentifier, SIGKILL) }
            process.waitUntilExit()
            throw StalledCheckError(message: "云端同名文件下载超时，已保留；联网后可复查本次修复。")
        }
        guard process.terminationStatus == 0,
              let payload = try? JSONDecoder().decode(SmallFilePayload.self, from: output.fileHandleForReading.readDataToEndOfFile()) else {
            throw StalledCheckError(message: "同名文件未通过读取核验，已保留。")
        }
        return payload
    }

    func trashReplacement(_ url: URL, root: URL, payload: SmallFilePayload) throws {
        try LinkRepairFiles.coordinateDelete(url) { coordinated in
            guard coordinated.standardizedFileURL == url.standardizedFileURL else {
                throw StalledCheckError(message: "协调后的文件路径发生变化，已保留。")
            }
            let (data, identity) = try LinkRepairFiles.readSmallFile(coordinated, root: root, limit: 4_096)
            guard data == payload.data, identity == payload.identity else {
                throw StalledCheckError(message: "同名文件已变化，已保留。")
            }
            try FileManager.default.trashItem(at: coordinated, resultingItemURL: nil)
        }
    }
}

actor StalledItemService {
    private let backupRoot: URL
    private let host: any LinkRepairHost
    init(backupRoot: URL? = nil, host: any LinkRepairHost = MacLinkRepairHost()) {
        self.backupRoot = backupRoot ?? FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/OneDriveForceSync/Backups")
        self.host = host
    }

    func accounts(roots: [URL], settingsDirectories: [URL]? = nil) throws -> [SyncCheckAccount] {
        let home = FileManager.default.homeDirectoryForCurrentUser
        let settings = settingsDirectories ?? [home.appendingPathComponent("Library/Application Support/OneDrive/settings"),
            home.appendingPathComponent("Library/Containers/com.microsoft.OneDrive-mac/Data/Library/Application Support/OneDrive/settings")]
        var result: [SyncCheckAccount] = []
        for directory in settings {
            for account in (try? FileManager.default.contentsOfDirectory(at: directory, includingPropertiesForKeys: nil)) ?? [] {
                guard account.lastPathComponent == "Personal" || account.lastPathComponent.hasPrefix("Business") else { continue }
                let db = account.appendingPathComponent("SyncEngineDatabase.db")
                guard FileManager.default.fileExists(atPath: db.path) else { continue }
                let reader = try SyncQueueReader(db)
                let recordedPaths = try reader.rows("SELECT lastKnownFolderPath FROM od_ScopeInfo_Records").compactMap(\.first)
                var matches = roots.filter { root in
                    recordedPaths.contains { !$0.isEmpty && URL(fileURLWithPath: $0).resolvingSymlinksInPath() == root.resolvingSymlinksInPath() }
                }
                if matches.isEmpty && account.lastPathComponent == "Personal" {
                    matches = roots.filter { ["onedrive-personal", "onedrive-个人"].contains($0.lastPathComponent.lowercased()) }
                }
                guard matches.count == 1, let root = matches.first else { continue }
                result.append(SyncCheckAccount(root: root, database: db))
            }
        }
        // Do not guess between duplicate clients/account databases for the same root.
        let unique = result.filter { candidate in result.filter { $0.root == candidate.root }.count == 1 }
        guard !unique.isEmpty else {
            throw StalledCheckError(message: "无法可靠匹配同步文件夹与本机账户记录。请先完成 OneDrive 登录；当前仅检查可确认对应关系的账户。")
        }
        return unique.sorted { $0.label < $1.label }
    }

    func inspect(_ account: SyncCheckAccount) throws -> StalledInspection {
        try Self.readOnlyInspection(account)
    }

    nonisolated static func readOnlyInspection(_ account: SyncCheckAccount) throws -> StalledInspection {
        try SyncQueueReader(account.database).inspect(account)
    }

    func remove(_ inspection: StalledInspection, selected: Set<String>) throws -> LinkRepairBatch {
        let items = inspection.items.filter { selected.contains($0.id) }
        guard !items.isEmpty, items.count == selected.count, items.allSatisfy(\.canRemove) else {
            throw StalledCheckError(message: "请仅选择检查结果中的失效链接。")
        }
        for item in items { _ = try LinkRepairFiles.requireSameBrokenLink(item, root: inspection.account.root) }
        let resolvedBackup = backupRoot.resolvingSymlinksInPath().standardizedFileURL
        let resolvedRoot = inspection.account.root.resolvingSymlinksInPath().standardizedFileURL
        guard !resolvedBackup.path.hasPrefix(resolvedRoot.path + "/"), resolvedBackup != resolvedRoot else {
            throw StalledCheckError(message: "备份必须保存在 OneDrive 同步目录之外。")
        }
        let stamp = ISO8601DateFormatter().string(from: Date()).replacingOccurrences(of: ":", with: "-")
        let directory = backupRoot.appendingPathComponent("stalled-links-\(stamp)-\(UUID().uuidString.prefix(8))")
        let files = FileManager.default
        try files.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        var batch = LinkRepairBatch(account: inspection.account, directory: directory, createdAt: Date(), entries: items.map { LinkRemovalEntry(item: $0) })
        // Complete the manifest and all independent link backups before changing any source.
        try LinkRepairFiles.writeJSON(inspection, to: directory.appendingPathComponent("inspection.json"))
        try LinkRepairFiles.writeJSON(batch, to: directory.appendingPathComponent("receipt.json"))
        for item in items {
            let destination = directory.appendingPathComponent("original-links/\(item.relativePath)")
            try files.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
            try files.createSymbolicLink(atPath: destination.path, withDestinationPath: item.target!)
        }
        for index in batch.entries.indices {
            let item = batch.entries[index].item
            do {
                let destination = directory.appendingPathComponent("removed-links/\(item.relativePath)")
                try files.createDirectory(at: destination.deletingLastPathComponent(), withIntermediateDirectories: true)
                try host.removeLink(item, root: inspection.account.root, destination: destination)
                batch.entries[index].removed = true
                batch.entries[index].note = "原链接已移至本机备份。"
            } catch { batch.entries[index].note = error.localizedDescription }
            // Stop on an audit-write failure, retaining the completed batch in memory for the UI.
            do { try LinkRepairFiles.writeJSON(batch, to: directory.appendingPathComponent("receipt.json")) }
            catch { batch.notes.append("写入修复记录失败：\(error.localizedDescription)"); break }
        }
        return batch
    }

    func finish(_ original: LinkRepairBatch, waitForClient: Bool = true,
                progress: (@MainActor @Sendable (String) -> Void)? = nil) async -> LinkRepairBatch {
        var batch = original
        let files = FileManager.default
        if waitForClient { try? await Task.sleep(nanoseconds: 4_000_000_000) }
        for index in batch.entries.indices where batch.entries[index].removed {
            let item = batch.entries[index].item
            await progress?("正在复查 \(item.relativePath.components(separatedBy: "/").last ?? item.relativePath)…")
            do {
                let url = try LinkRepairFiles.safeURL(item.relativePath, root: batch.account.root)
                guard let info = try LinkRepairFiles.metadata(url) else { continue }
                // A reappearing ordinary file is removable only if its complete bytes
                // are exactly the original link target (OneDrive's legacy representation).
                guard info.st_mode & S_IFMT == S_IFREG,
                      let target = item.target, target.utf8.count <= 4_000,
                      info.st_size <= target.utf8.count + 3 else {
                    batch.entries[index].note += " 同名项目仍存在，已保留。"; continue
                }
                let payload = try host.readReplacement(url, root: batch.account.root, limit: target.utf8.count + 3)
                guard Self.matchesLinkPayload(payload.data, target: target) else {
                    batch.entries[index].note += " 同名文件内容与原链接不同，已保留。"; continue
                }
                let backup = batch.directory.appendingPathComponent("cloud-copy-files/\(item.relativePath)")
                try files.createDirectory(at: backup.deletingLastPathComponent(), withIntermediateDirectories: true)
                if files.fileExists(atPath: backup.path) {
                    guard try Data(contentsOf: backup) == payload.data else {
                        throw StalledCheckError(message: "已有备份内容不同，未覆盖备份或移除同名文件。")
                    }
                } else { try payload.data.write(to: backup, options: .atomic) }
                try files.setAttributes([.posixPermissions: 0o600], ofItemAtPath: backup.path)
                try host.trashReplacement(url, root: batch.account.root, payload: payload)
                batch.entries[index].replacementRemoved = true
                batch.entries[index].note += " 同名文件完整内容已备份，移至废纸篓。"
            } catch { batch.entries[index].note += " " + error.localizedDescription }
        }
        if waitForClient { try? await Task.sleep(nanoseconds: 3_000_000_000) }
        batch.remainingPaths = batch.entries.filter(\.removed).compactMap { entry in
            // A changed parent is also an unresolved path, never proof of deletion.
            do {
                let url = try LinkRepairFiles.safeURL(entry.item.relativePath, root: batch.account.root)
                return try LinkRepairFiles.metadata(url) == nil ? nil : entry.item.relativePath
            } catch { return entry.item.relativePath }
        }
        do { batch.verification = try inspect(batch.account) }
        catch { batch.notes.append("暂时无法复查账户记录：\(error.localizedDescription)") }
        do { try LinkRepairFiles.writeJSON(batch, to: batch.directory.appendingPathComponent("receipt.json")) }
        catch { batch.notes.append("最终记录写入失败，请保留本窗口结果。") }
        return batch
    }

    static func matchesLinkPayload(_ data: Data, target: String) -> Bool {
        guard let text = String(data: data, encoding: .utf8), !text.isEmpty else { return false }
        let trimmed = text.trimmingCharacters(in: CharacterSet(charactersIn: "\0\r\n"))
        let withoutLeadingSlash = String(target.drop(while: { $0 == "/" }))
        return !trimmed.isEmpty && (trimmed == target || trimmed == withoutLeadingSlash)
    }
}
