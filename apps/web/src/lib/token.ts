import { createTokenStore } from '@ainative/api-client';

/** 预渲染时没有浏览器存储。 */
const store = typeof window === 'undefined' ? null : createTokenStore(window.sessionStorage, window.localStorage);

/**
 * 这个标签页正在用的令牌。界面和请求都读这一份，不直接读存储：别的标签页换人登录时，存储先变、通知后到，
 * 中间如果用新身份发请求、画界面，用的还是上一个人的缓存。
 */
let current = store?.read() ?? null;
const listeners = new Set<() => void>();

function refresh() {
  const next = store?.read() ?? null;
  if (next !== current) {
    current = next;
    listeners.forEach((listener) => listener());
  }
}

if (typeof window !== 'undefined') {
  window.addEventListener('storage', refresh);
  // 从往返缓存恢复的页面收不到期间的 storage 事件。
  window.addEventListener('pageshow', refresh);
  window.addEventListener('focus', () => {
    store?.activate();
    refresh();
  });
}

export function readToken(): string | null {
  return current;
}

export function signInToken(token: string) {
  store?.signIn(token);
  refresh();
}

export function signOutToken() {
  store?.signOut();
  refresh();
}

/** 切换空间换来的令牌。等待期间已经退出或换人登录时不换，返回 false。 */
export function replaceToken(from: string, to: string) {
  const replaced = store?.replace(from, to) ?? false;
  refresh();
  return replaced;
}

export function rejectToken(token: string) {
  store?.reject(token);
  refresh();
}

/** 这个标签页的令牌变化时回调，包括在别的标签页退出、换人登录引起的变化。 */
export function subscribeToken(onChange: () => void) {
  listeners.add(onChange);
  return () => void listeners.delete(onChange);
}
