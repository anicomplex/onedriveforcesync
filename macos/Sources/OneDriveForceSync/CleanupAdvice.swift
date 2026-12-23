import Foundation

enum CleanupRecommendation: String, CaseIterable, Sendable {
    case recommended = "建议清理", optional = "按需清理", review = "先确认再清理"
    var priority: Int { self == .recommended ? 0 : self == .optional ? 1 : 2 }
    var symbol: String { self == .recommended ? "checkmark.seal" : self == .optional ? "info.circle" : "exclamationmark.shield" }
}

enum CleanupAdviceFilter: String, CaseIterable {
    case all = "全部", recommended = "建议清理", optional = "按需清理", review = "需确认"
    func includes(_ advice: CleanupAdvice) -> Bool {
        self == .all || (self == .recommended && advice.recommendation == .recommended) ||
            (self == .optional && advice.recommendation == .optional) || (self == .review && advice.recommendation == .review)
    }
}

struct CleanupAdvice: Sendable {
    let kind: String
    var recommendation: CleanupRecommendation
    var purpose: String
    var impact: String
    var action: String
    var evidence: String
    var breakdown = ""

    var explanation: String {
        "建议：\(recommendation.rawValue)\n是什么：\(purpose)\n清理影响：\(impact)\n怎么处理：\(action)\n判断依据：\(evidence)" +
            (breakdown.isEmpty ? "" : "\n组内分类：\(breakdown)") +
            "\n\n这是根据路径、文件名及类型生成的建议，没有读取文件内容。超过保留期限不等于一定是垃圾。"
    }
}

/// Local, conservative metadata rules. Never infer that every file in Caches is disposable.
enum CleanupAdvisor {
    static func recommendedUserGroups(_ groups: [CleanupGroup]) -> Set<String> {
        Set(groups.filter { !$0.root.system && $0.advice.recommendation == .recommended }.map(\.id))
    }
    static func fileAdvice(_ file: CleanupFile) -> CleanupAdvice {
        var advice = identify(file)
        if file.root.system {
            if advice.recommendation == .recommended { advice.recommendation = .optional }
            advice.action += " 系统项目需要管理员授权，使用直接删除；不确定时先保留。"
        }
        return advice
    }

    static func groupAdvice(_ files: [CleanupFile]) -> CleanupAdvice {
        guard let first = files.first else { return unknown() }
        var worst = fileAdvice(first), counts: [CleanupRecommendation: Int] = [:], kinds = Set<String>()
        for file in files {
            let advice = fileAdvice(file)
            counts[advice.recommendation, default: 0] += 1; kinds.insert(advice.kind)
            if advice.recommendation.priority > worst.recommendation.priority ||
                (advice.recommendation == worst.recommendation && worst.kind == "unknown" && advice.kind != "unknown") { worst = advice }
        }
        worst.breakdown = CleanupRecommendation.allCases.compactMap { value in
            guard let count = counts[value], count > 0 else { return nil }
            return "\(value.rawValue) \(count) 个"
        }.joined(separator: " · ")
        if kinds.count > 1 {
            worst.purpose = "同组含多种文件；其中较需注意的类型：" + worst.purpose
            worst.action = "本组按最谨慎的一类提示。先查看逐文件明细，不要仅凭总大小整组删除。" + worst.action
        }
        return worst
    }

    private static func identify(_ file: CleanupFile) -> CleanupAdvice {
        let parts = file.relative.lowercased().components(separatedBy: "/")
        let directories = Array(parts.dropLast()), top = parts.first ?? "", leaf = parts.last ?? ""
        let ext = (leaf as NSString).pathExtension
        func directory(_ names: [String]) -> Bool { directories.contains { names.contains($0) } }
        func namespace(_ names: [String]) -> Bool {
            names.contains { top == $0 || top.hasPrefix($0 + ".") }
        }
        func result(_ kind: String, _ tier: CleanupRecommendation, _ purpose: String, _ impact: String, _ action: String, _ evidence: String) -> CleanupAdvice {
            CleanupAdvice(kind: kind, recommendation: tier, purpose: purpose, impact: impact, action: action, evidence: evidence)
        }

        if namespace(["passkit", "com.apple.passd", "com.apple.akd", "com.apple.accountsd", "com.apple.appleaccountd", "com.apple.amsaccountsd",
                      "com.apple.authenticationservicescore", "com.apple.secureelementservice", "com.apple.frauddefensed", "com.apple.findmy",
                      "com.apple.homekit", "com.apple.homed", "com.apple.family-settings", "familycircle", "askpermissiond", "com.apple.askpermissiond"]) {
            return result("service", .review, "账户、权限、安全或个人系统服务相关文件，具体用途无法仅凭名称确定。",
                          "清理可能使相关服务重新建立本地状态；不能保证没有功能影响。", "建议先保留，优先在对应应用或系统设置中管理。", "匹配账户／安全服务目录名；未验证内部数据用途。")
        }
        if top.contains("clouddrive") || namespace(["onedrive", "com.microsoft.onedrive", "com.baidu.baidunetdisk-mac", "quarkclouddrive", "com.microsoft.sharepoint-mac"]) {
            return result("cloud", .review, "网盘或云同步应用相关缓存，可能涉及离线副本与下载状态。",
                          "可能需要重新下载或重建同步状态；不能确认是否存在仅在本机保留的内容。", "先确认云端副本及未完成任务，优先使用网盘应用自带的清理。", "匹配网盘／云同步目录名。")
        }
        if namespace(["wechat", "wechattweak", "com.tencent.xinwechat", "com.tencent.wechat", "com.tencent.imamac", "com.tencent.qq", "com.microsoft.teams", "com.tinyspeck.slackmacgap", "telegram", "whatsapp", "zotero", "com.apple.music", "com.apple.ibooksx"]) || top.hasPrefix("com.adobe.") {
            return result("appdata", .review, "聊天、资料或媒体应用相关缓存，可能包含附件、预览或离线内容。",
                          "清理后可能需要重新获取内容；无法确认重要附件或素材是否还有其他副本。", "先保存需要的附件、资料和素材，优先使用应用自身的缓存管理。", "匹配聊天／资料／媒体应用目录名。")
        }
        if parts.contains(where: { part in ["backup", "recovery", "autosave", "draft", "unsaved", "resume_data", "incomplete"].contains { part.contains($0) } || part == "pending" }) || ["bak", "backup", "orig", "part", "crdownload", "download"].contains(ext) {
            return result("unfinished", .review, "疑似备份、恢复材料或未完成下载。", "可能失去恢复旧状态或继续下载的材料。",
                          "确认任务已结束且不需要恢复后再处理；有疑问先保留。", "命中备份／未完成任务的目录名或扩展名。")
        }
        if ["pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pages", "numbers", "key", "psd", "ai"].contains(ext) {
            return result("personal", .review, "疑似个人文档或创作素材，放在缓存／临时目录中也可能有价值。",
                          "可能删除唯一副本；仅凭目录与扩展名无法确认是否可重新生成。", "先查看完整路径并确认备份，需要的文件先另存。", "识别到文档／创作素材扩展名，未读取内容。")
        }
        if namespace(["onedriveforcesync"]) && directory(["swift-build", "checks", "icon-module-cache"]) {
            return result("helperbuild", .recommended, "同步助手的编译、测试或图标构建缓存。", "下次构建会重新生成，首次编译可能更慢。",
                          "不再需要这些构建中间文件时可清理；这里不包含已安装的应用或修复备份。", "匹配助手已限定的构建缓存子目录。")
        }
        if file.root.category == .caches && (namespace(["com.apple.iconservices", "com.apple.quicklook.thumbnailcache", "org.freedesktop.thumbnails", "com.hackemist.sdimagecache"]) || directory(["com.apple.iconservices", "com.apple.quicklook.thumbnailcache", "org.freedesktop.thumbnails"])) {
            return result("previews", .recommended, "图标、缩略图或界面图片的缓存副本。", "再次查看时通常会重新生成或获取图片，首次显示可能稍慢。",
                          "通常可清理已过期的缓存；系统级项目需额外确认。", "匹配已知图标／缩略图／图片缓存目录。")
        }
        if file.root.category == .caches && (namespace(["homebrew", "pip", "pnpm", "npm", "yarn", "uv", "pypoetry", "org.swift.swiftpm"]) || directory(["modulecache", "modulecache.noindex", "module-cache", "swift-build", "go-build", "clang", "shadercache", "gpucache", "grshadercache", "dawncache", "code cache", "cacheddata"])) {
            return result("rebuild", .optional, "编译、依赖下载、脚本或图形着色器的中间缓存。", "下次构建、安装或启动时可能重新编译或下载，耗时和网络流量会增加。",
                          "联网且近期不需要离线构建时可考虑清理；正在准备安装或离线工作时先保留。", "匹配构建／包管理／图形缓存目录名。")
        }
        if file.root.category == .caches && (top.hasSuffix(".shipit") || namespace(["com.google.googleupdater", "com.microsoft.edgeupdater", "quarkinstaller", "quarkclouddriveinstaller", "com.quark.macinstaller", "com.quark.clouddrive.macinstaller"]) || directory(["shipit", "update-cache", "updater-cache"])) {
            return result("updater", .optional, "疑似应用升级时的下载或解包缓存。", "下次升级可能需要重新下载；进行中的更新可能依赖这些文件。",
                          "确认没有正在安装或待完成的升级后再清理。", "匹配应用更新器缓存目录名。")
        }
        if file.root.category == .logs || ["crash", "ips", "dmp"].contains(ext) || namespace(["sentrycrash", "io.sentry", "chrome_crashpad_handler", "msedge_crashpad_handler", "crashpad_handler", "com.plausiblelabs.crashreporter.data"]) || directory(["crashpad", "crashreports", "diagnosticreports"]) {
            return result("diagnostics", .optional, "旧运行日志、崩溃报告或诊断材料。", "清理后无法再用这些旧记录追查当时的问题。",
                          "近期无需排查闪退或异常时可清理；正在排错、报修或向开发者反馈时先保留。", "位于日志目录，或匹配诊断目录／报告扩展名。")
        }
        if ["pdf", "doc", "docx", "xls", "xlsx", "ppt", "pptx", "pages", "numbers", "key", "jpg", "jpeg", "png", "heic", "gif", "mp4", "mov", "mkv", "mp3", "m4a", "wav", "psd", "ai", "zip", "7z", "rar", "dmg", "pkg"].contains(ext) {
            return result("personal", .review, "疑似文档、图片、音视频、压缩包或安装材料；位置在缓存／临时目录不代表没有价值。",
                          "可能删除唯一副本或需要再次获取的文件；仅凭扩展名无法确认它是不是缓存副本。", "先查看完整路径并确认有副本；需要的文件先另存。", "识别到文档／媒体／归档扩展名，未读取内容。")
        }
        if file.root.category == .temporary && ["tmp", "temp"].contains(ext) {
            return result("scratch", .recommended, "临时目录中已过期的临时工作文件。", "通常不需要长期保留，但无法确认应用是否仍计划使用它。",
                          "确认相关任务已结束后可考虑清理，优先移到废纸篓；清理前仍会复查使用状态。", "临时目录 + .tmp／.temp 扩展名 + 已超过保留期限。")
        }
        if file.root.category == .caches && (directory(["cache_data", "cache_storage", "cachestorage", "cfnetwork", "networkcache", "diskcache", "httpcache"]) || namespace(["com.apple.safari", "com.apple.safari.safebrowsing", "com.microsoft.edgemac", "microsoft edge", "com.google.chrome", "org.chromium.chromium", "com.brave.browser"])) {
            return result("network", .optional, "看起来是网页、应用资源或网络响应的缓存。", "再次访问可能重新下载，首次加载会变慢；不能确认是否含有离线资源。",
                          "联网时可按需清理。依赖离线页面、未完成任务或本地资源时先保留，不保证完全没有状态影响。", "匹配浏览器或网络资源缓存目录名。")
        }
        if top.hasPrefix("com.apple.") || file.root.system {
            return result("systemservice", .review, "macOS 服务或共享系统缓存，细分用途未能可靠识别。", "相关服务可能需要重建状态，无法确认是否影响离线数据或功能。",
                          "建议先保留，先查看明细并确认服务用途，不要只因标为“系统缓存”就整组删除。", "匹配 macOS 服务名称或系统目录位置，缺少具体内容证据。")
        }
        return unknown()
    }

    private static func unknown() -> CleanupAdvice {
        CleanupAdvice(kind: "unknown", recommendation: .review, purpose: "已过保留期限，但具体用途未能可靠识别。",
                      impact: "无法确认清理后是否需要重新下载、重建状态或影响离线使用。",
                      action: "先查看明细并确认所属应用；不确定就保留，确需处理时优先移到废纸篓。",
                      evidence: "仅确认目录位置与时间条件，没有匹配到具体用途规则。")
    }
}
