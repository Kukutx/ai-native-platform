import type { QueryClient } from '@tanstack/react-query';
import { readToken } from './token';

/** 这个标签页当前的身份（登录的人加所在空间），以及只属于它的查询缓存。 */
export interface Identity {
  token: string | null;
  queryClient: QueryClient;
}

export type IdentityStore = ReturnType<typeof createIdentityStore>;

/**
 * 每个身份各用一份查询缓存，身份一变就换新的。
 *
 * 只清空原来那份不够：已经发出的改动，答复回来时仍会执行 onSuccess，把上一个身份的数据写进缓存；换成新的，它写进的就是作废的那份。
 * 作废的那份也要清空，排队等待提交的改动才不会接着用新身份发出去。
 */
export function createIdentityStore(createQueryClient: () => QueryClient) {
  const initial: Identity = { token: null, queryClient: createQueryClient() };
  let identity = initial;
  return {
    /** 预渲染和水合时用：这时还不知道有没有登录。 */
    initial: () => initial,

    current() {
      const token = readToken();
      if (token !== identity.token) {
        identity.queryClient.clear();
        identity = { token, queryClient: createQueryClient() };
      }

      return identity;
    },
  };
}
