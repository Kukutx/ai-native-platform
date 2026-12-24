'use client';

import { createContext, useCallback, useContext, useEffect, useMemo, useSyncExternalStore } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { sessionCan, type AuthResponse, type SessionDto } from '@ainative/api-client';
import { api } from '@/lib/api';
import type { IdentityStore } from '@/lib/identity';
import { whenSubmitted } from '@/lib/pending';
import { queryKeys } from '@/lib/query-keys';
import { readToken, replaceToken, signInToken, signOutToken } from '@/lib/token';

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

interface SessionProviderProps {
  token: string | null;
  identities: IdentityStore;
  children: React.ReactNode;
}

const SessionContext = createContext<SessionContextValue | null>(null);

const neverChanges = () => () => {};

/** 当前身份的会话。身份变化时连同查询缓存整个换掉（见 Providers），所以这里的 token 在组件存续期间不变。 */
export function SessionProvider({ token, identities, children }: SessionProviderProps) {
  const queryClient = useQueryClient();
  const hydrated = useSyncExternalStore(
    neverChanges,
    () => true,
    () => false,
  );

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
      // 写进新身份的缓存：这个组件拿着的是上一个身份的。
      identities.current().queryClient.setQueryData(queryKeys.session, auth.session);
    },
    [identities],
  );

  const switchTenant = useCallback(
    async (tenantId: string) => {
      const from = readToken();
      // 切换会作废当前的缓存，还在排队的改动会一起丢掉：先等它们提交到当前空间。
      await whenSubmitted(queryClient);
      const auth = await api.auth.switchTenant({ tenantId });
      if (!from || !replaceToken(from, auth.accessToken)) {
        return false;
      }

      identities.current().queryClient.setQueryData(queryKeys.session, auth.session);
      return true;
    },
    [queryClient, identities],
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

  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useSession() {
  const context = useContext(SessionContext);
  if (!context) {
    throw new Error('useSession must be used within SessionProvider');
  }

  return context;
}
