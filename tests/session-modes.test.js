const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('fs');
const os = require('os');
const path = require('path');
const childProcess = require('child_process');

// 启动流程在加载时取得 spawn，所以先替换它，再加载启动流程。
let spawned = null;
childProcess.spawn = (file, args, options) => {
  spawned = { file, args, env: options.env };
  return { pid: 4242, killed: false, once() { return this; } };
};
const { LauncherSession } = require('../src/core/session');
const proxy = require('../src/core/proxy');
const { Patcher, getStatus } = require('../src/core/patcher');

const PROXY_KEYS = ['HTTP_PROXY', 'HTTPS_PROXY', 'http_proxy', 'https_proxy', 'ALL_PROXY', 'all_proxy', 'NO_PROXY', 'no_proxy'];
const LANGUAGE_SERVER_BYTES = Buffer.from('00755c246080780800744a488b54247848895060488b9424800000004889506805', 'hex');

proxy.probe = async () => ({
  ok: true,
  result: { kind: 'mixed', host: '127.0.0.1', port: 17890, scheme: 'http', loginOk: true, modelOk: true, modelDetail: null, rtt: 1 },
});

function withoutHostProxy() {
  const saved = {};
  for (const key of PROXY_KEYS) { saved[key] = process.env[key]; delete process.env[key]; }
  return saved;
}
function restoreHostProxy(saved) {
  for (const key of PROXY_KEYS) {
    if (saved[key] === undefined) delete process.env[key];
    else process.env[key] = saved[key];
  }
}
function workspace(flags) {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'startpad-modes-'));
  const exe = path.join(root, 'Antigravity.exe');
  const languageServer = path.join(root, 'resources', 'bin', 'language_server.exe');
  fs.mkdirSync(path.dirname(languageServer), { recursive: true });
  fs.writeFileSync(exe, '');
  fs.writeFileSync(languageServer, LANGUAGE_SERVER_BYTES);
  const config = { data: { targetPath: exe, proxyUrl: 'http://127.0.0.1:17890', autoRestore: true, ...flags } };
  const session = new LauncherSession({ config, patcher: new Patcher(path.join(root, 'userdata')) });
  session.runningFor = () => [];
  return { root, languageServer, session };
}

test('只开启“注入代理”：不修改文件，启动参数带代理', async () => {
  const saved = withoutHostProxy();
  const { root, languageServer, session } = workspace({ injectProxy: true, skipRegion: false });
  try {
    const result = await session.start();
    assert.equal(result.ok, true, result.error);
    assert.equal(result.injectedProxy, true);
    assert.equal(result.patched, false);
    assert.equal(getStatus(languageServer), 'unpatched');
    assert.equal(spawned.args[0], '--proxy-server=http://127.0.0.1:17890');
    assert.match(spawned.env.HTTPS_PROXY, /127\.0\.0\.1:17890/);
    await session.finishClientExit();
    assert.equal(session.phase, 'idle');
    assert.deepEqual(fs.readFileSync(languageServer), LANGUAGE_SERVER_BYTES);
  } finally { session.stopMonitor(); restoreHostProxy(saved); fs.rmSync(root, { recursive: true, force: true }); }
});

test('只开启“跳过位置限制”：修改文件，启动不带代理', async () => {
  const saved = withoutHostProxy();
  const { root, languageServer, session } = workspace({ injectProxy: false, skipRegion: true });
  try {
    const result = await session.start();
    assert.equal(result.ok, true, result.error);
    assert.equal(result.injectedProxy, false);
    assert.equal(result.patched, true);
    assert.equal(getStatus(languageServer), 'patched');
    assert.deepEqual(spawned.args, []);
    for (const key of PROXY_KEYS) assert.equal(spawned.env[key], undefined, `${key} 不应被注入`);
    await session.finishClientExit();
    assert.equal(session.phase, 'idle');
    assert.equal(getStatus(languageServer), 'unpatched');
    assert.deepEqual(fs.readFileSync(languageServer), LANGUAGE_SERVER_BYTES);
  } finally { session.stopMonitor(); restoreHostProxy(saved); fs.rmSync(root, { recursive: true, force: true }); }
});

test('两个开关都关闭：按原样启动，不改动文件', async () => {
  const { root, languageServer, session } = workspace({ injectProxy: false, skipRegion: false });
  try {
    const result = await session.start();
    assert.equal(result.ok, true, result.error);
    assert.equal(result.injectedProxy, false);
    assert.equal(result.patched, false);
    assert.deepEqual(spawned.args, []);
    assert.equal(getStatus(languageServer), 'unpatched');
    await session.finishClientExit();
    assert.equal(session.phase, 'idle');
    assert.deepEqual(fs.readFileSync(languageServer), LANGUAGE_SERVER_BYTES);
  } finally { session.stopMonitor(); fs.rmSync(root, { recursive: true, force: true }); }
});

test('开启“注入代理”但没有代理地址时，提示可以关闭该开关', async () => {
  const { root, languageServer, session } = workspace({ proxyUrl: '' });
  try {
    spawned = null;
    const result = await session.start();
    assert.equal(result.ok, false);
    assert.match(result.error, /关闭“注入代理”/);
    assert.equal(spawned, null);
    assert.equal(getStatus(languageServer), 'unpatched');
  } finally { session.stopMonitor(); fs.rmSync(root, { recursive: true, force: true }); }
});
