import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createTokenStore, type KeyValueStorage } from './token-store';

class MemoryStorage implements KeyValueStorage {
  private readonly values = new Map<string, string>();
  getItem(key: string) {
    return this.values.get(key) ?? null;
  }
  setItem(key: string, value: string) {
    this.values.set(key, value);
  }
  removeItem(key: string) {
    this.values.delete(key);
  }
}

/** 一个浏览器：标签页共用 shared，各有各的 own。 */
function browser() {
  const shared = new MemoryStorage();
  let logins = 0;
  const open = (own = new MemoryStorage()) => createTokenStore(own, shared, () => `login-${++logins}`);
  return { shared, open };
}

test('新开的标签页沿用已有的登录', () => {
  const { open } = browser();
  open().signIn('ann@a');

  assert.equal(open().read(), 'ann@a');
});

test('在一个标签页切换空间，不影响另一个标签页', () => {
  const { open } = browser();
  const first = open();
  first.signIn('ann@a');
  const second = open();
  assert.equal(second.read(), 'ann@a');

  assert.equal(first.replace('ann@a', 'ann@b'), true);

  assert.equal(first.read(), 'ann@b');
  assert.equal(second.read(), 'ann@a');
  assert.equal(open().read(), 'ann@b', '之后新开的标签页从最近用过的空间开始');
});

test('在一个标签页退出，所有标签页都退出，恢复关掉的标签页也不会重新登录', () => {
  const { open } = browser();
  const first = open();
  first.signIn('ann@a');
  const secondStorage = new MemoryStorage();
  assert.equal(open(secondStorage).read(), 'ann@a');

  first.signOut();

  assert.equal(open(secondStorage).read(), null);
});

test('换人登录后，还留着旧令牌的标签页改用新的身份', () => {
  const { open } = browser();
  const first = open();
  first.signIn('ann@a');
  const restored = new MemoryStorage();
  assert.equal(open(restored).read(), 'ann@a');

  // 期间 restored 所在的标签页是关着的，没有机会得知退出。
  first.signOut();
  first.signIn('bob@b');

  assert.equal(open(restored).read(), 'bob@b');
});

test('等待切换空间的答复时已经退出或换人，不会用迟到的令牌重新登录', () => {
  const { open } = browser();
  const first = open();
  const second = open();
  first.signIn('ann@a');
  assert.equal(second.read(), 'ann@a');

  second.signOut();
  assert.equal(first.replace('ann@a', 'ann@b'), false);
  assert.equal(first.read(), null);

  second.signIn('bob@b');
  assert.equal(first.replace('ann@a', 'ann@b'), false);
  assert.equal(first.read(), 'bob@b');
});

test('旧令牌迟到的 401 不影响新的登录', () => {
  const { open } = browser();
  const tab = open();
  tab.signIn('expired');
  tab.signIn('fresh');

  tab.reject('expired');

  assert.equal(tab.read(), 'fresh');
});

test('旧令牌迟到的 401 不会把标签页带到另一个标签页的空间', () => {
  const { open } = browser();
  const first = open();
  first.signIn('ann@a');
  const second = open();
  assert.equal(second.read(), 'ann@a');
  first.replace('ann@a', 'ann@b');
  second.activate();

  first.reject('ann@expired');

  assert.equal(first.read(), 'ann@b');
});

test('令牌失效时退出；同一次登录里有更新的令牌时改用它', () => {
  const { open } = browser();
  const first = open();
  const second = open();
  first.signIn('ann@a');
  assert.equal(second.read(), 'ann@a');
  first.replace('ann@a', 'ann@a-new-password');

  second.reject('ann@a');
  assert.equal(second.read(), 'ann@a-new-password');

  second.reject('ann@a-new-password');
  assert.equal(second.read(), null);
  assert.equal(first.read(), null);
});

test('新开的标签页留在正在用的标签页的空间，不是别的标签页最后切换到的空间', () => {
  const { open } = browser();
  const first = open();
  first.signIn('ann@a');
  const second = open();
  assert.equal(second.read(), 'ann@a');
  second.replace('ann@a', 'ann@b');

  first.activate();

  assert.equal(open().read(), 'ann@a');
  assert.equal(second.read(), 'ann@b');
});

test('退出或换人登录以后，回到原来的标签页不会把旧身份写回去', () => {
  const { open } = browser();
  const first = open();
  const second = open();
  first.signIn('ann@a');
  assert.equal(second.read(), 'ann@a');

  second.signOut();
  first.activate();
  assert.equal(open().read(), null);

  second.signIn('bob@b');
  first.activate();
  assert.equal(open().read(), 'bob@b');
});

/** 早先版本的标签页：直接在 localStorage 里读写令牌，收到 401 就删掉。 */
const LEGACY_KEY = 'ainative.token';

test('升级前已经登录的浏览器不用重新登录', () => {
  const { shared, open } = browser();
  shared.setItem(LEGACY_KEY, 'raw.jwt.token');
  const first = open();
  const second = open();
  assert.equal(first.read(), 'raw.jwt.token');
  assert.equal(second.read(), 'raw.jwt.token');

  first.replace('raw.jwt.token', 'ann@b');

  assert.equal(first.read(), 'ann@b');
  assert.equal(second.read(), 'raw.jwt.token');
});

test('还开着的旧版标签页读不到新格式，也不能让新版标签页退出', () => {
  const { shared, open } = browser();
  const tab = open();
  tab.signIn('ann@a');

  assert.equal(shared.getItem(LEGACY_KEY), null);
  shared.removeItem(LEGACY_KEY);

  assert.equal(tab.read(), 'ann@a');
});

test('退出时连旧版留下的令牌一起删掉', () => {
  const { shared, open } = browser();
  shared.setItem(LEGACY_KEY, 'raw.jwt.token');
  const tab = open();
  assert.equal(tab.read(), 'raw.jwt.token');

  tab.signOut();

  assert.equal(open().read(), null);
});

test('还没换成新格式时在旧版标签页换人登录，新版标签页跟着换', () => {
  const { shared, open } = browser();
  shared.setItem(LEGACY_KEY, 'ann.jwt');
  const tab = open();
  assert.equal(tab.read(), 'ann.jwt');

  shared.setItem(LEGACY_KEY, 'bob.jwt');

  assert.equal(tab.read(), 'bob.jwt');
});
