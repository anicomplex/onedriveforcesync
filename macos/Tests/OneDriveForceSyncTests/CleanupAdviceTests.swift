import Foundation

@MainActor
enum CleanupAdviceChecks {
    private static func file(_ path: String, category: CleanupCategory = .caches, system: Bool = false) -> CleanupFile {
        let root = CleanupRoot(url: URL(fileURLWithPath: "/fixture/\(category.rawValue)"), category: category, system: system)
        var info = stat(); info.st_size = 10
        return CleanupFile(root: root, relative: path, identity: CleanupIdentity(info), allocated: 512, modifiedAt: Date())
    }
    private static func group(_ files: [CleanupFile], id: String = "test") -> CleanupGroup {
        CleanupGroup(id: id, name: "test", root: files[0].root, files: files)
    }
    static let all: [(String, @MainActor () async throws -> Void)] = [
        ("助手构建缓存有重建影响说明", {
            let advice = CleanupAdvisor.fileAdvice(file("OneDriveForceSync/swift-build/old.o"))
            expectEqual(advice.recommendation, .recommended)
            expectTrue(advice.impact.contains("构建")); expectTrue(advice.evidence.contains("子目录"))
        }),
        ("缓存目录里的 PDF 不当成可随意删除的垃圾", {
            let advice = CleanupAdvisor.fileAdvice(file("ah.pdf"))
            expectEqual(advice.recommendation, .review); expectTrue(advice.impact.contains("唯一副本"))
        }),
        ("未知应用与未知系统服务不会得到肯定删除建议", {
            expectEqual(CleanupAdvisor.fileAdvice(file("unrecognized/opaque.bin")).recommendation, .review)
            let system = CleanupAdvisor.fileAdvice(file("com.apple.unrecognized/opaque.bin"))
            expectEqual(system.recommendation, .review); expectTrue(system.purpose.contains("macOS"))
        }),
        ("临时目录文档、下载和恢复材料优先保留", {
            for path in ["report.pdf", "video.mp4", "backup_123.tmp", "unsaved_document.tmp", "resume_data/task.bin", "file.crdownload"] {
                expectEqual(CleanupAdvisor.fileAdvice(file(path, category: .temporary)).recommendation, .review)
            }
            expectEqual(CleanupAdvisor.fileAdvice(file("completed.tmp", category: .temporary)).recommendation, .recommended)
        }),
        ("系统缩略图不被普通建议按钮一键勾选", {
            let user = group([file("com.apple.iconservices/image.bin")], id: "user")
            let system = group([file("com.apple.iconservices/image.bin", system: true)], id: "system")
            expectEqual(user.advice.recommendation, .recommended); expectEqual(system.advice.recommendation, .optional)
            expectTrue(system.advice.action.contains("管理员"))
            expectEqual(CleanupAdvisor.recommendedUserGroups([user, system]), ["user"])
        }),
        ("不靠目录名子串误判为可信缩略图", {
            for path in ["com.apple.iconservices-helper/file.bin", "MyThumbnailProject/file.bin", "fake.org.freedesktop.thumbnails/file.bin"] {
                expectEqual(CleanupAdvisor.fileAdvice(file(path)).recommendation, .review)
            }
        }),
        ("混合项目按最谨慎文件提示且有数量分布", {
            let mixed = group([file("org.freedesktop.thumbnails/image.bin"), file("org.freedesktop.thumbnails/backup_photo.tmp")])
            expectEqual(mixed.advice.recommendation, .review)
            expectTrue(mixed.advice.purpose.contains("多种")); expectTrue(mixed.advice.breakdown.contains("建议清理 1"))
            expectTrue(CleanupAdvisor.recommendedUserGroups([mixed]).isEmpty)
        }),
        ("账户、聊天和网盘缓存提示重要数据影响", {
            for path in ["PassKit/file.bin", "com.apple.AuthenticationServicesCore.AuthenticationServicesAgent/data.bin", "wechattweak/blob.bin", "Zotero/item.bin", "com.quark.clouddrive.desktop/file.bin"] {
                expectEqual(CleanupAdvisor.fileAdvice(file(path)).recommendation, .review)
            }
        }),
        ("包管理缓存提醒离线使用且文档不会被规则覆盖", {
            let cache = CleanupAdvisor.fileAdvice(file("Homebrew/downloads/archive.tar.gz"))
            expectEqual(cache.recommendation, .optional); expectTrue(cache.action.contains("离线"))
            expectEqual(CleanupAdvisor.fileAdvice(file("Homebrew/important.docx")).recommendation, .review)
        }),
        ("诊断报告解释丢失排错线索的影响", {
            let advice = CleanupAdvisor.fileAdvice(file("DiagnosticReports/app.ips", category: .logs))
            expectEqual(advice.recommendation, .optional); expectTrue(advice.action.contains("排错"))
            expectTrue(advice.impact.contains("追查"))
        }),
        ("建议明确标注依据与未读取内容", {
            let explanation = group([file("unknown/file.bin")]).advice.explanation
            expectTrue(explanation.contains("判断依据")); expectTrue(explanation.contains("没有读取文件内容"))
            expectTrue(explanation.contains("不等于一定"))
        })
    ]
}
