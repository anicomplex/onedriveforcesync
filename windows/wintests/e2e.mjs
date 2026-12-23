// Drives the real OneDriveForceSync.exe on a real Windows machine, with FakeOneDrive standing in for the client.
//   node e2e.mjs <OneDriveForceSync.exe> <folder with the fake OneDrive.exe> <output folder>
// Changes HKCU\Software\Microsoft\OneDrive, so it only runs on CI machines.
import { spawn, execFileSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { chromium } from 'playwright-core';

if (!process.env.CI) throw new Error('只在 CI 机器上运行：会改写当前用户的 OneDrive 注册表项');
const [exe, fakeDir, out] = process.argv.slice(2).map((p) => path.resolve(p));
const home = process.env.USERPROFILE;
const root = path.join(home, 'OneDrive - Test');
const logs = path.join(process.env.LOCALAPPDATA, 'OneDriveForceSync', 'logs');
if (fs.existsSync(root)) throw new Error('测试文件夹已存在：' + root);
fs.mkdirSync(out, { recursive: true });

const results = [];
const oneLine = (s) => String(s ?? '').replace(/\s+/g, ' ').trim();
const check = (name, ok, detail = '') => {
  results.push({ name, ok: !!ok, detail: oneLine(detail).slice(0, 500) });
  console.log(`${ok ? 'ok  ' : 'FAIL'} ${name}  ${results.at(-1).detail}`);
};
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const until = async (fn, ms = 15000) => {
  const t = Date.now();
  for (;;) {
    try { const v = await fn(); if (v) return v; } catch { /* not yet */ }
    if (Date.now() - t > ms) return null;
    await sleep(200);
  }
};
const read = (f, fallback = '') => { try { return fs.readFileSync(f, 'utf8'); } catch { return fallback; } };
const reg = (...a) => execFileSync('reg', a, { stdio: 'ignore' });
const processes = (name) => (execFileSync('tasklist', ['/fi', 'imagename eq ' + name, '/nh']).toString().toLowerCase().split(name.toLowerCase()).length - 1);
const running = () => processes('OneDrive.exe') > 0;
const end = (name) => { try { execFileSync('taskkill', ['/f', '/t', '/im', name], { stdio: 'ignore' }); } catch { /* not running */ } };
const files = (dir, n) => {
  fs.mkdirSync(path.join(root, dir), { recursive: true });
  for (let i = 0; i < n; i++) fs.writeFileSync(path.join(root, dir, `f${i}.txt`), 'x' + i);
};
const log = () => read(path.join(logs, 'startup.log'), '(没有启动日志)');
const readyMs = () => log().match(/\[\s*(\d+) ms\] 界面就绪/)?.[1];

// ---- a signed-in "OneDrive" with 660 synced files
files('照片', 300); files('文档', 300); files('归档', 60);
fs.writeFileSync(path.join(fakeDir, 'root.txt'), root);
const key = 'HKCU\\Software\\Microsoft\\OneDrive';
reg('add', key, '/v', 'OneDriveTrigger', '/d', path.join(fakeDir, 'OneDrive.exe'), '/f');
reg('add', key + '\\Accounts\\Personal', '/v', 'UserFolder', '/d', root, '/f');
reg('add', key + '\\Accounts\\Personal', '/v', 'UserEmail', '/d', 'test@example.com', '/f');
spawn(path.join(fakeDir, 'OneDrive.exe'), ['/background'], { detached: true, stdio: 'ignore' }).unref();
await sleep(5000);
check('模拟的 OneDrive 已运行', running(), read(path.join(fakeDir, 'fake.log')));

// The debugging port is only honoured together with --dev.
const env = { ...process.env, ODFS_DEBUG_PORT: '9222' };
const launch = (...args) => spawn(exe, args, { detached: true, stdio: 'ignore', env }).unref();

// ---- 1. what a user does: double-click
launch();
check('首次启动能打开界面', await until(readyMs, 60000), readyMs() ? readyMs() + ' ms' : log());
fs.writeFileSync(path.join(out, 'startup-first.log'), log());
end('OneDriveForceSync.exe');
await sleep(1500);

// ---- 2. quiet start after sign-in: no window, no browser, but recorder and brake work
launch('--dev', '--tray');
await sleep(6000);
const lastRecord = () => read(path.join(logs, 'blackbox.jsonl')).trim().split('\n').at(-1);
check('托盘启动不加载界面', /在通知区域后台运行/.test(log()) && !/WebView2/.test(log()), log());
check('托盘启动时黑匣子在记录', /"run":true/.test(lastRecord()), lastRecord() || '没有记录');

// ---- 3. a second start opens the window of the one in the tray
launch();
let cdpError = '';
const b = await until(async () => {
  try { return await chromium.connectOverCDP('http://127.0.0.1:9222', { timeout: 10000 }); } catch (e) { cdpError = e.message; return null; }
}, 45000);
const p = b && await until(() => b.contexts().flatMap((c) => c.pages()).find((x) => /onedriveforcesync\.example|data:/.test(x.url())));
const errors = [];
if (p) p.on('pageerror', (e) => errors.push(e.message));
const ready = p && await until(async () => (await p.textContent('#ver'))?.startsWith('v'), 30000);
check('再次双击从托盘打开界面', ready, ready ? await p.textContent('#ver') : '测试脚本连不上 WebView2：' + cdpError);

if (ready) await (async () => {
  p.setDefaultTimeout(10000);
  const text = async (s) => ((await p.textContent(s)) ?? '').trim();
  const all = (s) => p.$$eval(s, (x) => x.map((e) => e.textContent.replace(/\s+/g, ' ').trim()));
  const shot = (n) => p.screenshot({ path: path.join(out, n + '.png') }).catch(() => {});
  const nav = async (id) => { await p.click(`#nav [data-page="${id}"]`); await sleep(400); };

  await until(async () => /运行中/.test(await text('#sideStatus')));
  check('识别到 OneDrive 和账户', /运行中/.test(await text('#sideStatus')) && /账户\s*1/.test(await text('.hero')), await text('#sideStatus'));
  check('误删刹车开始守护', await until(async () => /守护 660/.test(await text('.hero'))), (await all('.hero .chip')).join(' / '));
  await shot('1-dashboard');
  const broken = [];
  for (const id of await p.$$eval('#nav [data-page]', (x) => x.map((e) => e.dataset.page))) {
    await nav(id);
    if (/显示出错/.test(await text('#page'))) broken.push(id);
  }
  check('每个页面都能打开', !broken.length, broken.join(' '));

  await nav('health'); await p.click('[data-act="healthRun"]');
  const health = await until(async () => (await p.$('[data-act="healthFilter"]')) && text('#page .hero'), 60000);
  check('全面体检能跑完', health, health);
  await shot('2-health');

  // ---- stuck files: a new file the client ignores, a bad name, and a local change that is not uploaded
  fs.writeFileSync(path.join(root, '文档', '卡住的报告.docx'), 'x'.repeat(5000));
  fs.writeFileSync(path.join(root, '文档', ' 前面有空格 卡住.txt'), 'x');
  fs.writeFileSync(path.join(fakeDir, 'hold.txt'), '\\f1.txt');
  await sleep(1500);
  // Written the way editors do. Windows does not notice a program that opens a file for appending only (Node's appendFileSync).
  const h = fs.openSync(path.join(root, '文档', 'f1.txt'), 'r+');
  fs.writeSync(h, 'changed', 2);
  fs.closeSync(h);
  await nav('pending'); await p.click('[data-act="pendingScan"]');
  await until(() => p.$('[data-act="pendingFilter"]'), 30000);
  await p.click('[data-act="pendingFilter"][data-f="all"]').catch(() => {});
  await sleep(300);
  const rows = await all('#page tbody tr'), nums = await all('#page .stat');
  check('卡住的文件：读到已同步状态', /已同步6[56]\d/.test(nums.join('|')), nums.join(' | '));
  check('卡住的文件：新文件被列出', rows.some((r) => r.includes('卡住的报告.docx')), rows.join(' || '));
  check('卡住的文件：本地改动被列出', rows.some((r) => r.startsWith('f1.txt')), rows.find((r) => r.startsWith('f1.txt')) ?? '');
  check('卡住的文件：名称问题标为卡住', rows.some((r) => /前面有空格/.test(r) && /名称/.test(r)));
  await shot('3-pending');

  await p.click('[data-act="syncTest"]');
  const st = await until(async () => { const t = await text('#page .card:has([data-act="syncTest"])'); return /再测一次/.test(t) && t; }, 100000);
  check('真实同步测试', /上传正常，用时/.test(st ?? ''), st);
  check('测试文件已清理', !fs.readdirSync(root).some((f) => f.startsWith('同步测试')));

  // ---- delete brake
  for (let i = 100; i < 140; i++) fs.unlinkSync(path.join(root, '文档', `f${i}.txt`));
  fs.renameSync(path.join(root, '归档'), path.join(root, '文档', '归档'));
  await sleep(4000);
  check('少量删除和移动不误触发', !(await p.$('.brake-bar')) && running());
  const t0 = Date.now();
  fs.renameSync(path.join(root, '照片'), path.join(home, '照片-gone'));
  const bar = await until(() => p.$('.brake-bar'), 20000);
  await until(() => !running(), 10000);
  check('移走 300 个文件后停下 OneDrive', bar && !running(), `${Date.now() - t0} ms · ${bar ? await text('#brakeBar') : '没有触发'}`);
  await shot('4-brake');
  if (bar) {
    await p.click('.modal [data-x="yes"]');
    check('确认后恢复同步', await until(running, 20000));
  }

  // ---- error codes: Windows itself supplies the wording
  await nav('toolbox');
  await p.fill('#errIn', '登录失败 0x8004de40 / 0x80070185 / 0x80070057');
  await p.press('#errIn', 'Enter');
  const errRows = await until(async () => { const r = await all('.err-row'); return r.length === 3 && r; }) ?? [];
  check('错误码翻译', errRows.length === 3 && /连不上云端/.test(errRows[0]) && /Windows 原文/.test(errRows[1]) && !/没有查到/.test(errRows[2]), errRows.join(' || '));
  await shot('5-errors');

  // ---- black box: a real crash, read back from the Windows event log
  // detached: Node's own job for child processes ends them on a crash before Windows can record it
  spawn(path.join(fakeDir, 'OneDrive.exe'), ['/crash'], { detached: true, stdio: 'ignore' }).unref();
  await sleep(6000);
  await nav('blackbox');
  const crashed = await until(async () => {
    await p.click('[data-act="boxRefresh"]').catch(() => {});
    await sleep(900);
    return (await all('#page .item')).some((x) => /崩溃/.test(x));
  }, 25000);
  const eventLog = () => { try { return execFileSync('wevtutil', ['qe', 'Application', '/q:*[System[Provider[@Name="Application Error"]]]', '/c:1', '/rd:true', '/f:text']).toString() || '系统日志里没有 1000 事件'; } catch (e) { return e.message; } };
  check('黑匣子读到真实的崩溃记录', crashed, crashed ? (await all('#page .item')).join(' || ') : eventLog());
  const boxStats = (await all('#page .stat')).join(' | ');
  check('黑匣子画出时间线，统计不矛盾', (await p.$$('.tl i.ok')).length > 0 && !/没有中断/.test(boxStats), boxStats);
  await shot('6-blackbox');

  // ---- junk: a project goes out as a whole; by now its files are cloud files
  files('代码\\web\\.git', 200); files('代码\\web\\node_modules\\lib', 500);
  fs.writeFileSync(path.join(root, '代码', 'web', 'package.json'), '{"name":"web"}');
  await sleep(5000);
  await nav('junk'); await p.click('[data-act="junkScan"]');
  const cards = await until(async () => { const t = await all('.junk'); return t.length && t; }) ?? [];
  check('找到拖慢同步的项目', cards.length === 1 && /web/.test(cards[0]) && /node_modules/.test(cards[0]) && /500 个/.test(cards[0]), cards.join(' || '));
  await shot('7-junk');
  if (cards.length) {
    await p.click('[data-act="junkMove"]');
    await p.click('.modal [data-x="yes"]');
    await until(async () => !(await p.$('.junk')), 40000);
    const dest = path.join(home, '已移出 OneDrive', 'web');
    const project = path.join(root, '代码', 'web');
    // Every file with its content. Not by Dirent type: Node calls files that still carry a cloud tag links.
    const good = [['.git', 200], ['node_modules\\lib', 500]].reduce((sum, [dir, n]) => sum + Array.from({ length: n }, (_, i) => read(path.join(dest, dir, `f${i}.txt`)) === 'x' + i).filter(Boolean).length, 0)
      + (read(path.join(dest, 'package.json')) === '{"name":"web"}' ? 1 : 0);
    check('整个项目移出，每个文件内容都对', good === 701 && !fs.existsSync(project), `${good} / 701 个文件 · ${(await all('.toast')).join(' / ')}`);
    const links = fs.readdirSync(dest, { recursive: true, withFileTypes: true }).filter((e) => e.isSymbolicLink()).length;
    check('移出的文件不再带云标记', links === 0, `${links} 个仍带标记`);
  }

  // ---- start after sign-in
  await nav('settings');
  const runKey = () => {
    try { return execFileSync('reg', ['query', 'HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run', '/v', 'OneDriveForceSync'], { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim(); } catch { return ''; }
  };
  await p.click('label:has([data-autostart])');
  const on = await until(runKey, 5000);
  await sleep(600);
  await p.click('label:has([data-autostart])');
  check('登录后自动启动可开可关', /--tray/.test(on ?? '') && await until(() => !runKey(), 5000), on);

  // ---- mini mode, single window
  await nav('dashboard');
  await p.click('.top-actions [data-act="mini"]'); await sleep(1500);
  check('迷你模式', await p.evaluate(() => document.body.classList.contains('mini') && innerWidth < 500), await p.evaluate(() => `${innerWidth}x${innerHeight}`));
  await shot('8-mini');
  const desktop = path.join(out, '9-desktop.png');
  execFileSync('powershell', ['-NoProfile', '-Command', `Add-Type -AssemblyName System.Windows.Forms,System.Drawing; $s=[Windows.Forms.Screen]::PrimaryScreen.Bounds; $b=New-Object Drawing.Bitmap $s.Width,$s.Height; [Drawing.Graphics]::FromImage($b).CopyFromScreen(0,0,0,0,$b.Size); $b.Save('${desktop}')`], { stdio: 'inherit' });
  await p.click('#mini [data-act="mini"]'); await sleep(1200);
  launch(); await sleep(4000);
  check('重复打开只保留一个窗口', processes('OneDriveForceSync.exe') === 1, processes('OneDriveForceSync.exe'));
})().catch(async (e) => {
  check('检查脚本走到最后', false, e.message);
  await p.screenshot({ path: path.join(out, 'stopped-here.png') }).catch(() => {});
});

check('界面没有脚本错误', errors.length === 0 && !/界面脚本错误/.test(log()), errors.join(' | '));
fs.writeFileSync(path.join(out, 'startup.log'), log());
fs.writeFileSync(path.join(out, 'results.json'), JSON.stringify(results, null, 1));
const bad = results.filter((r) => !r.ok);
const note = (kind, title, body) => console.log(`::${kind} title=${title}::${body.replace(/%/g, '%25').replace(/\r?\n/g, '%0A')}`);
note('notice', '首次启动日志', read(path.join(out, 'startup-first.log')).slice(0, 3000));
note('notice', `检查结果：${results.length - bad.length}/${results.length} 通过`, results.map((r) => `${r.ok ? '✓' : '✗'} ${r.name}  ${r.detail}`).join('\n').slice(0, 14000));
await b?.close().catch(() => {});
end('OneDriveForceSync.exe');
end('OneDrive.exe');
if (bad.length) { note('error', `${bad.length} 项未通过`, bad.map((r) => `${r.name}: ${r.detail}`).join('\n')); process.exit(1); }
