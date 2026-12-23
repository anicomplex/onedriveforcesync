import AppKit
import SwiftUI

private enum Style {
    static let blue = Color(red: 0.13, green: 0.40, blue: 0.89)
    static let card = Color(nsColor: .controlBackgroundColor)
    static let line = Color.primary.opacity(0.07)
}

struct MainView: View {
    @ObservedObject var model: AppModel

    var body: some View {
        HStack(spacing: 0) {
            sidebar
            Rectangle().fill(Style.line).frame(width: 1)
            VStack(alignment: .leading, spacing: 0) {
                header
                ScrollView {
                    VStack(alignment: .leading, spacing: 12) {
                        if let notice = model.notice { noticeView(notice) }
                        switch model.page {
                        case .overview: overview
                        case .inspection: inspectionPage
                        case .cleanup: MacCleanupView(model: model)
                        case .activity: activityPage
                        case .help: helpPage
                        }
                    }
                    .padding(.horizontal, 18)
                    .padding(.bottom, 18)
                }
                if model.page == .inspection, model.inspection != nil { inspectionFooter }
                if model.page == .cleanup, model.cleanupScan != nil { MacCleanupFooter(model: model) }
            }
            .background(Color(nsColor: .windowBackgroundColor))
        }
        .frame(minWidth: 650, minHeight: 490)
        .tint(Style.blue)
    }

    private var sidebar: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(spacing: 8) {
                Image(systemName: "arrow.triangle.2.circlepath")
                    .font(.system(size: 22, weight: .medium))
                    .foregroundStyle(Style.blue)
                VStack(alignment: .leading, spacing: 4) {
                    Text("同步助手").font(.system(size: 15, weight: .semibold))
                    Text("FOR ONEDRIVE").font(.system(size: 8, weight: .medium)).tracking(0.8)
                        .foregroundStyle(.secondary)
                }
            }
            .padding(.top, 23).padding(.bottom, 24).padding(.horizontal, 16)

            VStack(spacing: 6) {
                ForEach(Page.allCases, id: \.self) { page in
                    Button {
                        model.page = page
                    } label: {
                        HStack(spacing: 8) {
                            Image(systemName: page.symbol).font(.system(size: 15)).frame(width: 20)
                            Text(page.rawValue).font(.system(size: 12, weight: model.page == page ? .semibold : .regular))
                                .lineLimit(1).minimumScaleFactor(0.9)
                            Spacer(minLength: 0)
                        }
                        .foregroundStyle(model.page == page ? Style.blue : Color.primary.opacity(0.72))
                        .padding(.horizontal, 10).padding(.vertical, 10)
                        .background(model.page == page ? Style.blue.opacity(0.10) : Color.clear,
                                    in: RoundedRectangle(cornerRadius: 9))
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                }
            }
            .padding(.horizontal, 12)

            Spacer()
            VStack(alignment: .leading, spacing: 11) {
                Label("本机 · macOS", systemImage: "laptopcomputer")
                    .font(.system(size: 12, weight: .medium))
                HStack(spacing: 7) {
                    Circle().fill(statusColor).frame(width: 6, height: 6)
                    Text(model.statusTitle).font(.system(size: 11)).foregroundStyle(.secondary)
                }
                Text("同步助手 1.3")
                    .font(.system(size: 10)).foregroundStyle(.tertiary)
            }
            .padding(16)
        }
        .frame(width: 152)
        .background(.regularMaterial)
    }

    private var header: some View {
        HStack(alignment: .center) {
            VStack(alignment: .leading, spacing: 7) {
                Text(model.page.rawValue).font(.system(size: 21, weight: .semibold))
                Text(headerSubtitle).font(.system(size: 12)).foregroundStyle(.secondary)
            }
            Spacer()
            Button { model.refresh() } label: { Image(systemName: "arrow.clockwise") }
                .buttonStyle(.bordered).controlSize(.regular)
                .keyboardShortcut("r", modifiers: .command)
                .help("刷新本机运行状态（⌘R）")
                .accessibilityLabel("刷新运行状态")
        }
        .padding(.horizontal, 18).padding(.top, 18).padding(.bottom, 18)
    }

    private var headerSubtitle: String {
        switch model.page {
        case .overview: return "OneDrive 的日常维护，一处完成。"
        case .inspection: return "排查反复处理的更改，备份后再修复。"
        case .cleanup: return "清理整台 Mac 的缓存、旧日志和临时文件。"
        case .activity: return "查看操作结果，保留排查线索。"
        case .help: return "从重启开始，按需要逐步修复。"
        }
    }

    private var statusColor: Color {
        if model.resetPending { return .orange }
        return model.snapshot.isRunning ? .green : .secondary
    }

    private var overview: some View {
        Group {
            clientCard
            if model.resetPending { resetPendingCard }
            stalledEntryCard
            folderCard
            repairCard
            recentActivity
            HStack(spacing: 6) {
                Image(systemName: "clock").font(.system(size: 10))
                Text("每 3 秒检查运行状态 · 最近检查 \(model.snapshot.checkedAt.formatted(date: .omitted, time: .standard))")
                    .font(.system(size: 10))
            }
            .foregroundStyle(.tertiary)
        }
    }

    private var clientCard: some View {
        VStack(alignment: .leading, spacing: 13) {
            HStack {
                Text("客户端").font(.system(size: 11, weight: .medium)).foregroundStyle(.secondary)
                Spacer()
                HStack(spacing: 6) {
                    Circle().fill(statusColor).frame(width: 6, height: 6)
                    Text(model.isBusy ? "正在处理" : model.statusTitle).font(.system(size: 11, weight: .medium))
                }
                .foregroundStyle(statusColor)
                .padding(.horizontal, 10).padding(.vertical, 5)
                .background(statusColor.opacity(0.08), in: Capsule())
            }
            HStack(alignment: .center, spacing: 13) {
                ZStack {
                    RoundedRectangle(cornerRadius: 13).fill(Style.blue.opacity(0.08))
                    Image(systemName: "cloud.fill").font(.system(size: 27)).foregroundStyle(Style.blue)
                }
                .frame(width: 55, height: 55)
                VStack(alignment: .leading, spacing: 7) {
                    Text("OneDrive").font(.system(size: 21, weight: .semibold))
                    Text(model.snapshot.installation.map { "版本 \($0.version) · macOS" } ?? "请选择或安装 OneDrive 客户端")
                        .font(.system(size: 11)).foregroundStyle(.secondary)
                    if let installation = model.snapshot.installation {
                        Text(installation.url.path).font(.system(size: 10)).foregroundStyle(.tertiary)
                            .lineLimit(1).truncationMode(.middle).textSelection(.enabled)
                    }
                }
                Spacer(minLength: 0)
            }
            Divider().overlay(Style.line)
            HStack(spacing: 13) {
                if model.isBusy {
                    ProgressView().controlSize(.small)
                    Text(model.operation).font(.system(size: 12)).foregroundStyle(.secondary)
                } else {
                    Button { model.primaryAction() } label: {
                        Label(model.snapshot.isRunning ? "重启 OneDrive" : "启动 OneDrive",
                              systemImage: model.snapshot.isRunning ? "arrow.clockwise" : "play.fill")
                            .font(.system(size: 12, weight: .medium)).padding(.horizontal, 3).padding(.vertical, 2)
                    }
                    .buttonStyle(.borderedProminent).controlSize(.regular).disabled(!model.canRepair)
                    Text(model.snapshot.isRunning ? "退出并重新启动，继续同步。" : "启动客户端，恢复同步处理。")
                        .font(.system(size: 11)).foregroundStyle(.secondary)
                }
                Spacer(minLength: 0)
                if model.snapshot.installation == nil {
                    Button("选择应用…") { model.selectApplication() }
                        .disabled(model.isBusy || model.resetPending)
                }
            }
            Text("这里只检测程序是否运行。文件是否同步完成，请查看 OneDrive 菜单栏图标。")
                .font(.system(size: 10)).foregroundStyle(.tertiary)
        }
        .padding(16)
        .card()
    }

    private var folderCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            cardHeading("同步文件夹", symbol: "folder", detail: "在 Finder 中查看")
            if model.snapshot.folders.isEmpty {
                Text("尚未找到同步文件夹。请先打开 OneDrive，完成账户设置。")
                    .font(.system(size: 12)).foregroundStyle(.secondary)
            } else {
                ForEach(model.snapshot.folders, id: \.path) { folder in
                    HStack(spacing: 12) {
                        Image(systemName: "folder.fill").font(.system(size: 24))
                            .foregroundStyle(Style.blue.opacity(0.65))
                        VStack(alignment: .leading, spacing: 5) {
                            Text(folder.lastPathComponent).font(.system(size: 12, weight: .medium))
                            Text(folder.path.replacingOccurrences(of: NSHomeDirectory(), with: "~"))
                                .font(.system(size: 10)).foregroundStyle(.secondary).lineLimit(1)
                                .truncationMode(.middle).textSelection(.enabled)
                        }
                        Spacer()
                        Button("打开", systemImage: "arrow.up.forward") { model.openFolder(folder) }
                            .buttonStyle(.bordered).controlSize(.small)
                    }
                }
            }
        }
        .padding(16).card()
    }

    private var stalledEntryCard: some View {
        HStack(spacing: 12) {
            Image(systemName: "list.bullet.clipboard").font(.system(size: 21)).foregroundStyle(Style.blue)
            VStack(alignment: .leading, spacing: 5) {
                Text("一直在“处理更改”？").font(.system(size: 12, weight: .semibold))
                Text("检查失效链接与反复重试的项目。")
                    .font(.system(size: 11)).foregroundStyle(.secondary)
            }
            Spacer(minLength: 4)
            Button("检查项目") { model.checkStalledItems() }
                .controlSize(.small).disabled(!model.canCheck)
        }
        .padding(16).card()
    }

    private var inspectionPage: some View {
        Group {
            VStack(alignment: .leading, spacing: 12) {
                HStack {
                    Label("同步检查", systemImage: "magnifyingglass")
                        .font(.system(size: 12, weight: .semibold))
                    Spacer()
                    Button(model.inspection == nil ? "开始检查" : "重新检查") { model.checkStalledItems() }
                        .buttonStyle(.borderedProminent).controlSize(.small).disabled(!model.canCheck)
                }
                if model.checkAccounts.count > 1 {
                    Picker("账户", selection: Binding(get: { model.selectedCheckAccount }, set: { model.changeCheckAccount($0) })) {
                        ForEach(model.checkAccounts) { account in Text(account.label).tag(account.id) }
                    }
                    .disabled(model.isBusy)
                }
                if model.isBusy {
                    HStack(spacing: 9) {
                        ProgressView().controlSize(.small)
                        Text(model.operation).font(.system(size: 11)).foregroundStyle(.secondary)
                    }
                } else if model.inspection == nil {
                    Text("OneDrive 长时间停在同一个更改数量时，先检查具体项目。检查不会修改文件；发现失效链接后，可选择备份并移除。")
                        .font(.system(size: 12)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
                    if !model.canCheck {
                        Text(model.resetPending ? "请先完成正在进行的 OneDrive 重置。" : "请先完成 OneDrive 登录及同步文件夹设置。")
                            .font(.system(size: 11)).foregroundStyle(.orange)
                    }
                }
                if let result = model.inspection {
                    Text(result.account.label).font(.system(size: 11)).foregroundStyle(.secondary)
                    HStack(spacing: 0) {
                        inspectionMetric("候选记录", count: result.candidateCount)
                        inspectionMetric("文件重试", count: result.postponedFiles)
                        inspectionMetric("失效链接", count: result.removable.count)
                    }
                    Text("检查于 \(result.checkedAt.formatted(date: .omitted, time: .standard)) · 记录类型可能重叠，不代表全部同步进度。")
                        .font(.system(size: 10)).foregroundStyle(.tertiary)
                }
                if let error = model.checkError {
                    Text(error).font(.system(size: 11)).foregroundStyle(.orange).textSelection(.enabled)
                }
            }
            .padding(16).card()

            if let batch = model.lastLinkRepair { linkRepairResult(batch) }

            if let result = model.inspection {
                if !result.warnings.isEmpty {
                    VStack(alignment: .leading, spacing: 8) {
                        ForEach(result.warnings, id: \.self) { warning in
                            Label(warning, systemImage: "exclamationmark.circle")
                                .font(.system(size: 11)).foregroundStyle(.orange)
                        }
                    }
                    .padding(14).card()
                }
                if result.items.isEmpty {
                    VStack(alignment: .leading, spacing: 9) {
                        Label("未发现这类卡住项目", systemImage: "checkmark.circle")
                            .font(.system(size: 13, weight: .semibold)).foregroundStyle(.green)
                        Text("本次检查未找到可移除的失效链接。如果仍在处理更改，请查看 OneDrive 的网络、登录状态或具体报错。")
                            .font(.system(size: 11)).foregroundStyle(.secondary)
                    }
                    .padding(16).card()
                } else {
                    VStack(alignment: .leading, spacing: 12) {
                        HStack {
                            Text("\(result.items.count) 个项目").font(.system(size: 12, weight: .semibold))
                            Spacer()
                            if !result.removable.isEmpty {
                                Button(model.selectedStalledItems.isEmpty ? "选择全部失效链接" : "取消选择") {
                                    model.selectedStalledItems = model.selectedStalledItems.isEmpty ? Set(result.removable.map(\.id)) : []
                                }
                                .buttonStyle(.link).font(.system(size: 11)).disabled(model.isBusy)
                            }
                        }
                        ForEach(result.items) { item in
                            Divider().opacity(0.5)
                            stalledItemRow(item)
                        }
                        Text("仅失效链接可选择移除。目标存在的链接及普通文件需要人工处理。")
                            .font(.system(size: 10)).foregroundStyle(.tertiary)
                    }
                    .padding(16).card()
                }
            }
        }
    }

    private func inspectionMetric(_ title: String, count: Int) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(String(count)).font(.system(size: 21, weight: .semibold, design: .rounded))
            Text(title).font(.system(size: 10)).foregroundStyle(.secondary)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private func stalledItemRow(_ item: StalledItem) -> some View {
        HStack(alignment: .top, spacing: 10) {
            if item.canRemove {
                Toggle("选择 \(item.relativePath)", isOn: Binding(get: { model.selectedStalledItems.contains(item.id) }, set: { value in
                    if value { model.selectedStalledItems.insert(item.id) } else { model.selectedStalledItems.remove(item.id) }
                }))
                .labelsHidden().toggleStyle(.checkbox).disabled(model.isBusy).padding(.top, 1)
            } else {
                Image(systemName: item.kind == .missing ? "minus.circle" : "doc")
                    .foregroundStyle(.secondary).frame(width: 14).padding(.top, 2)
            }
            VStack(alignment: .leading, spacing: 5) {
                Text(item.relativePath).font(.system(size: 11, weight: .medium)).textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
                Text(item.kind.title + (item.retries > 0 ? " · 已重试 \(item.retries) 次" : ""))
                    .font(.system(size: 10)).foregroundStyle(item.canRemove ? Color.orange : Color.secondary)
                if let target = item.target {
                    Text("指向 \(target)").font(.system(size: 10)).foregroundStyle(.tertiary)
                        .lineLimit(2).truncationMode(.middle).textSelection(.enabled).help(target)
                }
                Text(item.reason).font(.system(size: 10)).foregroundStyle(.secondary)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
    }

    private var inspectionFooter: some View {
        HStack {
            VStack(alignment: .leading, spacing: 3) {
                Text("已选 \(model.selectedStalledItems.count) 个失效链接").font(.system(size: 11, weight: .medium))
                Text("先备份，再移除并重启复查。")
                    .font(.system(size: 10)).foregroundStyle(.secondary)
            }
            Spacer()
            Button("备份并移除…") { model.confirmRemoveStalledItems() }
                .buttonStyle(.borderedProminent).controlSize(.regular).disabled(!model.canRemoveStalledItems)
        }
        .padding(.horizontal, 18).padding(.vertical, 12)
        .background(.bar)
        .overlay(alignment: .top) { Divider() }
    }

    private func linkRepairResult(_ batch: LinkRepairBatch) -> some View {
        VStack(alignment: .leading, spacing: 11) {
            Label("最近修复结果", systemImage: "archivebox")
                .font(.system(size: 12, weight: .semibold))
            Text(batch.summary).font(.system(size: 11)).foregroundStyle(.secondary).textSelection(.enabled)
            HStack {
                Button("打开备份", systemImage: "folder") { model.openFolder(batch.directory) }
                Button("复查本次修复…") { model.confirmRecheckLastRepair() }
                    .disabled(model.isBusy || model.resetPending || !model.snapshot.folders.contains(batch.account.root) || batch.removedCount == 0)
            }
            .controlSize(.small)
            let details = batch.entries.filter { !$0.removed || $0.note.contains("保留") || $0.note.contains("失败") || $0.note.contains("超时") }
            if !details.isEmpty {
                DisclosureGroup("查看需处理的项目（\(details.count)）") {
                    VStack(alignment: .leading, spacing: 9) {
                        ForEach(details, id: \.item.id) { entry in
                            Text(entry.item.relativePath + "\n" + entry.note)
                                .font(.system(size: 10)).foregroundStyle(.secondary).textSelection(.enabled)
                        }
                    }.padding(.top, 9)
                }
                .font(.system(size: 11))
            }
        }
        .padding(16).card()
    }

    private var repairCard: some View {
        DisclosureGroup {
            VStack(spacing: 18) {
                repairRow(title: "强制重启", description: "用于 OneDrive 无响应；会中断正在进行的传输。",
                          symbol: "arrow.triangle.2.circlepath", button: "强制重启…", enabled: model.canRepair) {
                    model.confirmForceRestart()
                }
                Divider()
                repairRow(title: "重置 OneDrive", description: "使用微软重置程序；所有账户需要重新设置同步连接。",
                          symbol: "wrench.and.screwdriver", button: "重置…",
                          enabled: model.canRepair && model.snapshot.installation?.resetScript != nil) {
                    model.confirmReset()
                }
                if model.snapshot.installation != nil && model.snapshot.installation?.resetScript == nil {
                    Text("未找到微软重置程序，请更新 OneDrive。")
                        .font(.system(size: 11)).foregroundStyle(.orange)
                }
            }
            .padding(.top, 19)
        } label: {
            HStack {
                Label("高级修复", systemImage: "wrench.and.screwdriver")
                    .font(.system(size: 12, weight: .semibold))
                Spacer()
                Text("重启后仍有问题时使用").font(.system(size: 10)).foregroundStyle(.secondary)
            }
        }
        .padding(16).card()
    }

    private func repairRow(title: String, description: String, symbol: String, button: String,
                           enabled: Bool, action: @escaping () -> Void) -> some View {
        HStack(alignment: .center, spacing: 12) {
            Image(systemName: symbol).font(.system(size: 16)).foregroundStyle(.secondary).frame(width: 24)
            VStack(alignment: .leading, spacing: 6) {
                Text(title).font(.system(size: 12, weight: .medium))
                Text(description).font(.system(size: 11)).foregroundStyle(.secondary).fixedSize(horizontal: false, vertical: true)
            }
            Spacer(minLength: 16)
            Button(button, action: action).controlSize(.small).disabled(!enabled)
        }
    }

    private var resetPendingCard: some View {
        VStack(alignment: .leading, spacing: 12) {
            Label("请先完成终端中的重置", systemImage: "terminal")
                .font(.system(size: 13, weight: .semibold))
            Text("等待微软重置程序执行完毕，并检查是否有错误。完成后启动 OneDrive，重新登录并选择原来的同步位置。")
                .font(.system(size: 12)).foregroundStyle(.secondary)
            Button("重置已完成，启动 OneDrive…") { model.finishReset() }.disabled(model.isBusy)
        }
        .padding(16).frame(maxWidth: .infinity, alignment: .leading)
        .background(Color.orange.opacity(0.07), in: RoundedRectangle(cornerRadius: 13))
        .overlay(RoundedRectangle(cornerRadius: 13).strokeBorder(Color.orange.opacity(0.15)))
    }

    private var recentActivity: some View {
        VStack(alignment: .leading, spacing: 15) {
            HStack {
                cardHeading("最近活动", symbol: "clock.arrow.circlepath")
                Spacer()
                Button("查看全部") { model.page = .activity }.buttonStyle(.link).font(.system(size: 11))
            }
            ForEach(Array(model.activities.suffix(3).reversed())) { entry in activityRow(entry) }
        }
        .padding(16).card()
    }

    private var activityPage: some View {
        VStack(alignment: .leading, spacing: 18) {
            HStack {
                Text("\(model.activities.count) 条记录").font(.system(size: 12)).foregroundStyle(.secondary)
                Spacer()
                Button("复制", systemImage: "doc.on.doc") { model.copyLogs() }
                Button("导出…", systemImage: "square.and.arrow.up") { model.exportLogs() }
            }
            Divider()
            ForEach(Array(model.activities.reversed())) { entry in
                activityRow(entry)
                if entry.id != model.activities.first?.id { Divider().opacity(0.5) }
            }
            Text("仅记录本工具的操作与客户端运行状态。日志保存在本机；导出内容包含本机路径。")
                .font(.system(size: 10)).foregroundStyle(.tertiary).padding(.top, 8)
        }
        .padding(16).card()
    }

    private func activityRow(_ entry: Activity) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: logSymbol(entry.level)).font(.system(size: 12)).foregroundStyle(logColor(entry.level))
                .frame(width: 15).padding(.top, 2)
            Text(entry.message).font(.system(size: 11)).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading).textSelection(.enabled)
            Text(entry.date.formatted(date: model.page == .activity ? .numeric : .omitted, time: .standard))
                .font(.system(size: 10, design: .monospaced)).foregroundStyle(.tertiary)
        }
    }

    private var helpPage: some View {
        VStack(alignment: .leading, spacing: 22) {
            helpStep("01", title: "先重启，恢复日常同步", body: "点击「重启 OneDrive」。助手会先请求正常退出，确认退出后再启动。若 OneDrive 已停止，按钮会变为「启动 OneDrive」。")
            Divider()
            helpStep("02", title: "更改数量不动，检查卡住项目", body: "进入「卡住项目」，检查反复重试的文件。勾选失效链接，确认备份并移除后，助手会正常重启并复查。若云端恢复出同名链接内容文件，只在完整内容核验一致后继续备份清理。备份保存在本机；移除可能同步到其他设备。")
            Divider()
            helpStep("03", title: "无响应时，使用强制重启", body: "展开「高级修复」，选择「强制重启」。这会中断当前传输，因此适合正常退出失败或程序卡住的情况。")
            Divider()
            helpStep("04", title: "仍有问题，再重置连接", body: "重置会在终端运行微软随 OneDrive 提供的程序，可能显示钥匙串或权限提示。它会清除客户端设置与缓存凭据，断开所有账户的同步连接。等待终端执行完成，再回到助手启动 OneDrive、重新登录，并选择原来的同步位置。")
            Divider()
            VStack(alignment: .leading, spacing: 10) {
                Label("如何确认文件已经同步？", systemImage: "info.circle")
                    .font(.system(size: 13, weight: .semibold))
                Text("「正在运行」只说明 OneDrive 程序存在。暂停同步、网络错误、登录状态和文件上传进度，请在 OneDrive 菜单栏图标中查看。本工具通过重启和官方重置帮助恢复同步，无法保证解决每一种同步问题。")
                    .font(.system(size: 12)).foregroundStyle(.secondary).lineSpacing(4)
                Link("查看微软的重置说明 ↗", destination: URL(string: "https://support.microsoft.com/zh-cn/onedrive/reset-onedrive")!)
                    .font(.system(size: 12)).padding(.top, 3)
            }
            Divider()
            Text("关闭窗口后，助手仍可从菜单栏打开。要彻底退出，使用 ⌘Q 或菜单栏中的「退出同步助手」。")
                .font(.system(size: 11)).foregroundStyle(.secondary)
            HStack {
                Text("找不到客户端？").font(.system(size: 11)).foregroundStyle(.secondary)
                Button("选择 OneDrive.app…") { model.selectApplication() }
                    .disabled(model.isBusy || model.resetPending)
            }
        }
        .padding(16).card()
    }

    private func helpStep(_ number: String, title: String, body: String) -> some View {
        HStack(alignment: .top, spacing: 16) {
            Text(number).font(.system(size: 13, weight: .medium, design: .monospaced))
                .foregroundStyle(Style.blue).frame(width: 32, height: 30)
                .background(Style.blue.opacity(0.08), in: RoundedRectangle(cornerRadius: 8))
            VStack(alignment: .leading, spacing: 9) {
                Text(title).font(.system(size: 14, weight: .semibold))
                Text(body).font(.system(size: 12)).foregroundStyle(.secondary).lineSpacing(4)
            }
        }
    }

    private func cardHeading(_ title: String, symbol: String, detail: String? = nil) -> some View {
        HStack {
            Label(title, systemImage: symbol).font(.system(size: 12, weight: .semibold))
            if let detail {
                Spacer()
                Text(detail).font(.system(size: 10)).foregroundStyle(.tertiary)
            }
        }
    }

    private func noticeView(_ notice: String) -> some View {
        HStack(alignment: .top, spacing: 10) {
            Image(systemName: "info.circle").foregroundStyle(Style.blue)
            Text(notice).font(.system(size: 12)).foregroundStyle(.secondary)
                .frame(maxWidth: .infinity, alignment: .leading).textSelection(.enabled)
            Button { model.notice = nil } label: { Image(systemName: "xmark") }
                .buttonStyle(.plain).foregroundStyle(.tertiary).accessibilityLabel("关闭提示")
        }
        .padding(14).background(Style.blue.opacity(0.05), in: RoundedRectangle(cornerRadius: 10))
    }

    private func logSymbol(_ level: LogLevel) -> String {
        switch level {
        case .info: return "circle.dotted"
        case .success: return "checkmark.circle"
        case .warning: return "exclamationmark.circle"
        case .error: return "xmark.circle"
        }
    }

    private func logColor(_ level: LogLevel) -> Color {
        switch level {
        case .info: return .secondary
        case .success: return .green
        case .warning: return .orange
        case .error: return .red
        }
    }
}

private struct Card: ViewModifier {
    func body(content: Content) -> some View {
        content.frame(maxWidth: .infinity, alignment: .leading)
            .background(Style.card, in: RoundedRectangle(cornerRadius: 13))
            .overlay(RoundedRectangle(cornerRadius: 13).strokeBorder(Style.line))
    }
}

private extension View {
    func card() -> some View { modifier(Card()) }
}
