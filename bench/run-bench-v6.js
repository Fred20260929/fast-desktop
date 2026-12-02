'use strict';

const { spawn, execSync } = require('child_process');
const path = require('path');
const fs = require('fs');
const os = require('os');
const readline = require('readline');

const BASE_DIR = path.resolve(__dirname, '..');
const FAST_EXE = path.join(BASE_DIR, 'fast-desktop-v6.exe');
const WINFORMS_EXE = path.join(__dirname, 'TestApp.exe');
const WPF_EXE = path.join(__dirname, 'WpfTestApp.exe');

function percentile(arr, p) {
  if (!arr.length) return 0;
  const s = [...arr].sort((a, b) => a - b);
  const idx = Math.min(s.length - 1, Math.max(0, Math.ceil((p / 100) * s.length) - 1));
  return s[idx];
}

function mean(arr) {
  if (!arr.length) return 0;
  return Number((arr.reduce((a, b) => a + b, 0) / arr.length).toFixed(2));
}

function normStr(s) {
  return String(s || '').replace(/\s+/g, '').replace(/[:：]/g, '').toLowerCase();
}

function hasText(lines, needle) {
  const n = normStr(needle);
  return (lines || []).some((l) => normStr(l.text).indexOf(n) >= 0);
}

function findBrowserExe() {
  const cands = [
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    'C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe',
  ];
  for (const p of cands) {
    if (fs.existsSync(p)) return p;
  }
  return null;
}

class McpClient {
  constructor(exePath) {
    this.exePath = exePath;
    this.proc = null;
    this.pending = new Map();
    this.nextId = 1;
    this.stderr = '';
    this.exited = false;
  }

  async start() {
    const t0 = Date.now();
    this.proc = spawn(this.exePath, ['--v6'], { stdio: ['pipe', 'pipe', 'pipe'] });
    this.proc.stderr.on('data', (d) => { this.stderr += d.toString(); });
    this.proc.on('exit', (code) => {
      this.exited = true;
      for (const [, p] of this.pending.entries()) {
        p.reject(new Error(`fast-desktop-v6 exited early (code=${code})`));
      }
      this.pending.clear();
    });

    const rl = readline.createInterface({ input: this.proc.stdout, crlfDelay: Infinity });
    rl.on('line', (line) => {
      const t = line.trim();
      if (!t) return;
      let msg;
      try { msg = JSON.parse(t); } catch { return; }
      if (msg.id !== undefined && msg.id !== null && this.pending.has(msg.id)) {
        const { resolve, reject } = this.pending.get(msg.id);
        this.pending.delete(msg.id);
        if (msg.error) reject(new Error(msg.error.message || JSON.stringify(msg.error)));
        else resolve(msg.result);
      }
    });

    const init = await this.rpc('initialize', {});
    const coldStartMs = Date.now() - t0;
    this.notify('notifications/initialized', {});
    const list = await this.rpc('tools/list', {});
    return { coldStartMs, serverInfo: init.serverInfo, tools: list.tools || [] };
  }

  notify(method, params) {
    if (!this.proc || this.exited) return;
    this.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', method, params }) + '\n');
  }

  rpc(method, params) {
    return new Promise((resolve, reject) => {
      if (!this.proc || this.exited) return reject(new Error('Process not running'));
      const id = this.nextId++;
      const tmr = setTimeout(() => {
        if (this.pending.has(id)) {
          this.pending.delete(id);
          reject(new Error(`RPC timeout (15s) on id=${id} method=${method} params=${JSON.stringify(params).slice(0, 180)}`));
        }
      }, 15000);
      this.pending.set(id, {
        resolve: (v) => { clearTimeout(tmr); resolve(v); },
        reject: (e) => { clearTimeout(tmr); reject(e); },
      });
      this.proc.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
    });
  }

  async callTool(name, args) {
    const t0 = Date.now();
    const res = await this.rpc('tools/call', { name, arguments: args || {} });
    const wallMs = Date.now() - t0;
    const rawText = (res.content && res.content[0] && res.content[0].text) || '{}';
    const data = JSON.parse(rawText);
    return { wallMs, data, isError: !!res.isError, rawLen: rawText.length };
  }

  async stop() {
    if (!this.proc || this.exited) return;
    try { this.proc.stdin.end(); } catch {}
    await new Promise((r) => setTimeout(r, 150));
    if (!this.exited) {
      try { this.proc.kill(); } catch {}
    }
  }
}

function startGuiApp(exePath, name) {
  return new Promise((resolve, reject) => {
    const child = spawn(exePath, [], { stdio: ['pipe', 'pipe', 'pipe'] });
    let buf = '';
    let errBuf = '';
    const timer = setTimeout(() => {
      try { child.kill(); } catch {}
      reject(new Error(`${name} startup timeout. stderr=${errBuf}`));
    }, 8000);
    child.stderr.on('data', (d) => { errBuf += d.toString(); });
    child.stdout.on('data', (d) => {
      buf += d.toString();
      const idx = buf.indexOf('\n');
      if (idx >= 0) {
        clearTimeout(timer);
        const info = JSON.parse(buf.slice(0, idx).trim());
        resolve({ child, ...info });
      }
    });
    child.on('exit', (code) => {
      clearTimeout(timer);
      if (!buf.includes('\n')) reject(new Error(`${name} exited early code=${code} stderr=${errBuf}`));
    });
  });
}

async function stopGuiApp(app) {
  if (!app || !app.child || app.child.killed) return;
  try { app.child.stdin.write('quit\n'); } catch {}
  await new Promise((r) => setTimeout(r, 120));
  try { if (!app.child.killed) app.child.kill(); } catch {}
}

(async () => {
  const client = new McpClient(FAST_EXE);
  let winApp = null;
  let wpfApp = null;
  let cdpProc = null;
  const cpPath = path.join(__dirname, 'cp-v6.json');
  const tplPath = path.join(__dirname, 'tpl-gear-v6.png');
  const cdpTmpDir = path.join(os.tmpdir(), 'fast-desktop-v6-cdp-profile-' + Date.now());
  const cdpHtmlPath = path.join(__dirname, 'cdp-test-v6.html');
  for (const p of [cpPath, tplPath, cdpHtmlPath]) {
    if (fs.existsSync(p)) try { fs.unlinkSync(p); } catch {}
  }

  const report = {
    startedAt: new Date().toISOString(),
    version: '6.0.0',
    tests: {},
  };

  try {
    // Test 1: Handshake & 20 tools
    console.error('[BENCH] starting test1_handshake');
    const t1 = await client.start();
    console.error('[BENCH] test1 done:', t1.coldStartMs + 'ms tools=' + t1.tools.length);
    report.tests.test1_handshake = {
      coldStartMs: t1.coldStartMs,
      serverInfo: t1.serverInfo,
      toolCount: t1.tools.length,
      tools: t1.tools.map((t) => t.name),
      pass: t1.coldStartMs <= 160 && t1.tools.length === 20 && t1.serverInfo && t1.serverInfo.version === '6.0.0',
    };

    winApp = await startGuiApp(WINFORMS_EXE, 'TestApp');
    wpfApp = await startGuiApp(WPF_EXE, 'WpfTestApp');
    const hwnd = winApp.hwnd;
    const wpfHwnd = wpfApp.hwnd;
    await new Promise((r) => setTimeout(r, 150));

    // Test 2: WinForms UIA3 + Win32 ultra fast path (30 rounds)
    console.error('[BENCH] starting test2_winforms_uia_ultra');
    await client.callTool('fast_wake_window', { hwnd });
    const treeRes = await client.callTool('fast_uia_tree', { hwnd, interactiveOnly: true });
    const warmTreeRes = await client.callTool('fast_uia_tree', { hwnd, interactiveOnly: true });
    const wfLat = [];
    let wfOk = 0;
    for (let i = 0; i < 30; i++) {
      const val = `V5_WF_${i}`;
      const r1 = await client.callTool('fast_uia_action', { hwnd, action: 'set_value', automationId: 'NoteInput', value: val });
      const r2 = await client.callTool('fast_uia_action', { hwnd, action: 'click', automationId: 'ApplyAction' });
      const r3 = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'StatusLabel' });
      wfLat.push(r1.wallMs, r2.wallMs, r3.wallMs);
      if (r1.data.ok && r2.data.ok && r3.data.value === `APPLIED:${val}`) wfOk++;
    }
    const tog = await client.callTool('fast_uia_action', { hwnd, action: 'toggle', automationId: 'AutoSyncCheck' });
    report.tests.test2_winforms_uia_ultra = {
      treeCount: treeRes.data.count,
      coldTreeElapsedMs: treeRes.data.elapsedMs,
      warmTreeElapsedMs: warmTreeRes.data.elapsedMs,
      rounds: 30,
      correctCount: wfOk,
      toggleState: tog.data.value,
      p50Ms: percentile(wfLat, 50),
      p95Ms: percentile(wfLat, 95),
      meanMs: mean(wfLat),
      pass: treeRes.data.elapsedMs <= 140 && warmTreeRes.data.elapsedMs <= 35 && wfOk === 30 && tog.data.value === 'On' && percentile(wfLat, 50) <= 4 && percentile(wfLat, 95) <= 10,
    };

    // Test 3: Real WPF windowless UIA 3.0 COM (20 rounds + select/toggle)
    console.error('[BENCH] starting test3_wpf_windowless_uia3');
    await client.callTool('fast_wake_window', { hwnd: wpfHwnd });
    const wpfTree = await client.callTool('fast_uia_tree', { hwnd: wpfHwnd, interactiveOnly: true });
    const wpfChildNativeHwnds = (wpfTree.data.elements || []).map((e) => e.nativeHwnd || 0);
    const allZeroNativeHwnd = wpfChildNativeHwnds.length > 0 && wpfChildNativeHwnds.every((x) => x === 0);
    const wpfLat = [];
    let wpfOk = 0;
    for (let i = 0; i < 20; i++) {
      const val = `V5_WPF_${i}`;
      const r1 = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'set_value', automationId: 'WpfInput', value: val });
      const r2 = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'click', automationId: 'WpfApplyBtn' });
      const r3 = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'get_value', automationId: 'WpfStatus' });
      wpfLat.push(r1.wallMs, r2.wallMs, r3.wallMs);
      if (r1.data.ok && r2.data.ok && r3.data.value === `WPF_APPLIED:${val}`) wpfOk++;
    }
    const wpfSel = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'select', name: 'Item Beta', exact: true });
    const wpfChk = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'toggle', automationId: 'WpfCheck' });
    report.tests.test3_wpf_windowless_uia3 = {
      treeCount: wpfTree.data.count,
      treeElapsedMs: wpfTree.data.elapsedMs,
      allZeroNativeHwnd,
      rounds: 20,
      correctCount: wpfOk,
      selectOk: !!wpfSel.data.ok,
      toggleState: wpfChk.data.value,
      p50Ms: percentile(wpfLat, 50),
      p95Ms: percentile(wpfLat, 95),
      meanMs: mean(wpfLat),
      pass: wpfTree.data.elapsedMs <= 60 && allZeroNativeHwnd && wpfOk === 20 && wpfSel.data.ok && wpfChk.data.value === 'On' && percentile(wpfLat, 50) <= 12,
    };

    // Test 4: Real Windows Notepad 5KB payload roundtrip
    console.error('[BENCH] starting test4_real_notepad_win32');
    const tNp0 = Date.now();
    const npLaunch = await client.callTool('fast_launch', { path: 'C:\\Windows\\system32\\notepad.exe', waitReady: true, waitMs: 4000 });
    const npHwnd = npLaunch.data.hwnd;
    const npLines = [];
    for (let i = 0; i < 90; i++) npLines.push(`Line ${i}: 整机极速桌面自动化测试 V5_OK_${i}`);
    const payload5kb = npLines.join('\r\n');
    await client.callTool('fast_uia_action', { hwnd: npHwnd, action: 'set_value', automationId: '15', controlType: 'Document', value: payload5kb });
    const npRead = await client.callTool('fast_uia_action', { hwnd: npHwnd, action: 'get_value', automationId: '15', controlType: 'Document' });
    const exactMatch5kb = npRead.data.value === payload5kb;
    await client.callTool('fast_uia_action', { hwnd: npHwnd, action: 'set_value', automationId: '15', controlType: 'Document', value: '' });
    await client.callTool('fast_run_steps', {
      hwnd: npHwnd,
      steps: [
        { op: 'close' },
        { op: 'wait_window_gone', timeoutMs: 2500 },
      ],
    });
    const npWallMs = Date.now() - tNp0;
    report.tests.test4_real_notepad_win32 = {
      hwnd: npHwnd,
      payloadBytes: Buffer.byteLength(payload5kb, 'utf8'),
      exactMatch5kb,
      totalWallMs: npWallMs,
      pass: npHwnd > 0 && exactMatch5kb && npWallMs <= 800,
    };

    // Test 5: Cold OCR vs Custom ROI vs Frame-Hash Cache & Auto-Invalidation
    console.error('[BENCH] starting test5_ocr_ultra_and_roi');
    await client.callTool('fast_wake_window', { hwnd });
    await client.callTool('fast_system_health', { action: 'reset_caches' });
    const modes = ['none', 'upscale2x', 'auto'];
    const ocrComp = {};
    for (const mode of modes) {
      const lats = [];
      let lightHits = 0;
      let darkHits = 0;
      for (let i = 0; i < 5; i++) {
        const lRes = await client.callTool('fast_ocr_window', { hwnd, region: 'left', lang: 'zh-Hant-TW', enhance: mode, noCache: true });
        lats.push(lRes.wallMs);
        if (hasText(lRes.data.lines, '檔案傳輸') && hasText(lRes.data.lines, '傳送')) lightHits++;

        const rRes = await client.callTool('fast_ocr_window', { hwnd, region: 'right', lang: 'zh-Hans-CN', enhance: mode, noCache: true });
        lats.push(rRes.wallMs);
        if (hasText(rRes.data.lines, '确认导出') && hasText(rRes.data.lines, 'Save Report')) darkHits++;
      }
      ocrComp[mode] = {
        lightAccuracy: `${lightHits}/5`,
        darkAccuracy: `${darkHits}/5`,
        p50Ms: percentile(lats, 50),
        p95Ms: percentile(lats, 95),
        meanMs: mean(lats),
      };
    }

    const narrowLats = [];
    const narrowOcrLats = [];
    let narrowHits = 0;
    for (let i = 0; i < 5; i++) {
      const nRes = await client.callTool('fast_ocr_window', { hwnd, roi: [0.0, 0.28, 0.48, 0.30], lang: 'zh-Hant-TW', enhance: 'auto', noCache: true });
      narrowLats.push(nRes.wallMs);
      narrowOcrLats.push(nRes.data.ocrMs || 0);
      if (hasText(nRes.data.lines, '檔案傳輸')) narrowHits++;
    }

    await client.callTool('fast_ocr_window', { hwnd, region: 'left', lang: 'zh-Hans-CN', enhance: 'auto', noCache: false });
    const cacheHitLats = [];
    let allCacheHits = true;
    let cachedOcrMaxMs = 0;
    let captureSource = '';
    for (let i = 0; i < 6; i++) {
      const cRes = await client.callTool('fast_ocr_window', { hwnd, region: 'left', lang: 'zh-Hans-CN', enhance: 'auto', noCache: false });
      cacheHitLats.push(cRes.wallMs);
      if (!cRes.data.cacheHit) allCacheHits = false;
      if ((cRes.data.ocrMs || 0) > cachedOcrMaxMs) cachedOcrMaxMs = cRes.data.ocrMs || 0;
      if (cRes.data.captureSource) captureSource = cRes.data.captureSource;
    }
    const isBitBlt = captureSource === 'bitblt';
    const narrowRoiOcrP50Ms = percentile(narrowOcrLats, 50);

    await client.callTool('fast_uia_action', { hwnd, action: 'set_value', automationId: 'NoteInput', value: 'DYN:8842' });
    await client.callTool('fast_uia_action', { hwnd, action: 'click', automationId: 'ApplyAction' });
    await new Promise((r) => setTimeout(r, 40));
    const afterMut = await client.callTool('fast_ocr_window', { hwnd, region: 'left', lang: 'zh-Hans-CN', enhance: 'auto', noCache: false });
    const invalidatedAndReadNew = afterMut.data.cacheHit === false && hasText(afterMut.data.lines, '动态状态') && hasText(afterMut.data.lines, '8842');

    report.tests.test5_ocr_ultra_and_roi = {
      captureSource,
      coldComparison: ocrComp,
      narrowRoiHits: `${narrowHits}/5`,
      narrowRoiP50Ms: percentile(narrowLats, 50),
      narrowRoiOcrP50Ms,
      cachedP50Ms: percentile(cacheHitLats, 50),
      cachedOcrMaxMs,
      allCacheHits,
      invalidatedAndReadNew,
      pass:
        ocrComp.auto.lightAccuracy === '5/5' &&
        ocrComp.auto.darkAccuracy === '5/5' &&
        ocrComp.auto.p50Ms <= (isBitBlt ? 38 : 55) &&
        narrowHits === 5 &&
        narrowRoiOcrP50Ms <= 22 &&
        percentile(narrowLats, 50) <= (isBitBlt ? 28 : 40) &&
        allCacheHits &&
        cachedOcrMaxMs === 0 &&
        percentile(cacheHitLats, 50) <= (isBitBlt ? 4 : 22) &&
        invalidatedAndReadNew,
    };

    // Test 6: One-turn fast_snapshot
    console.error('[BENCH] starting test6_snapshot_one_turn');
    const snapWf = await client.callTool('fast_snapshot', { hwnd, compact: true });
    const snapWpf = await client.callTool('fast_snapshot', { hwnd: wpfHwnd, compact: true });
    const snapWithOcr = await client.callTool('fast_snapshot', { hwnd, includeOcr: true, region: 'left', lang: 'zh-Hant-TW', noCache: true, compact: true });
    report.tests.test6_snapshot_one_turn = {
      captureSource,
      wfWallMs: snapWf.wallMs,
      wfPayloadBytes: snapWf.rawLen,
      wfOcrUsed: snapWf.data.ocrUsed,
      wfContentUiaCount: snapWf.data.contentUiaCount,
      wpfWallMs: snapWpf.wallMs,
      wpfPayloadBytes: snapWpf.rawLen,
      wpfOcrUsed: snapWpf.data.ocrUsed,
      wpfContentUiaCount: snapWpf.data.contentUiaCount,
      withOcrWallMs: snapWithOcr.wallMs,
      withOcrLines: (snapWithOcr.data.ocrLines || []).length,
      pass:
        snapWf.wallMs <= 38 &&
        snapWf.data.ocrUsed === false &&
        snapWf.rawLen < 4096 &&
        snapWpf.wallMs <= 42 &&
        snapWpf.data.ocrUsed === false &&
        snapWpf.rawLen < 4096 &&
        snapWithOcr.wallMs <= (isBitBlt ? 60 : 80) &&
        snapWithOcr.data.ocrUsed === true &&
        (snapWithOcr.data.ocrLines || []).length > 0,
    };

    // Test 7: fast_run_steps v5 cross-app variables, branching, loop, pixel/color, checkpoint & negative gate
    console.error('[BENCH] starting test7_micro_workflow_v5');
    const t7Pos = await client.callTool('fast_run_steps', {
      hwnd: wpfHwnd,
      preserveClipboard: true,
      compact: true,
      steps: [
        { op: 'uia_set_value', automationId: 'WpfInput', value: 'CROSS_42' },
        { op: 'uia_click', automationId: 'WpfApplyBtn' },
        { op: 'uia_get_value', automationId: 'WpfStatus', saveAs: 'wpfVal' },
        { op: 'wake', hwnd },
        { op: 'uia_set_value', automationId: 'NoteInput', value: 'FROM_{{wpfVal}}' },
        { op: 'uia_click', automationId: 'ApplyAction' },
        {
          op: 'if_uia',
          automationId: 'StatusLabel',
          then: [{ op: 'uia_get_value', automationId: 'StatusLabel', saveAs: 'wfOut' }],
          else: [{ op: 'clipboard_set', text: 'FAIL_BRANCH', saveAs: 'wfOut' }],
        },
        {
          op: 'repeat',
          count: 5,
          steps: [{ op: 'uia_get_value', automationId: 'StatusLabel', saveAs: 'loopLast' }],
        },
        { op: 'find_color', region: 'right', hex: '#3B82F6', tolerance: 20, saveAs: 'bluePos' },
        { op: 'get_pixel', rx: 750, ry: 440, saveAs: 'statusHex' },
        { op: 'checkpoint_save', path: cpPath },
        { op: 'checkpoint_load', path: cpPath },
      ],
    });
    const negBatch = await client.callTool('fast_run_steps', {
      hwnd,
      stopOnError: true,
      steps: [
        { op: 'assert_text', region: 'left', text: '不存在的安全拦截词_999', lang: 'zh-Hant-TW', noCache: true },
        { op: 'uia_set_value', automationId: 'NoteInput', value: 'SHOULD_NOT_WRITE' },
      ],
    });
    const afterNeg = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'NoteInput' });

    report.tests.test7_micro_workflow_v5 = {
      ok: t7Pos.data.ok,
      wallMs: t7Pos.wallMs,
      internalMs: t7Pos.data.elapsedMs,
      completedSteps: t7Pos.data.completedSteps,
      vars: t7Pos.data.vars,
      checkpointExists: fs.existsSync(cpPath),
      negativeAborted: negBatch.data.ok === false && negBatch.data.completedSteps === 1,
      noteUnchanged: afterNeg.data.value === 'FROM_WPF_APPLIED:CROSS_42',
      pass:
        t7Pos.data.ok === true &&
        t7Pos.wallMs <= 500 &&
        t7Pos.data.vars &&
        t7Pos.data.vars.wfOut === 'APPLIED:FROM_WPF_APPLIED:CROSS_42' &&
        fs.existsSync(cpPath) &&
        negBatch.data.ok === false &&
        negBatch.data.completedSteps === 1 &&
        afterNeg.data.value === 'FROM_WPF_APPLIED:CROSS_42',
    };

    // Test 8: Native Win32 clipboard (Unicode/Emoji + 100KB + CF_HDROP + clear) & blocked hotkey
    console.error('[BENCH] starting test8_clipboard_and_input');
    const emojiText = '你好🚀Windows整机极速Clipboard_V5!';
    await client.callTool('fast_clipboard', { action: 'set', text: emojiText });
    const clipGet1 = await client.callTool('fast_clipboard', { action: 'get' });

    const smallText = 'NormalClip_1KB_'.repeat(64);
    const smallLats = [];
    let smallExact = true;
    for (let i = 0; i < 5; i++) {
      const ss = await client.callTool('fast_clipboard', { action: 'set', text: smallText });
      const sg = await client.callTool('fast_clipboard', { action: 'get' });
      smallLats.push(ss.wallMs, sg.wallMs);
      if (!ss.data.ok || sg.data.text !== smallText) smallExact = false;
    }

    const bigText = 'A中B文C'.repeat(20000);
    const bigLats = [];
    const bigIntLats = [];
    let bigExact = true;
    for (let i = 0; i < 5; i++) {
      const cs = await client.callTool('fast_clipboard', { action: 'set', text: bigText });
      const cg = await client.callTool('fast_clipboard', { action: 'get' });
      bigLats.push(cs.wallMs, cg.wallMs);
      bigIntLats.push(cs.data.elapsedMs || 0, cg.data.elapsedMs || 0);
      if (!cs.data.ok || cg.data.text !== bigText) bigExact = false;
    }

    await client.callTool('fast_clipboard', { action: 'set_files', paths: [FAST_EXE, cpPath] });
    const clipFiles = await client.callTool('fast_clipboard', { action: 'get' });
    await client.callTool('fast_clipboard', { action: 'clear' });
    const clipAfterClear = await client.callTool('fast_clipboard', { action: 'get' });
    const blockedHotkey = await client.callTool('fast_input', { action: 'hotkey', combo: 'alt+f4', force: false });

    report.tests.test8_clipboard_and_input = {
      emojiMatch: clipGet1.data.text === emojiText,
      smallExact,
      smallP50Ms: percentile(smallLats, 50),
      bigCharLength: bigText.length,
      bigExact,
      bigInternalP50Ms: percentile(bigIntLats, 50),
      bigP50Ms: percentile(bigLats, 50),
      cfHdropFiles: clipFiles.data.files ? clipFiles.data.files.length : 0,
      clearedOk: clipAfterClear.data.hasText === false,
      blockedUnsafeHotkey: blockedHotkey.data.ok === false,
      pass:
        clipGet1.data.text === emojiText &&
        smallExact &&
        percentile(smallLats, 50) <= 2 &&
        bigExact &&
        percentile(bigIntLats, 50) <= 2 &&
        percentile(bigLats, 50) <= 6 &&
        clipFiles.data.files &&
        clipFiles.data.files.length === 2 &&
        clipAfterClear.data.hasText === false &&
        blockedHotkey.data.ok === false,
    };

    // Test 9: Hung window resilience + focus steal recovery
    console.error('[BENCH] starting test9_hung_app_and_focus_resilience');
    await client.callTool('fast_wake_window', { hwnd });
    await client.callTool('fast_uia_action', { hwnd, action: 'click', automationId: 'FreezeBtn' });
    await new Promise((r) => setTimeout(r, 120));

    const hungCall = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'StatusLabel' });
    const wpfDuringFreeze = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'get_value', automationId: 'WpfStatus' });

    await new Promise((r) => setTimeout(r, 3300));
    await client.callTool('fast_uia_action', { hwnd, action: 'set_value', automationId: 'NoteInput', value: 'RESET_BADGE' });
    await client.callTool('fast_uia_action', { hwnd, action: 'click', automationId: 'ApplyAction' });
    const recoveredRead = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'StatusLabel' });

    await client.callTool('fast_wake_window', { hwnd: wpfHwnd, foreground: true });
    const wakeBack = await client.callTool('fast_wake_window', { hwnd, foreground: true });

    report.tests.test9_hung_app_and_focus_resilience = {
      hungCallReturnedFast: hungCall.wallMs <= 3500 && hungCall.data.ok === false,
      hungCallMs: hungCall.wallMs,
      wpfDuringFreezeOk: wpfDuringFreeze.data.ok === true,
      wpfDuringFreezeMs: wpfDuringFreeze.wallMs,
      recoveredOk: recoveredRead.data.value === 'APPLIED:RESET_BADGE',
      focusRecovered: wakeBack.data.focused === true,
      pass:
        hungCall.wallMs <= 3500 &&
        hungCall.data.ok === false &&
        wpfDuringFreeze.data.ok === true &&
        wpfDuringFreeze.wallMs <= 15 &&
        recoveredRead.data.value === 'APPLIED:RESET_BADGE' &&
        wakeBack.data.focused === true,
    };

    // Test 11: Pure memory unsafe ZNCC Template/Icon Matching (no text)
    console.error('[BENCH] starting test11_template_icon_matching');
    await client.callTool('fast_wake_window', { hwnd });
    await new Promise((r) => setTimeout(r, 60));
    const capTpl = await client.callTool('fast_capture_template', {
      hwnd,
      rx: winApp.iconRx,
      ry: winApp.iconRy,
      width: winApp.iconW,
      height: winApp.iconH,
      savePath: tplPath,
    });
    const tplLats = [];
    let tplHits = 0;
    let minScore = 1.0;
    for (let i = 0; i < 6; i++) {
      const f = await client.callTool('fast_find_template', {
        hwnd,
        templatePath: tplPath,
        region: 'left',
        threshold: 0.90,
      });
      tplLats.push(f.wallMs);
      if (f.data.found) tplHits++;
      if ((f.data.score || 0) < minScore) minScore = f.data.score || 0;
    }
    const tplClick = await client.callTool('fast_find_template', {
      hwnd,
      templatePath: tplPath,
      region: 'left',
      threshold: 0.90,
      click: true,
    });
    const afterTplClick = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'StatusLabel' });
    const tplNeg = await client.callTool('fast_find_template', {
      hwnd,
      templatePath: tplPath,
      region: 'right',
      threshold: 0.85,
    });
    const expectedCx = 80 + winApp.iconRx + Math.floor(winApp.iconW / 2);
    const expectedCy = 80 + winApp.iconRy + Math.floor(winApp.iconH / 2);
    const exactCoordMatched =
      Math.abs((tplClick.data.cx || 0) - expectedCx) <= 1 &&
      Math.abs((tplClick.data.cy || 0) - expectedCy) <= 1;
    const clickVerified = afterTplClick.data.value === 'ICON_CLICK:GEAR_TOOL';

    report.tests.test11_template_icon_matching = {
      capturedSize: `${capTpl.data.width}x${capTpl.data.height}`,
      captureMs: capTpl.wallMs,
      hits: `${tplHits}/6`,
      minScore,
      p50Ms: percentile(tplLats, 50),
      p95Ms: percentile(tplLats, 95),
      expectedCenter: [expectedCx, expectedCy],
      foundCenter: [tplClick.data.cx, tplClick.data.cy],
      exactCoordMatched,
      clickVerified,
      inputModeUsed: tplClick.data.inputModeUsed,
      stoleFocus: tplClick.data.stoleFocus,
      movedMouse: tplClick.data.movedMouse,
      clickScore: tplClick.data.score,
      negativeNotFound: tplNeg.data.found === false,
      negativeScore: tplNeg.data.score,
      pass:
        capTpl.data.ok === true &&
        fs.existsSync(tplPath) &&
        tplHits === 6 &&
        minScore >= 0.90 &&
        percentile(tplLats, 50) <= 25 &&
        exactCoordMatched &&
        clickVerified &&
        tplClick.data.inputModeUsed === 'background' &&
        tplClick.data.movedMouse === false &&
        tplClick.data.stoleFocus === false &&
        tplNeg.data.found === false,
    };

    // Test 12: Live Read-Only Probes on Real Third-Party Apps (Antigravity, WeChatAppEx, Weixin)
    console.error('[BENCH] starting test12_thirdparty_live_readonly');
    const winList = (await client.callTool('fast_list_windows', { includeHidden: false })).data.windows || [];
    const pickLargest = (pred) => {
      const cands = winList.filter(pred);
      cands.sort((a, b) => (b.width * b.height) - (a.width * a.height));
      return cands[0] || null;
    };

    const agWin = pickLargest((w) => normStr(w.processName) === 'antigravity' && w.width >= 600 && w.height >= 400);
    const wxAppWin = pickLargest((w) => normStr(w.processName) === 'wechatappex' && w.width >= 300 && w.height >= 300);
    const wxWin = pickLargest((w) => normStr(w.processName) === 'weixin' && w.title === '微信' && w.width >= 400 && w.height >= 400);

    let agRes = { present: false, pass: true };
    if (agWin) {
      const s = await client.callTool('fast_snapshot', { hwnd: agWin.hwnd, compact: true, maxNodes: 60 });
      agRes = {
        present: true,
        hwnd: agWin.hwnd,
        title: agWin.title,
        className: agWin.className,
        scanMode: s.data.uiaScanMode,
        uiaCount: s.data.uiaCount,
        uiaElapsedMs: s.data.uiaElapsedMs,
        totalWallMs: s.wallMs,
        pass: s.data.ok === true && s.data.uiaScanMode === 'bounded_bfs' && s.data.uiaCount >= 3 && s.data.uiaElapsedMs <= 350,
      };
    }

    let wxAppRes = { present: false, pass: true };
    if (wxAppWin) {
      const s = await client.callTool('fast_snapshot', { hwnd: wxAppWin.hwnd, compact: true });
      wxAppRes = {
        present: true,
        hwnd: wxAppWin.hwnd,
        title: wxAppWin.title,
        uiaCount: s.data.uiaCount,
        contentUiaCount: s.data.contentUiaCount,
        ocrUsed: s.data.ocrUsed,
        ocrReason: s.data.ocrReason || '',
        ocrEnhanceUsed: s.data.ocrEnhanceUsed || '',
        ocrLinesCount: (s.data.ocrLines || []).length,
        wallMs: s.wallMs,
        pass: s.data.ok === true && s.data.ocrUsed === true && (s.data.ocrLines || []).length > 0,
      };
    }

    let wxRes = { present: false, pass: true };
    if (wxWin) {
      const s = await client.callTool('fast_snapshot', { hwnd: wxWin.hwnd, compact: true, lang: 'zh-Hant-TW' });
      wxRes = {
        present: true,
        hwnd: wxWin.hwnd,
        size: `${wxWin.width}x${wxWin.height}`,
        uiaCount: s.data.uiaCount,
        ocrUsed: s.data.ocrUsed,
        ocrEnhanceUsed: s.data.ocrEnhanceUsed || '',
        ocrLinesCount: (s.data.ocrLines || []).length,
        sampleLines: (s.data.ocrLines || []).slice(0, 5).map((l) => l.text),
        wallMs: s.wallMs,
        pass: s.data.ok === true && s.data.ocrUsed === true && s.data.ocrEnhanceUsed !== 'none' && (s.data.ocrLines || []).length > 0,
      };
    }

    report.tests.test12_thirdparty_live_readonly = {
      antigravity: agRes,
      wechatAppEx: wxAppRes,
      weixin: wxRes,
      pass: agRes.pass && wxAppRes.pass && wxRes.pass,
    };

    // Test 13: Universal Zero-Dep CDP Bridge (Isolated Headless Edge on Port 19229)
    console.error('[BENCH] starting test13_universal_cdp_bridge');
    const browserExe = findBrowserExe();
    if (!browserExe) {
      throw new Error('Neither msedge.exe nor chrome.exe found on system for isolated CDP test');
    }
    fs.mkdirSync(cdpTmpDir, { recursive: true });
    fs.writeFileSync(
      cdpHtmlPath,
      '<!doctype html><html><meta charset="utf-8"><title>FastDesktopV6CdpBench</title><body>' +
      '<input id="inp" type="text" /><button id="btn" onclick="document.getElementById(\'out\').textContent=\'CDP_ACK:\'+document.getElementById(\'inp\').value">Submit</button>' +
      '<div id="out">IDLE</div></body></html>',
      'utf8'
    );
    const cdpFileUrl = 'file:///' + cdpHtmlPath.replace(/\\/g, '/');
    cdpProc = spawn(browserExe, [
      '--headless=new',
      '--disable-gpu',
      '--no-first-run',
      '--no-default-browser-check',
      '--disable-extensions',
      '--remote-debugging-port=19229',
      `--user-data-dir=${cdpTmpDir}`,
      '--window-size=900,600',
      cdpFileUrl,
    ], { stdio: 'ignore' });

    let disc = null;
    for (let attempt = 0; attempt < 25; attempt++) {
      await new Promise((r) => setTimeout(r, 150));
      const d = await client.callTool('fast_cdp', { action: 'discover', ports: [19229], discoverTimeoutMs: 120 });
      if (d.data.ok && d.data.count > 0 && d.data.targets.some((t) => (t.url || '').includes('cdp-test-v6'))) {
        disc = d;
        break;
      }
    }
    if (!disc) throw new Error('Isolated Edge CDP target did not appear on port 19229 within timeout');

    const dq = await client.callTool('fast_cdp', { action: 'dom_query', port: 19229, urlContains: 'cdp-test-v6' });
    const cdpLats = [];
    let cdpMatched = 0;
    for (let i = 0; i < 5; i++) {
      const val = `CDP_V6_${i}`;
      const f = await client.callTool('fast_cdp', { action: 'dom_fill', port: 19229, urlContains: 'cdp-test-v6', selector: '#inp', value: val });
      const c = await client.callTool('fast_cdp', { action: 'dom_click', port: 19229, urlContains: 'cdp-test-v6', selector: '#btn' });
      const e = await client.callTool('fast_cdp', { action: 'eval', port: 19229, urlContains: 'cdp-test-v6', expression: "document.getElementById('out').textContent" });
      cdpLats.push(f.wallMs, c.wallMs, e.wallMs);
      if (f.data.ok && c.data.ok && e.data.value === `CDP_ACK:${val}`) cdpMatched++;
    }
    const cdpSteps = await client.callTool('fast_run_steps', {
      compact: true,
      steps: [
        { op: 'cdp_fill', port: 19229, urlContains: 'cdp-test-v6', selector: '#inp', value: 'BATCH_99' },
        { op: 'cdp_click', port: 19229, urlContains: 'cdp-test-v6', selector: '#btn' },
        { op: 'cdp_eval', port: 19229, urlContains: 'cdp-test-v6', expression: "document.getElementById('out').textContent", saveAs: 'cdpOut' },
      ],
    });

    report.tests.test13_universal_cdp_bridge = {
      browserUsed: path.basename(browserExe),
      discoverWallMs: disc.wallMs,
      discoveredTargets: disc.data.count,
      domQueryCount: dq.data.value && dq.data.value.count,
      rounds: 5,
      matchedCount: cdpMatched,
      opP50Ms: percentile(cdpLats, 50),
      opP95Ms: percentile(cdpLats, 95),
      batchVars: cdpSteps.data.vars,
      batchWallMs: cdpSteps.wallMs,
      pass:
        disc.data.count >= 1 &&
        (dq.data.value && dq.data.value.count >= 2) &&
        cdpMatched === 5 &&
        percentile(cdpLats, 50) <= 30 &&
        cdpSteps.data.vars && cdpSteps.data.vars.cdpOut === 'CDP_ACK:BATCH_99',
    };

    // Close isolated CDP browser cleanly before soak test
    await client.callTool('fast_system_health', { action: 'reset_caches' });
    try {
      execSync(`powershell -NoProfile -Command "Get-CimInstance Win32_Process -Filter \\"Name='msedge.exe' OR Name='chrome.exe'\\" | Where-Object { \\$_.CommandLine -match 'fast-desktop-v6-cdp-profile' } | ForEach-Object { Stop-Process -Id \\$_.ProcessId -Force -ErrorAction SilentlyContinue }"`, { stdio: 'ignore' });
    } catch {}
    cdpProc = null;

    // Test 14: Universal COM / WPS / CAD / Office Automation Bridge
    console.error('[BENCH] starting test14_com_automation_bridge');
    const comDetect = await client.callTool('fast_com', { action: 'detect' });
    const reqRegistered = ['KWPS.Application', 'KET.Application', 'KWPP.Application', 'AutoCAD.Application', 'SldWorks.Application', 'Shell.Application', 'Scripting.FileSystemObject'];
    const regMap = {};
    for (const item of (comDetect.data.items || [])) {
      regMap[item.progId] = !!item.registered;
    }
    const allReqRegistered = reqRegistered.every((k) => regMap[k] === true);

    const comLats = [];
    let comCallOk = 0;
    for (let i = 0; i < 5; i++) {
      const c1 = await client.callTool('fast_com', {
        action: 'call',
        progId: 'Scripting.FileSystemObject',
        path: 'GetAbsolutePathName',
        args: ['C:\\Windows\\System32'],
        createIfNotRunning: true,
      });
      const c2 = await client.callTool('fast_com', {
        action: 'call',
        progId: 'Shell.Application',
        path: 'Windows.Count',
        createIfNotRunning: true,
      });
      comLats.push(c1.wallMs, c2.wallMs);
      if (c1.data.ok && String(c1.data.value).toLowerCase() === 'c:\\windows\\system32' && c2.data.ok && typeof c2.data.value === 'number') {
        comCallOk++;
      }
    }
    report.tests.test14_com_automation_bridge = {
      detectWallMs: comDetect.wallMs,
      registeredCount: comDetect.data.registeredCount,
      runningCount: comDetect.data.runningCount,
      allReqRegistered,
      comCallCorrect: `${comCallOk}/5`,
      p50Ms: percentile(comLats, 50),
      p95Ms: percentile(comLats, 95),
      pass: comDetect.wallMs <= 120 && allReqRegistered && comCallOk === 5 && percentile(comLats, 50) <= 20,
    };

    // Test 15: Android Emulator / ADB Auto-Discovery Probe
    console.error('[BENCH] starting test15_android_bridge_probe');
    const andStat = await client.callTool('fast_android', { action: 'status' });
    report.tests.test15_android_bridge_probe = {
      ok: andStat.data.ok,
      wallMs: andStat.wallMs,
      ldconsoleFound: andStat.data.ldconsoleFound,
      ldconsolePath: andStat.data.ldconsolePath,
      adbFound: andStat.data.adbFound,
      adbPath: andStat.data.adbPath,
      adbDaemonListening: andStat.data.adbDaemonListening,
      pass: andStat.data.ok === true && andStat.wallMs <= 1500,
    };

    // Test 16: Zero-Mouse-Steal & Zero-Focus-Steal Occluded Background Operations
    console.error('[BENCH] starting test16_background_zero_steal');
    await client.callTool('fast_run_steps', {
      steps: [{ op: 'move', hwnd: wpfHwnd, x: 80, y: 80 }],
    });
    await client.callTool('fast_wake_window', { hwnd: wpfHwnd, foreground: true });
    await new Promise((r) => setTimeout(r, 60));

    const hBase = (await client.callTool('fast_system_health', { action: 'status' })).data;
    const baseCursorX = hBase.cursorX;
    const baseCursorY = hBase.cursorY;
    const baseFg = hBase.foregroundHwnd;

    // 1) Occluded background template click
    const bgTpl = await client.callTool('fast_find_template', {
      hwnd,
      templatePath: tplPath,
      region: 'left',
      threshold: 0.90,
      click: true,
    });
    const bgTplStatus = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'StatusLabel' });

    // 2) Occluded background smart_click (light left)
    const bgSmartLight = await client.callTool('fast_smart_click', {
      hwnd,
      text: '檔案傳輸',
      region: 'left',
      lang: 'zh-Hant-TW',
      noCache: true,
    });
    const bgLightStatus = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'StatusLabel' });

    // 3) Occluded background smart_click (dark right)
    const bgSmartDark = await client.callTool('fast_smart_click', {
      hwnd,
      text: '确认导出',
      region: 'right',
      lang: 'zh-Hans-CN',
      noCache: true,
    });
    const bgDarkStatus = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'StatusLabel' });

    // 4) Occluded background paste without touching clipboard canary
    await client.callTool('fast_clipboard', { action: 'set', text: 'CANARY_KEEP_ME' });
    await client.callTool('fast_uia_action', { hwnd, action: 'set_value', automationId: 'NoteInput', value: '' });
    const bgPaste = await client.callTool('fast_input', { action: 'paste', hwnd, text: 'BG_PASTE_V6' });
    const noteAfterPaste = await client.callTool('fast_uia_action', { hwnd, action: 'get_value', automationId: 'NoteInput' });
    const clipCanary = await client.callTool('fast_clipboard', { action: 'get' });

    // 5) Minimize then background wake (default foreground:false) + OCR
    await client.callTool('fast_run_steps', { steps: [{ op: 'minimize', hwnd }] });
    await new Promise((r) => setTimeout(r, 60));
    const wakeBg = await client.callTool('fast_wake_window', { hwnd });
    await new Promise((r) => setTimeout(r, 60));
    const ocrAfterBgWake = await client.callTool('fast_ocr_window', { hwnd, region: 'left', lang: 'zh-Hant-TW', noCache: true });

    // 6) Multi-step occluded background batch
    const bgBatch = await client.callTool('fast_run_steps', {
      hwnd,
      compact: true,
      steps: [
        { op: 'smart_click', text: '檔案傳輸', region: 'left', lang: 'zh-Hant-TW', noCache: true },
        { op: 'uia_get_value', automationId: 'StatusLabel', saveAs: 'afterSmart' },
        { op: 'find_template', templatePath: tplPath, region: 'left', threshold: 0.90, click: true },
        { op: 'uia_get_value', automationId: 'StatusLabel', saveAs: 'afterTpl' },
      ],
    });

    const hAfter = (await client.callTool('fast_system_health', { action: 'status' })).data;
    await client.callTool('fast_run_steps', {
      steps: [{ op: 'move', hwnd: wpfHwnd, x: 940, y: 100 }],
    });

    const cursorUnchanged = hAfter.cursorX === baseCursorX && hAfter.cursorY === baseCursorY;
    const fgUnchanged = hAfter.foregroundHwnd === baseFg && hAfter.foregroundHwnd !== hwnd;

    report.tests.test16_background_zero_steal = {
      baseCursor: [baseCursorX, baseCursorY],
      afterCursor: [hAfter.cursorX, hAfter.cursorY],
      baseFg,
      afterFg: hAfter.foregroundHwnd,
      targetHwnd: hwnd,
      cursorUnchanged,
      fgUnchanged,
      tplClickStatus: bgTplStatus.data.value,
      tplMovedMouse: bgTpl.data.movedMouse,
      tplStoleFocus: bgTpl.data.stoleFocus,
      smartLightStatus: bgLightStatus.data.value,
      smartDarkStatus: bgDarkStatus.data.value,
      pasteMethodUsed: bgPaste.data.methodUsed,
      noteAfterPaste: noteAfterPaste.data.value,
      clipboardPreserved: clipCanary.data.text === 'CANARY_KEEP_ME',
      wakeBgReady: wakeBg.data.readyForBackground,
      wakeBgStoleFocus: wakeBg.data.stoleFocus,
      ocrAfterBgWakeHit: hasText(ocrAfterBgWake.data.lines, '檔案傳輸'),
      batchStoleFocusCount: bgBatch.data.stoleFocusCount,
      batchMovedMouseCount: bgBatch.data.movedMouseCount,
      batchVars: bgBatch.data.vars,
      pass:
        cursorUnchanged &&
        fgUnchanged &&
        bgTplStatus.data.value === 'ICON_CLICK:GEAR_TOOL' &&
        bgTpl.data.movedMouse === false &&
        bgTpl.data.stoleFocus === false &&
        bgLightStatus.data.value === 'CUSTOM_CLICK:檔案傳輸' &&
        bgSmartLight.data.movedMouse === false &&
        bgDarkStatus.data.value === 'DARK_CLICK:确认导出' &&
        bgSmartDark.data.movedMouse === false &&
        noteAfterPaste.data.value === 'BG_PASTE_V6' &&
        clipCanary.data.text === 'CANARY_KEEP_ME' &&
        wakeBg.data.readyForBackground === true &&
        wakeBg.data.stoleFocus === false &&
        hasText(ocrAfterBgWake.data.lines, '檔案傳輸') &&
        bgBatch.data.stoleFocusCount === 0 &&
        bgBatch.data.movedMouseCount === 0 &&
        bgBatch.data.vars &&
        bgBatch.data.vars.afterSmart === 'CUSTOM_CLICK:檔案傳輸' &&
        bgBatch.data.vars.afterTpl === 'ICON_CLICK:GEAR_TOOL',
    };

    // Test 10: 3,000-round accelerated 8-hour cross-ecosystem endurance & leak test
    console.error('[BENCH] starting test10_endurance_8h_soak');
    await client.callTool('fast_wake_window', { hwnd });
    await client.callTool('fast_system_health', { action: 'keep_awake' });
    const h0 = (await client.callTool('fast_system_health', { action: 'gc' })).data;
    const soakLat = [];
    const checkpoints = [{ round: 0, ...h0 }];
    let errors = 0;

    for (let i = 1; i <= 3000; i++) {
      let r;
      const m = i % 10;
      if (m === 1) {
        r = await client.callTool('fast_uia_action', { hwnd, action: 'set_value', automationId: 'NoteInput', value: `SOAK_${i}` });
      } else if (m === 2) {
        r = await client.callTool('fast_uia_action', { hwnd, action: 'click', automationId: 'ApplyAction' });
      } else if (m === 3) {
        r = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'set_value', automationId: 'WpfInput', value: `W_${i}` });
      } else if (m === 4) {
        r = await client.callTool('fast_uia_action', { hwnd: wpfHwnd, action: 'click', automationId: 'WpfApplyBtn' });
      } else if (m === 5) {
        r = await client.callTool('fast_ocr_window', { hwnd, region: 'right', lang: 'zh-Hans-CN', enhance: 'auto', noCache: false });
      } else if (m === 6) {
        r = await client.callTool('fast_ocr_window', { hwnd, roi: [0.0, 0.28, 0.48, 0.30], lang: 'zh-Hant-TW', enhance: 'auto', noCache: true });
      } else if (m === 7) {
        r = await client.callTool('fast_snapshot', { hwnd, compact: true });
      } else if (m === 8) {
        r = await client.callTool('fast_find_template', { hwnd, templatePath: tplPath, region: 'left', threshold: 0.90 });
      } else if (m === 9) {
        r = await client.callTool('fast_com', { action: 'call', progId: 'Scripting.FileSystemObject', path: 'GetExtensionName', args: ['report.json'], createIfNotRunning: true });
      } else {
        r = await client.callTool('fast_run_steps', {
          hwnd,
          compact: true,
          preserveClipboard: false,
          steps: [
            { op: 'uia_get_value', automationId: 'StatusLabel', saveAs: 'wfS' },
            { op: 'clipboard_set', text: `CP_${i}` },
            { op: 'clipboard_get', saveAs: 'cpS' },
          ],
        });
      }
      soakLat.push(r.wallMs);
      if (!r.data || !r.data.ok || (m === 8 && !r.data.found)) {
        errors++;
        if (errors <= 5) console.error(`[BENCH] soak error i=${i} m=${m} data=${JSON.stringify(r.data).slice(0, 120)}`);
      }

      if (i % 500 === 0) {
        console.error('[BENCH] soak progress round=' + i + ' errors=' + errors);
        const hs = (await client.callTool('fast_system_health', { action: 'status' })).data;
        checkpoints.push({ round: i, ...hs });
      }
    }

    await client.callTool('fast_system_health', { action: 'release_awake' });
    const hEnd = (await client.callTool('fast_system_health', { action: 'gc' })).data;

    const first500 = soakLat.slice(0, 500);
    const last500 = soakLat.slice(2500, 3000);
    const firstP50 = percentile(first500, 50);
    const lastP50 = percentile(last500, 50);
    const firstMean = mean(first500);
    const lastMean = mean(last500);
    const driftPct = firstMean > 0 ? Number((((lastMean - firstMean) / firstMean) * 100).toFixed(1)) : 0;
    const gdiDelta = hEnd.gdiObjects - h0.gdiObjects;
    const userDelta = hEnd.userObjects - h0.userObjects;
    const handleDelta = hEnd.handleCount - h0.handleCount;
    const memDeltaMb = Number((hEnd.privateMb - h0.privateMb).toFixed(2));

    report.tests.test10_endurance_8h_soak = {
      rounds: 3000,
      errors,
      first500P50Ms: firstP50,
      last500P50Ms: lastP50,
      first500MeanMs: firstMean,
      last500MeanMs: lastMean,
      overallP50Ms: percentile(soakLat, 50),
      overallP95Ms: percentile(soakLat, 95),
      overallMeanMs: mean(soakLat),
      latencyDriftPct: driftPct,
      gdiStart: h0.gdiObjects,
      gdiEnd: hEnd.gdiObjects,
      gdiDelta,
      userStart: h0.userObjects,
      userEnd: hEnd.userObjects,
      userDelta,
      handleStart: h0.handleCount,
      handleEnd: hEnd.handleCount,
      handleDelta,
      privateMbStart: h0.privateMb,
      privateMbEnd: hEnd.privateMb,
      memDeltaMb,
      keepAwakeReleased: hEnd.keepAwake === false,
      checkpoints,
      pass:
        errors === 0 &&
        gdiDelta <= 2 &&
        userDelta <= 2 &&
        handleDelta <= 25 &&
        memDeltaMb <= 10 &&
        Math.abs(driftPct) < 15 &&
        hEnd.keepAwake === false,
    };

    report.allPassed = Object.values(report.tests).every((t) => t.pass);
    report.stderr = client.stderr.trim() || null;
    console.log(JSON.stringify(report, null, 2));
    process.exitCode = report.allPassed ? 0 : 1;
  } catch (err) {
    console.error(JSON.stringify({ ok: false, error: err.message, stack: err.stack, partialReport: report, stderr: client.stderr }, null, 2));
    process.exitCode = 1;
  } finally {
    try {
      execSync(`powershell -NoProfile -Command "Get-CimInstance Win32_Process -Filter \\"Name='msedge.exe' OR Name='chrome.exe'\\" | Where-Object { \\$_.CommandLine -match 'fast-desktop-v6-cdp-profile' } | ForEach-Object { Stop-Process -Id \\$_.ProcessId -Force -ErrorAction SilentlyContinue }"`, { stdio: 'ignore' });
    } catch {}
    for (const p of [cpPath, tplPath, cdpHtmlPath]) {
      if (fs.existsSync(p)) try { fs.unlinkSync(p); } catch {}
    }
    if (fs.existsSync(cdpTmpDir)) {
      try { fs.rmSync(cdpTmpDir, { recursive: true, force: true }); } catch {}
    }
    await client.stop();
    await stopGuiApp(winApp);
    await stopGuiApp(wpfApp);
    process.exit(process.exitCode || 0);
  }
})();
