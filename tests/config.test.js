const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('fs');
const os = require('os');
const path = require('path');
const { Config, DEFAULTS } = require('../src/core/config');

test('旧版本只迁移一次为不自动启动，之后尊重用户选择', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'startpad-config-'));
  try {
    fs.writeFileSync(path.join(root, 'config.json'), JSON.stringify({ autoLaunch: true, proxyUrl: 'http://127.0.0.1:18080' }));
    const migrated = new Config(root);
    assert.equal(DEFAULTS.autoLaunch, false);
    assert.equal(migrated.data.autoLaunch, false);
    assert.equal(migrated.data.settingsVersion, 2);
    assert.equal(migrated.data.proxyUrl, 'http://127.0.0.1:18080');
    migrated.set({ autoLaunch: true });
    const reopened = new Config(root);
    assert.equal(reopened.data.autoLaunch, true);
    assert.equal(reopened.data.settingsVersion, 2);
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});

test('两个启动开关默认开启，旧配置缺少这两项时也保持开启，关闭后会被记住', () => {
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'startpad-config-modes-'));
  try {
    fs.writeFileSync(path.join(root, 'config.json'), JSON.stringify({ autoLaunch: false, proxyUrl: 'http://127.0.0.1:17897', settingsVersion: 2 }));
    const legacy = new Config(root);
    assert.equal(DEFAULTS.injectProxy, true);
    assert.equal(DEFAULTS.skipRegion, true);
    assert.equal(legacy.data.injectProxy, true);
    assert.equal(legacy.data.skipRegion, true);
    legacy.set({ injectProxy: false });
    const reopened = new Config(root);
    assert.equal(reopened.data.injectProxy, false);
    assert.equal(reopened.data.skipRegion, true);
    assert.equal(reopened.data.proxyUrl, 'http://127.0.0.1:17897');
  } finally {
    fs.rmSync(root, { recursive: true, force: true });
  }
});
