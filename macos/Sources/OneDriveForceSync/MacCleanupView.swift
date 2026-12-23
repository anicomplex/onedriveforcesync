import SwiftUI

struct MacCleanupView: View {
    @ObservedObject var model: AppModel

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            VStack(alignment: .leading, spacing: 12) {
                HStack {
                    Label("全机垃圾扫描", systemImage: "sparkles").font(.system(size: 13, weight: .semibold))
                    Spacer()
                    Button(model.cleanupScan == nil ? "开始扫描" : "重新扫描") { model.scanMacCleanup() }
                        .buttonStyle(.borderedProminent).controlSize(.small).disabled(!model.canScanCleanup)
                }
                if model.isBusy {
                    HStack {
                        ProgressView().controlSize(.small)
                        Text(model.operation).font(.system(size: 11)).foregroundStyle(.secondary)
                        Spacer()
                        if !model.operation.contains("管理员") { Button("停止") { model.stopCleanup() }.controlSize(.small) }
                    }
                } else if let scan = model.cleanupScan {
                    HStack(spacing: 20) {
                        metric(ByteCountFormatter.string(fromByteCount: scan.bytes, countStyle: .file), label: "候选占用 · 估算")
                        metric("\(scan.files.count)", label: "旧文件")
                        metric("\(scan.groups.count)", label: "项目组")
                    }
                    Text("已检查 \(scan.visited) 项 · \(scan.date.formatted(date: .omitted, time: .standard)) · 默认不勾选。")
                        .font(.system(size: 10)).foregroundStyle(.tertiary)
                }
                Text("扫描本机用户与系统缓存、旧日志、临时目录。缓存和临时文件保留最近 7 天，日志保留最近 30 天；跳过云同步数据、链接、数据库、恢复文件及正在使用的内容。")
                    .font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                if let error = model.cleanupError { Text(error).font(.system(size: 11)).foregroundStyle(.orange).textSelection(.enabled) }
                if let scan = model.cleanupScan {
                    HStack(spacing: 12) {
                        ForEach(CleanupRecommendation.allCases, id: \.self) { value in
                            Label("\(value.rawValue) \(scan.groups.filter { $0.advice.recommendation == value }.count) 组", systemImage: value.symbol)
                                .font(.system(size: 10)).foregroundStyle(adviceColor(value))
                        }
                    }
                    Picker("建议筛选", selection: $model.cleanupAdviceFilter) {
                        ForEach(CleanupAdviceFilter.allCases, id: \.self) { filter in Text(filter.rawValue).tag(filter) }
                    }.pickerStyle(.segmented).disabled(model.isBusy)
                    Text("建议来自路径与文件类型，超过保留期限不等于一定是垃圾。用途不明或混合项目按较谨慎的一类提示。")
                        .font(.system(size: 10)).foregroundStyle(.secondary)
                }
                Button("补充系统扫描…", systemImage: "lock.shield") { model.confirmSystemScan() }
                    .controlSize(.small).disabled(!model.canScanCleanup)
            }.cleanupCard()

            if model.pendingSystemCleanup != nil {
                VStack(alignment: .leading, spacing: 10) {
                    Label(model.pendingSystemScan ? "请完成终端中的系统扫描" : "请完成终端中的系统清理", systemImage: "terminal").font(.system(size: 12, weight: .semibold))
                    Text("在终端输入管理员登录密码，等待执行完成，再读取结果。终端中输入密码时不会显示字符。")
                        .font(.system(size: 11)).foregroundStyle(.secondary)
                    HStack {
                        Button("读取终端结果") { model.readSystemCleanupResult() }
                        Button("清除等待…") { model.cancelSystemCleanupWait() }
                    }.controlSize(.small).disabled(model.isBusy)
                }.cleanupCard()
            }

            if let receipt = model.cleanupReceipt {
                VStack(alignment: .leading, spacing: 10) {
                    Label("最近清理结果", systemImage: "checkmark.circle").font(.system(size: 12, weight: .semibold))
                    Text(receipt.summary).font(.system(size: 11)).foregroundStyle(.secondary).textSelection(.enabled)
                    if let url = model.cleanupRecordURL {
                        Button("打开清理记录", systemImage: "folder") { model.openFolder(url) }.controlSize(.small)
                    }
                    let failures = receipt.entries.filter { !$0.completed }
                    if !failures.isEmpty {
                        DisclosureGroup("跳过的项目（\(failures.count)）") {
                            ForEach(Array(failures.prefix(30).enumerated()), id: \.offset) { _, entry in
                                Text(entry.path + "\n" + entry.note).font(.system(size: 10)).foregroundStyle(.secondary).textSelection(.enabled)
                            }
                        }.font(.system(size: 11))
                    }
                }.cleanupCard()
            }

            if let scan = model.cleanupScan {
                if !scan.warnings.isEmpty {
                    DisclosureGroup {
                        VStack(alignment: .leading, spacing: 8) {
                            ForEach(scan.warnings, id: \.self) { warning in
                                Text(warning).font(.system(size: 10)).foregroundStyle(.secondary).textSelection(.enabled)
                            }
                        }.padding(.top, 8)
                    } label: {
                        Label("扫描提示／未完成范围（\(scan.warnings.count)）", systemImage: "exclamationmark.circle")
                            .font(.system(size: 11)).foregroundStyle(.orange)
                    }.cleanupCard()
                }
                if scan.files.isEmpty {
                    Label("未发现符合保留期限的可清理文件", systemImage: "checkmark.circle")
                        .font(.system(size: 12)).foregroundStyle(.secondary).cleanupCard()
                }
                ForEach(CleanupCategory.allCases, id: \.self) { category in
                    let groups = scan.groups.filter { $0.root.category == category && model.cleanupAdviceFilter.includes($0.advice) }
                    if !groups.isEmpty {
                        VStack(alignment: .leading, spacing: 10) {
                            HStack {
                                Label(category.rawValue, systemImage: category.symbol).font(.system(size: 12, weight: .semibold))
                                Spacer()
                                Button("加选建议清理") { model.selectedCleanupGroups.formUnion(CleanupAdvisor.recommendedUserGroups(groups)) }
                                    .buttonStyle(.link).font(.system(size: 10))
                                    .disabled(model.isBusy || !groups.contains { !$0.root.system && $0.advice.recommendation == .recommended })
                            }
                            ForEach(groups) { group in
                                Divider().opacity(0.5)
                                groupRow(group)
                            }
                        }.cleanupCard()
                    }
                }
                if !scan.groups.isEmpty && !scan.groups.contains(where: { model.cleanupAdviceFilter.includes($0.advice) }) {
                    Text("本次没有符合此建议的项目，可切换到“全部”查看。")
                        .font(.system(size: 11)).foregroundStyle(.secondary).cleanupCard()
                }
            } else if !model.isBusy {
                VStack(alignment: .leading, spacing: 10) {
                    Label("扫描范围覆盖整台 Mac", systemImage: "laptopcomputer").font(.system(size: 12, weight: .semibold))
                    Text(verbatim: "用户：~/Library/Caches、~/Library/Logs、本用户运行缓存及临时目录\n系统：/Library/Caches、/Library/Logs、/private/var/log、/private/var/tmp")
                        .font(.system(size: 10, design: .monospaced)).foregroundStyle(.secondary).textSelection(.enabled)
                    Text("系统项目需单独勾选并申请管理员授权。不会扫描个人文档来判断“垃圾”，也不会自动清空废纸篓。")
                        .font(.system(size: 11)).foregroundStyle(.secondary)
                }.cleanupCard()
            }
            Link("Apple 储存空间说明 ↗", destination: URL(string: "https://support.apple.com/102624")!)
                .font(.system(size: 10)).padding(.top, 2)
        }
    }

    private func metric(_ value: String, label: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(value).font(.system(size: 19, weight: .semibold, design: .rounded))
            Text(label).font(.system(size: 10)).foregroundStyle(.secondary)
        }.frame(maxWidth: .infinity, alignment: .leading)
    }

    private func groupRow(_ group: CleanupGroup) -> some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack(alignment: .top, spacing: 9) {
            Toggle(group.name, isOn: Binding(get: { model.selectedCleanupGroups.contains(group.id) }, set: { selected in
                if selected { model.selectedCleanupGroups.insert(group.id) } else { model.selectedCleanupGroups.remove(group.id) }
            })).labelsHidden().toggleStyle(.checkbox).disabled(model.isBusy).padding(.top, 2)
            VStack(alignment: .leading, spacing: 4) {
                Text(group.name).font(.system(size: 11, weight: .medium)).lineLimit(2)
                Label(group.advice.recommendation.rawValue, systemImage: group.advice.recommendation.symbol)
                    .font(.system(size: 10, weight: .medium)).foregroundStyle(adviceColor(group.advice.recommendation))
                Text("\(group.files.count) 个文件 · \(group.root.system ? "系统项目 · 需管理员" : "用户项目")")
                    .font(.system(size: 10)).foregroundStyle(group.root.system ? Color.orange : Color.secondary)
                Text(group.root.url.path).font(.system(size: 9)).foregroundStyle(.tertiary).lineLimit(1).truncationMode(.middle)
            }.frame(maxWidth: .infinity, alignment: .leading)
            VStack(alignment: .trailing, spacing: 5) {
                Text(ByteCountFormatter.string(fromByteCount: group.bytes, countStyle: .file)).font(.system(size: 11, weight: .medium))
                Button("解读 / 明细") { model.showCleanupDetails(group) }.buttonStyle(.link).font(.system(size: 10))
            }
            }
            Text(group.advice.purpose).font(.system(size: 11)).foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            DisclosureGroup("清理影响与判断依据") {
                VStack(alignment: .leading, spacing: 7) {
                    Text("清理影响：" + group.advice.impact)
                    Text("处理建议：" + group.advice.action)
                    Text("判断依据：" + group.advice.evidence).foregroundStyle(.tertiary)
                    Text(group.advice.breakdown).foregroundStyle(.tertiary)
                }.font(.system(size: 10)).textSelection(.enabled).padding(.top, 7)
            }.font(.system(size: 10))
        }
    }

    private func adviceColor(_ recommendation: CleanupRecommendation) -> Color {
        recommendation == .recommended ? .green : recommendation == .optional ? .blue : .orange
    }
}

struct MacCleanupFooter: View {
    @ObservedObject var model: AppModel
    var body: some View {
        VStack(alignment: .leading, spacing: 9) {
            HStack {
                Text("已选 \(model.selectedCleanup.count) 组 · \(ByteCountFormatter.string(fromByteCount: model.cleanupBytes, countStyle: .file))")
                    .font(.system(size: 11, weight: .medium))
                Spacer()
                Button("取消选择") { model.selectedCleanupGroups = [] }.buttonStyle(.link).font(.system(size: 10)).disabled(model.isBusy)
            }
            if model.selectedCleanup.contains(where: { $0.advice.recommendation == .review }) {
                Label("已选含需确认的项目，请先看明细，优先使用废纸篓。", systemImage: "exclamationmark.shield")
                    .font(.system(size: 10)).foregroundStyle(.orange)
            }
            HStack {
                Picker("用户清理", selection: $model.cleanupMode) {
                    ForEach(CleanupMode.allCases, id: \.self) { mode in Text(mode.rawValue).tag(mode) }
                }.labelsHidden().frame(width: 123).disabled(model.isBusy)
                Spacer(minLength: 3)
                Button("清理用户项目…") { model.confirmMacCleanup() }
                    .buttonStyle(.borderedProminent).disabled(!model.canScanCleanup || !model.selectedCleanup.contains { !$0.root.system })
                Button("管理员清理…") { model.confirmMacCleanup(system: true) }
                    .disabled(!model.canScanCleanup || !model.selectedCleanup.contains { $0.root.system })
            }.controlSize(.small)
        }
        .padding(.horizontal, 18).padding(.vertical, 11).background(.bar).overlay(alignment: .top) { Divider() }
    }
}

private extension View {
    func cleanupCard() -> some View {
        padding(16).frame(maxWidth: .infinity, alignment: .leading)
            .background(Color(nsColor: .controlBackgroundColor), in: RoundedRectangle(cornerRadius: 13))
            .overlay(RoundedRectangle(cornerRadius: 13).strokeBorder(Color.primary.opacity(0.07)))
    }
}
