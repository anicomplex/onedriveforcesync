import AppKit
import Foundation
import Darwin

enum CleanupCategory: String, Codable, CaseIterable, Sendable {
    case caches = "应用与系统缓存", logs = "旧日志", temporary = "过期临时文件"
    var days: Int { self == .logs ? 30 : 7 }
    var symbol: String { self == .caches ? "externaldrive" : self == .logs ? "doc.text" : "clock.arrow.circlepath" }
}

enum CleanupMode: String, CaseIterable, Codable, Sendable {
    case trash = "移到废纸篓", delete = "直接删除"
}

struct CleanupRoot: Codable, Hashable, Sendable {
    let url: URL
    let category: CleanupCategory
    let system: Bool
}

struct CleanupIdentity: Codable, Equatable, Sendable {
    let device: Int32, inode: UInt64, size: Int64, modified: Int64, modifiedNanos: Int64, changed: Int64, changedNanos: Int64
    init(_ s: stat) {
        device = s.st_dev; inode = s.st_ino; size = s.st_size
        modified = Int64(s.st_mtimespec.tv_sec); modifiedNanos = Int64(s.st_mtimespec.tv_nsec)
        changed = Int64(s.st_ctimespec.tv_sec); changedNanos = Int64(s.st_ctimespec.tv_nsec)
    }
}

struct CleanupFile: Codable, Identifiable, Sendable {
    let root: CleanupRoot
    let relative: String
    let identity: CleanupIdentity
    let allocated: Int64
    let modifiedAt: Date
    var id: String { root.url.appendingPathComponent(relative).path }
    var url: URL { root.url.appendingPathComponent(relative) }
    var groupID: String { root.url.path + "|" + (root.category == .temporary ? "临时文件" : relative.components(separatedBy: "/").first!) }
}

struct CleanupGroup: Identifiable, Sendable {
    let id: String, name: String
    let root: CleanupRoot
    let files: [CleanupFile]
    let advice: CleanupAdvice
    init(id: String, name: String, root: CleanupRoot, files: [CleanupFile]) {
        self.id = id; self.name = name; self.root = root; self.files = files
        advice = CleanupAdvisor.groupAdvice(files)
    }
    var bytes: Int64 { files.reduce(0) { $0 + $1.allocated } }
}

struct CleanupScan: Codable, Sendable {
    let date: Date
    let files: [CleanupFile]
    let warnings: [String]
    let visited: Int
    let groups: [CleanupGroup]
    init(date: Date, files: [CleanupFile], warnings: [String], visited: Int) {
        self.date = date; self.files = files; self.warnings = warnings; self.visited = visited
        groups = Dictionary(grouping: files, by: \.groupID).map { key, files in
            CleanupGroup(id: key, name: files[0].root.category == .temporary ? "过期临时文件" : files[0].relative.components(separatedBy: "/")[0],
                         root: files[0].root, files: files.sorted { $0.allocated > $1.allocated })
        }.sorted { $0.bytes > $1.bytes }
    }
    private enum CodingKeys: CodingKey { case date, files, warnings, visited }
    init(from decoder: Decoder) throws {
        let data = try decoder.container(keyedBy: CodingKeys.self)
        self.init(date: try data.decode(Date.self, forKey: .date), files: try data.decode([CleanupFile].self, forKey: .files),
                  warnings: try data.decode([String].self, forKey: .warnings), visited: try data.decode(Int.self, forKey: .visited))
    }
    func encode(to encoder: Encoder) throws {
        var data = encoder.container(keyedBy: CodingKeys.self)
        try data.encode(date, forKey: .date); try data.encode(files, forKey: .files)
        try data.encode(warnings, forKey: .warnings); try data.encode(visited, forKey: .visited)
    }
    var bytes: Int64 { files.reduce(0) { $0 + $1.allocated } }
}

struct CleanupReceiptEntry: Codable, Sendable {
    let path: String
    let bytes: Int64
    let completed: Bool
    let note: String
    let trashPath: String?
}

struct CleanupReceipt: Codable, Sendable {
    let date: Date
    let mode: CleanupMode
    let entries: [CleanupReceiptEntry]
    var notProcessed = 0
    var warning = ""
    var count: Int { entries.filter(\.completed).count }
    var bytes: Int64 { entries.filter(\.completed).reduce(0) { $0 + $1.bytes } }
    var summary: String {
        let size = ByteCountFormatter.string(fromByteCount: bytes, countStyle: .file)
        var text = mode == .trash ? "已将 \(count) 个文件（约 \(size)）移到废纸篓；清空废纸篓后才能释放空间。" : "已删除 \(count) 个文件，处理占用约 \(size)。实际可用空间可能因系统缓存、压缩及快照而不同。"
        let skipped = entries.count - count
        if skipped > 0 { text += "\(skipped) 个项目已跳过，详见清理记录。" }
        if notProcessed > 0 { text += "清理已停止，\(notProcessed) 个文件未处理。" }
        if !warning.isEmpty { text += warning }
        return text
    }
}

struct CleanupPlan: Codable, Sendable {
    let userID: UInt32
    let mode: CleanupMode
    let files: [CleanupFile]
    let runningApps: [String]
    let protectedPaths: [String]
    let outputPath: String
}

struct CleanupSystemScanRequest: Codable, Sendable {
    let userID: UInt32
    let runningApps: [String]
}

final class CleanupCancellation: @unchecked Sendable {
    private let lock = NSLock()
    private var value = false
    func cancel() { lock.lock(); value = true; lock.unlock() }
    var cancelled: Bool { lock.lock(); defer { lock.unlock() }; return value }
}

struct CleanupError: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

/// Only regular files within these explicit roots are candidates. No recursive deletion.
enum MacCleanupFiles {
    static func canonicalPath(_ path: String) -> String {
        let value = path.hasPrefix("/var/") ? "/private" + path : path.hasPrefix("/tmp/") ? "/private" + path : path
        return value.precomposedStringWithCanonicalMapping
    }

    static func canonicalRoot(_ root: CleanupRoot) -> CleanupRoot {
        // Resolve /var and other parent aliases, but never follow a linked cleanup root.
        let parent = root.url.deletingLastPathComponent().resolvingSymlinksInPath()
        let url = URL(fileURLWithPath: canonicalPath(parent.appendingPathComponent(root.url.lastPathComponent).path), isDirectory: true)
        return CleanupRoot(url: url, category: root.category, system: root.system)
    }
    static func excludedLeaf(_ relative: String, root: CleanupRoot) -> Bool {
        let name = relative.components(separatedBy: "/").last!.lowercased()
        if [".db", ".sqlite", ".sqlite3", ".plist", "-wal", "-shm"].contains(where: name.hasSuffix) { return true }
        return root.category == .logs && ![".log", ".txt", ".jsonl", ".gz", ".crash", ".ips", ".previous"].contains(where: name.hasSuffix) && !name.contains(".log.")
    }
    static func roots(home: URL = FileManager.default.homeDirectoryForCurrentUser, temporary: URL = URL(fileURLWithPath: NSTemporaryDirectory())) -> [CleanupRoot] {
        var roots = [CleanupRoot(url: home.appendingPathComponent("Library/Caches"), category: .caches, system: false),
         CleanupRoot(url: home.appendingPathComponent("Library/Logs"), category: .logs, system: false),
         CleanupRoot(url: temporary.resolvingSymlinksInPath(), category: .temporary, system: false),
         CleanupRoot(url: URL(fileURLWithPath: "/Library/Caches"), category: .caches, system: true),
         CleanupRoot(url: URL(fileURLWithPath: "/Library/Logs"), category: .logs, system: true),
         CleanupRoot(url: URL(fileURLWithPath: "/private/var/log"), category: .logs, system: true),
         CleanupRoot(url: URL(fileURLWithPath: "/private/var/tmp"), category: .temporary, system: true)]
        var buffer = [CChar](repeating: 0, count: Int(PATH_MAX))
        // _CS_DARWIN_USER_CACHE_DIR from the macOS unistd.h SDK.
        let length = confstr(65_538, &buffer, buffer.count)
        if length > 0 && length <= buffer.count {
            let url = URL(fileURLWithPath: String(cString: buffer))
            if !roots.contains(where: { $0.url == url }) { roots.append(CleanupRoot(url: url, category: .caches, system: false)) }
        }
        return roots
    }

    static func protected(_ relative: String, root: CleanupRoot, runningApps: [String]) -> Bool {
        let pieces = relative.lowercased().components(separatedBy: "/")
        let ownBuild = !root.system && root.category == .caches && pieces[0] == "onedriveforcesync" &&
            (pieces.count == 1 || ["swift-build", "checks", "icon-module-cache"].contains(pieces[1]))
        let protectedNames = ["onedrive", "fileprovider", "clouddocs", "cloudkit", "ubiquity", "com.apple.bird", "keychain", "credential", "autosave", "autorecovery", "recovery", "draft", "offline", "session", "cleanupjobs"]
        if pieces.enumerated().contains(where: { index, part in protectedNames.contains { name in
            !(ownBuild && index == 0 && name == "onedrive") && part.contains(name)
        } }) { return true }
        if pieces.contains(where: { $0.hasSuffix(".app") || $0.hasSuffix(".bundle") || $0.hasSuffix(".framework") }) { return true }
        if root.category == .caches, let top = pieces.first {
            return runningApps.contains { app in
                let name = app.lowercased()
                return !name.isEmpty && (top == name || top.hasPrefix(name + ".") || (name.count >= 5 && top.contains(name)))
            }
        }
        return false
    }

    static func oldRegular(_ info: stat, root: CleanupRoot, now: Date, userID: UInt32) -> Bool {
        guard info.st_mode & S_IFMT == S_IFREG, info.st_nlink == 1, info.st_size > 0,
              info.st_uid == userID || (root.system && info.st_uid == 0),
              // SF_DATALESS (sys/stat.h): never hydrate or delete cloud placeholders.
              info.st_flags & (UInt32(UF_IMMUTABLE | SF_IMMUTABLE | UF_APPEND | SF_APPEND) | 0x40000000) == 0 else { return false }
        let latest = max(info.st_mtimespec.tv_sec, info.st_atimespec.tv_sec)
        return Double(latest) < now.timeIntervalSince1970 - Double(root.category.days * 86_400)
    }

    static func isOpen(_ path: String, openPaths: Set<String>, root: URL) -> Bool {
        let normalized = canonicalPath(path)
        if openPaths.contains(normalized) { return true }
        var parent = URL(fileURLWithPath: normalized).deletingLastPathComponent()
        let boundary = canonicalPath(root.path)
        // A process with cwd at /Users/name or /var does not use every cache below it.
        while parent.path.hasPrefix(boundary + "/") {
            if openPaths.contains(parent.path) { return true }
            parent.deleteLastPathComponent()
        }
        return false
    }

    /// Keep each parent open with O_NOFOLLOW: a swapped parent cannot redirect deletion.
    static func parentDescriptor(_ file: CleanupFile) throws -> (Int32, String) {
        let pieces = file.relative.components(separatedBy: "/")
        guard pieces.allSatisfy(LinkRepairFiles.safeComponent) else { throw CleanupError(message: "路径无效，已跳过。") }
        var descriptor = open(file.root.url.path, O_RDONLY | O_DIRECTORY | O_NOFOLLOW)
        guard descriptor >= 0 else { throw CleanupError(message: "目录不可访问，可能需要管理员权限。") }
        for piece in pieces.dropLast() {
            let next = openat(descriptor, piece, O_RDONLY | O_DIRECTORY | O_NOFOLLOW)
            close(descriptor)
            guard next >= 0 else { throw CleanupError(message: "上级目录已变化或不可访问，已跳过。") }
            descriptor = next
        }
        return (descriptor, pieces.last!)
    }

    static func verify(_ file: CleanupFile, descriptor: Int32, name: String, now: Date, userID: UInt32) throws -> stat {
        var info = stat()
        guard fstatat(descriptor, name, &info, AT_SYMLINK_NOFOLLOW) == 0,
              CleanupIdentity(info) == file.identity, oldRegular(info, root: file.root, now: now, userID: userID) else {
            throw CleanupError(message: "文件已变化、近期使用或不存在，已跳过。")
        }
        return info
    }

    static func openFiles(userID: UInt32) throws -> Set<String> {
        // lsof is read only. Use a private output file to avoid pipe deadlocks on large listings.
        let directory = FileManager.default.temporaryDirectory.appendingPathComponent("OneDriveCleanupProbe-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        defer { try? FileManager.default.removeItem(at: directory) }
        let output = directory.appendingPathComponent("open-files")
        FileManager.default.createFile(atPath: output.path, contents: nil, attributes: [.posixPermissions: 0o600])
        let handle = try FileHandle(forWritingTo: output)
        defer { try? handle.close() }
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/sbin/lsof")
        process.arguments = ["-n", "-P", "-F0n"] + (geteuid() == 0 ? [] : ["-u", String(userID)])
        process.standardOutput = handle; process.standardError = FileHandle.nullDevice
        try process.run()
        let deadline = Date().addingTimeInterval(8)
        while process.isRunning && Date() < deadline { usleep(20_000) }
        if process.isRunning {
            process.terminate(); usleep(100_000)
            if process.isRunning { kill(process.processIdentifier, SIGKILL) }; process.waitUntilExit()
            throw CleanupError(message: "打开文件检查超时。为避免清理正在使用的内容，本次已停止，请稍后重试。")
        }
        guard process.terminationStatus == 0,
              let size = (try FileManager.default.attributesOfItem(atPath: output.path)[.size]) as? NSNumber,
              size.intValue <= 32_000_000 else { throw CleanupError(message: "无法确认正在使用的文件，本次清理已停止。") }
        let data = try Data(contentsOf: output)
        return Set(data.split(separator: 0).compactMap { bytes -> String? in
            let text = String(decoding: bytes, as: UTF8.self).trimmingCharacters(in: .newlines)
            guard text.hasPrefix("n/"), !text.hasSuffix(" (deleted)") else { return nil }
            return String(text.dropFirst()).precomposedStringWithCanonicalMapping
        })
    }

    static func apply(_ plan: CleanupPlan, openPaths: Set<String>, cancellation: CleanupCancellation? = nil,
                      progress: ((Int, Int) -> Void)? = nil) -> CleanupReceipt {
        var entries: [CleanupReceiptEntry] = []
        for (index, file) in plan.files.enumerated() {
            if cancellation?.cancelled == true { break }
            progress?(index + 1, plan.files.count)
            do {
                guard !protected(file.relative, root: file.root, runningApps: plan.runningApps),
                      !excludedLeaf(file.relative, root: file.root),
                      !isOpen(file.id, openPaths: openPaths, root: file.root.url),
                      !plan.protectedPaths.contains(where: { file.id == $0 || file.id.hasPrefix($0 + "/") }) else {
                    throw CleanupError(message: "文件正在使用或属于保留内容，已跳过。")
                }
                let (descriptor, name) = try parentDescriptor(file)
                defer { close(descriptor) }
                _ = try verify(file, descriptor: descriptor, name: name, now: Date(), userID: plan.userID)
                var trashURL: NSURL?
                try LinkRepairFiles.coordinateDelete(file.url) { coordinated in
                    guard coordinated.standardizedFileURL == file.url.standardizedFileURL else { throw CleanupError(message: "文件路径已变化。") }
                    _ = try verify(file, descriptor: descriptor, name: name, now: Date(), userID: plan.userID)
                    let (current, currentName) = try parentDescriptor(file)
                    defer { close(current) }
                    var previousParent = stat(), currentParent = stat()
                    guard fstat(descriptor, &previousParent) == 0, fstat(current, &currentParent) == 0,
                          previousParent.st_dev == currentParent.st_dev, previousParent.st_ino == currentParent.st_ino else {
                        throw CleanupError(message: "上级目录已变化，已跳过。")
                    }
                    _ = try verify(file, descriptor: current, name: currentName, now: Date(), userID: plan.userID)
                    if plan.mode == .delete {
                        guard unlinkat(current, currentName, 0) == 0 else {
                            throw CleanupError(message: "删除失败：\(String(cString: strerror(errno)))")
                        }
                    } else {
                        // Recheck the pathname as well before the path-based Trash API.
                        try FileManager.default.trashItem(at: coordinated, resultingItemURL: &trashURL)
                    }
                }
                entries.append(CleanupReceiptEntry(path: file.id, bytes: file.allocated, completed: true, note: "已完成", trashPath: trashURL?.path))
            } catch {
                entries.append(CleanupReceiptEntry(path: file.id, bytes: file.allocated, completed: false, note: error.localizedDescription, trashPath: nil))
            }
        }
        return CleanupReceipt(date: Date(), mode: plan.mode, entries: entries, notProcessed: plan.files.count - entries.count)
    }

    /// Elevated workers accept only a user-owned plan and fixed macOS cleanup roots.
    static func runElevatedPlan(_ path: String) throws {
        guard geteuid() == 0, let info = try LinkRepairFiles.metadata(URL(fileURLWithPath: path)),
              info.st_mode & S_IFMT == S_IFREG, info.st_size < 32_000_000 else { throw CleanupError(message: "管理员清理计划无效。") }
        let plan = try JSONDecoder().decode(CleanupPlan.self, from: Data(contentsOf: URL(fileURLWithPath: path)))
        guard info.st_uid == plan.userID, plan.userID != 0, plan.mode == .delete,
              let user = getpwuid(plan.userID) else { throw CleanupError(message: "清理计划所有者无效。") }
        let home = URL(fileURLWithPath: String(cString: user.pointee.pw_dir))
        let allowed = roots(home: home).filter(\.system).map(canonicalRoot)
        guard !plan.files.isEmpty, plan.files.count <= 50_000,
              plan.files.allSatisfy({ allowed.contains($0.root) }),
              plan.outputPath == URL(fileURLWithPath: path).deletingLastPathComponent().appendingPathComponent("system-result.json").path else {
            throw CleanupError(message: "计划超出允许的系统缓存、日志和临时目录。")
        }
        let receipt = apply(plan, openPaths: try openFiles(userID: plan.userID), progress: { current, total in
            if current == 1 || current % 100 == 0 || current == total {
                fputs("正在处理 \(current)/\(total) 个已选文件…\n", stderr)
            }
        })
        let data = try JSONEncoder().encode(receipt)
        // Return JSON over the authorization pipe, never write root data to a user-supplied pathname.
        FileHandle.standardOutput.write(data)
    }

    static func runElevatedScan(_ path: String) throws {
        guard geteuid() == 0, let info = try LinkRepairFiles.metadata(URL(fileURLWithPath: path)),
              info.st_mode & S_IFMT == S_IFREG, info.st_size < 100_000 else { throw CleanupError(message: "管理员扫描请求无效。") }
        let request = try JSONDecoder().decode(CleanupSystemScanRequest.self, from: Data(contentsOf: URL(fileURLWithPath: path)))
        guard info.st_uid == request.userID, request.userID != 0, let user = getpwuid(request.userID) else {
            throw CleanupError(message: "扫描请求所有者无效。")
        }
        let home = URL(fileURLWithPath: String(cString: user.pointee.pw_dir))
        let roots = roots(home: home).filter(\.system).map(canonicalRoot)
        let scan = try MacCleanupService.scanNow(roots: roots, userID: request.userID, runningApps: request.runningApps,
                    protectedPaths: [], cancellation: CleanupCancellation())
        FileHandle.standardOutput.write(try JSONEncoder().encode(scan))
    }
}

actor MacCleanupService {
    private let roots: [CleanupRoot]
    private let userID: UInt32
    init(roots: [CleanupRoot]? = nil, userID: UInt32 = getuid()) {
        self.roots = (roots ?? MacCleanupFiles.roots()).map(MacCleanupFiles.canonicalRoot); self.userID = userID
    }

    func scan(runningApps: [String], protectedPaths: [String], cancellation: CleanupCancellation,
              openPaths supplied: Set<String>? = nil) throws -> CleanupScan {
        try Self.scanNow(roots: roots, userID: userID, runningApps: runningApps, protectedPaths: protectedPaths,
                         cancellation: cancellation, openPaths: supplied)
    }

    nonisolated static func scanNow(roots: [CleanupRoot], userID: UInt32, runningApps: [String], protectedPaths: [String],
                                   cancellation: CleanupCancellation, openPaths supplied: Set<String>? = nil) throws -> CleanupScan {
        let now = Date(), rawOpenPaths = try supplied ?? MacCleanupFiles.openFiles(userID: userID)
        let openPaths = Set(rawOpenPaths.map(MacCleanupFiles.canonicalPath))
        let protectedPaths = protectedPaths.map(MacCleanupFiles.canonicalPath)
        var files: [CleanupFile] = [], warnings: [String] = [], visited = 0
        let deadline = now.addingTimeInterval(30)
        for root in roots {
            if cancellation.cancelled || Date() > deadline || visited >= 100_000 { break }
            guard let info = try? LinkRepairFiles.metadata(root.url), info.st_mode & S_IFMT == S_IFDIR else { continue }
            var errors = 0
            let flags = O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_NONBLOCK | O_CLOEXEC
            let rootDescriptor = open(root.url.path, flags)
            guard rootDescriptor >= 0 else {
                warnings.append("无法读取 \(root.url.path)，可能需要额外权限。"); continue
            }
            var openedRoot = stat()
            guard fstat(rootDescriptor, &openedRoot) == 0, openedRoot.st_dev == info.st_dev, openedRoot.st_ino == info.st_ino else {
                close(rootDescriptor); warnings.append("扫描目录已变化，已跳过 \(root.url.path)。"); continue
            }
            // Foundation's recursive enumerator may open special files while descending.
            // Read directory entries directly and open only verified directories, without following links.
            func walk(_ descriptor: Int32, prefix: String, depth: Int) {
                guard let stream = fdopendir(descriptor) else { close(descriptor); errors += 1; return }
                defer { closedir(stream) }
                while !cancellation.cancelled && Date() <= deadline && visited < 100_000 {
                    errno = 0
                    guard let entry = readdir(stream) else { if errno != 0 { errors += 1 }; break }
                    let name = withUnsafePointer(to: &entry.pointee.d_name) {
                        String(cString: UnsafeRawPointer($0).assumingMemoryBound(to: CChar.self))
                    }
                    if name == "." || name == ".." { continue }
                    visited += 1
                    let relative = prefix.isEmpty ? name : prefix + "/" + name
                    let url = root.url.appendingPathComponent(relative)
                    var metadata = stat()
                    guard fstatat(descriptor, name, &metadata, AT_SYMLINK_NOFOLLOW) == 0 else { errors += 1; continue }
                    guard metadata.st_dev == info.st_dev else { continue }
                    if MacCleanupFiles.protected(relative, root: root, runningApps: runningApps) ||
                        protectedPaths.contains(where: { url.path == $0 || url.path.hasPrefix($0 + "/") }) ||
                        MacCleanupFiles.isOpen(url.path, openPaths: openPaths, root: root.url) { continue }
                    if metadata.st_mode & S_IFMT == S_IFDIR {
                        guard depth < 128, metadata.st_flags & 0x40000000 == 0 else { errors += 1; continue }
                        let child = openat(descriptor, name, flags)
                        guard child >= 0 else { errors += 1; continue }
                        var opened = stat()
                        guard fstat(child, &opened) == 0, opened.st_dev == metadata.st_dev, opened.st_ino == metadata.st_ino else {
                            close(child); errors += 1; continue
                        }
                        walk(child, prefix: relative, depth: depth + 1)
                        continue
                    }
                    guard MacCleanupFiles.oldRegular(metadata, root: root, now: now, userID: userID) else { continue }
                    if MacCleanupFiles.excludedLeaf(relative, root: root) { continue }
                    let file = CleanupFile(root: root, relative: relative, identity: CleanupIdentity(metadata), allocated: Int64(metadata.st_blocks) * 512,
                                           modifiedAt: Date(timeIntervalSince1970: Double(metadata.st_mtimespec.tv_sec)))
                    if let (fd, leaf) = try? MacCleanupFiles.parentDescriptor(file) {
                        let verified = try? MacCleanupFiles.verify(file, descriptor: fd, name: leaf, now: now, userID: userID)
                        close(fd); if verified != nil { files.append(file) }
                    }
                }
            }
            walk(rootDescriptor, prefix: "", depth: 0)
            if errors > 0 { warnings.append("\(root.url.path) 中有 \(errors) 处无法访问，已跳过。") }
        }
        if cancellation.cancelled { warnings.append("扫描已停止，显示已完成部分。") }
        else if Date() > deadline || visited >= 100_000 { warnings.append("已达到本次扫描上限，结果为部分项目；清理后可再次扫描。") }
        return CleanupScan(date: now, files: files, warnings: warnings, visited: visited)
    }

    func clean(_ scan: CleanupScan, selectedGroups: Set<String>, mode: CleanupMode, runningApps: [String], protectedPaths: [String],
               cancellation: CleanupCancellation, directory: URL, openPaths supplied: Set<String>? = nil) throws -> CleanupReceipt {
        let selected = scan.groups.filter { selectedGroups.contains($0.id) }.flatMap(\.files)
        guard !selected.isEmpty, selected.count <= 50_000, selected.allSatisfy({ roots.contains($0.root) }),
              selected.allSatisfy({ !$0.root.system }) else { throw CleanupError(message: "所选项目无效；系统项目需单独使用管理员清理。") }
        let plan = CleanupPlan(userID: userID, mode: mode, files: selected, runningApps: runningApps, protectedPaths: protectedPaths,
                               outputPath: directory.appendingPathComponent("user-result.json").path)
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        try LinkRepairFiles.writeJSON(plan, to: directory.appendingPathComponent("user-plan.json"))
        let rawOpenPaths = try supplied ?? MacCleanupFiles.openFiles(userID: userID)
        var result = MacCleanupFiles.apply(plan, openPaths: Set(rawOpenPaths.map(MacCleanupFiles.canonicalPath)), cancellation: cancellation)
        do { try LinkRepairFiles.writeJSON(result, to: directory.appendingPathComponent("user-result.json")) }
        catch { result.warning = "清理结果保存失败，请保留本窗口结果：\(error.localizedDescription)" }
        return result
    }

    func prepareSystemPlan(_ scan: CleanupScan, selectedGroups: Set<String>, runningApps: [String], protectedPaths: [String], directory: URL) throws -> URL {
        let files = scan.groups.filter { selectedGroups.contains($0.id) }.flatMap(\.files)
        guard !files.isEmpty, files.count <= 50_000, files.allSatisfy({ roots.contains($0.root) && $0.root.system }) else { throw CleanupError(message: "系统清理选择无效。") }
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let plan = CleanupPlan(userID: userID, mode: .delete, files: files, runningApps: runningApps, protectedPaths: protectedPaths,
                               outputPath: directory.appendingPathComponent("system-result.json").path)
        let url = directory.appendingPathComponent("system-plan.json")
        // The root worker uses JSONDecoder's default date format; this plan has no Date values except file dates.
        let data = try JSONEncoder().encode(plan)
        try data.write(to: url, options: .atomic)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        return url
    }

    func prepareSystemScan(runningApps: [String], directory: URL) throws -> URL {
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true, attributes: [.posixPermissions: 0o700])
        let url = directory.appendingPathComponent("system-scan-request.json")
        try JSONEncoder().encode(CleanupSystemScanRequest(userID: userID, runningApps: runningApps)).write(to: url, options: .atomic)
        try FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: url.path)
        return url
    }
}

enum CleanupAdministrator {
    static func shellQuote(_ value: String) -> String { "'" + value.replacingOccurrences(of: "'", with: "'\\''") + "'" }

    @MainActor static func open(plan: URL, scanning: Bool = false) async throws {
        guard let executable = Bundle.main.executableURL else { throw CleanupError(message: "无法找到清理程序。") }
        let directory = plan.deletingLastPathComponent(), command = directory.appendingPathComponent(scanning ? "系统扫描.command" : "系统清理.command")
        let pending = directory.appendingPathComponent("system-result.pending"), output = directory.appendingPathComponent("system-result.json")
        let status = directory.appendingPathComponent("system-status.txt")
        let title = scanning ? "macOS 系统垃圾扫描：只读取固定系统缓存、日志和临时目录的元数据，不删除文件。" : "macOS 系统垃圾清理：只处理助手中已勾选的旧缓存、日志和临时文件。"
        let flag = scanning ? "--scan-macos-system" : "--clean-macos-system"
        let script = """
        #!/bin/zsh
        umask 077
        printf '%s\n' \(shellQuote(title)) '请输入 Mac 管理员登录密码；密码不会保存在同步助手中。'
        /usr/bin/sudo -k -- \(shellQuote(executable.path)) \(flag) \(shellQuote(plan.path)) > \(shellQuote(pending.path))
        cleanup_status=$?
        if [[ $cleanup_status -eq 0 ]]; then
            /bin/mv -- \(shellQuote(pending.path)) \(shellQuote(output.path))
            cleanup_status=$?
        fi
        printf '%s\n' "$cleanup_status" > \(shellQuote(status.path))
        printf '%s\n' '执行结束。请回到同步助手，点击“读取终端结果”。'
        exit "$cleanup_status"
        """
        try script.write(to: command, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o700], ofItemAtPath: command.path)
        guard let terminal = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.apple.Terminal") else {
            throw CleanupError(message: "找不到 macOS 终端，未开始系统清理。")
        }
        try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
            NSWorkspace.shared.open([command], withApplicationAt: terminal, configuration: NSWorkspace.OpenConfiguration()) { _, error in
                if let error { continuation.resume(throwing: error) } else { continuation.resume() }
            }
        }
    }
}
