// Fake host for previewing the UI in a normal browser (dev/preview.html). Not shipped in the exe.
const mockSettings = { minimizeToTray: false, guard: true, freeableDays: 60, maskEmails: true, reduceMotion: false, notify: true, brakeMode: 'stop', brakeFiles: 200, theme: new URLSearchParams(location.search).get('theme') || 'dark', mini: new URLSearchParams(location.search).get('mini') === '1', miniTop: true };
(() => {
  let listener = null;
  const emit = (event, data) => setTimeout(() => listener && listener({ type: 'event', event, data }), 0);
  const reply = (id, data, error) => listener && listener({ type: 'reply', id, ok: !error, data, error });
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const now = Date.now();
  const iso = (msAgo) => new Date(now - msAgo).toISOString();
  const D = 86400000;
  const P = 'C:\\Users\\Lin\\OneDrive';
  const B = 'C:\\Users\\Lin\\OneDrive - Contoso';
  const status = {
    installed: true, exePath: 'C:\\Users\\Lin\\AppData\\Local\\Microsoft\\OneDrive\\OneDrive.exe', version: '25.214.1103.0003', running: true,
    processes: 1, responding: true, memoryMB: 214.6, startedAt: iso(3 * 3600e3), autostart: true, policyBlocked: false, installScope: '当前用户',
    accounts: [
      { id: 'Personal', type: 'personal', email: 'l•••••@outlook.com', folder: P, folderExists: true, libraries: [], disk: { root: 'C:\\', free: 84.2e9, total: 511e9 } },
      { id: 'Business1', type: 'business', email: 'l•••••@contoso.com', folder: B, folderExists: true, tenant: 'Contoso', libraries: [], disk: { root: 'C:\\', free: 84.2e9, total: 511e9 } },
    ],
  };
  const logs = [
    { time: iso(50 * 60e3), level: 'info', message: '工具已启动', detail: '版本 2.0.0' },
    { time: iso(40 * 60e3), level: 'ok', message: '重启 OneDrive完成', detail: 'OneDrive 已重启' },
    { time: iso(12 * 60e3), level: 'warn', message: '检测到 OneDrive 已退出' },
    { time: iso(11 * 60e3), level: 'ok', message: '守护模式：已自动重新启动 OneDrive' },
  ];
  const issues = [
    { kind: 'name', severity: 'error', path: P + '\\工作\\报价单: 2026 版?.xlsx', name: '报价单: 2026 版?.xlsx', detail: '包含 OneDrive 不允许的字符（" * : < > ? / \\ |）', suggested: '报价单： 2026 版？.xlsx' },
    { kind: 'name', severity: 'error', path: P + '\\照片\\旅行 ', name: '旅行 ', isDirectory: true, detail: '名称首尾有空格', suggested: '旅行' },
    { kind: 'name', severity: 'error', path: B + '\\项目\\CON.txt', name: 'CON.txt', detail: '使用了 Windows 保留名称（CON、PRN、AUX、NUL、COM0-9、LPT0-9）', suggested: 'CON_.txt' },
    { kind: 'name', severity: 'error', path: B + '\\资料\\会议纪要<草稿>.docx', name: '会议纪要<草稿>.docx', detail: '包含 OneDrive 不允许的字符（" * : < > ? / \\ |）', suggested: '会议纪要＜草稿＞.docx' },
    { kind: 'cloudPath', severity: 'error', path: P + '\\备份\\手机\\DCIM\\Camera\\2025\\很长很长的目录名称……\\IMG_20250101.jpg', name: 'IMG_20250101.jpg', detail: '云端路径 437 个字符，超过 OneDrive 的 400 字符上限' },
    { kind: 'link', severity: 'error', path: P + '\\开发\\venv\\lib64', name: 'lib64', isDirectory: true, linkType: 'symlink', detail: '符号链接：OneDrive 不支持同步符号链接，可能导致同步卡住' },
    { kind: 'link', severity: 'error', path: P + '\\开发\\node_modules', name: 'node_modules', isDirectory: true, linkType: 'junction', detail: '目录联接（Junction）：OneDrive 不支持同步联接，可能导致“正在处理更改”长时间不结束' },
    { kind: 'size', severity: 'error', path: P + '\\虚拟机\\Win11.vhdx', name: 'Win11.vhdx', size: 281e9, detail: '文件超过 OneDrive 单文件 250 GB 上限，无法上传' },
  ];
  const conflicts = [
    { folder: P + '\\财务', original: P + '\\财务\\2026 预算.xlsx', copy: P + '\\财务\\2026 预算-DESKTOP-7Q2K9LM.xlsx', device: 'DESKTOP-7Q2K9LM', originalSize: 482113, copySize: 491220, originalModified: iso(2 * D), copyModified: iso(0.2 * D), originalLocal: true, copyLocal: true },
    { folder: B + '\\方案', original: B + '\\方案\\产品路线图.pptx', copy: B + '\\方案\\产品路线图-LAPTOP-LIN.pptx', device: 'LAPTOP-LIN', originalSize: 8.2e6, copySize: 7.9e6, originalModified: iso(0.5 * D), copyModified: iso(4 * D), originalLocal: true, copyLocal: false },
  ];
  const freeable = Array.from({ length: 160 }, (_, i) => ({ path: `${i % 3 ? P : B}\\${['视频', '照片', '归档', '安装包'][i % 4]}\\文件_${1000 + i}.${['mp4', 'jpg', 'zip', 'iso'][i % 4]}`, size: Math.round(2e9 / (i + 1.5)), lastUsed: iso((70 + i * 3) * D) }));
  const scan = {
    files: 48213, folders: 3920, entries: 52133, totalBytes: 312.4e9, localBytes: 96.8e9, freeableBytes: freeable.reduce((a, f) => a + f.size, 0), freeableFiles: freeable.length,
    counts: { name: 4, cloudPath: 1, link: 2, size: 1, conflict: 2 }, truncated: false, cancelled: false, elapsedMs: 8423, unreadable: 0, officeOpen: 1,
    roots: [
      { path: P, label: 'OneDrive 个人', kind: 'personal', files: 30112, folders: 2510, totalBytes: 201e9, localBytes: 64.1e9, cloudOnlyFiles: 21000, placeholders: 30000, pinnedFiles: 120 },
      { path: B, label: 'OneDrive 工作/学校', kind: 'business', files: 18101, folders: 1410, totalBytes: 111.4e9, localBytes: 32.7e9, cloudOnlyFiles: 11000, placeholders: 18000, pinnedFiles: 0 },
    ],
    issues, conflicts, freeable,
    topFolders: [['视频', 120e9, 30e9], ['照片', 70e9, 22e9], ['归档', 41e9, 3e9], ['工作', 28e9, 18e9], ['开发', 19e9, 12e9], ['文档', 12e9, 7e9], ['音乐', 9e9, 1e9], ['（根目录中的文件）', 2e9, 1.6e9]]
      .map(([name, t, l], i) => ({ path: name.startsWith('（') ? P : P + '\\' + name, root: P, name, totalBytes: t, localBytes: l, files: 3000 - i * 300 })),
    locks: [{ path: B + '\\资料\\季度汇报.xlsx', apps: ['Microsoft Excel'], pids: [8812] }],
  };
  const checks = [
    { id: 'client.installed', category: '客户端', status: 'ok', title: 'OneDrive 客户端', detail: '版本 25.214.1103.0003 · 当前用户', fixes: [] },
    { id: 'client.running', category: '客户端', status: 'ok', title: '运行状态', detail: '运行中 · 内存 215 MB · 已运行 3 小时 2 分', fixes: [] },
    { id: 'client.autostart', category: '客户端', status: 'ok', title: '开机自动启动', detail: '已启用', fixes: [] },
    { id: 'accounts', category: '账户', status: 'ok', title: '已登录账户', detail: '个人 l•••••@outlook.com；工作/学校 l•••••@contoso.com', fixes: [] },
    { id: 'power', category: '系统', status: 'warn', title: '节电模式', detail: 'Windows 节电模式已开启，OneDrive 会自动暂停同步（电量 18%）。接上电源或关闭节电模式后恢复。', fixes: [{ action: 'openUrl', label: '打开电源设置', args: { url: 'ms-settings:batterysaver' } }] },
    { id: 'shell.overlay', category: '系统', status: 'warn', title: '资源管理器同步图标', detail: 'OneDrive 的状态图标排在第 17 位（共 23 个），Windows 只加载前 15 个，资源管理器中看不到同步状态图标。可卸载不用的网盘软件。', fixes: [{ action: 'repair.restartExplorer', label: '重启资源管理器' }] },
    { id: 'net.endpoints', category: '网络', status: 'ok', title: 'OneDrive 服务连通性', detail: '8 个服务全部可达，平均响应 182 ms', fixes: [] },
    { id: 'files.names', category: '文件', status: 'error', title: '文件名规则', detail: '4 个项目的名称不被 OneDrive 接受，无法上传', fixes: [{ action: 'nav', label: '查看并修复', args: { page: 'files', filter: 'name' } }] },
    { id: 'files.links', category: '文件', status: 'error', title: '符号链接 / 联接', detail: '发现 2 个符号链接或目录联接，OneDrive 无法同步，常导致“正在处理更改”卡住', fixes: [{ action: 'nav', label: '查看并修复', args: { page: 'files', filter: 'link' } }] },
    { id: 'files.cloudPath', category: '文件', status: 'error', title: '路径长度', detail: '1 个项目的路径超过 400 字符', fixes: [{ action: 'nav', label: '查看并修复', args: { page: 'files', filter: 'cloudPath' } }] },
    { id: 'files.conflicts', category: '文件', status: 'warn', title: '冲突副本', detail: '发现 2 组冲突副本（同一文件在多处修改产生）', fixes: [{ action: 'nav', label: '查看并修复', args: { page: 'conflicts', filter: 'conflict' } }] },
    { id: 'files.locked', category: '文件', status: 'warn', title: '被占用的文件', detail: '1 个最近修改的文件正被其他程序占用，OneDrive 要等程序关闭后才能上传：Microsoft Excel', fixes: [{ action: 'nav', label: '查看', args: { page: 'files', filter: 'locked' } }] },
    { id: 'credentials', category: '账户', status: 'info', title: '缓存登录凭据', detail: '凭据管理器中有 2 条 OneDrive 缓存凭据。反复要求登录或登录报错时可清除。', fixes: [] },
    { id: 'system.longpaths', category: '系统', status: 'info', title: '长路径支持', detail: '系统未启用长路径：超过 260 字符的路径在部分程序中无法打开。', fixes: [] },
    { id: 'kfm.Desktop', category: '文件夹备份', status: 'ok', title: '“桌面”备份到 OneDrive', detail: P + '\\桌面', fixes: [] },
  ];
  const network = {
    online: true, metered: false, costDetail: '不计流量', proxy: null, proxyScript: null, clockSkewSeconds: 0.4,
    endpoints: [
      ['login.live.com', '个人账户登录', 96], ['login.microsoftonline.com', '工作/学校账户登录', 142], ['onedrive.live.com', 'OneDrive 网页', 188], ['api.onedrive.com', 'OneDrive 同步接口', 173],
      ['graph.microsoft.com', 'Microsoft Graph', 121], ['g.live.com', '客户端更新检查', 402], ['oneclient.sfx.ms', '客户端更新下载', 0], ['contoso-my.sharepoint.com', 'SharePoint 租户（Contoso）', 236],
    ].map(([host, label, ms]) => ms ? { host, label, ok: true, dnsMs: 12 + ms / 10, totalMs: ms, httpStatus: 200, address: '13.107.42.' + (ms % 200) } : { host, label, ok: false, dnsMs: 0, totalMs: 7000, error: '连接超时' }),
  };
  const ago = (min) => iso(min * 60e3);
  const pendingItems = [
    { path: P + '\\工作\\报价单: 2026 版?.xlsx', name: '报价单: 2026 版?.xlsx', size: 48213, kind: 'new', sinceUtc: ago(4320), stuck: true, reasonKind: 'name', reason: '文件名包含 OneDrive 不接受的内容' },
    { path: P + '\\视频\\毕业典礼 4K.mp4', name: '毕业典礼 4K.mp4', size: 18.4e9, kind: 'modified', sinceUtc: ago(1560), stuck: true, reasonKind: 'unknown', reason: 'OneDrive 迟迟没有处理，也没有给出原因' },
    { path: B + '\\资料\\季度汇报.xlsx', name: '季度汇报.xlsx', size: 912344, kind: 'modified', sinceUtc: ago(95), stuck: true, reasonKind: 'locked', reason: '正被 Microsoft Excel 打开，关闭后才会上传' },
    { path: P + '\\照片\\IMG_4021.HEIC', name: 'IMG_4021.HEIC', size: 2.1e6, kind: 'new', sinceUtc: ago(2), stuck: false, reasonKind: 'wait', reason: '刚刚修改，正在排队或上传' },
  ];
  const brakeState = { watching: true, ready: true, files: 48213, active: false, stopped: false, verdict: null };
  // For previews: window.__trip('delete' | 'encrypt')
  window.__trip = (kind) => { Object.assign(brakeState, { active: true, stopped: true, verdict: { kind, files: kind === 'delete' ? 1284 : 36, seconds: 9, extension: kind === 'delete' ? null : 'l0ckd', samples: ['照片\\2024 云南', '照片\\2025 春节', '文档\\合同', '工作\\2026 预算.xlsx'].map((x) => P + '\\' + x + (kind === 'delete' ? '' : '.l0ckd')) } }); status.running = false; emit('brake', { ...brakeState }); emit('status', { ...status }); };
  let monitor = null, t = 0;
  function startMonitor() {
    if (monitor) return;
    monitor = setInterval(() => {
      t++;
      const burst = Math.sin(t / 6) > 0.3;
      emit('monitor.sample', { time: new Date().toISOString(), running: true, processes: 1, cpu: +(burst ? 6 + Math.random() * 9 : Math.random() * 1.5).toFixed(1), memoryMB: 214 + Math.random() * 6, readKBs: burst ? 800 + Math.random() * 2200 : Math.random() * 40, writeKBs: burst ? 300 + Math.random() * 900 : Math.random() * 20, otherKBs: Math.random() * 60 });
      if (burst && t % 2 === 0) emit('monitor.files', [{ time: new Date().toISOString(), kind: ['新建', '变更', '变更', '重命名', '删除'][t % 5], path: `${P}\\照片\\2026\\IMG_${4000 + t}.HEIC` }]);
    }, 1000);
  }
  for (let i = 0; i < 60; i++) { t++; const burst = Math.sin(t / 6) > 0.3; setTimeout(() => emit('monitor.sample', { time: new Date().toISOString(), running: true, processes: 1, cpu: burst ? 5 + Math.random() * 8 : Math.random(), memoryMB: 214, readKBs: burst ? 900 + Math.random() * 2000 : 10, writeKBs: burst ? 400 : 5, otherKBs: 20 }), 0); }

  async function pipeline(name, steps, delays) {
    const st = steps.map(([key, label]) => ({ key, label, state: 'pending', detail: null }));
    emit('pipeline', { name, steps: st });
    for (let i = 0; i < st.length; i++) {
      st[i].state = 'running'; emit('pipeline', { name, steps: st.map((x) => ({ ...x })) });
      await sleep(delays[i] || 500);
      st[i].state = steps[i][2] || 'ok'; st[i].detail = steps[i][3] || null;
      emit('pipeline', { name, steps: st.map((x) => ({ ...x })) });
    }
    return { steps: st, warnings: st.filter((x) => x.state === 'warn').length };
  }

  let autostart = false;
  const part = (path, name, kind, why, files, bytes, rebuild) => ({ path, name, kind, why, files, bytes, rebuild });
  const junk = {
    totalFiles: 78412, totalBytes: 312e9, junkFiles: 47211, junkBytes: 71.6e9, cancelled: false, elapsedMs: 2410,
    groups: [
      { path: P + '\\虚拟机\\Win11 测试.vhdx', name: 'Win11 测试.vhdx', isProject: false, isDirectory: false, canMove: true, files: 1, bytes: 68.4e9, moveFiles: 1, moveBytes: 68.4e9, cloudOnly: 0, changedToday: 1, parts: [part(P + '\\虚拟机\\Win11 测试.vhdx', 'Win11 测试.vhdx', 'vm', '虚拟磁盘：虚拟机一开机就在变，每次都要重新比对和上传', 1, 68.4e9)] },
      { path: P + '\\代码\\商城前端', name: '商城前端', isProject: true, isDirectory: true, canMove: true, files: 43120, bytes: 1.31e9, moveFiles: 43388, moveBytes: 1.36e9, cloudOnly: 0, changedToday: 214, parts: [part(P + '\\代码\\商城前端\\node_modules', 'node_modules', 'deps', 'npm 依赖包，动辄几万个小文件', 40210, 1.1e9, '在项目里运行 npm install'), part(P + '\\代码\\商城前端\\.git', '.git', 'repo', 'Git 仓库数据，每次提交都会改动许多小文件；同步到一半的仓库可能损坏', 2910, 0.21e9)] },
      { path: B + '\\数据分析', name: '数据分析', isProject: true, isDirectory: true, canMove: true, files: 4090, bytes: 0.62e9, moveFiles: 4131, moveBytes: 0.9e9, cloudOnly: 12, changedToday: 3, parts: [part(B + '\\数据分析\\.venv', '.venv', 'deps', 'Python 虚拟环境，不能在电脑之间共用', 4090, 0.62e9, '重新创建虚拟环境并安装依赖')] },
    ],
  };
  function blackbox(hours) {
    const H = 3600e3, end = Date.now(), from = end - hours * H, spans = [], stories = [];
    const add = (a, b, state, title, detail, kind, ongoing) => { if (b <= from) return; const s = { from: new Date(Math.max(a, from)).toISOString(), to: new Date(b).toISOString(), state }; spans.push(s); if (title) stories.unshift({ from: s.from, to: ongoing ? null : s.to, kind: kind || state, title, detail, ongoing: !!ongoing }); };
    const days = Math.ceil(hours / 24) + 1;
    for (let d = days; d >= 0; d--) {
      const t = end - d * 24 * H - 2 * H, k = (h) => t + h * H;
      if (d > 9) { add(t, k(24), 'unknown'); continue; }
      add(k(0), k(5), 'ok');
      if (d % 3 === 0) { add(k(5), k(5.6), 'off', 'OneDrive 崩溃', '出错模块 ntdll.dll，异常代码 0xc0000005 · 36 分钟后恢复', 'crash'); add(k(5.6), k(9), 'ok'); } else add(k(5), k(9), 'ok');
      add(k(9), k(11.2), 'saver', '进入节电模式', 'OneDrive 默认在节电模式下暂停同步 · 持续 2 小时 12 分');
      add(k(11.2), k(18.5), 'sleep', '电脑睡眠或关机', '这段时间不会同步 · 7 小时 18 分后恢复');
      add(k(18.5), k(21), 'ok');
      if (d % 2) { add(k(21), k(21.4), 'offline', '断网', '没有网络，无法同步 · 24 分钟后恢复'); add(k(21.4), k(24), 'ok'); } else add(k(21), k(24), 'ok');
    }
    for (let i = spans.length - 1; i > 0; i--) if (spans[i].state === spans[i - 1].state) { spans[i - 1].to = spans[i].to; spans.splice(i, 1); }
    const cut = spans.filter((s) => new Date(s.from) < end).map((s) => ({ ...s, to: new Date(Math.min(new Date(s.to), end)).toISOString() }));
    const minutes = {};
    cut.forEach((s) => { minutes[s.state] = (minutes[s.state] || 0) + (new Date(s.to) - new Date(s.from)) / 60e3; });
    return { from: new Date(from).toISOString(), to: new Date(end).toISOString(), spans: cut, stories: stories.filter((s) => new Date(s.from) < end), marks: [], minutes, knownMinutes: Object.entries(minutes).reduce((a, [k, v]) => a + (k === 'unknown' ? 0 : v), 0) };
  }

  const handlers = {
    'app.init': async () => ({ version: '2.3.0', machine: 'DESKTOP-7Q2K9LM', user: 'Lin', windows: 'Windows 11 Pro 24H2 (build 26100)', admin: false, settings: { ...mockSettings }, log: logs }),
    'status.get': async () => status,
    'settings.set': async (a) => { mockSettings[a.key] = a.value; return { ...mockSettings }; },
    'ui.ready': async () => true,
    'ui.error': async (a) => { console.error('ui.error ' + a.message); return true; },
    'window.theme': async () => true,
    'window.drag': async () => true,
    'window.minimize': async () => true,
    'window.close': async () => true,
    'window.mini': async (a) => { mockSettings.mini = !!a.on; return { ...mockSettings }; },
    'window.top': async (a) => { mockSettings.miniTop = !!a.on; return { ...mockSettings }; },
    'health.run': async () => {
      for (const [k, l] of [['client', '检查客户端与账户'], ['network', '测试网络与服务连通性']]) emit('health.phase', { key: k, label: l, state: 'running' });
      await sleep(500); emit('health.phase', { key: 'client', state: 'done' });
      emit('health.phase', { key: 'scan', state: 'running' });
      for (let i = 1; i <= 8; i++) { await sleep(250); emit('scan.progress', { files: i * 6000, folders: i * 490, bytes: i * 39e9, entries: i * 6500, issues: i, current: P + '\\照片\\2025\\' + i }); }
      emit('health.phase', { key: 'scan', state: 'done' }); emit('health.phase', { key: 'locks', state: 'running' }); await sleep(400);
      emit('health.phase', { key: 'locks', state: 'done' }); emit('health.phase', { key: 'network', state: 'done' });
      return { score: 38, grade: '需要修复', checks, network, scan, time: new Date().toISOString() };
    },
    'net.probe': async () => { await sleep(1400); return network; },
    'scan.start': async () => { for (let i = 1; i <= 10; i++) { await sleep(220); emit('scan.progress', { files: i * 4800, folders: i * 390, bytes: i * 31e9, entries: i * 5200, issues: i, current: P + '\\视频\\剪辑\\' + i }); } return scan; },
    'scan.details': async () => scan,
    'locks.check': async () => scan.locks,
    'files.rename': async (a) => a.items.map((i) => ({ path: i.path, ok: true, message: '已重命名为 ' + i.newName })),
    'links.remove': async (a) => ({ results: a.paths.map((p) => ({ path: p, ok: true, message: '已移除链接' })), backup: 'C:\\Users\\Lin\\AppData\\Local\\OneDriveForceSync\\Backups\\links-20261216-201500' }),
    'conflicts.resolve': async (a) => a.items.map((i) => ({ path: i.copy, ok: true, message: 'ok' })),
    'space.freeOlder': async () => { await sleep(800); return { files: 120, failed: 0, bytes: 9.6e9 }; },
    'forcesync.run': () => pipeline('forcesync', [['env', '检查客户端环境', 'ok', 'OneDrive 25.214.1103.0003 · 2 个账户'], ['net', '测试云端连通性', 'ok', '7/8 个服务可达'], ['power', '检查暂停条件', 'warn', '节电模式已开启（OneDrive 会暂停）'], ['dns', '刷新 DNS 缓存', 'ok', '已刷新 DNS 解析缓存。'], ['autostart', '确认开机自启', 'ok', '已启用'], ['stop', '关闭 OneDrive', 'ok', '已正常退出'], ['start', '重新启动 OneDrive', 'ok', 'OneDrive 已启动并开始重新扫描'], ['watch', '观察同步活动', 'ok', '检测到同步活动：峰值 CPU 14.2%，I/O 38.6 MB']], [500, 900, 300, 300, 200, 900, 900, 1500]),
    'client.restart': () => pipeline('restart', [['stop', '关闭 OneDrive', 'ok', '已正常退出'], ['start', '重新启动', 'ok', 'OneDrive 已启动']], [800, 900]).then(() => 'OneDrive 已重启'),
    'client.reset': () => pipeline('reset', [['reset', '执行官方重置', 'ok', 'OneDrive 已在重置后自动启动']], [2000]).then(() => 'OneDrive 已在重置后自动启动，请按提示重新登录或确认同步位置。'),
    'app.licenses': async () => ({ license: 'Required Notice: Copyright (c) 2026 Dragon Jiang\n\n（预览中不含全文，见仓库的 LICENSE.md）', thirdParty: '（预览中不含全文，见仓库的 THIRD-PARTY-NOTICES.txt）' }),
    'brake.get': async () => ({ ...brakeState }),
    'brake.resume': async () => { Object.assign(brakeState, { active: false, stopped: false, verdict: null }); status.running = true; emit('brake', { ...brakeState }); return 'OneDrive 已恢复同步'; },
    'pending.scan': async () => { for (let i = 1; i <= 6; i++) { await sleep(200); emit('pending.progress', { files: i * 8000, current: P + '\\照片\\' + i }); } return { files: 48213, synced: 48209, total: 4, stuckCount: 3, cancelled: false, elapsedMs: 3120, unreadable: [], blockers: ['当前网络按流量计费，OneDrive 默认暂停'], items: pendingItems }; },
    'autostart.get': async () => autostart,
    'autostart.set': async (a) => (autostart = a.on),
    'error.explain': async (a) => (a.text.match(/0x[0-9a-f]{8}/gi) || []).map((c) => ({
      '0x8004de40': { code: '0x8004de40', title: 'OneDrive 连不上云端', cause: '通常是网络不通，或代理、防火墙、VPN 拦住了连接；TLS 设置过旧也会这样。', source: 'microsoft', url: 'https://learn.microsoft.com/', fixes: [{ act: 'netProbe', label: '测试网络' }, { act: 'url:ms-settings:network-proxy', label: '打开代理设置' }, { act: 'clientReset', label: '重置 OneDrive' }] },
      '0x80070185': { code: '0x80070185', title: '云端操作没有成功', cause: 'OneDrive 没能完成这次下载或上传，但没有给出具体原因。先测试网络，再重启 OneDrive 重试。', source: 'windows', systemText: '云操作失败。', fixes: [{ act: 'netProbe', label: '测试网络' }, { act: 'clientRestart', label: '重启 OneDrive' }] },
    }[c.toLowerCase()] || { code: c, title: '没有查到可靠的说明', cause: '这个代码不在本工具的列表里。', source: 'unknown', url: 'https://support.microsoft.com/', fixes: [{ act: 'netProbe', label: '测试网络' }] })),
    'blackbox.get': async (a) => blackbox(a.hours),
    'junk.scan': async () => { for (let i = 1; i <= 5; i++) { await sleep(180); emit('junk.progress', { files: i * 9000, current: P + '\\代码\\商城前端\\node_modules\\' + i }); } return JSON.parse(JSON.stringify(junk)); },
    'junk.target': async () => 'C:\\Users\\Lin\\已移出 OneDrive',
    'junk.move': async (a) => { await sleep(500); return a.paths.map((p) => ({ path: p, ok: true, newPath: a.target + '\\' + p.split('\\').pop() })); },
    'junk.recycle': async (a) => a.paths.map((p) => ({ path: p, ok: true })),
    'synctest.run': async () => { for (let i = 0; i < 4; i++) { emit('synctest.progress', P + `：测试文件已写入，等待 OneDrive 上传… ${i} 秒`); await sleep(350); } return [{ account: '个人', folder: P, ok: true, seconds: 3.4 }, { account: '工作/学校', folder: B, ok: true, seconds: 5.1 }]; },
    'monitor.start': async () => { startMonitor(); return [P, B]; },
    'monitor.stop': async () => true,
    'report.export': async () => 'C:\\Users\\Lin\\Desktop\\OneDrive诊断报告-20261216-201500.html',
  };
  window.__MOCK__ = {
    listen: (fn) => { listener = fn; },
    post: async (m) => {
      const h = handlers[m.cmd];
      try { reply(m.id, h ? await h(m.args || {}) : true); } catch (e) { reply(m.id, null, e.message); }
    },
  };
})();
