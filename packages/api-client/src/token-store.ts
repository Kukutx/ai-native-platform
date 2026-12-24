/** 只用到浏览器存储的这三个方法。 */
export type KeyValueStorage = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;

const KEY = 'ainative.login';
/** 早先的版本在 localStorage 的这个键里直接存令牌。不沿用这个键：还开着的旧版标签页读到新格式会当成坏令牌，把所有标签页一起退出。 */
const LEGACY_KEY = 'ainative.token';

/** login 是每次登录生成的编号，同一次登录里切换空间不变。 */
interface Entry {
  login: string;
  token: string;
}

/**
 * 网页端的登录令牌。
 *
 * 令牌里带着空间，所以每个标签页用自己的令牌（own，sessionStorage）：在一个标签页切换空间，不会让另一个标签页里
 * 填到一半的表单提交到新的空间。整个浏览器共用的那份（shared，localStorage）是最近在用的标签页的令牌，新开的标签页从它开始。
 *
 * 登录和退出对整个浏览器生效：标签页自己的令牌只有和 shared 属于同一次登录才算数。退出以后，恢复「刚关闭的标签页」
 * 不会带着原来的身份回来；换人登录以后，其他标签页也不会继续用上一个人的身份。
 */
export function createTokenStore(own: KeyValueStorage, shared: KeyValueStorage, newLogin: () => string = () => crypto.randomUUID()) {
  // 编号和令牌写在一个值里：别的标签页不会读到新编号配旧令牌。
  const saveOwn = (entry: Entry) => own.setItem(KEY, JSON.stringify(entry));
  const saveShared = (entry: Entry) => {
    shared.setItem(KEY, JSON.stringify(entry));
    shared.removeItem(LEGACY_KEY);
  };

  function loadShared(): Entry | null {
    const legacy = shared.getItem(LEGACY_KEY);
    // 沿用早先版本的登录，不让已经登录的人重新登录；换了人登录时令牌不同，编号也就不同。
    return load(shared) ?? (legacy ? { login: legacy, token: legacy } : null);
  }

  function current(): Entry | null {
    const latest = loadShared();
    if (!latest) {
      own.removeItem(KEY);
      return null;
    }

    const mine = load(own);
    if (mine?.login === latest.login) {
      return mine;
    }

    saveOwn(latest);
    return latest;
  }

  function signOut() {
    shared.removeItem(KEY);
    shared.removeItem(LEGACY_KEY);
    own.removeItem(KEY);
  }

  return {
    /** 这个标签页当前的令牌；没有登录时为 null。 */
    read: () => current()?.token ?? null,

    /** 登录：整个浏览器换成这次登录的身份。 */
    signIn(token: string) {
      const entry = { login: newLogin(), token };
      saveShared(entry);
      saveOwn(entry);
    },

    /** 退出：所有标签页一起退出。 */
    signOut,

    /** 用户正在用这个标签页：接下来从它新开的标签页留在同一个空间，而不是别的标签页最后切换到的空间。 */
    activate() {
      const entry = current();
      if (entry && entry.token !== loadShared()?.token) {
        saveShared(entry);
      }
    },

    /**
     * 同一次登录里换令牌（切换空间）：只影响这个标签页和之后新开的标签页。
     * 等待服务端答复期间已经退出或换人登录时不换，返回 false。
     */
    replace(from: string, to: string) {
      const entry = current();
      if (entry?.token !== from) {
        return false;
      }

      const next = { login: entry.login, token: to };
      saveShared(next);
      saveOwn(next);
      return true;
    },

    /**
     * 服务端不认这个令牌了（401）。这个标签页已经换过令牌时忽略，迟到的旧请求不能把新的登录顶掉；
     * 同一次登录里别的标签页用着另一个令牌时改用它（例如被移出了这个空间，另一个空间还在），否则退出。
     */
    reject(token: string) {
      if (current()?.token !== token) {
        return;
      }

      const latest = loadShared();
      if (latest && latest.token !== token) {
        saveOwn(latest);
      } else {
        signOut();
      }
    },
  };
}

function load(storage: KeyValueStorage): Entry | null {
  const text = storage.getItem(KEY);
  if (!text) {
    return null;
  }

  try {
    const { login, token } = JSON.parse(text) as Partial<Entry>;
    return login && token ? { login, token } : null;
  } catch {
    return null;
  }
}
