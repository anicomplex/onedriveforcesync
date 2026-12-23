/* OneDrive 强制同步工具 — UI layer. Talks to the native host over WebView2 messages. */
(() => {
  'use strict';

  // ------------------------------------------------------------------ utils
  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => Array.from(r.querySelectorAll(s));
  const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const attr = (o) => esc(JSON.stringify(o));
  const num = (n) => (n == null ? '—' : Number(n).toLocaleString('zh-CN'));
  function bytes(b) {
    if (b == null) return '—';
    const u = ['B', 'KB', 'MB', 'GB', 'TB'];
    let v = Number(b), i = 0;
    while (v >= 1024 && i < u.length - 1) { v /= 1024; i++; }
    return i === 0 ? `${v} B` : `${v.toFixed(v >= 100 ? 0 : 1)} ${u[i]}`;
  }
  const rate = (kb) => (kb >= 1024 ? `${(kb / 1024).toFixed(1)} MB/s` : `${kb.toFixed(kb >= 100 ? 0 : 1)} KB/s`);
  const time = (t) => { const d = new Date(t); return isNaN(d) ? '' : d.toLocaleTimeString('zh-CN', { hour12: false }); };
  const dateTime = (t) => { const d = new Date(t); return isNaN(d) ? '' : d.toLocaleString('zh-CN', { hour12: false }); };
  const fileName = (p) => String(p || '').split(/[\\/]/).pop();
  const dirName = (p) => { const s = String(p || ''); const i = Math.max(s.lastIndexOf('\\'), s.lastIndexOf('/')); return i > 0 ? s.slice(0, i) : s; };
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  function ago(t) {
    const s = (Date.now() - new Date(t)) / 1000;
    if (s < 60) return '刚刚';
    if (s < 3600) return `${Math.floor(s / 60)} 分钟前`;
    if (s < 86400) return `${Math.floor(s / 3600)} 小时前`;
    return `${Math.floor(s / 86400)} 天前`;
  }

  const boot = new URLSearchParams(window.__BOOT_QUERY__ || location.search);
  if (boot.get('theme') === 'light') document.documentElement.dataset.theme = 'light';
  if (boot.get('mini') === '1') document.body.classList.add('mini');
  if (boot.get('win11') === '1') document.body.classList.add('win11');
  const cssVar = (name) => getComputedStyle(document.documentElement).getPropertyValue(name).trim();
  const isMini = () => document.body.classList.contains('mini');
  const isLight = () => document.documentElement.dataset.theme === 'light';

  // ------------------------------------------------------------------ icons
  const P = {
    dashboard: 'M3 13h8V3H3v10zm0 8h8v-6H3v6zm10 0h8V11h-8v10zm0-18v6h8V3h-8z',
    health: 'M12 21.35l-1.45-1.32C5.4 15.36 2 12.28 2 8.5 2 5.42 4.42 3 7.5 3c1.74 0 3.41.81 4.5 2.09C13.09 3.81 14.76 3 16.5 3 19.58 3 22 5.42 22 8.5c0 3.78-3.4 6.86-8.55 11.54L12 21.35z',
    files: 'M14 2H6c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V8l-6-6zm2 16H8v-2h8v2zm0-4H8v-2h8v2zm-3-5V3.5L18.5 9H13z',
    conflicts: 'M16 1H4c-1.1 0-2 .9-2 2v14h2V3h12V1zm3 4H8c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h11c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm0 16H8V7h11v14z',
    space: 'M11 2v20c-5.07-.5-9-4.79-9-10s3.93-9.5 9-10zm2.03 0v8.99H22c-.47-4.74-4.24-8.52-8.97-8.99zm0 11.01V22c4.74-.47 8.5-4.25 8.97-8.99h-8.97z',
    monitor: 'M3.5 18.49l6-6.01 4 4L22 6.92l-1.41-1.41-7.09 7.97-4-4L2 16.99z',
    network: 'M1 9l2 2c4.97-4.97 13.03-4.97 18 0l2-2C16.93 2.93 7.08 2.93 1 9zm8 8l3 3 3-3a4.237 4.237 0 0 0-6 0zm-4-4l2 2a7.074 7.074 0 0 1 10 0l2-2C15.14 9.14 8.87 9.14 5 13z',
    toolbox: 'M22.7 19l-9.1-9.1c.9-2.3.4-5-1.5-6.9-2-2-5-2.4-7.4-1.3L9 6 6 9 1.6 4.7C.4 7.1.9 10.1 2.9 12.1c1.9 1.9 4.6 2.4 6.9 1.5l9.1 9.1c.4.4 1 .4 1.4 0l2.3-2.3c.5-.4.5-1.1.1-1.4z',
    logs: 'M3 13h2v-2H3v2zm0 4h2v-2H3v2zm0-8h2V7H3v2zm4 4h14v-2H7v2zm0 4h14v-2H7v2zM7 7v2h14V7H7z',
    settings: 'M19.14 12.94c.04-.3.06-.61.06-.94 0-.32-.02-.64-.07-.94l2.03-1.58a.49.49 0 0 0 .12-.61l-1.92-3.32a.488.488 0 0 0-.59-.22l-2.39.96c-.5-.38-1.03-.7-1.62-.94l-.36-2.54a.484.484 0 0 0-.48-.41h-3.84c-.24 0-.43.17-.47.41l-.36 2.54c-.59.24-1.13.57-1.62.94l-2.39-.96c-.22-.08-.47 0-.59.22L2.74 8.87c-.12.21-.08.47.12.61l2.03 1.58c-.05.3-.09.63-.09.94s.02.64.07.94l-2.03 1.58a.49.49 0 0 0-.12.61l1.92 3.32c.12.22.37.29.59.22l2.39-.96c.5.38 1.03.7 1.62.94l.36 2.54c.05.24.24.41.48.41h3.84c.24 0 .44-.17.47-.41l.36-2.54c.59-.24 1.13-.56 1.62-.94l2.39.96c.22.08.47 0 .59-.22l1.92-3.32c.12-.22.07-.47-.12-.61l-2.01-1.58zM12 15.6c-1.98 0-3.6-1.62-3.6-3.6s1.62-3.6 3.6-3.6 3.6 1.62 3.6 3.6-1.62 3.6-3.6 3.6z',
    bolt: 'M7 2v11h3v9l7-12h-4l4-8z',
    check: 'M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z',
    x: 'M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z',
    warn: 'M1 21h22L12 2 1 21zm12-3h-2v-2h2v2zm0-4h-2v-4h2v4z',
    info: 'M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z',
    error: 'M12 2C6.47 2 2 6.47 2 12s4.47 10 10 10 10-4.47 10-10S17.53 2 12 2zm5 13.59L15.59 17 12 13.41 8.41 17 7 15.59 10.59 12 7 8.41 8.41 7 12 10.59 15.59 7 17 8.41 13.41 12 17 15.59z',
    refresh: 'M17.65 6.35A7.958 7.958 0 0 0 12 4c-4.42 0-7.99 3.58-7.99 8s3.57 8 7.99 8c3.73 0 6.84-2.55 7.73-6h-2.08A5.99 5.99 0 0 1 12 18c-3.31 0-6-2.69-6-6s2.69-6 6-6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z',
    folder: 'M10 4H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2h-8l-2-2z',
    trash: 'M6 19c0 1.1.9 2 2 2h8c1.1 0 2-.9 2-2V7H6v12zM19 4h-3.5l-1-1h-5l-1 1H5v2h14V4z',
    link: 'M3.9 12c0-1.71 1.39-3.1 3.1-3.1h4V7H7c-2.76 0-5 2.24-5 5s2.24 5 5 5h4v-1.9H7c-1.71 0-3.1-1.39-3.1-3.1zM8 13h8v-2H8v2zm9-6h-4v1.9h4c1.71 0 3.1 1.39 3.1 3.1s-1.39 3.1-3.1 3.1h-4V17h4c2.76 0 5-2.24 5-5s-2.24-5-5-5z',
    cloud: 'M19.35 10.04A7.49 7.49 0 0 0 12 4C9.11 4 6.6 5.64 5.35 8.04A5.994 5.994 0 0 0 0 14c0 3.31 2.69 6 6 6h13c2.76 0 5-2.24 5-5 0-2.64-2.05-4.78-4.65-4.96z',
    cloudDown: 'M19.35 10.04A7.49 7.49 0 0 0 12 4C9.11 4 6.6 5.64 5.35 8.04A5.994 5.994 0 0 0 0 14c0 3.31 2.69 6 6 6h13c2.76 0 5-2.24 5-5 0-2.64-2.05-4.78-4.65-4.96zM17 13l-5 5-5-5h3V9h4v4h3z',
    cloudUp: 'M19.35 10.04A7.49 7.49 0 0 0 12 4C9.11 4 6.6 5.64 5.35 8.04A5.994 5.994 0 0 0 0 14c0 3.31 2.69 6 6 6h13c2.76 0 5-2.24 5-5 0-2.64-2.05-4.78-4.65-4.96zM14 13v4h-4v-4H7l5-5 5 5h-3z',
    shield: 'M12 1L3 5v6c0 5.55 3.84 10.74 9 12 5.16-1.26 9-6.45 9-12V5l-9-4z',
    play: 'M8 5v14l11-7z',
    pause: 'M6 19h4V5H6v14zm8-14v14h4V5h-4z',
    external: 'M19 19H5V5h7V3H5a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h14c1.1 0 2-.9 2-2v-7h-2v7zM14 3v2h3.59l-9.83 9.83 1.41 1.41L19 6.41V10h2V3h-7z',
    power: 'M13 3h-2v10h2V3zm4.83 2.17l-1.42 1.42A6.92 6.92 0 0 1 19 12c0 3.87-3.13 7-7 7A6.995 6.995 0 0 1 7.58 6.58L6.17 5.17A8.932 8.932 0 0 0 3 12a9 9 0 0 0 18 0c0-2.74-1.23-5.18-3.17-6.83z',
    key: 'M12.65 10A5.99 5.99 0 0 0 7 6c-3.31 0-6 2.69-6 6s2.69 6 6 6a5.99 5.99 0 0 0 5.65-4H17v4h4v-4h2v-4H12.65zM7 14c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2z',
    window: 'M20 6h-8l-2-2H4c-1.1 0-1.99.9-1.99 2L2 18c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V8c0-1.1-.9-2-2-2zm0 12H4V8h16v10z',
    report: 'M6 2h9l5 5v15H6V2zm8 1.5V8h4.5L14 3.5zM8 12h8v1.6H8V12zm0 3.4h8V17H8v-1.6zm0-6.8h4v1.6H8V8.6z',
    layers: 'M11.99 18.54l-7.37-5.73L3 14.07l9 7 9-7-1.63-1.27-7.38 5.74zM12 16l7.36-5.73L21 9l-9-7-9 7 1.63 1.27L12 16z',
    moon2: 'M12 3a9 9 0 1 0 9 9c0-.46-.04-.92-.1-1.36a5.389 5.389 0 0 1-4.4 2.26 5.403 5.403 0 0 1-3.14-9.8c-.44-.06-.9-.1-1.36-.1z',
    history: 'M13 3a9 9 0 0 0-9 9H1l3.89 3.89.07.14L9 12H6c0-3.87 3.13-7 7-7s7 3.13 7 7-3.13 7-7 7c-1.93 0-3.68-.79-4.94-2.06l-1.42 1.42A8.954 8.954 0 0 0 13 21a9 9 0 0 0 0-18zm-1 5v5l4.28 2.54.72-1.21-3.5-2.08V8H12z',
    edit: 'M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04a.996.996 0 0 0 0-1.41l-2.34-2.34a.996.996 0 0 0-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z',
    lock: 'M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z',
    expand: 'M4 4h7v2H7.41l4.3 4.29-1.42 1.42L6 7.41V11H4V4zm16 16h-7v-2h3.59l-4.3-4.29 1.42-1.42L18 16.59V13h2v7z',
    collapse: 'M11 11H4V9h3.59L3.29 4.71l1.42-1.42L9 7.59V4h2v7zm2 2h7v2h-3.59l4.3 4.29-1.42 1.42L15 16.41V20h-2v-7z',
    sun: 'M12 7a5 5 0 1 0 0 10 5 5 0 0 0 0-10zM2 13h2a1 1 0 0 0 0-2H2a1 1 0 0 0 0 2zm18 0h2a1 1 0 0 0 0-2h-2a1 1 0 0 0 0 2zM11 2v2a1 1 0 0 0 2 0V2a1 1 0 0 0-2 0zm0 18v2a1 1 0 0 0 2 0v-2a1 1 0 0 0-2 0zM5.99 4.58a1 1 0 0 0-1.41 1.41l1.06 1.06a1 1 0 0 0 1.41-1.41L5.99 4.58zm12.37 12.37a1 1 0 0 0-1.41 1.41l1.06 1.06a1 1 0 0 0 1.41-1.41l-1.06-1.06zm1.06-10.96a1 1 0 0 0-1.41-1.41l-1.06 1.06a1 1 0 0 0 1.41 1.41l1.06-1.06zM7.05 18.36a1 1 0 0 0-1.41-1.41l-1.06 1.06a1 1 0 0 0 1.41 1.41l1.06-1.06z',
    moon: 'M12 3a9 9 0 1 0 9 9c0-.46-.04-.92-.1-1.36a5.39 5.39 0 0 1-4.4 2.26 5.4 5.4 0 0 1-3.14-9.8c-.44-.06-.9-.1-1.36-.1z',
    minimize: 'M5 11h14v2H5z',
    pin: 'M16 9V4h1c.55 0 1-.45 1-1s-.45-1-1-1H7c-.55 0-1 .45-1 1s.45 1 1 1h1v5c0 1.66-1.34 3-3 3v2h5.97v7l1 1 1-1v-7H19v-2c-1.66 0-3-1.34-3-3z',
    sparkle: 'M19 9l1.25-2.75L23 5l-2.75-1.25L19 1l-1.25 2.75L15 5l2.75 1.25L19 9zm-7.5.5L9 4 6.5 9.5 1 12l5.5 2.5L9 20l2.5-5.5L17 12l-5.5-2.5zM19 15l-1.25 2.75L15 19l2.75 1.25L19 23l1.25-2.75L23 19l-2.75-1.25L19 15z',
    cpu: 'M15 9H9v6h6V9zm-2 4h-2v-2h2v2zm8-2V9h-2V7c0-1.1-.9-2-2-2h-2V3h-2v2h-2V3H9v2H7c-1.1 0-2 .9-2 2v2H3v2h2v2H3v2h2v2c0 1.1.9 2 2 2h2v2h2v-2h2v2h2v-2h2c1.1 0 2-.9 2-2v-2h2v-2h-2v-2h2zm-4 6H7V7h10v10z',
    speed: 'M20.38 8.57l-1.23 1.85a8 8 0 0 1-.22 7.58H5.07A8 8 0 0 1 15.58 6.85l1.85-1.23A10 10 0 0 0 3.35 19a2 2 0 0 0 1.72 1h13.85a2 2 0 0 0 1.74-1 10 10 0 0 0-.27-10.44zm-9.79 6.84a2 2 0 0 0 2.83 0l5.66-8.49-8.49 5.66a2 2 0 0 0 0 2.83z',
    file: 'M6 2c-1.1 0-1.99.9-1.99 2L4 20c0 1.1.89 2 1.99 2H18c1.1 0 2-.9 2-2V8l-6-6H6zm7 7V3.5L18.5 9H13z',
    search: 'M10 3a7 7 0 1 0 4.2 12.6l5.1 5.1 1.4-1.4-5.1-5.1A7 7 0 0 0 10 3zm0 2a5 5 0 1 1 0 10 5 5 0 0 1 0-10z',
    globe: 'M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20zm6.9 6h-2.9a15.6 15.6 0 0 0-1.4-3.6A8 8 0 0 1 18.9 8zM12 4c.8 1.2 1.5 2.5 1.9 4h-3.8c.4-1.4 1.1-2.8 1.9-4zM4.3 14a8.2 8.2 0 0 1 0-4h3.4a16.5 16.5 0 0 0 0 4H4.3zm.8 2h3a15.6 15.6 0 0 0 1.3 3.6A8 8 0 0 1 5.1 16zM8 8H5.1a8 8 0 0 1 4.3-3.6C8.8 5.6 8.4 6.7 8 8zm4 12c-.8-1.2-1.5-2.5-1.9-4h3.8c-.4 1.4-1.1 2.8-1.9 4zm2.3-6H9.7a14.7 14.7 0 0 1 0-4h4.6a14.7 14.7 0 0 1 0 4zm.3 5.6c.6-1.1 1-2.3 1.3-3.6h3a8 8 0 0 1-4.3 3.6zm1.7-5.6a16.5 16.5 0 0 0 0-4h3.4a8.2 8.2 0 0 1 0 4h-3.4z',
  };
  const ic = (name) => `<svg viewBox="0 0 24 24"><path d="${P[name] || P.info}"/></svg>`;
  const statusIcon = (s) => ({ ok: 'check', warn: 'warn', error: 'error', fail: 'error', info: 'info' }[s] || 'info');

  // ------------------------------------------------------------------ bridge
  const native = window.chrome && window.chrome.webview;
  const transport = native
    ? { post: (m) => native.postMessage(m), listen: (fn) => native.addEventListener('message', (e) => fn(e.data)) }
    : window.__MOCK__;
  if (!transport) { document.body.innerHTML = '<p style="padding:40px">此页面需要在 OneDrive 强制同步工具中打开。</p>'; return; }
  const pending = new Map();
  const listeners = {};
  let seq = 0;
  transport.listen((msg) => {
    if (!msg) return;
    if (msg.type === 'reply') {
      const p = pending.get(msg.id);
      if (!p) return;
      pending.delete(msg.id);
      msg.ok ? p.resolve(msg.data) : p.reject(new Error(msg.error || '操作失败'));
    } else if (msg.type === 'event') {
      (listeners[msg.event] || []).forEach((fn) => { try { fn(msg.data); } catch (e) { console.error(e); } });
    }
  });
  const api = (cmd, args = {}) => new Promise((resolve, reject) => {
    const id = String(++seq);
    pending.set(id, { resolve, reject });
    transport.post({ id, cmd, args });
  });
  const withTimeout = (p, ms, what) => Promise.race([p, new Promise((_, no) => setTimeout(() => no(new Error(`${what}超过 ${ms / 1000} 秒没有响应`)), ms))]);
  // Script errors go to the host's start-up log; without this a broken page just looks frozen.
  const reportError = (e) => { const m = (e && (e.stack || e.message)) || String(e); console.error(m); transport.post({ id: 'err', cmd: 'ui.error', args: { message: m.slice(0, 2000) } }); };
  window.addEventListener('error', (e) => reportError(e.error || e.message));
  window.addEventListener('unhandledrejection', (e) => reportError(e.reason));
  const on = (evt, fn) => { (listeners[evt] = listeners[evt] || []).push(fn); };

  // ------------------------------------------------------------------ state
  const S = {
    page: 'dashboard',
    info: null,
    status: null,
    settings: {},
    busy: null,
    health: { running: false, phases: {}, result: null, filter: 'issues' },
    scan: { running: false, progress: null, summary: null, details: null },
    files: { tab: 'name', selected: new Set(), edits: {} },
    monitor: { samples: [], events: [], paused: false },
    net: { running: false, result: null },
    logs: [],
    logFilter: 'all',
    pipeline: null,
    freeDays: null,
    pending: { running: false, progress: null, result: null, filter: 'stuck' },
    syncTest: { running: false, text: '', result: null },
    junk: { running: false, progress: null, result: null },
    box: { hours: 24, data: null, loading: false },
    err: { text: '', list: null },
    autostart: null,
    brake: null,
  };

  const PAGES = [
    { id: 'dashboard', label: '总览', icon: 'dashboard', title: '总览', sub: 'OneDrive 同步状态一目了然' },
    { id: 'health', label: '全面体检', icon: 'health', title: '全面体检', sub: '客户端、账户、网络、文件规则、占用、冲突，一次查清' },
    { id: 'files', label: '问题文件', icon: 'files', title: '问题文件', sub: '找出 OneDrive 无法上传的文件并一键修复' },
    { id: 'pending', label: '卡住的文件', icon: 'cloudUp', title: '卡住的文件', sub: '逐个查看还没上传的文件，以及它为什么没上传' },
    { id: 'conflicts', label: '冲突副本', icon: 'conflicts', title: '冲突副本', sub: '同一文件在多处修改后产生的“-电脑名”副本' },
    { id: 'space', label: '空间管理', icon: 'space', title: '空间管理', sub: '按需文件：释放本机空间或始终保留在设备上' },
    { id: 'junk', label: '拖慢同步', icon: 'layers', title: '拖慢同步的文件夹', sub: '找出不该放在 OneDrive 里的依赖包、代码仓库、缓存和虚拟机，并移出去' },
    { id: 'monitor', label: '实时监控', icon: 'monitor', title: '实时监控', sub: 'OneDrive 进程活动与同步文件夹变化，实时刷新' },
    { id: 'blackbox', label: '同步黑匣子', icon: 'history', title: '同步黑匣子', sub: '同步什么时候断过、断了多久、因为什么' },
    { id: 'network', label: '网络诊断', icon: 'network', title: '网络诊断', sub: '逐项测试登录、同步、更新服务的连通性' },
    { id: 'toolbox', label: '修复工具箱', icon: 'toolbox', title: '修复工具箱', sub: '从温和到彻底，按需选择修复手段' },
    { sep: true },
    { id: 'logs', label: '活动日志', icon: 'logs', title: '活动日志', sub: '本工具执行过的所有操作与结果' },
    { id: 'settings', label: '设置', icon: 'settings', title: '设置', sub: '守护模式、通知、外观与隐私' },
  ];

  // ------------------------------------------------------------------ toasts & modals
  function toast(kind, title, text) {
    if (isMini() && kind !== 'error') return;
    const el = document.createElement('div');
    el.className = 'toast';
    el.innerHTML = `<div class="status-icon ${kind}">${ic(statusIcon(kind))}</div><div><b>${esc(title)}</b>${text ? `<span>${esc(text)}</span>` : ''}</div>`;
    $('#toasts').appendChild(el);
    setTimeout(() => { el.classList.add('out'); setTimeout(() => el.remove(), 320); }, kind === 'error' ? 7000 : 4200);
  }

  function modal(html, { wide = false, onClose } = {}) {
    const root = document.createElement('div');
    root.className = 'backdrop';
    root.innerHTML = `<div class="modal ${wide ? 'wide' : ''}" role="dialog" aria-modal="true">${html}</div>`;
    $('#modalRoot').appendChild(root);
    const close = () => { root.remove(); onClose && onClose(); };
    root.addEventListener('mousedown', (e) => { if (e.target === root && !root.dataset.locked) close(); });
    root.close = close;
    return root;
  }

  function confirmDialog({ title, body, ok = '确定', danger = false, icon = danger ? 'warn' : 'info' }) {
    return new Promise((resolve) => {
      let done = false;
      const m = modal(`<h3><span class="status-icon ${danger ? 'error' : 'info'}">${ic(icon)}</span>${esc(title)}</h3>
        <div class="body">${body}</div>
        <div class="actions"><button class="btn" data-x="no">取消</button><button class="btn ${danger ? 'danger' : 'primary'}" data-x="yes">${esc(ok)}</button></div>`,
      { onClose: () => { if (!done) resolve(false); } });
      m.querySelector('[data-x="no"]').onclick = () => { done = true; resolve(false); m.close(); };
      m.querySelector('[data-x="yes"]').onclick = () => { done = true; resolve(true); m.close(); };
      setTimeout(() => m.querySelector('[data-x="yes"]').focus(), 30);
    });
  }

  // Pipeline modal: renders step lists streamed from the host ("pipeline" events).
  let pipeModal = null;
  function openPipeline(title, subtitle) {
    pipeModal && pipeModal.close();
    S.pipeline = { title, subtitle, steps: [], done: false, error: null, result: null };
    showPipeModal();
    renderPipeline();
  }
  function showPipeModal() {
    if (pipeModal || !S.pipeline || isMini()) return;
    pipeModal = modal(`<div id="pipeBody"></div>`, { wide: true, onClose: () => { pipeModal = null; if (S.pipeline && S.pipeline.done) S.pipeline = null; } });
    pipeModal.dataset.locked = '1';
  }
  function renderPipeline() {
    if (isMini()) { renderMini(); return; }
    if (!pipeModal || !S.pipeline) return;
    const p = S.pipeline;
    const total = p.steps.length || 1;
    const finished = p.steps.filter((s) => ['ok', 'warn', 'fail', 'skip'].includes(s.state)).length;
    const running = !p.done;
    const head = p.done
      ? (p.error ? `<span class="status-icon error">${ic('error')}</span>` : `<span class="status-icon ok">${ic('check')}</span>`)
      : '<span class="spinner" style="width:22px;height:22px"></span>';
    $('#pipeBody', pipeModal).innerHTML = `
      <h3>${head}${esc(p.title)}</h3>
      <div class="body">${esc(p.done ? (p.error || p.result || '已完成') : p.subtitle || '')}</div>
      <div class="progress-line"><i style="width:${(finished / total) * 100}%"></i></div>
      <div class="steps">${p.steps.map((s) => `
        <div class="step ${s.state}">
          <div class="si">${s.state === 'running' ? '<span class="spinner"></span>' : s.state === 'pending' || s.state === 'skip' ? '' : ic(statusIcon(s.state))}</div>
          <div><div class="sl">${esc(s.label)}</div>${s.detail ? `<div class="sd">${esc(s.detail)}</div>` : ''}</div>
        </div>`).join('')}</div>
      <div class="actions">${running ? '<span class="muted" style="margin-right:auto;align-self:center;font-size:12.5px">请勿关闭本工具，操作完成后即可继续</span>' : ''}
        <button class="btn ${p.done ? 'primary' : ''}" ${running ? 'disabled' : ''} data-x="close">${p.done ? '完成' : '进行中…'}</button></div>`;
    const btn = $('[data-x="close"]', pipeModal);
    if (btn) btn.onclick = () => pipeModal && pipeModal.close();
  }
  on('pipeline', (d) => { if (S.pipeline) { S.pipeline.steps = d.steps; renderPipeline(); } });

  async function runPipeline(title, subtitle, cmd, args) {
    openPipeline(title, subtitle);
    try {
      const r = await api(cmd, args);
      S.pipeline.result = typeof r === 'string' ? r : (r && r.warnings ? `完成，但有 ${r.warnings} 项需要留意（见下方黄色提示）` : '全部步骤已完成');
      if (!isMini()) toast(r && r.warnings ? 'warn' : 'ok', title + '完成', typeof r === 'string' ? r : '');
    } catch (e) {
      S.pipeline.error = e.message;
      if (!isMini()) toast('error', title + '失败', e.message);
    }
    S.pipeline.done = true;
    renderPipeline();
    refreshStatus();
  }

  // ------------------------------------------------------------------ actions
  const busyNow = () => S.busy && S.busy.busy;

  async function call(cmd, args, okTitle) {
    try {
      const r = await api(cmd, args);
      if (okTitle) toast('ok', okTitle, typeof r === 'string' ? r : '');
      return r;
    } catch (e) {
      toast('error', '操作失败', e.message);
      throw e;
    }
  }

  const actions = {
    nav: (el) => go(el.dataset.page, el.dataset.filter),
    forcesync: () => runPipeline('一键强制同步', '依次排查暂停条件、网络与客户端，然后让 OneDrive 重新扫描全部更改', 'forcesync.run'),
    restart: () => runPipeline('重启 OneDrive', '先请求正常退出，再重新启动', 'client.restart', { force: false }),
    forceRestart: async () => {
      if (await confirmDialog({ title: '强制重启 OneDrive？', body: '正常退出超时后会直接结束 OneDrive 进程。正在上传的文件会在重启后继续，不会丢失本地文件。', ok: '强制重启', danger: true }))
        runPipeline('强制重启 OneDrive', '正常退出失败时直接结束进程', 'client.restart', { force: true });
    },
    start: () => call('client.start', {}, 'OneDrive 已启动').then(refreshStatus).catch(() => {}),
    reset: async () => {
      const ok = await confirmDialog({
        title: '重置 OneDrive？', danger: true, ok: '我已了解，开始重置',
        body: `<p>这是微软官方的 <b>OneDrive.exe /reset</b>，用于解决其他方法无效的同步问题：</p>
          <ul><li>会断开所有同步连接，清除 OneDrive 设置与缓存，之后进行完整的同步检查</li>
          <li><b>不会删除</b>本机或云端的文件</li><li>可能需要重新登录，并重新选择原来的同步位置和“选择文件夹”设置</li>
          <li>文件较多时，重新检查可能需要较长时间</li></ul>`,
      });
      if (ok) runPipeline('重置 OneDrive', '执行官方重置并确保 OneDrive 重新启动', 'client.reset');
    },
    clearCreds: async () => {
      const ok = await confirmDialog({
        title: '清除 OneDrive 缓存凭据？', danger: true, ok: '清除并重启',
        body: '<p>适用于反复要求登录、登录报错（如 0x8004de40 / 0x8004de44）的情况。将关闭 OneDrive、删除凭据管理器中的 “OneDrive Cached Credential” 条目，再重新启动。</p><p>之后需要重新登录 OneDrive，文件不受影响。</p>',
      });
      if (ok) call('repair.clearCredentials', {}, '凭据已清除').catch(() => {});
    },
    autostart: () => call('repair.autostart', {}, '开机自启已恢复').then(refreshStatus).catch(() => {}),
    flushDns: () => call('repair.flushDns', {}, 'DNS 缓存已刷新').catch(() => {}),
    restartExplorer: async () => {
      if (await confirmDialog({ title: '重启资源管理器？', body: '任务栏和打开的文件夹窗口会短暂消失并自动恢复，用于重新加载 OneDrive 的同步状态图标和右键菜单。', ok: '重启' }))
        call('repair.restartExplorer', {}, '资源管理器已重启').catch(() => {});
    },
    collectLogs: () => call('repair.collectLogs', {}, '已开始收集日志').catch(() => {}),
    openLogs: () => api('repair.openLogs').catch((e) => toast('error', '无法打开', e.message)),
    openData: () => api('app.openData').catch(() => {}),
    licenses: async () => {
      try {
        const t = await api('app.licenses');
        const m = modal(`<h3>许可协议</h3><div class="body"><p>© 2026 Dragon Jiang。可以下载、自行编译、修改和转发，仅限非商业用途，转发时必须保留署名和协议。以下面的英文原文为准。</p>
          <pre class="legal">${esc(t.license)}</pre><p>软件中包含的第三方组件按各自的协议授权：</p><pre class="legal">${esc(t.thirdParty)}</pre></div>
          <div class="actions"><button class="btn primary" data-x="ok">关闭</button></div>`, { wide: true });
        m.querySelector('[data-x="ok"]').onclick = () => m.close();
      } catch (e) { toast('error', '无法显示许可协议', e.message); }
    },
    report: async (el) => {
      if (el) el.disabled = true;
      try { const p = await api('report.export'); toast('ok', '诊断报告已导出', p); } catch (e) { toast('error', '导出失败', e.message); }
      if (el) el.disabled = false;
    },
    openUrl: (el) => api('openUrl', { url: el.dataset.url }).catch((e) => toast('error', '无法打开', e.message)),
    reveal: (el) => api('files.reveal', { path: el.dataset.path }).catch((e) => toast('error', '无法打开位置', e.message)),
    openFolder: (el) => api('openFolder', { path: el.dataset.path }).catch((e) => toast('error', '无法打开', e.message)),
    healthRun: () => runHealth(),
    scanStart: () => runScan(),
    scanCancel: () => api('scan.cancel'),
    fix: (el) => runFix(JSON.parse(el.dataset.fix)),
    tab: (el) => { S.files.tab = el.dataset.tab; S.files.selected.clear(); render(); },
    healthFilter: (el) => { S.health.filter = el.dataset.f; render(); },
    selectAll: (el) => {
      const rows = currentFileRows();
      if (el.checked) rows.forEach((r) => S.files.selected.add(r.path)); else S.files.selected.clear();
      render();
    },
    renameSelected: () => renameSelected(),
    removeLinks: () => removeLinks(),
    lockRefresh: async (el) => { el.disabled = true; try { S.scan.details.locks = await api('locks.check'); toast('ok', '占用检测完成', `${S.scan.details.locks.length} 个文件被占用`); } catch (e) { toast('error', '检测失败', e.message); } render(); },
    conflict: (el) => resolveConflicts([+el.dataset.i], el.dataset.keep),
    conflictsNewer: () => resolveAllNewer(),
    freeDays: (el) => { S.freeDays = +el.dataset.days; render(); },
    freeOlder: () => freeOlder(),
    pin: (el) => setPin(el.dataset.path, el.dataset.keep === '1'),
    pickFolder: (el) => pickFolder(el.dataset.keep === '1'),
    netProbe: () => runNet(),
    pendingScan: () => runPending(),
    pendingCancel: () => api('pending.cancel'),
    pendingFilter: (el) => { S.pending.filter = el.dataset.f; render(); },
    pendingFix: (el) => { go('files', el.dataset.filter); if (!S.scan.details) runScan(); },
    syncTest: () => runSyncTest(),
    junkScan: () => runJunk(),
    junkCancel: () => api('junk.cancel'),
    junkMove: (el) => moveJunk([+el.dataset.i]),
    junkMoveAll: () => moveJunk(S.junk.result.groups.map((g, i) => i).filter((i) => S.junk.result.groups[i].canMove && !S.junk.result.groups[i].cloudOnly)),
    junkRecycle: (el) => recycleJunk(+el.dataset.i),
    boxRange: (el) => { S.box.hours = +el.dataset.h; loadBox(); },
    boxRefresh: () => loadBox(),
    errLookup: () => lookupErrors($('#errIn').value),
    errFix: (el) => errorFix(el.dataset.fix),
    brakeOpen: () => showBrake(),
    brakeResume: () => resumeBrake(true),
    recycleBin: () => api('brake.recycleBin').catch((e) => toast('error', '无法打开', e.message)),
    brakeMode: (el) => saveSetting('brakeMode', el.dataset.v),
    monitorPause: () => { S.monitor.paused = !S.monitor.paused; render(); },
    monitorClear: () => { S.monitor.events = []; render(); },
    logFilter: (el) => { S.logFilter = el.dataset.f; render(); },
    palette: () => openPalette(),
    theme: (el) => saveSetting('theme', el.dataset.v),
    mini: () => setMini(!isMini()),
    miniTop: () => api('window.top', { on: !S.settings.miniTop }).then((s) => { S.settings = s; renderMini(); }).catch((e) => toast('error', '设置失败', e.message)),
    miniOpen: (el) => { setMini(false); if (el.dataset.page) go(el.dataset.page); },
    winMin: () => api('window.minimize').catch(() => {}),
    winClose: () => api('window.close').catch(() => {}),
    pipeDismiss: () => { S.pipeline = null; renderMini(); },
  };

  function saveSetting(key, value) {
    return api('settings.set', { key, value }).then((s) => { S.settings = s; applySettings(); if (S.page === 'settings') render(); toast('ok', '设置已保存'); })
      .catch((err) => toast('error', '保存失败', err.message));
  }

  document.addEventListener('click', (e) => {
    const el = e.target.closest('[data-act]');
    if (!el || el.disabled) return;
    const fn = actions[el.dataset.act];
    if (fn) { e.preventDefault(); fn(el, e); }
  });
  document.addEventListener('change', (e) => {
    const el = e.target;
    if (el.matches('[data-autostart]')) {
      const on = el.checked;
      api('autostart.set', { on }).then((v) => { S.autostart = v; toast('ok', v ? '登录 Windows 后会在后台启动' : '不再自动启动'); })
        .catch((err) => { S.autostart = !on; toast('error', '设置失败', err.message); }).finally(() => render());
      return;
    }
    if (el.matches('[data-setting]')) {
      const key = el.dataset.setting;
      saveSetting(key, el.type === 'checkbox' ? el.checked : Number(el.value));
    } else if (el.matches('[data-pick]')) {
      el.checked ? S.files.selected.add(el.dataset.pick) : S.files.selected.delete(el.dataset.pick);
      updateSelectionBar();
    }
  });
  document.addEventListener('keydown', (e) => { if (e.key === 'Enter' && e.target.id === 'errIn') lookupErrors(e.target.value); });
  // Pasting an error message anywhere in the window explains it.
  document.addEventListener('paste', (e) => {
    const field = e.target.closest && e.target.closest('input, textarea');
    if (isMini() || $('.backdrop') || (field && field.id !== 'errIn')) return;
    const text = (e.clipboardData && e.clipboardData.getData('text')) || '';
    if (field || /0x[0-9a-f]{8}|\b8[0-9a-f]{7}\b/i.test(text)) { e.preventDefault(); lookupErrors(text); }
  });
  document.addEventListener('input', (e) => {
    const el = e.target;
    if (el.matches('[data-edit]')) S.files.edits[el.dataset.edit] = el.value;
  });

  async function runFix(fix) {
    const a = fix.args || {};
    switch (fix.action) {
      case 'nav': return go(a.page, a.filter);
      case 'openUrl': return api('openUrl', { url: a.url }).catch((e) => toast('error', '无法打开', e.message));
      case 'client.start': return actions.start();
      case 'client.open': return call('client.open', {}, '已打开 OneDrive').catch(() => {});
      case 'client.restart': return a.force ? actions.forceRestart() : actions.restart();
      case 'client.reset': return actions.reset();
      case 'repair.autostart': return actions.autostart();
      case 'repair.flushDns': return actions.flushDns();
      case 'repair.restartExplorer': return actions.restartExplorer();
      default: return call(fix.action, a, '已完成').catch(() => {});
    }
  }

  // ------------------------------------------------------------------ status
  async function refreshStatus() {
    try { S.status = await withTimeout(api('status.get'), 20000, '读取 OneDrive 状态'); } catch { /* keep last */ }
    S.statusLoaded = true;
    if (isMini()) { renderMini(); return; }
    renderChrome();
    if (S.page === 'dashboard') render();
  }
  on('status', (s) => {
    const flipped = !S.status || S.status.running !== s.running;
    S.status = s;
    S.statusLoaded = true;
    if (isMini()) { renderMini(); return; }
    renderChrome();
    if (S.page === 'dashboard') flipped ? render() : updateDashboardLive();
  });
  on('busy', (b) => { S.busy = b; if (isMini()) renderMini(); else if (S.page === 'toolbox' || S.page === 'dashboard') render(); else renderChrome(); });
  on('log', (entry) => { S.logs.push(entry); if (S.logs.length > 500) S.logs.shift(); if (S.page === 'logs') render(); });
  on('toast', (t) => toast('info', t.title, t.text));
  on('progress', (p) => {
    if (typeof p === 'string') toast('info', p);
    else if (p && p.total) {
      const chip = $('#busyChip');
      chip.classList.remove('hidden');
      chip.lastElementChild.textContent = `${p.label} ${p.done}/${p.total}`;
      if (p.done === p.total) setTimeout(renderChrome, 800);
    }
  });
  on('mini', (v) => { S.settings.mini = v; applyMode(v); });
  on('tray', (a) => { if (a === 'forcesync') actions.forcesync(); else if (a === 'restart') actions.restart(); });

  // ------------------------------------------------------------------ health / scan / network
  async function runHealth() {
    if (S.health.running) return;
    S.health.running = true;
    S.health.phases = {};
    S.scan.progress = null;
    go('health');
    try {
      S.health.result = await api('health.run', { scan: true });
      if (S.health.result.scan) { S.scan.summary = S.health.result.scan; await loadScanDetails(); }
      if (S.health.result.network) S.net.result = S.health.result.network;
      const r = S.health.result;
      const issues = r.checks.filter((c) => c.status === 'error' || c.status === 'warn').length;
      toast(issues ? 'warn' : 'ok', `体检完成 · ${r.score} 分`, issues ? `${issues} 项需要处理` : '没有发现问题');
    } catch (e) { toast('error', '体检失败', e.message); }
    S.health.running = false;
    render();
    renderChrome();
  }
  on('health.phase', (p) => { S.health.phases[p.key] = p; if (S.page === 'health') render(); });

  async function runScan() {
    if (S.scan.running) return;
    S.scan.running = true;
    S.scan.progress = { entries: 0, files: 0, folders: 0, bytes: 0, current: '', issues: 0 };
    S.files.selected.clear();
    render();
    try {
      S.scan.summary = await api('scan.start');
      await loadScanDetails();
      toast(S.scan.summary.cancelled ? 'warn' : 'ok', S.scan.summary.cancelled ? '扫描已取消' : '扫描完成', `${num(S.scan.summary.files)} 个文件 · 用时 ${(S.scan.summary.elapsedMs / 1000).toFixed(1)} 秒`);
      if (!S.scan.summary.cancelled) api('locks.check').then((l) => { if (S.scan.details) { S.scan.details.locks = l; render(); renderChrome(); } }).catch(() => {});
    } catch (e) { toast('error', '扫描失败', e.message); }
    S.scan.running = false;
    render();
    renderChrome();
  }
  async function loadScanDetails() {
    S.scan.details = await api('scan.details');
    S.files.edits = {};
    S.freeDays = null;
  }
  on('scan.progress', (p) => {
    S.scan.progress = p;
    const box = $('#scanLive');
    if (!box) return;
    box.querySelector('[data-k=files]').textContent = num(p.files);
    box.querySelector('[data-k=folders]').textContent = num(p.folders);
    box.querySelector('[data-k=bytes]').textContent = bytes(p.bytes);
    box.querySelector('[data-k=issues]').textContent = num(p.issues);
    const cur = $('#scanPath');
    if (cur) cur.textContent = p.current || '';
  });

  // ------------------------------------------------------------------ files that are not uploaded
  async function runPending() {
    if (S.pending.running) return;
    S.pending.running = true;
    S.pending.progress = null;
    render();
    try {
      const r = await api('pending.scan');
      S.pending.result = r;
      S.pending.filter = r.stuckCount || !r.total ? 'stuck' : 'all';
      const readable = r.files && r.unreadable.length === 0;
      if (r.cancelled) toast('warn', '检查已停止', '结果只包含已检查的部分');
      else if (r.stuckCount) toast('warn', `${num(r.stuckCount)} 个文件卡住了`, '每个文件旁边写明了原因');
      else if (r.total) toast('info', `${num(r.total)} 个文件正在等待上传`, '没有发现卡住的文件');
      else if (readable) toast('ok', '全部文件都已同步', `共 ${num(r.files)} 个文件`);
    } catch (e) { toast('error', '检查失败', e.message); }
    S.pending.running = false;
    render();
  }
  on('pending.progress', (p) => {
    S.pending.progress = p;
    if ($('#pendN')) { $('#pendN').textContent = num(p.files); $('#pendPath').textContent = p.current || ''; }
  });

  // ------------------------------------------------------------------ error codes / black box / junk
  async function lookupErrors(text) {
    S.err.text = String(text || '').trim().slice(0, 2000);
    if (!S.err.text) return;
    go('toolbox');
    try { S.err.list = await api('error.explain', { text: S.err.text }); } catch (e) { toast('error', '无法查询', e.message); return; }
    render();
    const box = $('#errCard');
    if (box) box.scrollIntoView({ block: 'nearest' });
  }

  function errorFix(fix) {
    if (fix.startsWith('url:')) return api('openUrl', { url: fix.slice(4) }).catch((e) => toast('error', '无法打开', e.message));
    if (fix.startsWith('copy:')) return copyText(fix.slice(5));
    const run = {
      netProbe: () => { go('network'); runNet(); }, clientStart: actions.start, clientRestart: actions.restart, clientReset: actions.reset,
      clientOpen: () => call('client.open', {}, '已打开 OneDrive').catch(() => {}), clearCredentials: actions.clearCreds,
      scanFiles: () => { go('files'); if (!S.scan.details) runScan(); }, pendingScan: () => { go('pending'); runPending(); }, openSpace: () => go('space'),
    }[fix];
    return run && run();
  }

  function copyText(t) {
    const area = document.createElement('textarea');
    area.value = t;
    document.body.appendChild(area);
    area.select();
    const ok = document.execCommand('copy');
    area.remove();
    toast(ok ? 'ok' : 'error', ok ? '已复制' : '无法复制', t);
  }

  async function loadBox() {
    S.box.loading = true;
    if (S.page === 'blackbox') render();
    try {
      const [d, on] = await Promise.all([api('blackbox.get', { hours: S.box.hours }), api('autostart.get')]);
      S.box.data = d;
      S.autostart = on;
    } catch (e) { toast('error', '无法读取记录', e.message); }
    S.box.loading = false;
    if (S.page === 'blackbox') render();
  }

  async function runJunk() {
    if (S.junk.running) return;
    S.junk.running = true;
    S.junk.progress = null;
    render();
    try {
      const r = await api('junk.scan');
      S.junk.result = r;
      if (r.cancelled) toast('warn', '检查已停止', '结果只包含已检查的部分');
      else toast(r.groups.length ? 'warn' : 'ok', r.groups.length ? `找到 ${r.groups.length} 处` : '没有发现拖慢同步的内容', r.groups.length ? `${num(r.junkFiles)} 个文件，${bytes(r.junkBytes)}` : `共检查 ${num(r.totalFiles)} 个文件`);
    } catch (e) { toast('error', '检查失败', e.message); }
    S.junk.running = false;
    render();
  }
  on('junk.progress', (p) => {
    S.junk.progress = p;
    if ($('#junkN')) { $('#junkN').textContent = num(p.files); $('#junkPath').textContent = p.current || ''; }
  });

  async function moveJunk(indexes) {
    const list = indexes.map((i) => S.junk.result.groups[i]).filter(Boolean);
    if (!list.length) return;
    let target = await api('junk.target').catch(() => '');
    const files = list.reduce((a, g) => a + g.moveFiles, 0), size = list.reduce((a, g) => a + g.moveBytes, 0);
    const go2 = await new Promise((resolve) => {
      const m = modal(`<h3><span class="status-icon info">${ic('external')}</span>移出 OneDrive？</h3>
        <div class="body"><p>将移动 ${list.length === 1 ? `<b>${esc(list[0].name)}</b>` : `<b>${list.length}</b> 项`}，共 ${num(files)} 个文件，${bytes(size)}${list.some((g) => g.isProject) ? '（项目会整个移走，包括你自己的文件）' : ''}。</p>
          <div class="row" style="margin:12px 0"><div class="input ellipsis" id="jt" style="display:flex;align-items:center" title="${esc(target)}">${esc(target)}</div><button class="btn sm" id="jp">更改…</button></div>
          <p>移出后，这些文件<b>不再有云端备份</b>，其他电脑上的副本也会随同步删除。OneDrive 网页版的回收站会保留一段时间。</p></div>
        <div class="actions"><button class="btn" data-x="no">取消</button><button class="btn primary" data-x="yes">移出</button></div>`, { onClose: () => resolve(false) });
      $('#jp', m).onclick = async () => { const f = await api('dialog.pickFolder', { title: '移动到哪个文件夹（不能在 OneDrive 里）', start: target }).catch(() => null); if (f) { target = f; $('#jt', m).textContent = f; $('#jt', m).title = f; } };
      m.querySelector('[data-x="no"]').onclick = () => { resolve(false); m.close(); };
      m.querySelector('[data-x="yes"]').onclick = () => { resolve(true); m.close(); };
    });
    if (!go2) return;
    try {
      const res = await api('junk.move', { paths: list.map((g) => g.path), target });
      const ok = res.filter((r) => r.ok);
      S.junk.result.groups = S.junk.result.groups.filter((g) => !ok.some((r) => r.path === g.path));
      if (ok.length) toast('ok', `已移出 ${ok.length} 项`, ok.length === 1 ? ok[0].newPath : target);
      res.filter((r) => !r.ok).forEach((r) => toast('error', '没有移出 ' + fileName(r.path), r.message));
    } catch (e) { toast('error', '移出失败', e.message); }
    render();
  }

  async function recycleJunk(i) {
    const g = S.junk.result.groups[i];
    const parts = g.parts.filter((p) => p.rebuild);
    const kinds = [...new Map(parts.map((p) => [p.name, p])).values()];
    const n = parts.reduce((a, p) => a + p.files, 0);
    if (!await confirmDialog({ title: `删除 ${g.name} 里可重新生成的内容？`, danger: true, ok: '移到回收站', icon: 'trash',
      body: `<p>共 ${num(n)} 个文件，${bytes(parts.reduce((a, p) => a + p.bytes, 0))}。你自己写的文件不会动。</p><ul>${kinds.slice(0, 6).map((p) => `<li><b>${esc(p.name)}</b>：${esc(p.rebuild)}</li>`).join('')}</ul><p>只是暂时清掉：下次使用时还会重新生成。想一劳永逸，请把整个项目移出 OneDrive。</p>` })) return;
    try {
      const res = await api('junk.recycle', { paths: parts.map((p) => p.path) });
      const ok = res.filter((r) => r.ok).map((r) => r.path);
      g.parts = g.parts.filter((p) => !ok.includes(p.path));
      g.files = g.parts.reduce((a, p) => a + p.files, 0);
      g.bytes = g.parts.reduce((a, p) => a + p.bytes, 0);
      if (!g.parts.length) S.junk.result.groups.splice(i, 1);
      if (ok.length) toast('ok', '已移到回收站', `${ok.length} 个文件夹`);
      res.filter((r) => !r.ok).slice(0, 3).forEach((r) => toast('error', '没有删除 ' + fileName(r.path), r.message));
    } catch (e) { toast('error', '删除失败', e.message); }
    render();
  }

  async function runSyncTest() {
    if (S.syncTest.running) return;
    S.syncTest = { running: true, text: '正在写入测试文件…', result: null };
    go('pending');
    try { S.syncTest.result = await api('synctest.run'); } catch (e) { toast('error', '同步测试没有完成', e.message); }
    S.syncTest.running = false;
    if (S.page === 'pending') render();
  }
  on('synctest.progress', (t) => { S.syncTest.text = t; const el = $('#stText'); if (el) el.textContent = t; });

  // ------------------------------------------------------------------ delete guard
  const brakeText = (v) => v.kind === 'encrypt' ? `${v.seconds} 秒内有 ${num(v.files)} 个文件被改成陌生的扩展名${v.extension ? `（.${v.extension}）` : ''}`
    : v.kind === 'note' ? `${num(v.files)} 个文件夹里同时出现了疑似勒索信` : `${v.seconds} 秒内有 ${num(v.files)} 个文件被删除`;
  let brakeModal = null;

  on('brake', (b) => {
    const before = S.brake;
    S.brake = b;
    if (isMini()) { renderMini(); return; }
    renderChrome();
    renderBrakeBar();
    if (b.active && !(before && before.active)) showBrake();
    else if (brakeModal) b.active ? fillBrake() : brakeModal.close();
    if (S.page === 'settings' || S.page === 'dashboard') render();
  });

  function renderBrakeBar() {
    const b = S.brake, el = $('#brakeBar');
    if (!b || !b.active) { el.innerHTML = ''; return; }
    el.innerHTML = `<div class="brake-bar" role="alert"><span class="status-icon error">${ic('shield')}</span>
      <div class="grow"><b>${b.stopped ? '误删刹车已生效，OneDrive 已暂停' : '发现大量异常改动'}</b><span>${esc(brakeText(b.verdict))}</span></div>
      <button class="btn sm primary" data-act="brakeOpen">查看并处理</button></div>`;
  }

  function fillBrake() {
    const b = S.brake, v = b.verdict;
    const ransom = v.kind !== 'delete';
    brakeModal.firstElementChild.innerHTML = `<h3><span class="status-icon error">${ic('shield')}</span>${b.stopped ? '已暂停 OneDrive 同步' : '发现大量异常改动'}</h3>
      <div class="body"><p class="brake-what">${esc(brakeText(v))}</p>
        <div class="brake-list">${v.samples.map((p) => `<div class="path">${esc(p)}</div>`).join('')}</div>
        ${ransom ? '<p><b>这很像勒索软件在加密文件。</b>如果不是你自己做的：先断开网络，不要恢复同步，用安全软件全盘扫描，再到 OneDrive 网页版用“还原你的 OneDrive”回到之前的时间点。</p>'
          : `<p>${b.stopped ? '为了不让这些删除同步到云端和其他设备，已经先停下 OneDrive。' : '当前设置为“只提醒”，OneDrive 仍在同步。'}如果不是你删的，先从回收站还原，再恢复同步。</p>
             <p class="dim">在其他设备上删除、或在 OneDrive 设置里取消选择文件夹，也会出现同样的提示。停下之前已经传到云端的删除，可以在网页版回收站找回。</p>`}</div>
      <div class="actions">${ransom ? '' : `<button class="btn" data-act="recycleBin">${ic('trash')}打开回收站</button>`}
        <button class="btn" data-x="yes">是我做的，${b.stopped ? '恢复同步' : '不再提醒'}</button>
        <button class="btn primary" data-x="no">${b.stopped ? '先保持暂停' : '知道了'}</button></div>`;
    brakeModal.querySelector('[data-x="yes"]').onclick = () => { brakeModal.close(); resumeBrake(true); };
    brakeModal.querySelector('[data-x="no"]').onclick = () => { const stopped = b.stopped; brakeModal.close(); if (!stopped) resumeBrake(false); };
  }
  function showBrake() {
    if (!S.brake || !S.brake.active || isMini()) return;
    if (!brakeModal) brakeModal = modal('', { wide: true, onClose: () => { brakeModal = null; } });
    fillBrake();
    const b = brakeModal.querySelector('[data-x="no"]');
    setTimeout(() => b.focus(), 30);
  }
  async function resumeBrake(confirmed) {
    try { toast('ok', await api('brake.resume', { confirmed }), confirmed ? '接下来 10 分钟内的大量删除不再提醒，方便你继续整理' : ''); } catch (e) { toast('error', '未能恢复同步', e.message); }
    refreshStatus();
  }

  async function runNet() {
    if (S.net.running) return;
    S.net.running = true;
    render();
    try { S.net.result = await api('net.probe'); } catch (e) { toast('error', '网络诊断失败', e.message); }
    S.net.running = false;
    render();
  }

  // ------------------------------------------------------------------ file fixes
  const KIND = {
    name: { label: '文件名不合规', icon: 'edit' },
    cloudPath: { label: '路径过长', icon: 'file' },
    link: { label: '链接 / 联接', icon: 'link' },
    size: { label: '超大文件', icon: 'cloudUp' },
    locked: { label: '被占用', icon: 'lock' },
    localPath: { label: '本地长路径', icon: 'folder' },
  };
  function issuesOf(kind) {
    const d = S.scan.details;
    if (!d) return [];
    if (kind === 'locked') return (d.locks || []).map((l) => ({ path: l.path, name: fileName(l.path), detail: '被占用：' + l.apps.join('、'), apps: l.apps }));
    return (d.issues || []).filter((i) => i.kind === kind);
  }
  const currentFileRows = () => issuesOf(S.files.tab);
  function issueCount(kind) {
    const d = S.scan.details;
    if (!d) return 0;
    if (kind === 'locked') return (d.locks || []).length;
    return (d.counts && d.counts[kind]) || 0;
  }

  async function renameSelected() {
    const rows = currentFileRows().filter((r) => S.files.selected.has(r.path));
    if (!rows.length) return toast('info', '请先勾选要修复的项目');
    const items = rows.map((r) => ({ path: r.path, newName: (S.files.edits[r.path] ?? r.suggested ?? '').trim() }));
    if (items.some((i) => !i.newName)) return toast('warn', '有项目没有填写新名称');
    const ok = await confirmDialog({
      title: `重命名 ${items.length} 个项目？`, ok: '重命名',
      body: `<p>重命名会同步到云端和其他设备。不合规字符会替换为外观相似的全角字符。</p><ul>${items.slice(0, 6).map((i) => `<li><span class="mono">${esc(fileName(i.path))}</span> → <b>${esc(i.newName)}</b></li>`).join('')}${items.length > 6 ? `<li>…另外 ${items.length - 6} 项</li>` : ''}</ul>`,
    });
    if (!ok) return;
    const res = await call('files.rename', { items }).catch(() => null);
    if (!res) return;
    afterBatch(res, '重命名');
  }

  async function removeLinks() {
    const rows = currentFileRows().filter((r) => S.files.selected.has(r.path));
    if (!rows.length) return toast('info', '请先勾选链接');
    const ok = await confirmDialog({
      title: `移除 ${rows.length} 个链接？`, danger: true, ok: '备份清单并移除',
      body: '<p>OneDrive 不支持同步符号链接和目录联接，它们常让同步长时间停在“正在处理更改”。</p><ul><li>只删除<b>链接本身</b>，链接指向的原始文件夹和文件<b>不受影响</b></li><li>移除前会保存清单和 <span class="mono">restore-links.cmd</span> 恢复脚本</li><li>如仍需要这些内容同步，请把真实文件夹移入 OneDrive</li></ul>',
    });
    if (!ok) return;
    const r = await call('links.remove', { paths: rows.map((x) => x.path) }).catch(() => null);
    if (!r) return;
    afterBatch(r.results, '移除链接');
    toast('info', '清单与恢复脚本已保存', r.backup);
  }

  function afterBatch(results, label) {
    const ok = results.filter((r) => r.ok);
    const fail = results.filter((r) => !r.ok);
    const done = new Set(ok.map((r) => r.path));
    if (S.scan.details) {
      S.scan.details.issues = S.scan.details.issues.filter((i) => !done.has(i.path));
      const c = S.scan.details.counts;
      ok.forEach(() => { if (c[S.files.tab] > 0) c[S.files.tab]--; });
    }
    S.files.selected.clear();
    if (fail.length) toast('warn', `${label}：${ok.length} 项成功，${fail.length} 项失败`, fail[0].message);
    else toast('ok', `${label}完成`, `${ok.length} 项已处理`);
    render();
    renderChrome();
  }

  function updateSelectionBar() {
    const n = S.files.selected.size;
    const el = $('#selCount');
    if (el) el.textContent = n ? `已选 ${n} 项` : '未选择';
    $$('[data-needs-sel]').forEach((b) => { b.disabled = n === 0; });
  }

  // ------------------------------------------------------------------ conflicts
  async function resolveConflicts(indexes, keep) {
    const list = S.scan.details.conflicts;
    const items = indexes.map((i) => list[i]).filter(Boolean);
    const text = { original: '保留原文件，副本移到回收站', copy: '用副本替换原文件（原文件移到回收站）', both: '两者都保留（副本改为易读的名称）' }[keep];
    if (keep !== 'both') {
      const ok = await confirmDialog({ title: '处理冲突副本？', ok: '确定', body: `<p>${esc(text)}。</p><p class="muted">删除的文件可以在 Windows 回收站和 OneDrive 网页回收站中找回。</p>` });
      if (!ok) return;
    }
    const res = await call('conflicts.resolve', { items: items.map((c) => ({ original: c.original, copy: c.copy, keep })) }).catch(() => null);
    if (!res) return;
    const done = new Set(res.filter((r) => r.ok).map((r) => r.path));
    S.scan.details.conflicts = list.filter((c) => !done.has(c.copy));
    S.scan.details.counts.conflict = S.scan.details.conflicts.length;
    const fail = res.filter((r) => !r.ok);
    fail.length ? toast('warn', `${done.size} 组已处理，${fail.length} 组失败`, fail[0].message) : toast('ok', '冲突已处理', `${done.size} 组`);
    render();
    renderChrome();
  }
  async function resolveAllNewer() {
    const list = S.scan.details.conflicts;
    if (!list.length) return;
    const ok = await confirmDialog({
      title: `为 ${list.length} 组冲突保留较新版本？`, ok: '全部处理',
      body: '<p>按修改时间比较，每组保留较新的那一份，另一份移到回收站（可恢复）。仅在云端的文件按 OneDrive 记录的时间比较。</p>',
    });
    if (!ok) return;
    const items = list.map((c) => ({ original: c.original, copy: c.copy, keep: new Date(c.copyModified) > new Date(c.originalModified) ? 'copy' : 'original' }));
    const res = await call('conflicts.resolve', { items }).catch(() => null);
    if (!res) return;
    const done = new Set(res.filter((r) => r.ok).map((r) => r.path));
    S.scan.details.conflicts = list.filter((c) => !done.has(c.copy));
    S.scan.details.counts.conflict = S.scan.details.conflicts.length;
    toast('ok', '冲突已处理', `${done.size} 组`);
    render();
    renderChrome();
  }

  // ------------------------------------------------------------------ space
  async function freeOlder() {
    const days = S.freeDays || S.settings.freeableDays || 60;
    const est = freeEstimate(days);
    const ok = await confirmDialog({
      title: `释放 ${bytes(est.bytes)} 本机空间？`, ok: '释放空间',
      body: `<p>将 <b>${num(est.files)}</b> 个超过 <b>${days}</b> 天未使用、已同步的文件设为“仅在线”。</p><ul><li>文件仍在 OneDrive 中，双击即可重新下载</li><li>设为“始终保留在此设备上”的文件不受影响</li><li>离线时将无法打开这些文件</li></ul>`,
    });
    if (!ok) return;
    try {
      const r = await api('space.freeOlder', { days });
      toast(r.failed ? 'warn' : 'ok', `已释放约 ${bytes(r.bytes)}`, `${r.files} 个文件` + (r.failed ? `，${r.failed} 个失败` : ''));
      await loadScanDetails();
    } catch (e) { toast('error', '释放失败', e.message); }
    render();
  }
  function freeEstimate(days) {
    const d = S.scan.details;
    if (!d) return { files: 0, bytes: 0 };
    const cutoff = Date.now() - days * 86400000;
    const list = (d.freeable || []).filter((f) => new Date(f.lastUsed) < cutoff);
    return { files: list.length, bytes: list.reduce((a, f) => a + f.size, 0) };
  }
  async function setPin(path, keep) {
    const ok = await confirmDialog({
      title: keep ? '始终保留在此设备上？' : '释放此文件夹的空间？',
      ok: keep ? '下载并保留' : '释放空间',
      body: keep
        ? `<p><span class="mono">${esc(path)}</span></p><p>OneDrive 会在后台下载其中所有文件，离线也能打开。请确认磁盘空间充足。</p>`
        : `<p><span class="mono">${esc(path)}</span></p><p>其中已同步的文件将只保留在云端，双击时再下载。尚未上传完成的文件不会被释放。</p>`,
    });
    if (!ok) return;
    call('space.pin', { path, keep }, keep ? '已设为始终保留' : '已开始释放空间').catch(() => {});
  }
  async function pickFolder(keep) {
    const start = S.status && S.status.accounts && S.status.accounts[0] ? S.status.accounts[0].folder : '';
    const path = await api('dialog.pickFolder', { start, title: keep ? '选择要始终保留在此设备上的文件夹' : '选择要释放空间的文件夹' }).catch(() => null);
    if (path) setPin(path, keep);
  }

  // ------------------------------------------------------------------ monitor
  let monitorOn = false;
  function syncMonitor() {
    const want = isMini() || S.page === 'monitor' || S.page === 'dashboard';
    if (want && !monitorOn) { monitorOn = true; api('monitor.start').catch(() => { monitorOn = false; }); }
    if (!want && monitorOn) { monitorOn = false; api('monitor.stop').catch(() => {}); }
  }
  on('monitor.sample', (s) => {
    S.monitor.samples.push(s);
    if (S.monitor.samples.length > 120) S.monitor.samples.shift();
    if (isMini()) { updateMiniLive(); return; }
    if (S.page === 'monitor') updateMonitor();
    if (S.page === 'dashboard') updateDashboardLive();
  });
  on('monitor.files', (events) => {
    if (S.monitor.paused) return;
    S.monitor.events = events.concat(S.monitor.events).slice(0, 300);
    if (S.page === 'monitor') {
      const feed = $('#feed');
      if (feed) feed.insertAdjacentHTML('afterbegin', events.slice(0, 60).map(feedRow).join(''));
      while (feed && feed.children.length > 300) feed.lastElementChild.remove();
      const n = $('#evCount');
      if (n) n.textContent = num(S.monitor.events.length);
    }
  });
  const KIND_COLOR = { 新建: 'ok', 删除: 'error', 重命名: 'violet', 变更: 'info', 溢出: 'warn' };
  const feedRow = (e) => `<div class="ev"><span class="dim mono">${esc(time(e.time))}</span><span class="tag ${KIND_COLOR[e.kind] || 'info'}">${esc(e.kind)}</span><span class="ellipsis" title="${esc(e.path)}">${esc(fileName(e.path))} <span class="dim">· ${esc(dirName(e.path))}</span></span></div>`;

  function drawChart(canvas, series, opts = {}) {
    if (!canvas) return;
    const dpr = window.devicePixelRatio || 1;
    const w = canvas.clientWidth, h = canvas.clientHeight;
    if (!w || !h) return;
    if (canvas.width !== w * dpr || canvas.height !== h * dpr) { canvas.width = w * dpr; canvas.height = h * dpr; }
    const ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);
    const n = opts.points || 60;
    const pad = opts.grid ? 28 : 4;
    if (opts.grid) {
      ctx.strokeStyle = cssVar('--chart-grid');
      ctx.lineWidth = 1;
      for (let i = 0; i <= 4; i++) { const y = 8 + ((h - pad - 8) * i) / 4; ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(w, y); ctx.stroke(); }
    }
    series.forEach((s) => {
      const data = s.data.slice(-n);
      const max = Math.max(s.min || 1, ...data) * 1.15;
      const pts = data.map((v, i) => [w - ((data.length - 1 - i) * w) / (n - 1), 8 + (h - pad - 8) * (1 - v / max)]);
      if (pts.length < 2) return;
      const path = new Path2D();
      path.moveTo(pts[0][0], pts[0][1]);
      for (let i = 1; i < pts.length; i++) {
        const [x0, y0] = pts[i - 1], [x1, y1] = pts[i];
        const cx = (x0 + x1) / 2;
        path.bezierCurveTo(cx, y0, cx, y1, x1, y1);
      }
      const fill = new Path2D(path);
      fill.lineTo(pts[pts.length - 1][0], h - pad);
      fill.lineTo(pts[0][0], h - pad);
      fill.closePath();
      const g = ctx.createLinearGradient(0, 0, 0, h);
      g.addColorStop(0, s.color + (isLight() ? '26' : '55'));
      g.addColorStop(1, s.color + '00');
      ctx.fillStyle = g;
      ctx.fill(fill);
      ctx.strokeStyle = s.color;
      ctx.lineWidth = isLight() ? 1.6 : 2;
      ctx.shadowColor = s.color;
      ctx.shadowBlur = Number(cssVar('--chart-glow')) || 0;
      ctx.stroke(path);
      ctx.shadowBlur = 0;
      const last = pts[pts.length - 1];
      ctx.fillStyle = cssVar('--chart-dot') || '#fff';
      ctx.beginPath();
      ctx.arc(last[0] - 3, last[1], 3, 0, Math.PI * 2);
      ctx.fill();
      if (opts.grid) {
        ctx.fillStyle = cssVar('--chart-label');
        ctx.font = '11px Segoe UI, sans-serif';
        ctx.textAlign = s.axis === 'right' ? 'right' : 'left';
        ctx.fillText(s.fmt(max / 1.15), s.axis === 'right' ? w - 4 : 4, 20 + (s.axis === 'right' ? 0 : 0));
      }
    });
  }
  const ioOf = (s) => s.readKBs + s.writeKBs + s.otherKBs;

  // ------------------------------------------------------------------ navigation & chrome
  function go(page, filter) {
    if (!PAGES.find((p) => p.id === page)) return;
    S.page = page;
    if (page === 'files' && filter && KIND[filter]) { S.files.tab = filter; S.files.selected.clear(); }
    render();
    syncMonitor();
    if (page === 'blackbox') loadBox();
    if (page === 'settings') api('autostart.get').then((v) => { if (v !== S.autostart) { S.autostart = v; if (S.page === 'settings') render(); } }).catch(() => {});
  }

  function badges() {
    const b = {};
    const d = S.scan.details;
    if (d) {
      const f = ['name', 'cloudPath', 'link', 'size'].reduce((a, k) => a + issueCount(k), 0) + issueCount('locked');
      if (f) b.files = { n: f, cls: '' };
      if (d.conflicts && d.conflicts.length) b.conflicts = { n: d.conflicts.length, cls: 'warn' };
    }
    if (S.pending.result && S.pending.result.stuckCount) b.pending = { n: S.pending.result.stuckCount, cls: 'warn' };
    if (S.junk.result && S.junk.result.groups.length) b.junk = { n: S.junk.result.groups.length, cls: 'warn' };
    if (S.health.result) {
      const n = S.health.result.checks.filter((c) => c.status === 'error').length;
      if (n) b.health = { n, cls: '' };
    }
    return b;
  }

  function statusLine(st) {
    let dot = 'err', label = '未检测到 OneDrive', meta = '请安装或登录 OneDrive';
    if (!st && !S.statusLoaded) return { dot: '', label: '正在检测 OneDrive…', meta: '读取客户端状态' };
    if (st && st.installed) {
      if (st.policyBlocked) { dot = 'err'; label = '已被组策略禁用'; meta = '请联系管理员'; }
      else if (st.running) { dot = st.responding ? 'ok' : 'warn'; label = st.responding ? 'OneDrive 运行中' : 'OneDrive 未响应'; meta = `v${st.version || '?'} · ${Math.round(st.memoryMB)} MB`; }
      else { dot = 'err'; label = 'OneDrive 未运行'; meta = '文件不会同步'; }
    }
    return { dot, label, meta };
  }

  function renderChrome() {
    const b = badges();
    $('#nav').innerHTML = PAGES.map((p) => p.sep ? '<div class="nav-sep"></div>'
      : `<button data-act="nav" data-page="${p.id}" class="${S.page === p.id ? 'active' : ''}">${ic(p.icon)}<span>${p.label}</span>${b[p.id] ? `<span class="badge ${b[p.id].cls}">${b[p.id].n}</span>` : ''}</button>`).join('');
    const page = PAGES.find((p) => p.id === S.page);
    $('#pageTitle').textContent = page.title;
    $('#pageSub').textContent = page.sub;
    const st = S.status;
    const { dot, label, meta } = statusLine(st);
    $('#sideStatus').innerHTML = `<div class="row"><span class="dot ${dot}"></span><span class="label">${esc(label)}</span></div><div class="meta">${esc(meta)}</div>
      ${S.brake && S.brake.active && S.brake.stopped ? '<button class="btn sm mt" style="width:100%" data-act="brakeOpen">' + ic('shield') + '误删刹车已生效</button>' : st && st.installed && !st.running && !st.policyBlocked ? '<button class="btn primary sm mt" style="width:100%" data-act="start">' + ic('play') + '启动 OneDrive</button>' : ''}`;
    const chip = $('#busyChip');
    if (busyNow()) { chip.classList.remove('hidden'); chip.lastElementChild.textContent = S.busy.name + '…'; }
    else if (S.health.running) { chip.classList.remove('hidden'); chip.lastElementChild.textContent = '正在体检…'; }
    else if (S.scan.running) { chip.classList.remove('hidden'); chip.lastElementChild.textContent = '正在扫描…'; }
    else if (S.pending.running) { chip.classList.remove('hidden'); chip.lastElementChild.textContent = '正在检查同步状态…'; }
    else chip.classList.add('hidden');
  }

  function render() {
    renderChrome();
    renderBrakeBar();
    const view = VIEWS[S.page];
    const el = $('#page');
    const scroll = el.dataset.page === S.page ? el.scrollTop : 0;
    if (el.dataset.page !== S.page) { el.style.animation = 'none'; void el.offsetWidth; el.style.animation = ''; }
    el.dataset.page = S.page;
    try { el.innerHTML = view(); } catch (e) {
      reportError(e);
      el.innerHTML = `<div class="card"><div class="empty"><div class="icon">${ic('error')}</div><h3>这个页面显示出错</h3><p>${esc(e.message)}。错误已写入启动日志，其他页面仍可使用。</p></div></div>`;
      return;
    }
    el.scrollTop = scroll;
    if (S.page === 'monitor') updateMonitor();
    if (S.page === 'dashboard') updateDashboardLive();
    if (S.page === 'files') updateSelectionBar();
    $$('[data-count]', el).forEach(countUp);
  }

  function countUp(el) {
    const to = Number(el.dataset.count);
    if (!isFinite(to) || el.dataset.done) return;
    el.dataset.done = '1';
    const fmt = el.dataset.fmt === 'bytes' ? bytes : num;
    const start = performance.now();
    const dur = 900;
    const step = (t) => {
      const k = Math.min(1, (t - start) / dur);
      const e = 1 - Math.pow(1 - k, 3);
      el.textContent = fmt(Math.round(to * e));
      if (k < 1) requestAnimationFrame(step);
    };
    requestAnimationFrame(step);
  }

  // ------------------------------------------------------------------ components
  function ring(score, label, small = false) {
    const r = 76, c = 2 * Math.PI * r;
    const has = score != null;
    const off = has ? c * (1 - score / 100) : c;
    const id = 'g' + Math.random().toString(36).slice(2, 7);
    const col = isLight()
      ? Array(2).fill(!has ? 'rgba(17,24,39,.1)' : cssVar(score >= 90 ? '--ok' : score >= 75 ? '--accent' : score >= 50 ? '--warn' : '--err'))
      : !has ? ['#3b4170', '#3b4170'] : score >= 90 ? ['#22e4ff', '#34d399'] : score >= 75 ? ['#22e4ff', '#7c6cff'] : score >= 50 ? ['#fbbf24', '#ff8a3d'] : ['#ff4fd8', '#fb7185'];
    return `<div class="ring ${small ? 'small' : ''}">
      ${has ? '<div class="ring-comet"></div>' : ''}
      <svg viewBox="0 0 176 176"><defs><linearGradient id="${id}" x1="0" y1="0" x2="1" y2="1"><stop offset="0" stop-color="${col[0]}"/><stop offset="1" stop-color="${col[1]}"/></linearGradient></defs>
        <circle class="ticks" cx="88" cy="88" r="62"/>
        <circle class="track" cx="88" cy="88" r="${r}"/>
        <circle class="bar" cx="88" cy="88" r="${r}" stroke="url(#${id})" stroke-dasharray="${c}" stroke-dashoffset="${c}" data-off="${off}"/></svg>
      <div class="ring-center"><div class="num">${has ? `<span data-count="${score}">0</span>` : '--'}</div><div class="lbl">${esc(label)}</div></div></div>`;
  }
  // animate rings after insertion
  new MutationObserver(() => {
    $$('[data-off]').forEach((b) => { const off = b.dataset.off; b.removeAttribute('data-off'); requestAnimationFrame(() => requestAnimationFrame(() => b.setAttribute('stroke-dashoffset', off))); });
  }).observe(document.getElementById('page'), { childList: true, subtree: true });

  function stat(k, icon, v, s, color, countAttrs = '') {
    return `<div class="card stat hover"><div class="k">${ic(icon)}${esc(k)}</div><div class="v" ${countAttrs}>${v}</div><div class="s">${s}</div><div class="glow" style="background:${color}"></div></div>`;
  }

  function checkRow(c) {
    return `<div class="item"><div class="status-icon ${c.status}">${ic(statusIcon(c.status))}</div>
      <div class="grow"><div class="title">${esc(c.title)} <span class="dim" style="font-weight:400;font-size:12px">· ${esc(c.category)}</span></div><div class="sub">${esc(c.detail)}</div></div>
      <div class="row">${(c.fixes || []).map((f) => `<button class="btn sm ${f.danger ? 'danger' : f.action === 'nav' ? '' : 'primary'}" data-act="fix" data-fix="${attr(f)}">${esc(f.label)}</button>`).join('')}</div></div>`;
  }

  const emptyState = (icon, title, text, btn) => `<div class="card"><div class="empty"><div class="icon">${ic(icon)}</div><h3>${esc(title)}</h3><p>${text}</p>${btn || ''}</div></div>`;

  function scanLiveCard() {
    const p = S.scan.progress || {};
    return `<div class="card"><div class="row" style="gap:24px"><div class="radar"><i></i></div><div class="grow">
      <div class="card-title" style="margin:0">${ic('search')}正在扫描同步文件夹<span class="spacer"></span><button class="btn sm danger" data-act="scanCancel">停止</button></div>
      <p class="muted" style="margin:6px 0 0">只读取文件名、大小和属性，不会打开或下载任何文件内容。</p>
      <div id="scanLive" class="scan-live">
        <div><div class="muted">文件</div><div class="v" data-k="files">${num(p.files)}</div></div>
        <div><div class="muted">文件夹</div><div class="v" data-k="folders">${num(p.folders)}</div></div>
        <div><div class="muted">总大小</div><div class="v" data-k="bytes">${bytes(p.bytes)}</div></div>
        <div><div class="muted">发现问题</div><div class="v" data-k="issues" style="color:var(--warn)">${num(p.issues)}</div></div>
      </div><div class="scan-path" id="scanPath">${esc(p.current || '')}</div></div></div></div>`;
  }

  // ------------------------------------------------------------------ views
  const VIEWS = {
    dashboard() {
      const st = S.status || {};
      const h = S.health.result;
      const d = S.scan.details;
      let title = '准备就绪', lead = '运行一次全面体检，找出所有阻碍同步的问题。';
      if (!S.status && !S.statusLoaded) { title = '正在检测 OneDrive…'; lead = '读取客户端和账户状态。'; }
      else if (!st.installed) { title = '没有找到 OneDrive'; lead = '请先安装 OneDrive 并登录账户。'; }
      else if (st.policyBlocked) { title = 'OneDrive 被组策略禁用'; lead = '单位 IT 管理员禁止了 OneDrive 同步。'; }
      else if (S.brake && S.brake.active && S.brake.stopped) { title = '误删刹车已暂停同步'; lead = brakeText(S.brake.verdict) + '。确认之后才会恢复同步。'; }
      else if (!st.running) { title = 'OneDrive 没有运行'; lead = '文件不会同步。点击“一键强制同步”立即恢复。'; }
      else if (h) {
        const e = h.checks.filter((c) => c.status === 'error').length, w = h.checks.filter((c) => c.status === 'warn').length;
        title = e ? `发现 ${e} 个严重问题` : w ? `状态${h.grade}，有 ${w} 项建议` : '一切正常，同步畅通';
        lead = `上次体检：${ago(h.time)}。` + (e || w ? '点开“全面体检”查看并一键修复。' : '没有发现会阻碍同步的问题。');
      } else if (st.running) { title = 'OneDrive 正在运行'; }
      const accounts = st.accounts || [];
      const issues = d ? ['name', 'cloudPath', 'link', 'size', 'locked'].reduce((a, k) => a + issueCount(k), 0) + (d.conflicts || []).length : null;
      const avgNet = S.net.result && S.net.result.endpoints.length ? Math.round(S.net.result.endpoints.filter((e) => e.ok).reduce((a, e) => a + e.totalMs, 0) / Math.max(1, S.net.result.endpoints.filter((e) => e.ok).length)) : null;
      return `
      <div class="card hero">
        ${ring(h ? h.score : null, h ? h.grade : '未体检')}
        <div style="position:relative;z-index:1">
          <h2>${esc(title)}</h2><p class="lead">${esc(lead)}</p>
          <div class="row wrap">
            <span class="chip">${ic('cloud')}版本 <b>${esc(st.version || '—')}</b></span>
            <span class="chip">${ic('shield')}账户 <b>${accounts.length}</b></span>
            <span class="chip">${ic('cpu')}内存 <b>${st.running ? Math.round(st.memoryMB) + ' MB' : '—'}</b></span>
            <span class="chip">${ic('power')}开机自启 <b>${st.autostart ? '已开启' : '未开启'}</b></span>
            ${S.brake ? `<span class="chip">${ic('trash')}误删刹车 <b>${S.brake.active ? '已触发' : !S.brake.watching ? '未开启' : S.brake.ready ? `守护 ${num(S.brake.files)} 个文件` : '准备中…'}</b></span>` : ''}
          </div>
        </div>
        <div class="hero-actions">
          <button class="btn primary big shimmer" data-act="forcesync" ${busyNow() || !st.installed ? 'disabled' : ''}>${ic('bolt')}一键强制同步</button>
          <button class="btn big" data-act="healthRun" ${S.health.running ? 'disabled' : ''}>${ic('health')}${S.health.running ? '体检中…' : '全面体检'}</button>
        </div>
      </div>
      <div class="grid g4 mt">
        ${stat('同步文件', 'file', d ? `<span data-count="${d.files}">0</span>` : '—', d ? `${num(d.folders)} 个文件夹` : '体检或扫描后显示', '#22e4ff')}
        ${stat('本机占用', 'space', d ? `<span data-count="${d.localBytes}" data-fmt="bytes">0</span>` : '—', d ? `云端总量 ${bytes(d.totalBytes)}` : '扫描后显示', '#7c6cff')}
        ${stat('待处理问题', 'warn', issues == null ? '—' : `<span data-count="${issues}">0</span>`, issues == null ? '扫描后显示' : issues ? '点击左侧“问题文件”“冲突副本”处理' : '没有发现问题文件', '#ff4fd8')}
        ${stat('服务延迟', 'speed', avgNet == null ? '—' : avgNet + ' ms', S.net.result ? `${S.net.result.endpoints.filter((e) => e.ok).length}/${S.net.result.endpoints.length} 个服务可达` : '网络诊断后显示', '#34d399')}
      </div>
      <div class="grid g2 mt">
        <div class="card"><div class="card-title">${ic('shield')}账户与同步文件夹<span class="spacer"></span><small>${accounts.length} 个</small></div>
          ${accounts.length ? accounts.map((a) => {
            const used = a.disk ? (a.disk.total - a.disk.free) / a.disk.total : 0;
            return `<div class="account"><div class="avatar ${a.type}">${a.type === 'business' ? 'B' : 'P'}</div>
              <div class="grow"><div class="row"><b class="ellipsis">${esc(a.email || a.displayName || a.id)}</b><span class="tag ${a.type === 'business' ? 'violet' : 'info'}">${a.type === 'business' ? '工作/学校' : '个人'}</span>${a.folderExists ? '' : '<span class="tag error">文件夹丢失</span>'}</div>
              <div class="sub muted ellipsis" style="font-size:12px;margin-top:2px">${esc(a.folder)}</div>
              ${a.disk ? `<div class="row" style="margin-top:8px;gap:10px"><div class="bar-track grow"><div class="bar-fill" style="width:${(used * 100).toFixed(1)}%"></div></div><span class="dim" style="font-size:11.5px;white-space:nowrap">${esc(a.disk.root)} 可用 ${bytes(a.disk.free)}</span></div>` : ''}
              </div><button class="btn xs ghost" data-act="openFolder" data-path="${esc(a.folder)}" title="打开文件夹">${ic('folder')}</button></div>`;
          }).join('') : '<div class="empty" style="padding:24px"><p>没有找到已登录的 OneDrive 账户。</p></div>'}
        </div>
        <div class="card"><div class="card-title">${ic('monitor')}实时活动<span class="spacer"></span><small id="liveNow">等待数据…</small></div>
          <canvas class="spark" id="spark"></canvas>
          <div class="row mt" style="gap:22px;font-size:12.5px">
            <span><span class="legend-dot" style="background:var(--s1)"></span>CPU <b id="liveCpu">—</b></span>
            <span><span class="legend-dot" style="background:var(--s2)"></span>磁盘/网络 I/O <b id="liveIo">—</b></span>
            <span class="spacer grow"></span><button class="btn xs" data-act="nav" data-page="monitor">详细监控 →</button>
          </div>
        </div>
      </div>
      <div class="section-title">最近活动</div>
      <div class="card" style="padding:8px">${S.logs.slice(-6).reverse().map(logRow).join('') || '<div class="empty" style="padding:24px"><p>暂无记录</p></div>'}</div>`;
    },

    health() {
      const h = S.health.result;
      const phases = [['client', '客户端与账户', 'shield'], ['network', '网络连通性', 'network'], ['scan', '扫描同步文件夹', 'search'], ['locks', '被占用文件', 'lock']];
      const phaseHtml = `<div class="phases">${phases.map(([k, label, icon]) => {
        const p = S.health.phases[k];
        const state = p ? p.state : 'pending';
        return `<div class="phase ${state}">${state === 'running' ? '<div class="scan-beam"></div>' : ''}<div class="status-icon ${state === 'done' ? 'ok' : state === 'fail' ? 'error' : 'info'}">${state === 'running' ? '<span class="spinner"></span>' : ic(state === 'done' ? 'check' : state === 'fail' ? 'error' : icon)}</div><div><b>${label}</b><div class="muted" style="font-size:12px">${{ pending: '等待中', running: '进行中…', done: '完成', fail: '未完成' }[state]}</div></div></div>`;
      }).join('')}</div>`;
      if (S.health.running) {
        return `${phaseHtml}${S.health.phases.scan && S.health.phases.scan.state === 'running' ? `<div class="mt">${scanLiveCard()}</div>` : ''}
          <div class="card mt"><div class="empty"><div class="icon">${ic('health')}</div><h3>正在体检…</h3><p>检查 OneDrive 客户端、账户、组策略、磁盘、节电与按流量计费、网络与时间偏差、文件名规则、路径长度、链接、超大文件、冲突副本和被占用文件。</p></div></div>`;
      }
      if (!h) return emptyState('health', '还没有体检记录', '全面体检会检查 20 多个常见的 OneDrive 同步故障点，并给出可以一键执行的修复。整个过程只读取信息，不会修改任何文件。', '<button class="btn primary big shimmer" data-act="healthRun">' + ic('sparkle') + '开始全面体检</button>');
      const filt = S.health.filter;
      const order = { error: 0, warn: 1, info: 2, ok: 3 };
      const list = h.checks.slice().sort((a, b) => order[a.status] - order[b.status]).filter((c) => filt === 'all' || (filt === 'issues' ? c.status === 'error' || c.status === 'warn' : c.status === 'ok' || c.status === 'info'));
      const cnt = (f) => h.checks.filter((c) => (f === 'issues' ? c.status === 'error' || c.status === 'warn' : c.status === 'ok' || c.status === 'info')).length;
      return `<div class="card hero" style="grid-template-columns:auto 1fr auto">
          ${ring(h.score, h.grade, true)}
          <div style="position:relative;z-index:1"><h2>${h.checks.filter((c) => c.status === 'error').length} 个问题 · ${h.checks.filter((c) => c.status === 'warn').length} 项提醒</h2>
          <p class="lead" style="margin:0">${esc(dateTime(h.time))} 完成 · 共检查 ${h.checks.length} 项${h.scan ? ` · 扫描 ${num(h.scan.files)} 个文件` : ''}</p></div>
          <div class="hero-actions" style="flex-direction:row"><button class="btn" data-act="report">${ic('report')}导出报告</button><button class="btn primary" data-act="healthRun">${ic('refresh')}重新体检</button></div>
        </div>
        <div class="row mt"><div class="tabs">
          <button data-act="healthFilter" data-f="issues" class="${filt === 'issues' ? 'active' : ''}">需要处理 <span class="count">${cnt('issues')}</span></button>
          <button data-act="healthFilter" data-f="ok" class="${filt === 'ok' ? 'active' : ''}">正常 <span class="count">${cnt('ok')}</span></button>
          <button data-act="healthFilter" data-f="all" class="${filt === 'all' ? 'active' : ''}">全部 <span class="count">${h.checks.length}</span></button></div></div>
        <div class="card mt" style="padding:8px">${list.length ? `<div class="list">${list.map(checkRow).join('')}</div>` : `<div class="empty"><div class="icon">${ic('check')}</div><h3>这里没有项目</h3><p>${filt === 'issues' ? '太好了，没有需要处理的问题。' : ''}</p></div>`}</div>`;
    },

    files() {
      if (S.scan.running) return scanLiveCard();
      const d = S.scan.details;
      if (!d) return emptyState('files', '扫描同步文件夹', '找出 OneDrive 拒绝上传的文件：不合规的名称、超过 400 字符的路径、符号链接/联接、超过 250 GB 的文件，以及正被其他程序占用的文件。', '<button class="btn primary big shimmer" data-act="scanStart">' + ic('search') + '开始扫描</button>');
      const tab = S.files.tab;
      const rows = currentFileRows();
      const tabs = Object.keys(KIND).map((k) => `<button data-act="tab" data-tab="${k}" class="${tab === k ? 'active' : ''}">${ic(KIND[k].icon)}${KIND[k].label}<span class="count">${issueCount(k)}</span></button>`).join('');
      const total = issueCount(tab);
      let tools = '';
      if (tab === 'name') tools = `<button class="btn primary sm" data-act="renameSelected" data-needs-sel>${ic('edit')}重命名所选</button>`;
      if (tab === 'link') tools = `<button class="btn danger sm" data-act="removeLinks" data-needs-sel>${ic('link')}移除所选链接</button>`;
      if (tab === 'locked') tools = `<button class="btn sm" data-act="lockRefresh">${ic('refresh')}重新检测</button>`;
      const tips = {
        name: '下方“新名称”已自动生成（不合规字符替换为外观相似的全角字符），可直接修改。',
        cloudPath: 'OneDrive 限制云端路径（含文件名）不超过 400 字符。请缩短文件夹层级或名称后重新同步。',
        link: '符号链接与目录联接不会被同步，且经常让 OneDrive 卡在“正在处理更改”。移除只删除链接本身。',
        size: 'OneDrive 单个文件上限 250 GB。请压缩分卷或移出同步文件夹。',
        locked: '这些最近修改的文件正被其他程序打开，OneDrive 需要等程序关闭后才能上传。保存并关闭对应程序即可。',
        localPath: '本地路径超过 260 字符，在未启用长路径的系统上，部分程序无法打开。',
      };
      const canSelect = tab === 'name' || tab === 'link';
      return `<div class="row wrap" style="justify-content:space-between"><div class="tabs">${tabs}</div>
          <button class="btn sm" data-act="scanStart">${ic('refresh')}重新扫描</button></div>
        <div class="card mt" style="padding:16px 18px">
          <div class="row" style="margin-bottom:12px"><span class="muted grow" style="font-size:12.5px">${esc(tips[tab])}</span>
            ${canSelect ? '<span class="dim" id="selCount" style="font-size:12.5px">未选择</span>' : ''}${tools}</div>
          ${rows.length ? `<div class="table-wrap"><table class="table"><thead><tr>
              ${canSelect ? `<th style="width:36px"><input type="checkbox" class="check" data-act="selectAll" ${rows.length && rows.every((r) => S.files.selected.has(r.path)) ? 'checked' : ''}></th>` : ''}
              <th>名称</th><th>说明</th>${tab === 'name' ? '<th style="width:28%">新名称</th>' : ''}<th style="width:60px"></th></tr></thead><tbody>
            ${rows.slice(0, 1500).map((r) => `<tr>
              ${canSelect ? `<td><input type="checkbox" class="check" data-pick="${esc(r.path)}" ${S.files.selected.has(r.path) ? 'checked' : ''}></td>` : ''}
              <td><div style="font-weight:600;word-break:break-all">${r.isDirectory ? ic('folder') + ' ' : ''}${esc(r.name)}</div><div class="path">${esc(dirName(r.path))}</div></td>
              <td class="muted" style="font-size:12.5px">${esc(r.detail)}${r.size && tab === 'size' ? ' · ' + bytes(r.size) : ''}</td>
              ${tab === 'name' ? `<td><input class="input" data-edit="${esc(r.path)}" value="${esc(S.files.edits[r.path] ?? r.suggested ?? '')}"></td>` : ''}
              <td><button class="btn xs ghost" data-act="reveal" data-path="${esc(r.path)}" title="在资源管理器中显示">${ic('external')}</button></td></tr>`).join('')}
            </tbody></table></div>${total > rows.length ? `<p class="dim" style="font-size:12px">仅显示前 ${rows.length} 项，共 ${num(total)} 项。修复后重新扫描可查看其余项目。</p>` : ''}`
          : `<div class="empty"><div class="icon">${ic('check')}</div><h3>没有发现此类问题</h3><p>${tab === 'locked' && !d.locks ? '正在检测被占用的文件…' : '这一类别一切正常。'}</p></div>`}
        </div>
        ${d.truncated ? `<p class="muted" style="font-size:12.5px">${ic('info')} ${esc(d.truncatedReason)}，结果为部分扫描。</p>` : ''}
        ${d.unreadable ? `<p class="muted" style="font-size:12.5px">${ic('warn')} ${d.unreadable} 个文件夹拒绝访问，已跳过。</p>` : ''}`;
    },

    pending() {
      const t = S.syncTest, r = S.pending.result;
      const testCard = `<div class="card"><div class="row" style="gap:18px"><div class="status-icon info" style="width:44px;height:44px;font-size:22px">${t.running ? '<span class="spinner"></span>' : ic('speed')}</div>
          <div class="grow"><b>真实同步测试</b><div class="muted" style="font-size:12.5px;margin-top:2px" id="stText">${t.running ? esc(t.text) : '在同步文件夹放一个很小的测试文件，计时到 OneDrive 报告“已同步”为止，然后删除它。'}</div>
          ${(t.result || []).map((x) => `<div class="row" style="margin-top:8px;font-size:13px"><span class="tag ${x.ok ? 'ok' : 'warn'}">${esc(x.account)}</span><span>${x.ok ? `上传正常，用时 <b>${x.seconds}</b> 秒` : esc(x.error)}</span></div>`).join('')}</div>
          <button class="btn ${r ? '' : 'primary'}" data-act="syncTest" ${t.running || busyNow() ? 'disabled' : ''}>${t.running ? '测试中…' : t.result ? '再测一次' : '开始测试'}</button></div></div>`;
      if (S.pending.running) {
        const p = S.pending.progress || {};
        return `<div class="card"><div class="row" style="gap:24px"><div class="radar"><i></i></div><div class="grow">
          <div class="card-title" style="margin:0">${ic('search')}正在逐个核对同步状态<span class="spacer"></span><button class="btn sm danger" data-act="pendingCancel">停止</button></div>
          <p class="muted" style="margin:6px 0 0">已检查 <b id="pendN">${num(p.files || 0)}</b> 个文件。只读取状态，不会打开或下载文件。</p>
          <div class="scan-path" id="pendPath">${esc(p.current || '')}</div></div></div></div><div class="mt">${testCard}</div>`;
      }
      if (!r) return emptyState('cloudUp', '查出哪些文件没传上去', '直接向 Windows 询问每个文件的同步状态，列出还没上传的文件、等了多久，以及卡住的原因：名称不合规、被程序占用、路径过长，或 OneDrive 自己没有处理。', `<button class="btn primary big shimmer" data-act="pendingScan">${ic('search')}开始检查</button>`) + `<div class="mt">${testCard}</div>`;
      const all = r.items, stuck = all.filter((f) => f.stuck);
      const list = S.pending.filter === 'stuck' ? stuck : all;
      const readableNone = r.unreadable.length && !r.synced && !all.length;
      const tagOf = { name: ['error', '名称'], path: ['error', '路径过长'], size: ['error', '过大'], locked: ['warn', '被占用'], wait: ['info', '排队中'], unknown: ['warn', '无响应'] };
      const fixOf = (f) => f.reasonKind === 'name' || f.reasonKind === 'path' || f.reasonKind === 'size'
        ? `<button class="btn xs" style="margin-right:6px" data-act="pendingFix" data-filter="${{ name: 'name', path: 'cloudPath', size: 'size' }[f.reasonKind]}">去修复</button>` : '';
      return `<div class="grid g4">
          ${stat('已同步', 'check', num(r.synced), `共检查 ${num(r.files)} 个文件`, '#34d399')}
          ${stat('等待上传', 'cloudUp', num(Math.max(0, r.total - r.stuckCount)), '10 分钟内的改动', '#22e4ff')}
          ${stat('卡住', 'warn', num(r.stuckCount), r.stuckCount ? '下方列出每个文件的原因' : '没有发现', '#ff4fd8')}
          ${stat('检查用时', 'history', (r.elapsedMs / 1000).toFixed(1) + ' 秒', r.cancelled ? '已提前停止' : '只读检查', '#7c6cff')}</div>
        ${r.blockers.length ? `<div class="card mt"><div class="card-title">${ic('pause')}影响所有文件的原因</div><div class="list">${r.blockers.map((x) => `<div class="item"><div class="status-icon warn">${ic('warn')}</div><div class="grow">${esc(x)}</div></div>`).join('')}</div></div>` : ''}
        ${r.unreadable.length ? `<div class="card mt"><div class="row"><span class="status-icon info">${ic('info')}</span><div class="grow"><b>有 ${r.unreadable.length} 个文件夹无法判断</b><div class="muted" style="font-size:12.5px">其中的文件都没有同步状态，通常是关闭了“文件随选”。这不代表没有同步。${r.unreadable.map((p) => `<div class="path">${esc(p)}</div>`).join('')}</div></div></div></div>` : ''}
        <div class="mt">${testCard}</div>
        ${readableNone ? `<div class="row mt" style="justify-content:flex-end"><button class="btn sm" data-act="pendingScan">${ic('refresh')}重新检查</button></div>` : `
        <div class="row mt" style="justify-content:space-between"><div class="tabs">
          <button data-act="pendingFilter" data-f="stuck" class="${S.pending.filter === 'stuck' ? 'active' : ''}">卡住 <span class="count">${num(r.stuckCount)}</span></button>
          <button data-act="pendingFilter" data-f="all" class="${S.pending.filter === 'all' ? 'active' : ''}">全部未同步 <span class="count">${num(r.total)}</span></button></div>
          <div class="row">${stuck.some((f) => f.reasonKind === 'unknown') ? `<button class="btn sm primary" data-act="restart" ${busyNow() ? 'disabled' : ''}>${ic('refresh')}重启 OneDrive</button>` : ''}<button class="btn sm" data-act="pendingScan">${ic('search')}重新检查</button></div></div>
        <div class="card mt" style="padding:16px 18px">${list.length ? `<div class="table-wrap"><table class="table"><thead><tr><th>文件</th><th>原因</th><th style="width:110px">已等待</th><th style="width:120px"></th></tr></thead><tbody>
          ${list.slice(0, 1000).map((f) => `<tr><td><div style="font-weight:600;word-break:break-all">${esc(f.name)} <span class="dim" style="font-weight:400;font-size:12px">${bytes(f.size)}</span></div><div class="path">${esc(dirName(f.path))}</div></td>
            <td><span class="tag ${tagOf[f.reasonKind][0]}">${tagOf[f.reasonKind][1]}</span><div class="muted" style="font-size:12.5px;margin-top:4px">${esc(f.reason)}</div></td>
            <td class="muted" style="white-space:nowrap">${waited(f.sinceUtc)}</td>
            <td style="text-align:right;white-space:nowrap">${fixOf(f)}<button class="btn xs ghost" data-act="reveal" data-path="${esc(f.path)}" title="在资源管理器中显示">${ic('external')}</button></td></tr>`).join('')}</tbody></table></div>
          ${r.total > all.length || list.length > 1000 ? `<p class="dim" style="font-size:12px">只显示前 ${num(Math.min(1000, list.length))} 项。</p>` : ''}`
          : `<div class="empty"><div class="icon">${ic('check')}</div><h3>${r.total ? '没有卡住的文件' : '全部文件都已同步'}</h3><p>${r.total ? '其余文件是刚刚改动的，正在正常排队。' : ''}</p></div>`}</div>`}`;
    },

    junk() {
      const r = S.junk.result;
      if (S.junk.running) {
        const p = S.junk.progress || {};
        return `<div class="card"><div class="row" style="gap:24px"><div class="radar"><i></i></div><div class="grow">
          <div class="card-title" style="margin:0">${ic('search')}正在清点文件夹<span class="spacer"></span><button class="btn sm danger" data-act="junkCancel">停止</button></div>
          <p class="muted" style="margin:6px 0 0">已清点 <b id="junkN">${num(p.files || 0)}</b> 个文件</p><div class="scan-path" id="junkPath">${esc(p.current || '')}</div></div></div></div>`;
      }
      if (!r) return emptyState('layers', '是什么拖慢了同步？', '几万个小文件的 node_modules、每次提交都在变的 .git、一开机就改动的虚拟机磁盘，都会让 OneDrive 一直“正在处理更改”。找出它们，再整个移到 OneDrive 外面。', `<button class="btn primary big shimmer" data-act="junkScan">${ic('search')}开始查找</button>`);
      if (!r.groups.length) return emptyState('check', '没有发现拖慢同步的内容', `共检查 ${num(r.totalFiles)} 个文件。`, `<button class="btn" data-act="junkScan">${ic('refresh')}重新查找</button>`);
      const kind = { repo: ['violet', '代码仓库'], deps: ['warn', '依赖包'], build: ['info', '编译输出'], cache: ['info', '缓存'], vm: ['error', '虚拟磁盘'], mail: ['error', '邮件数据'], small: ['warn', '海量小文件'] };
      const files = r.groups.reduce((a, g) => a + g.files, 0), size = r.groups.reduce((a, g) => a + g.bytes, 0);
      const pct = (a, b) => b ? (a / b * 100).toFixed(a / b >= .1 ? 0 : 1) + '%' : '0%';
      const movable = r.groups.filter((g) => g.canMove && !g.cloudOnly).length;
      return `<div class="grid keep3">
          ${stat('占全部文件', 'layers', pct(files, r.totalFiles), `${num(files)} / ${num(r.totalFiles)} 个文件`, '#ff4fd8')}
          ${stat('占全部容量', 'space', pct(size, r.totalBytes), `${bytes(size)} / ${bytes(r.totalBytes)}`, '#7c6cff')}
          ${stat('24 小时内有改动', 'refresh', num(r.groups.reduce((a, g) => a + g.changedToday, 0)), '个文件，OneDrive 要重新处理', '#22e4ff')}</div>
        <div class="row mt" style="justify-content:space-between"><span class="muted">${r.groups.length} 处，影响最大的排在前面</span><div class="row"><button class="btn sm" data-act="junkScan">${ic('refresh')}重新查找</button>
          ${movable > 1 ? `<button class="btn sm primary" data-act="junkMoveAll" ${busyNow() ? 'disabled' : ''}>${ic('external')}全部移出（${movable}）</button>` : ''}</div></div>
        ${r.groups.map((g, i) => {
          const byName = [...g.parts.reduce((m, p) => { const x = m.get(p.name) || { ...p, files: 0, bytes: 0, n: 0 }; x.files += p.files; x.bytes += p.bytes; x.n++; return m.set(p.name, x); }, new Map()).values()];
          const again = g.parts.some((p) => p.rebuild);
          return `<div class="card mt junk"><div class="row" style="gap:16px;align-items:flex-start"><div class="status-icon ${g.parts[0].kind === 'vm' || g.parts[0].kind === 'mail' ? 'error' : 'warn'}">${ic(g.isDirectory ? 'folder' : 'file')}</div>
            <div class="grow" style="min-width:0"><div class="row wrap" style="gap:8px"><b style="font-size:15px">${esc(g.name)}</b>${[...new Set(g.parts.map((p) => p.kind))].map((k) => `<span class="tag ${kind[k][0]}">${kind[k][1]}</span>`).join('')}</div><div class="path">${esc(g.path)}</div>
              <div class="parts">${byName.slice(0, 4).map((p) => `<div><b>${esc(p.name)}${p.n > 1 ? ` × ${p.n}` : ''}</b><span class="grow muted">${esc(p.why)}</span><span class="n">${num(p.files)} 个 · ${bytes(p.bytes)}</span></div>`).join('')}</div>
              ${g.cloudOnly ? `<div class="hint">${ic('info')}其中 ${num(g.cloudOnly)} 个文件只在云端。移出前先到“空间管理”设为始终保留，等下载完。</div>` : ''}
              ${!g.canMove ? `<div class="hint">${ic('info')}直接放在同步文件夹的最外层，不能整个移走。建议先建一个项目文件夹把它们装进去。</div>` : ''}</div>
            <div class="side"><button class="btn sm primary" data-act="junkMove" data-i="${i}" ${!g.canMove || g.cloudOnly || busyNow() ? 'disabled' : ''}>${ic('external')}${g.isProject ? '移出整个项目' : '移出'}</button>
              ${again ? `<button class="btn sm" data-act="junkRecycle" data-i="${i}">${ic('trash')}清理可再生内容</button>` : ''}
              <button class="btn sm ghost" data-act="reveal" data-path="${esc(g.path)}">${ic('folder')}打开位置</button></div></div></div>`;
        }).join('')}`;
    },

    blackbox() {
      const d = S.box.data;
      const ranges = `<div class="segmented">${[[24, '24 小时'], [168, '7 天'], [720, '30 天']].map(([h, l]) => `<button data-act="boxRange" data-h="${h}" class="${S.box.hours === h ? 'active' : ''}">${l}</button>`).join('')}</div>`;
      const auto = S.autostart === false ? `<div class="card mt"><div class="setting" style="padding:0;border:0"><div class="text"><b>让记录不中断</b><span>只有本工具运行时才会记录。打开后，登录 Windows 时它会在通知区域安静启动，误删刹车也会一直有效</span></div>
        <label class="switch"><input type="checkbox" data-autostart><i></i></label></div></div>` : '';
      if (!d) return `<div class="row" style="justify-content:space-between">${ranges}</div><div class="card mt"><div class="empty"><span class="spinner"></span><p>正在读取记录…</p></div></div>`;
      const m = d.minutes, awake = d.knownMinutes - (m.sleep || 0), okMin = m.ok || 0;
      const stops = d.stories.filter((s) => s.kind !== 'sleep');
      const longest = stops.reduce((a, s) => Math.max(a, new Date(s.to || d.to) - new Date(s.from)), 0);
      const st = { ok: 'ok', off: 'off', held: 'off', offline: 'off', saver: 'pause', metered: 'pause', sleep: 'sleep', unknown: 'none' };
      const words = { ok: '正常', off: 'OneDrive 没有运行', held: '误删刹车暂停', offline: '断网', saver: '节电模式', metered: '按流量计费的网络', sleep: '电脑睡眠或关机', unknown: '没有记录' };
      const t0 = new Date(d.from), t1 = new Date(d.to), H = 3600e3;
      const rows = [];
      if (S.box.hours === 24) rows.push([t0, t1, '']);
      else for (let a = new Date(t1.getFullYear(), t1.getMonth(), t1.getDate()); a > t0 - 24 * H; a = new Date(a.getFullYear(), a.getMonth(), a.getDate() - 1)) {
        const b = new Date(a.getFullYear(), a.getMonth(), a.getDate() + 1);
        if (b <= t0) break;
        rows.push([a, b, `${a.getMonth() + 1}/${a.getDate()} 周${'日一二三四五六'[a.getDay()]}`]);
      }
      const band = ([a, b, label]) => {
        const w = b - a;
        const seg = d.spans.map((s) => [Math.max(new Date(s.from), a), Math.min(new Date(s.to), b), s]).filter(([x, y]) => y > x).map(([x, y, s]) =>
          `<i class="${st[s.state]}" style="left:${(x - a) / w * 100}%;width:max(2px, ${(y - x) / w * 100}%)" data-tip="${esc(words[s.state])}|${esc(clock(s.from))} – ${esc(clock(s.to))}|${esc(spanText(new Date(s.to) - new Date(s.from)))}"></i>`).join('');
        return `<div class="tl-row">${label ? `<span class="tl-day">${label}</span>` : ''}<div class="tl">${seg}</div></div>`;
      };
      const ticks = [];
      if (S.box.hours === 24) for (let h = new Date(t0.getFullYear(), t0.getMonth(), t0.getDate(), Math.ceil((t0.getHours() + 1) / 4) * 4); h < t1; h = new Date(h.getTime() + 4 * H)) ticks.push([(h - t0) / (t1 - t0) * 100, `${String(h.getHours()).padStart(2, '0')}:00`]);
      else for (let h = 0; h <= 24; h += 6) ticks.push([h / 24 * 100, `${h}:00`]);
      const look = { off: ['error', 'power'], crash: ['error', 'error'], held: ['error', 'shield'], offline: ['error', 'network'], saver: ['warn', 'pause'], metered: ['warn', 'pause'], sleep: ['info', 'moon2'] };
      const act = (s) => !s.ongoing ? '' : { off: `<button class="btn sm primary" data-act="start" ${busyNow() ? 'disabled' : ''}>启动 OneDrive</button>`, crash: `<button class="btn sm primary" data-act="start" ${busyNow() ? 'disabled' : ''}>启动 OneDrive</button>`, held: '<button class="btn sm primary" data-act="brakeOpen">查看并处理</button>',
        offline: '<button class="btn sm" data-act="nav" data-page="network">网络诊断</button>', saver: '<button class="btn sm" data-act="errFix" data-fix="url:ms-settings:batterysaver">节电设置</button>', metered: '<button class="btn sm" data-act="errFix" data-fix="url:ms-settings:network-status">网络设置</button>' }[s.kind] || '';
      return `<div class="row" style="justify-content:space-between">${ranges}<button class="btn sm" data-act="boxRefresh" ${S.box.loading ? 'disabled' : ''}>${ic('refresh')}刷新</button></div>
        <div class="grid keep3 mt">
          ${stat('可以同步的时间', 'check', awake > 1 ? Math.floor(okMin / awake * 100) + '%' : '—', awake > 1 ? '不算睡眠、关机和没有记录的时间' : '记录刚开始', '#34d399')}
          ${stat('中断次数', 'warn', num(stops.length), longest ? `最长 ${spanText(longest)}` : stops.length ? '都很快恢复了' : '没有中断', '#ff4fd8')}
          ${stat('有记录的时间', 'history', spanText(d.knownMinutes * 60e3), d.knownMinutes < S.box.hours * 60 * .9 ? '其余时间本工具没有运行' : '覆盖整个时段', '#7c6cff')}</div>
        <div class="card mt"><div class="card-title">${ic('history')}时间线<span class="spacer"></span><small class="tl-key"><span><i class="ok"></i>正常</span><span><i class="pause"></i>自动暂停</span><span><i class="off"></i>停止或断网</span><span><i class="sleep"></i>睡眠或关机</span><span><i class="none"></i>没有记录</span></small></div>
          <div class="tl-box ${S.box.hours === 24 ? 'one' : ''}">${rows.map(band).join('')}<div class="tl-axis">${ticks.map(([x, l]) => `<span style="left:${x}%">${l}</span>`).join('')}</div></div></div>
        <div class="card mt"><div class="card-title">${ic('logs')}发生了什么</div>
          ${d.stories.length ? `<div class="list">${d.stories.slice(0, 100).map((s) => `<div class="item"><div class="status-icon ${look[s.kind][0]}">${ic(look[s.kind][1])}</div><div class="grow"><div class="title">${esc(s.title)}${s.ongoing ? ' <span class="tag warn">进行中</span>' : ''}</div><div class="sub">${esc(s.detail)}</div></div>
            <span class="muted" style="white-space:nowrap;font-size:12.5px">${esc(clock(s.from))}${s.ongoing || s.to === s.from ? '' : ` – ${esc(clock(s.to, s.from))}`}</span>${act(s)}</div>`).join('')}</div>`
            : `<div class="empty"><div class="icon">${ic('check')}</div><h3>这段时间没有中断</h3><p>${d.knownMinutes < 5 ? '记录从现在开始，过一会儿再来看。' : ''}</p></div>`}</div>${auto}
        <p class="dim mt" style="font-size:12px">崩溃和睡眠来自 Windows 事件日志，其余由本工具记录。只保存在本机。</p>`;
    },

    conflicts() {
      if (S.scan.running) return scanLiveCard();
      const d = S.scan.details;
      if (!d) return emptyState('conflicts', '查找冲突副本', '当同一个文件在两台设备上同时被修改，OneDrive 会保留一份名为“文件名-电脑名”的副本。扫描后可以并排比较、一键保留较新版本。', '<button class="btn primary big shimmer" data-act="scanStart">' + ic('search') + '开始扫描</button>');
      const list = d.conflicts || [];
      if (!list.length) return emptyState('check', '没有冲突副本', '同步文件夹中没有发现“-电脑名”形式的冲突副本。', '<button class="btn" data-act="scanStart">' + ic('refresh') + '重新扫描</button>');
      const side = (label, path, size, mod, local, newer) => `<div class="version ${newer ? 'newer' : ''}">
          <div class="row"><span class="tag ${label === '原文件' ? 'info' : 'violet'}">${label}</span>${newer ? '<span class="tag ok">较新</span>' : ''}${local ? '' : '<span class="tag">' + ic('cloud') + ' 仅云端</span>'}<span class="spacer grow"></span><button class="btn xs ghost" data-act="reveal" data-path="${esc(path)}">${ic('external')}</button></div>
          <div class="name" style="margin-top:8px">${esc(fileName(path))}</div>
          <div class="muted" style="font-size:12.5px;margin-top:4px">${bytes(size)} · ${esc(dateTime(mod))}</div></div>`;
      return `<div class="row" style="justify-content:space-between"><span class="muted">共 ${list.length} 组冲突。删除的版本进入回收站，可以随时找回。</span>
          <div class="row"><button class="btn sm" data-act="scanStart">${ic('refresh')}重新扫描</button><button class="btn primary sm" data-act="conflictsNewer">${ic('sparkle')}全部保留较新版本</button></div></div>
        ${list.slice(0, 300).map((c, i) => {
          const copyNewer = new Date(c.copyModified) > new Date(c.originalModified);
          return `<div class="card conflict mt">
            ${side('原文件', c.original, c.originalSize, c.originalModified, c.originalLocal, !copyNewer)}
            <div class="vs">VS</div>
            ${side('副本 · ' + (c.device || '其他设备'), c.copy, c.copySize, c.copyModified, c.copyLocal, copyNewer)}
            <div class="acts"><button class="btn sm" data-act="conflict" data-i="${i}" data-keep="original">保留原文件</button>
              <button class="btn sm" data-act="conflict" data-i="${i}" data-keep="copy">保留副本</button>
              <button class="btn sm ghost" data-act="conflict" data-i="${i}" data-keep="both">都保留</button></div></div>`;
        }).join('')}`;
    },

    space() {
      if (S.scan.running) return scanLiveCard();
      const d = S.scan.details;
      const pickers = `<div class="row"><button class="btn sm" data-act="pickFolder" data-keep="0">${ic('cloudUp')}选择文件夹释放空间…</button><button class="btn sm" data-act="pickFolder" data-keep="1">${ic('pin')}选择文件夹始终保留…</button></div>`;
      if (!d) return emptyState('space', '分析空间占用', '统计每个同步文件夹在本机实际占用多少空间、哪些文件只在云端，并找出长期未使用、可以安全释放的文件。', `<div class="row"><button class="btn primary big shimmer" data-act="scanStart">${ic('search')}开始分析</button></div><div class="mt">${pickers}</div>`);
      const local = d.localBytes, cloud = Math.max(0, d.totalBytes - d.localBytes);
      const total = Math.max(1, d.totalBytes);
      const C = 2 * Math.PI * 70;
      const scanDays = S.settings.freeableDays || 60;
      const days = S.freeDays || scanDays;
      const est = freeEstimate(days);
      const roots = d.roots || [];
      const placeholders = roots.reduce((a, r) => a + r.placeholders, 0);
      const maxFolder = Math.max(1, ...(d.topFolders || []).map((f) => f.totalBytes));
      return `<div class="grid g2">
        <div class="card"><div class="card-title">${ic('space')}空间分布</div>
          <div class="row" style="gap:30px">
            <div class="donut"><svg viewBox="0 0 180 180"><defs><linearGradient id="dg" x1="0" y1="0" x2="1" y2="1"><stop offset="0" style="stop-color:var(--s1)"/><stop offset="1" style="stop-color:${isLight() ? 'var(--s1)' : 'var(--s2)'}"/></linearGradient></defs>
              <circle cx="90" cy="90" r="70" style="stroke:var(--cloud-fill)"/>
              <circle cx="90" cy="90" r="70" stroke="url(#dg)" stroke-linecap="round" stroke-dasharray="${C}" stroke-dashoffset="${C}" data-off="${C * (1 - local / total)}" class="bar" style="transition:stroke-dashoffset 1.4s cubic-bezier(.2,.8,.2,1)"/></svg>
              <div class="center"><div style="font-size:24px;font-weight:750" data-count="${local}" data-fmt="bytes">0</div><div class="muted" style="font-size:12px">本机占用</div></div></div>
            <div class="legend grow">
              <div class="row"><span class="sw" style="background:var(--grad)"></span><span class="grow">本机已下载</span><b>${bytes(local)}</b></div>
              <div class="row"><span class="sw" style="background:var(--cloud-fill)"></span><span class="grow">仅在云端</span><b>${bytes(cloud)}</b></div>
              <div class="row"><span class="sw" style="background:var(--line-2)"></span><span class="grow">文件总数</span><b>${num(d.files)}</b></div>
              <div class="row"><span class="sw" style="background:var(--ok);opacity:.6"></span><span class="grow">按需文件占位符</span><b>${num(placeholders)}</b></div>
              ${placeholders === 0 && d.files > 0 ? '<p class="muted" style="font-size:12px;margin:4px 0 0">未检测到按需文件占位符：可能未开启 OneDrive “按需文件”，此时无法释放空间。</p>' : ''}
            </div></div></div>
        <div class="card"><div class="card-title">${ic('cloudUp')}一键释放空间</div>
          <p class="muted" style="margin:0 0 14px;font-size:13px">把长期未使用、已同步到云端的文件设为“仅在线”。文件仍在 OneDrive 中，需要时双击即可下载。</p>
          <div class="row wrap"><span class="muted" style="font-size:12.5px">未使用超过</span><div class="segmented">${[30, 60, 90, 180, 365].map((n) => `<button data-act="freeDays" data-days="${n}" class="${days === n ? 'active' : ''}" ${n < scanDays ? 'disabled title="请在设置中调低天数后重新扫描"' : ''}>${n} 天</button>`).join('')}</div></div>
          <div class="row mt2" style="align-items:flex-end;gap:18px"><div><div class="muted" style="font-size:12.5px">可释放</div><div style="font-size:34px;font-weight:750" class="grad-text">${bytes(est.bytes)}</div><div class="dim" style="font-size:12px">${num(est.files)} 个文件</div></div>
            <span class="grow"></span><button class="btn primary big" data-act="freeOlder" ${est.files ? '' : 'disabled'}>${ic('bolt')}释放空间</button></div>
          <div class="mt">${pickers}</div></div></div>
        <div class="card mt"><div class="card-title">${ic('folder')}占用最多的文件夹<span class="spacer"></span><small><span class="legend-dot" style="background:var(--s1)"></span>本机 <span class="legend-dot" style="background:var(--cloud-fill);margin-left:10px"></span>云端</small></div>
          ${(d.topFolders || []).slice(0, 14).map((f) => `<div class="folder-row"><div class="ellipsis" title="${esc(f.path)}"><b>${esc(f.name)}</b><div class="dim" style="font-size:11.5px">${num(f.files)} 个文件</div></div>
            <div class="stack-bar"><div class="total" style="width:${(f.totalBytes / maxFolder) * 100}%"></div><div class="local" style="width:${(f.localBytes / maxFolder) * 100}%"></div></div>
            <div style="font-size:12.5px;text-align:right"><b>${bytes(f.localBytes)}</b><div class="dim">/ ${bytes(f.totalBytes)}</div></div>
            <div class="row" style="gap:6px">${f.path === f.root ? '' : `<button class="btn xs" data-act="pin" data-path="${esc(f.path)}" data-keep="0" title="释放空间">${ic('cloudUp')}</button><button class="btn xs" data-act="pin" data-path="${esc(f.path)}" data-keep="1" title="始终保留在此设备上">${ic('pin')}</button>`}</div></div>`).join('') || '<p class="muted">没有数据</p>'}
        </div>
        ${roots.length > 1 ? `<div class="grid g3 mt">${roots.map((r) => `<div class="card"><div class="card-title" style="margin-bottom:6px">${ic('cloud')}${esc(r.label)}</div><div class="dim ellipsis" style="font-size:12px">${esc(r.path)}</div>
          <div class="row mt" style="justify-content:space-between;font-size:12.5px"><span>本机 <b>${bytes(r.localBytes)}</b></span><span>总计 <b>${bytes(r.totalBytes)}</b></span><span>${num(r.files)} 个文件</span></div></div>`).join('')}</div>` : ''}
        ${est.files ? `<div class="section-title">可释放的大文件</div><div class="card" style="padding:8px"><div class="table-wrap" style="max-height:340px;min-height:0;border:0"><table class="table"><thead><tr><th>文件</th><th style="width:110px">大小</th><th style="width:160px">上次使用</th><th style="width:50px"></th></tr></thead><tbody>
          ${(d.freeable || []).filter((f) => new Date(f.lastUsed) < Date.now() - days * 86400000).slice(0, 60).map((f) => `<tr><td><b>${esc(fileName(f.path))}</b><div class="path">${esc(dirName(f.path))}</div></td><td>${bytes(f.size)}</td><td class="muted">${esc(dateTime(f.lastUsed))}</td><td><button class="btn xs ghost" data-act="reveal" data-path="${esc(f.path)}">${ic('external')}</button></td></tr>`).join('')}
          </tbody></table></div></div>` : ''}`;
    },

    monitor() {
      const last = S.monitor.samples[S.monitor.samples.length - 1];
      return `<div class="grid g4">
          ${stat('状态', 'power', `<span id="mState">${last ? (last.running ? '运行中' : '未运行') : '—'}</span>`, `<span id="mProc">${last ? last.processes + ' 个进程' : '等待数据'}</span>`, '#34d399')}
          ${stat('CPU', 'cpu', '<span id="mCpu">—</span>', '占全部处理器核心', '#22e4ff')}
          ${stat('I/O 吞吐', 'speed', '<span id="mIo">—</span>', '<span id="mIoSub">读 / 写 / 其他</span>', '#ff4fd8')}
          ${stat('内存', 'cpu', '<span id="mMem">—</span>', '工作集', '#7c6cff')}
        </div>
        <div class="card mt"><div class="card-title">${ic('monitor')}OneDrive 活动曲线<span class="spacer"></span><small><span class="legend-dot" style="background:var(--s1)"></span>CPU % <span class="legend-dot" style="background:var(--s2);margin-left:12px"></span>I/O 吞吐</small></div>
          <canvas class="chart" id="chart"></canvas>
          <p class="dim" style="font-size:12px;margin:8px 0 0">持续有 I/O 说明 OneDrive 正在上传、下载或校验文件；长时间显示“正在处理”而这里完全没有活动时，可尝试“一键强制同步”。</p></div>
        <div class="card mt"><div class="card-title">${ic('files')}同步文件夹变化<small>（<span id="evCount">${num(S.monitor.events.length)}</span> 条）</small><span class="spacer"></span>
            <button class="btn xs" data-act="monitorPause">${ic(S.monitor.paused ? 'play' : 'pause')}${S.monitor.paused ? '继续' : '暂停'}</button><button class="btn xs ghost" data-act="monitorClear">${ic('trash')}清空</button></div>
          <div class="feed" id="feed">${S.monitor.events.slice(0, 300).map(feedRow).join('')}</div>
          ${S.monitor.events.length ? '' : '<p class="muted" id="feedEmpty" style="font-size:12.5px">在同步文件夹中新建、修改或下载文件时，会实时显示在这里。</p>'}</div>`;
    },

    network() {
      const r = S.net.result;
      if (S.net.running) return `<div class="card"><div class="empty"><div class="radar"><i></i></div><h3>正在测试网络…</h3><p>依次解析并连接微软账户登录、OneDrive 同步接口、Microsoft Graph、客户端更新以及你的 SharePoint 租户。</p></div></div>`;
      if (!r) return emptyState('network', '测试 OneDrive 网络连通性', '逐个检测 DNS 解析、HTTPS 连接、代理设置、按流量计费状态和系统时间偏差 —— 这些都是 OneDrive 卡在“正在连接”或“登录失败”的常见原因。', '<button class="btn primary big shimmer" data-act="netProbe">' + ic('network') + '开始测试</button>');
      const okN = r.endpoints.filter((e) => e.ok).length;
      const maxMs = Math.max(200, ...r.endpoints.map((e) => e.totalMs));
      const skew = r.clockSkewSeconds;
      return `<div class="grid g4">
          ${stat('服务可达', 'globe', `${okN} / ${r.endpoints.length}`, okN === r.endpoints.length ? '全部正常' : '部分服务无法访问', okN === r.endpoints.length ? '#34d399' : '#fb7185')}
          ${stat('网络计费', 'speed', esc(r.costDetail || '未知'), r.metered ? 'OneDrive 默认会暂停同步' : '不影响同步', r.metered ? '#fbbf24' : '#22e4ff')}
          ${stat('系统代理', 'shield', r.proxy || r.proxyScript ? '已配置' : '未配置', esc(r.proxy || r.proxyScript || '直接连接'), '#7c6cff')}
          ${stat('时间偏差', 'history', skew == null ? '—' : `${Math.abs(skew) < 1 ? '<1' : Math.round(Math.abs(skew))} 秒`, skew != null && Math.abs(skew) > 300 ? '偏差过大，会导致登录失败' : '与微软服务器一致', skew != null && Math.abs(skew) > 300 ? '#fb7185' : '#34d399')}
        </div>
        <div class="row mt2" style="justify-content:space-between;margin-bottom:14px"><span class="section-title" style="margin:0">服务端点</span><div class="row"><button class="btn sm" data-act="flushDns">${ic('refresh')}刷新 DNS</button><button class="btn primary sm" data-act="netProbe">${ic('network')}重新测试</button></div></div>
        <div class="grid g3">${r.endpoints.map((e) => `<div class="card endpoint hover">
            <div class="row"><span class="status-icon ${e.ok ? 'ok' : 'error'}" style="width:30px;height:30px">${ic(e.ok ? 'check' : 'error')}</span><b class="grow ellipsis">${esc(e.label)}</b>${e.viaProxy ? '<span class="tag violet">代理</span>' : ''}</div>
            <div class="host">${esc(e.host)}${e.address ? ' · ' + esc(e.address) : ''}</div>
            ${e.ok ? `<div class="latency"><b>${Math.round(e.totalMs)}</b><span class="muted">ms</span><span class="spacer grow"></span><span class="dim" style="font-size:12px">DNS ${Math.round(e.dnsMs)} ms · HTTP ${e.httpStatus}</span></div>
              <div class="bar-track"><div class="bar-fill" style="width:${Math.max(4, (e.totalMs / maxMs) * 100)}%;background:${e.totalMs > 1500 ? 'linear-gradient(90deg,var(--warn),var(--err))' : 'var(--grad)'}"></div></div>`
              : `<div style="color:var(--err);font-size:13px">${esc(e.error || '无法访问')}</div>`}
          </div>`).join('')}</div>`;
    },

    toolbox() {
      const b = busyNow();
      const tools = [
        { t: '一键强制同步', d: '检查暂停条件与网络 → 刷新 DNS → 确认自启 → 重启 OneDrive → 观察活动。大多数“卡住不同步”的首选。', i: 'bolt', a: 'forcesync', btn: '立即执行', primary: true, risk: ['ok', '安全'] },
        { t: '真实同步测试', d: '放一个很小的测试文件到同步文件夹，计时到它真的传上云端为止。比“进程在运行”更能说明同步是否正常。', i: 'speed', a: 'syncTest', btn: '开始测试', risk: ['ok', '安全'] },
        { t: '重启 OneDrive', d: '先请求 OneDrive 正常退出，再重新启动，让它重新扫描本地更改。', i: 'refresh', a: 'restart', btn: '重启', risk: ['ok', '安全'] },
        { t: '强制重启', d: 'OneDrive 无响应或无法正常退出时，直接结束进程后重新启动。', i: 'power', a: 'forceRestart', btn: '强制重启', risk: ['warn', '谨慎'] },
        { t: '重置 OneDrive', d: '微软官方 /reset：断开并重建所有同步连接。不会删除文件，但需要重新登录并检查设置。', i: 'history', a: 'reset', btn: '重置…', danger: true, risk: ['error', '彻底'] },
        { t: '清除缓存凭据', d: '删除凭据管理器中的 OneDrive 登录缓存，解决反复要求登录、登录错误代码等问题。', i: 'key', a: 'clearCreds', btn: '清除…', danger: true, risk: ['warn', '需重新登录'] },
        { t: '恢复开机自启', d: '把 OneDrive 重新加入开机启动项，避免重启电脑后同步停止。', i: 'power', a: 'autostart', btn: '恢复', risk: ['ok', '安全'] },
        { t: '刷新 DNS 缓存', d: '清除系统 DNS 缓存，解决切换网络或代理后无法连接 OneDrive 服务的问题。', i: 'network', a: 'flushDns', btn: '刷新', risk: ['ok', '安全'] },
        { t: '重启资源管理器', d: '重新加载资源管理器中的同步状态图标和右键菜单（图标不显示或不更新时使用）。', i: 'window', a: 'restartExplorer', btn: '重启', risk: ['ok', '安全'] },
        { t: '收集官方日志', d: '运行 OneDrive 自带的 CollectSyncLogs，在桌面生成日志包，可提交给微软支持。', i: 'report', a: 'collectLogs', btn: '收集', risk: ['info', '只读'] },
        { t: '导出诊断报告', d: '生成包含体检、网络、扫描结果的 HTML 报告，便于存档或发给 IT 支持（默认隐藏邮箱）。', i: 'report', a: 'report', btn: '导出', risk: ['info', '只读'] },
        { t: 'OneDrive 日志文件夹', d: '打开 %LOCALAPPDATA%\\Microsoft\\OneDrive\\logs，查看客户端原始日志。', i: 'folder', a: 'openLogs', btn: '打开', risk: ['info', '只读'] },
        { t: 'OneDrive 网页版', d: '在浏览器中打开 OneDrive，核对云端文件、查看网页回收站与存储空间。', i: 'globe', a: 'openUrl', url: 'https://onedrive.live.com/', btn: '打开', risk: ['info', '只读'] },
      ];
      const exclusive = ['forcesync', 'restart', 'forceRestart', 'reset', 'clearCreds', 'autostart', 'flushDns', 'restartExplorer', 'syncTest'];
      const src = { microsoft: ['ok', '微软文档'], windows: ['info', 'Windows 系统说明'], community: ['warn', '用户经验，仅供参考'], unknown: ['', '未收录'] };
      const err = `<div class="card" id="errCard"><div class="card-title">${ic('search')}错误码翻译<span class="spacer"></span><small>在任何页面按 Ctrl+V 粘贴报错也可以</small></div>
        <div class="row"><input class="input" id="errIn" style="height:40px" spellcheck="false" placeholder="粘贴错误码或整段报错，例如 0x8004de40" value="${esc(S.err.text)}"><button class="btn primary" style="height:40px" data-act="errLookup">查询</button></div>
        ${S.err.list ? S.err.list.length ? S.err.list.map((e) => `<div class="err-row"><div class="row wrap" style="gap:10px"><code>${esc(e.code)}</code><b style="font-size:15px">${esc(e.title)}</b><span class="tag ${src[e.source][0]}">${src[e.source][1]}</span></div>
            <p>${esc(e.cause)}${e.systemText ? `<span class="dim"> Windows 原文：${esc(e.systemText)}</span>` : ''}</p>
            <div class="row wrap">${e.fixes.map((f, i) => `<button class="btn sm ${i ? '' : 'primary'}" data-act="errFix" data-fix="${esc(f.act)}">${esc(f.label)}</button>`).join('')}${e.url ? `<button class="btn sm ghost" data-act="openUrl" data-url="${esc(e.url)}">${ic('external')}微软说明</button>` : ''}</div></div>`).join('')
          : '<p class="muted" style="margin:14px 0 0">这段文字里没有找到错误码。错误码通常是 0x 开头的 8 位字符，例如 0x8004de40。</p>' : ''}</div>`;
      return `${err}<div class="grid g3 mt">${tools.map((x) => `<div class="card tool hover ${x.danger ? 'danger' : ''}">
          <div class="row"><div class="ico">${ic(x.i)}</div><span class="spacer grow"></span><span class="tag ${x.risk[0]}">${x.risk[1]}</span></div>
          <h4>${esc(x.t)}</h4><p>${esc(x.d)}</p>
          <div class="foot"><span></span><button class="btn sm ${x.primary ? 'primary' : x.danger ? 'danger' : ''}" data-act="${x.a}" ${x.url ? `data-url="${esc(x.url)}"` : ''} ${b && exclusive.includes(x.a) ? 'disabled' : ''}>${esc(x.btn)}</button></div></div>`).join('')}</div>
        <p class="dim mt" style="font-size:12px">${ic('info')} 修复建议顺序：一键强制同步 → 清理问题文件 → 清除缓存凭据 → 重置 OneDrive。本工具为独立的第三方工具，非 Microsoft 官方产品。</p>`;
    },

    logs() {
      const f = S.logFilter;
      const list = S.logs.filter((l) => f === 'all' || l.level === f).slice().reverse();
      const n = (lv) => S.logs.filter((l) => l.level === lv).length;
      return `<div class="row" style="justify-content:space-between"><div class="tabs">
          ${[['all', '全部', S.logs.length], ['ok', '成功', n('ok')], ['warn', '提醒', n('warn')], ['error', '错误', n('error')], ['info', '信息', n('info')]].map(([k, l, c]) => `<button data-act="logFilter" data-f="${k}" class="${f === k ? 'active' : ''}">${l}<span class="count">${c}</span></button>`).join('')}</div>
          <div class="row"><button class="btn sm" data-act="openData">${ic('folder')}打开数据目录</button></div></div>
        <div class="card mt" style="padding:8px">${list.map(logRow).join('') || '<div class="empty"><p>暂无记录</p></div>'}</div>`;
    },

    settings() {
      const s = S.settings;
      const sw = (key, title, text) => `<div class="setting"><div class="text"><b>${title}</b><span>${text}</span></div><label class="switch"><input type="checkbox" data-setting="${key}" ${s[key] ? 'checked' : ''}><i></i></label></div>`;
      return `<div class="grid g2">
        <div class="card"><div class="card-title">${ic('shield')}守护与通知</div>
          ${sw('guard', '守护模式', 'OneDrive 意外退出时，自动在 8 秒后重新启动它（需要本工具保持运行）')}
          ${sw('notify', '状态通知', 'OneDrive 停止运行时发送通知')}
          <div class="setting"><div class="text"><b>登录 Windows 后自动启动</b><span>在通知区域安静运行，不弹窗口。这样误删刹车和同步黑匣子一直有效</span></div><label class="switch"><input type="checkbox" data-autostart ${S.autostart ? 'checked' : ''}><i></i></label></div>
          ${sw('minimizeToTray', '关闭时最小化到通知区域', '点击关闭按钮后继续在后台守护；右键通知区域图标可退出')}
        </div>
        <div class="card"><div class="card-title">${ic('settings')}偏好</div>
          ${sw('maskEmails', '隐藏邮箱地址', '界面与导出的报告中只显示邮箱首字母和域名')}
          ${sw('reduceMotion', '减少动画', '关闭背景流光和装饰动画，适合低性能设备')}
          <div class="setting"><div class="text"><b>“可释放空间”判定天数</b><span>超过此天数未使用的已同步文件，视为可以释放（下次扫描生效）</span></div>
            <select class="input" style="width:120px" data-setting="freeableDays">${[30, 60, 90, 180, 365].map((n) => `<option value="${n}" ${Number(s.freeableDays) === n ? 'selected' : ''}>${n} 天</option>`).join('')}</select></div>
        </div></div>
        <div class="card mt"><div class="card-title">${ic('trash')}误删刹车<span class="spacer"></span><small>${!S.brake || !S.brake.watching ? '没有在监视' : S.brake.ready ? `正在守护 ${num(S.brake.files)} 个文件` : '正在清点文件…'}</small></div>
          <div class="setting"><div class="text"><b>大量文件被删除或加密时</b><span>立即停下 OneDrive，等你确认后再继续，避免误删或勒索软件的破坏同步到云端。需要本工具保持运行</span></div>
            <div class="segmented">${[['stop', '自动暂停'], ['warn', '只提醒'], ['off', '关闭']].map(([v, l]) => `<button data-act="brakeMode" data-v="${v}" class="${(s.brakeMode || 'stop') === v ? 'active' : ''}">${l}</button>`).join('')}</div></div>
          <div class="setting"><div class="text"><b>触发数量</b><span>1 分钟内删除的文件达到这个数量就触发。移动、重命名和临时文件不计入</span></div>
            <select class="input" style="width:120px" data-setting="brakeFiles" ${s.brakeMode === 'off' ? 'disabled' : ''}>${[50, 100, 200, 500, 1000].map((n) => `<option value="${n}" ${Number(s.brakeFiles || 200) === n ? 'selected' : ''}>${n} 个</option>`).join('')}</select></div>
        </div>
        <div class="card mt"><div class="card-title">${ic('sun')}外观与窗口</div>
          <div class="setting"><div class="text"><b>外观</b><span>浅色是简洁克制的风格；“跟随系统”会随 Windows 的应用颜色模式自动切换</span></div>
            <div class="segmented">${[['dark', '深色'], ['light', '浅色'], ['system', '跟随系统']].map(([v, l]) => `<button data-act="theme" data-v="${v}" class="${(s.theme || 'system') === v ? 'active' : ''}">${l}</button>`).join('')}</div></div>
          <div class="setting"><div class="text"><b>迷你模式</b><span>缩成屏幕角落的小窗，显示运行状态、健康分、实时活动，并可一键同步。快捷键 Ctrl+M，托盘菜单也能切换</span></div>
            <button class="btn sm" data-act="mini">${ic('collapse')}进入迷你模式</button></div>
          ${sw('miniTop', '迷你窗口置顶', '迷你模式下窗口始终显示在其他窗口之上')}
        </div>
        <div class="card mt"><div class="row" style="gap:18px"><img src="${window.__LOGO__ || 'logo.svg'}" alt="" style="width:64px;height:64px">
          <div class="grow"><b style="font-size:16px">OneDrive 强制同步工具 <span class="grad-text">${esc(S.info ? S.info.version : '')}</span></b>
          <div class="muted" style="font-size:12.5px;margin-top:4px">${esc(S.info ? `${S.info.windows} · ${S.info.machine}` : '')}${S.info && S.info.admin ? ' · 以管理员身份运行（不推荐，OneDrive 本身不能以管理员身份运行）' : ''}</div>
          <div class="muted" style="font-size:12.5px;margin-top:4px">© 2026 <b>Dragon Jiang</b> · 源码公开，仅限非商业用途</div>
          <div class="dim" style="font-size:12px;margin-top:4px">独立的第三方辅助工具，非 Microsoft 官方产品。所有检查在本机完成，不上传任何数据。</div></div>
          <div class="row"><button class="btn sm" data-act="licenses">${ic('report')}许可协议</button><button class="btn sm" data-act="openData">${ic('folder')}数据目录</button></div></div></div>`;
    },
  };

  const spanText = (ms) => {
    const m = ms / 60000;
    if (m < 1) return `${Math.max(0, Math.round(ms / 1000))} 秒`;
    if (m < 60) return `${Math.floor(m)} 分钟`;
    if (m < 1440) { const h = Math.floor(m / 60), r = Math.floor(m % 60); return r ? `${h} 小时 ${r} 分` : `${h} 小时`; }
    const d = Math.floor(m / 1440), h = Math.floor(m % 1440 / 60);
    return h ? `${d} 天 ${h} 小时` : `${d} 天`;
  };
  /** "今天 08:02", "昨晚" is left to the reader; the date is dropped when it equals the one before. */
  function clock(t, prev) {
    const d = new Date(t), hm = `${String(d.getHours()).padStart(2, '0')}:${String(d.getMinutes()).padStart(2, '0')}`;
    if (prev && new Date(prev).toDateString() === d.toDateString()) return hm;
    const day = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(t).setHours(0, 0, 0, 0)) / 86400000);
    return `${day === 0 ? '今天' : day === 1 ? '昨天' : `${d.getMonth() + 1}/${d.getDate()}`} ${hm}`;
  }
  const waited = (t) => {
    const m = Math.max(0, (Date.now() - new Date(t)) / 60000);
    return m < 1 ? '不到 1 分钟' : m < 60 ? `${Math.floor(m)} 分钟` : m < 2880 ? `${Math.floor(m / 60)} 小时` : `${Math.floor(m / 1440)} 天`;
  };
  const logRow = (l) => `<div class="log"><span class="t">${esc(dateTime(l.time))}</span><span class="lv ${esc(l.level)}"></span><div><div>${esc(l.message)}</div>${l.detail ? `<div class="d">${esc(l.detail)}</div>` : ''}</div></div>`;

  // One tooltip for the timeline; follows the pointer, also shows on narrow spans.
  const tip = document.createElement('div');
  tip.className = 'tip hidden';
  document.body.appendChild(tip);
  document.addEventListener('mousemove', (e) => {
    const el = e.target.closest && e.target.closest('[data-tip]');
    tip.classList.toggle('hidden', !el);
    if (!el) return;
    const [a, b, c] = el.dataset.tip.split('|');
    tip.innerHTML = `<b>${esc(a)}</b><span>${esc(b)}</span><span>${esc(c)}</span>`;
    tip.style.left = Math.min(innerWidth - tip.offsetWidth - 12, Math.max(12, e.clientX - tip.offsetWidth / 2)) + 'px';
    tip.style.top = (e.clientY - tip.offsetHeight - 16 < 8 ? e.clientY + 20 : e.clientY - tip.offsetHeight - 16) + 'px';
  });

  function updateDashboardLive() {
    const s = S.monitor.samples;
    const last = s[s.length - 1];
    if (!$('#spark')) return;
    drawChart($('#spark'), [
      { data: s.map((x) => x.cpu), color: cssVar('--s1'), min: 5 },
      { data: s.map(ioOf), color: cssVar('--s2'), min: 50 },
    ]);
    if (last) {
      $('#liveCpu').textContent = last.cpu.toFixed(1) + '%';
      $('#liveIo').textContent = rate(ioOf(last));
      $('#liveNow').textContent = last.running ? (ioOf(last) > 50 || last.cpu > 2 ? '正在活动' : '空闲') : 'OneDrive 未运行';
    }
  }

  function updateMonitor() {
    const s = S.monitor.samples;
    const last = s[s.length - 1];
    drawChart($('#chart'), [
      { data: s.map((x) => x.cpu), color: cssVar('--s1'), min: 5, fmt: (v) => v.toFixed(0) + '%', axis: 'left' },
      { data: s.map(ioOf), color: cssVar('--s2'), min: 50, fmt: rate, axis: 'right' },
    ], { grid: true, points: 120 });
    if (!last) return;
    $('#mState').textContent = last.running ? '运行中' : '未运行';
    $('#mProc').textContent = `${last.processes} 个进程`;
    $('#mCpu').textContent = last.cpu.toFixed(1) + '%';
    $('#mIo').textContent = rate(ioOf(last));
    $('#mIoSub').textContent = `读 ${rate(last.readKBs)} · 写 ${rate(last.writeKBs)}`;
    $('#mMem').textContent = Math.round(last.memoryMB) + ' MB';
    const empty = $('#feedEmpty');
    if (empty && S.monitor.events.length) empty.remove();
  }
  window.addEventListener('resize', () => { if (isMini()) { updateMiniLive(); return; } if (S.page === 'monitor') updateMonitor(); if (S.page === 'dashboard') updateDashboardLive(); });

  // ------------------------------------------------------------------ mini mode
  function miniIssues() {
    const d = S.scan.details, h = S.health.result;
    if (d) return ['name', 'cloudPath', 'link', 'size', 'locked'].reduce((a, k) => a + issueCount(k), 0) + (d.conflicts || []).length;
    if (h) return h.checks.filter((c) => c.status === 'error' || c.status === 'warn').length;
    return null;
  }

  function renderMini() {
    const root = $('#mini');
    if (!root || !isMini()) return;
    const st = S.status || {};
    const { dot, label, meta } = statusLine(S.status);
    const p = S.pipeline;
    const h = S.health.result;
    const issues = miniIssues();
    const busy = busyNow() || (p && !p.done);
    const brake = S.brake && S.brake.active ? S.brake : null;
    let mid;
    if (brake && !(p && !p.done)) {
      mid = `<div class="m-pipe tight"><div class="t"><span class="status-icon error">${ic('shield')}</span><span class="ellipsis">${brake.stopped ? '误删刹车：已暂停同步' : '发现大量异常改动'}</span></div>
        <div class="d" title="${esc(brakeText(brake.verdict))}">${esc(brakeText(brake.verdict))}</div><div class="d" title="${esc(brake.verdict.samples[0] || '')}">${esc(brake.verdict.samples[0] || '')}</div></div>`;
    } else if (p) {
      const total = p.steps.length || 1;
      const fin = p.steps.filter((x) => ['ok', 'warn', 'fail', 'skip'].includes(x.state)).length;
      const cur = p.steps.find((x) => x.state === 'running');
      const head = p.done ? `<span class="status-icon ${p.error ? 'error' : 'ok'}">${ic(p.error ? 'error' : 'check')}</span>` : '<span class="spinner"></span>';
      const text = p.done ? (p.error || String(p.result || '已完成').replace('（见下方黄色提示）', '，点“查看详情”了解')) : cur ? cur.label + (cur.detail ? ' · ' + cur.detail : '') : (p.subtitle || '准备中…');
      mid = `<div class="m-pipe"><div class="t">${head}<span class="ellipsis">${esc(p.title)}</span><span class="dim" style="margin-left:auto;font-weight:400;font-size:11.5px">${p.done ? '' : `${fin}/${total}`}</span></div>
        <div class="progress-line"><i style="width:${p.done ? 100 : (fin / total) * 100}%"></i></div><div class="d" title="${esc(text)}">${esc(text)}</div></div>`;
    } else {
      const sc = h ? (h.score >= 90 ? 'var(--ok)' : h.score >= 75 ? 'var(--text)' : h.score >= 50 ? 'var(--warn)' : 'var(--err)') : 'var(--dim)';
      mid = `<div class="m-box" data-act="miniOpen" data-page="health" title="打开全面体检"><div class="v" style="color:${sc}">${h ? h.score : '--'}</div><div class="k">${h ? esc(h.grade) : '未体检'}</div></div>
        <div class="m-spark"><div class="cap">CPU <b id="miniCpu">—</b> · I/O <b id="miniIo">—</b></div><canvas id="miniSpark"></canvas></div>
        <div class="m-box" data-act="miniOpen" data-page="${issues ? 'files' : 'health'}" title="查看问题"><div class="v" style="color:${issues ? 'var(--warn)' : issues === 0 ? 'var(--ok)' : 'var(--dim)'}">${issues == null ? '--' : issues}</div><div class="k">待处理问题</div></div>`;
    }
    const acts = brake && !(p && !p.done)
      ? `<button class="btn primary" data-act="miniOpen">${ic('expand')}查看并处理</button><button class="btn" data-act="brakeResume">是我做的</button>`
      : p && p.done
      ? `<button class="btn primary" data-act="pipeDismiss">${ic('check')}好的</button><button class="btn" data-act="miniOpen">${ic('expand')}查看详情</button>`
      : `<button class="btn primary" data-act="forcesync" ${busy || !st.installed ? 'disabled' : ''}>${p ? '<span class="spinner"></span>处理中…' : ic('bolt') + '一键强制同步'}</button>
         <button class="btn" data-act="restart" ${busy || !st.installed ? 'disabled' : ''}>${ic('refresh')}重启</button>`;
    root.innerHTML = `<div class="m-top"><span class="dot ${dot}"></span><div class="grow"><div class="label ellipsis">${esc(label)}</div><div class="meta ellipsis">${esc(meta)}</div></div>
        <button class="icon-btn ${S.settings.miniTop ? 'on' : ''}" data-act="miniTop" title="${S.settings.miniTop ? '取消置顶' : '窗口置顶'}">${ic('pin')}</button>
        <button class="icon-btn" data-act="mini" title="展开完整界面 (Ctrl+M)">${ic('expand')}</button>
        <button class="icon-btn" data-act="winMin" title="最小化">${ic('minimize')}</button>
        <button class="icon-btn close" data-act="winClose" title="关闭">${ic('x')}</button></div>
      <div class="m-mid">${mid}</div><div class="m-actions">${acts}</div>`;
    updateMiniLive();
  }

  function updateMiniLive() {
    const c = $('#miniSpark');
    if (!c) return;
    const s = S.monitor.samples;
    drawChart(c, [
      { data: s.map((x) => x.cpu), color: cssVar('--s1'), min: 5 },
      { data: s.map(ioOf), color: cssVar('--s2'), min: 50 },
    ], { points: 40 });
    const last = s[s.length - 1];
    if (last) { $('#miniCpu').textContent = last.cpu.toFixed(1) + '%'; $('#miniIo').textContent = rate(ioOf(last)); }
  }

  function applyMode(on) {
    document.body.classList.toggle('mini', on);
    const pal = $('.palette');
    if (pal) pal.closest('.backdrop').remove();
    if (on) {
      if (pipeModal) { const m = pipeModal; pipeModal = null; m.remove(); }
      renderMini();
    } else {
      $('#mini').innerHTML = '';
      render();
      showPipeModal();
      renderPipeline();
      if (S.brake && S.brake.active) showBrake();
    }
    syncMonitor();
  }

  function setMini(on) {
    if (on === isMini()) return;
    applyMode(on);
    api('window.mini', { on }).then((s) => { S.settings = s; }).catch((e) => { applyMode(!on); toast('error', '无法切换迷你模式', e.message); });
  }

  // Borderless mini window: CSS app-region moves it on current WebView2 runtimes. Where the runtime
  // ignores app-region, the mousedown reaches the page and the host starts the move instead.
  document.getElementById('mini').addEventListener('mousedown', (e) => {
    if (e.button !== 0 || e.target.closest('button, .m-box, a, input')) return;
    api('window.drag').catch(() => {});
  });

  // ------------------------------------------------------------------ command palette
  function openPalette() {
    if ($('.palette')) return;
    const items = [
      ...PAGES.filter((p) => !p.sep).map((p) => ({ label: '前往：' + p.label, icon: p.icon, hint: '页面', run: () => go(p.id) })),
      { label: '一键强制同步', icon: 'bolt', hint: '修复', run: actions.forcesync },
      { label: '全面体检', icon: 'health', hint: '诊断', run: actions.healthRun },
      { label: '扫描同步文件夹', icon: 'search', hint: '诊断', run: () => { go('files'); runScan(); } },
      { label: '检查卡住的文件', icon: 'cloudUp', hint: '诊断', run: () => { go('pending'); runPending(); } },
      { label: '查找拖慢同步的文件夹', icon: 'layers', hint: '诊断', run: () => { go('junk'); runJunk(); } },
      { label: '错误码翻译', icon: 'search', hint: '诊断', run: () => { go('toolbox'); $('#errIn').focus(); } },
      { label: '真实同步测试', icon: 'speed', hint: '诊断', run: runSyncTest },
      { label: '测试网络', icon: 'network', hint: '诊断', run: () => { go('network'); runNet(); } },
      { label: '重启 OneDrive', icon: 'refresh', hint: '修复', run: actions.restart },
      { label: '强制重启 OneDrive', icon: 'power', hint: '修复', run: actions.forceRestart },
      { label: '重置 OneDrive', icon: 'history', hint: '修复', run: actions.reset },
      { label: '清除缓存凭据', icon: 'key', hint: '修复', run: actions.clearCreds },
      { label: '刷新 DNS 缓存', icon: 'network', hint: '修复', run: actions.flushDns },
      { label: '重启资源管理器', icon: 'window', hint: '修复', run: actions.restartExplorer },
      { label: '导出诊断报告', icon: 'report', hint: '工具', run: () => actions.report() },
      { label: '收集官方日志', icon: 'report', hint: '工具', run: actions.collectLogs },
      { label: '迷你模式', icon: 'collapse', hint: '窗口', run: () => setMini(true) },
      { label: '外观：浅色', icon: 'sun', hint: '外观', run: () => saveSetting('theme', 'light') },
      { label: '外观：深色', icon: 'moon', hint: '外观', run: () => saveSetting('theme', 'dark') },
      { label: '外观：跟随系统', icon: 'settings', hint: '外观', run: () => saveSetting('theme', 'system') },
    ];
    const m = modal(`<input placeholder="输入操作或页面名称…" id="palIn"><div class="opts" id="palOpts"></div>`);
    m.firstElementChild.classList.add('palette');
    let sel = 0, shown = items;
    const draw = () => {
      $('#palOpts', m).innerHTML = shown.map((x, i) => `<div class="opt ${i === sel ? 'sel' : ''}" data-i="${i}">${ic(x.icon)}<span>${esc(x.label)}</span><span class="hint">${esc(x.hint)}</span></div>`).join('') || '<div class="opt muted">没有匹配的操作</div>';
      const el = $('.opt.sel', m);
      el && el.scrollIntoView({ block: 'nearest' });
    };
    const runSel = (i) => { const x = shown[i]; if (x) { m.close(); x.run(); } };
    const input = $('#palIn', m);
    input.addEventListener('input', () => { const q = input.value.trim().toLowerCase(); shown = items.filter((x) => x.label.toLowerCase().includes(q) || x.hint.includes(q)); if (/(0x)?[0-9a-f]{8}/.test(q)) shown = [{ label: '翻译错误码：' + input.value.trim(), icon: 'search', hint: '诊断', run: () => lookupErrors(input.value) }, ...shown]; sel = 0; draw(); });
    input.addEventListener('keydown', (e) => {
      if (e.key === 'ArrowDown') { sel = Math.min(shown.length - 1, sel + 1); draw(); e.preventDefault(); }
      else if (e.key === 'ArrowUp') { sel = Math.max(0, sel - 1); draw(); e.preventDefault(); }
      else if (e.key === 'Enter') runSel(sel);
    });
    $('#palOpts', m).addEventListener('click', (e) => { const o = e.target.closest('.opt[data-i]'); if (o) runSel(+o.dataset.i); });
    draw();
    input.focus();
  }

  document.addEventListener('keydown', (e) => {
    if (e.ctrlKey && e.key.toLowerCase() === 'm') { e.preventDefault(); setMini(!isMini()); return; }
    if (isMini()) { if (e.key === 'F5') { e.preventDefault(); refreshStatus(); } return; }
    if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') { e.preventDefault(); openPalette(); return; }
    if (e.key === 'Escape') { const b = $$('.backdrop').pop(); if (b && !b.dataset.locked) b.close(); return; }
    if (e.key === 'F5') { e.preventDefault(); refreshStatus(); return; }
    if (e.ctrlKey && /^[1-9]$/.test(e.key)) {
      const pages = PAGES.filter((p) => !p.sep);
      const p = pages[Number(e.key) - 1];
      if (p) { e.preventDefault(); go(p.id); }
    }
  });
  $('#paletteBtn').addEventListener('click', openPalette);
  $('#reportBtn').addEventListener('click', (e) => actions.report(e.currentTarget));
  document.addEventListener('contextmenu', (e) => { if (!e.target.closest('input')) e.preventDefault(); });

  const lightQuery = window.matchMedia('(prefers-color-scheme: light)');
  let sentDark = null;
  function applySettings() {
    document.body.classList.toggle('calm', !!S.settings.reduceMotion);
    const t = S.settings.theme || 'system';
    const light = t === 'light' || (t === 'system' && lightQuery.matches);
    const changed = isLight() !== light;
    if (light) document.documentElement.dataset.theme = 'light'; else delete document.documentElement.dataset.theme;
    if (sentDark !== !light) { sentDark = !light; api('window.theme', { dark: !light }).catch(() => {}); }
    if (changed) { if (isMini()) renderMini(); else if (S.info) render(); }
  }
  lightQuery.addEventListener('change', () => { if ((S.settings.theme || 'system') === 'system') applySettings(); });

  // ------------------------------------------------------------------ boot
  (async function boot() {
    // Paint first, ask later: the window must never wait for OneDrive.
    render();
    renderMini();
    api('ui.ready').catch(() => {});
    try {
      S.info = await withTimeout(api('app.init'), 8000, '初始化');
      S.settings = S.info.settings || {};
      S.logs = S.info.log || [];
      $('#ver').textContent = 'v' + S.info.version;
      document.body.classList.toggle('mini', !!S.settings.mini);
      applySettings();
    } catch (e) {
      toast('error', '初始化失败', e.message);
      reportError(e);
    }
    render();
    renderMini();
    syncMonitor();
    refreshStatus();
    api('brake.get').then((b) => { if (b === true || !b) return; S.brake = b; if (isMini()) renderMini(); else { render(); showBrake(); } }).catch(() => {});
  })();
})();
