'use client';

import { createContext, Fragment, useCallback, useContext, useEffect, useMemo, useState, useSyncExternalStore } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { sessionCan, type AuthResponse, type SessionDto } from '@ainative/api-client';
import { api } from '@/lib/api';
import { whenSubmitted } from '@/lib/pending';
import { queryKeys } from '@/lib/query-keys';
import { readToken, replaceToken, signInToken, signOutToken, subscribeToken } from '@/lib/token';

interface SessionContextValue {
  token: string | null;
  session: SessionDto | undefined;
  loading: boolean;
  /** 会话加载失败（例如服务器连不上、接口地址不对）时的错误；有会话数据时为 null。 */
  error: unknown;
  /** 重新加载会话。 */
  retry: () => void;
  retrying: boolean;
  signIn: (auth: AuthResponse) => void;
  signOut: () => void;
  /** 切换空间；等待期间已经退出或换人登录时不切换，返回 false。 */
  switchTenant: (tenantId: string) => Promise<boolean>;
  can: (feature: string) => boolean;
}

const SessionContext = createContext<SessionContextValue | null>(null);

export function SessionProvider({ children }: { children: React.ReactNode }) {
  const queryClient = useQueryClient();
  // 身份一变（登录、退出、切换空间，或在别的标签页退出）就清空缓存：里面的数据属于上一个身份。
  const subscribe = useCallback(
    (notify: () => void) =>
      subscribeToken(() => {
        queryClient.clear();
        notify();
      }),
    [queryClient],
  );
  const token = useSyncExternalStore(subscribe, readToken, () => null);
  const [hydrated, setHydrated] = useState(false);
  useEffect(() => setHydrated(true), []);

  const {
    data: session,
    isPending,
    error,
    isFetching,
    refetch,
  } = useQuery({
    queryKey: queryKeys.session,
    queryFn: ({ signal }) => api.auth.session(signal),
    enabled: !!token,
    staleTime: 60_000,
  });

  // 动作目录按当前身份的权限过滤，而且不会自动过期（见 lib/catalogs）：会话里的权限变化时（例如管理员调整了角色）一并刷新。
  const grants = session ? `${session.features.join(',')}|${session.disabledFeatures.join(',')}` : '';
  useEffect(() => {
    if (grants) {
      void queryClient.invalidateQueries({ queryKey: queryKeys.actions });
    }
  }, [grants, queryClient]);

  const signIn = useCallback(
    (auth: AuthResponse) => {
      signInToken(auth.accessToken);
      queryClient.setQueryData(queryKeys.session, auth.session);
    },
    [queryClient],
  );

  const switchTenant = useCallback(
    async (tenantId: string) => {
      const from = readToken();
      // 切换会清空缓存，还在排队的改动会一起丢掉：先等它们提交到当前空间。
      await whenSubmitted(queryClient);
      const auth = await api.auth.switchTenant({ tenantId });
      if (!from || !replaceToken(from, auth.accessToken)) {
        return false;
      }

      queryClient.setQueryData(queryKeys.session, auth.session);
      return true;
    },
    [queryClient],
  );

  // 只在没有会话时关心重试进度，避免后台刷新会话时整个应用跟着重新渲染。
  const retrying = !session && isFetching;
  const value = useMemo<SessionContextValue>(
    () => ({
      token,
      session,
      loading: !hydrated || (!!token && isPending),
      error: session ? null : error,
      retry: () => void refetch(),
      retrying,
      signIn,
      signOut: signOutToken,
      switchTenant,
      can: (feature) => sessionCan(session, feature),
    }),
    [token, session, isPending, error, refetch, retrying, hydrated, signIn, switchTenant],
  );

  // 身份变化时整个界面重新挂载：填到一半的表单、选中的记录、筛选条件都属于上一个空间，留着会提交到新的空间。
  return (
    <SessionContext.Provider value={value}>
      <Fragment key={token}>{children}</Fragment>
    </SessionContext.Provider>
  );
}

export function useSession() {
  const context = useContext(SessionContext);
  if (!context) {
    throw new Error('useSession must be used within SessionProvider');
  }

  return context;
}
