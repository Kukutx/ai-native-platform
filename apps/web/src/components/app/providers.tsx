'use client';

import { useEffect, useState, useSyncExternalStore } from 'react';
import { MutationCache, QueryCache, QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { ThemeProvider } from 'next-themes';
import { toast } from 'sonner';
import { toProblem } from '@ainative/api-client';
import { Toaster } from '@/components/ui/sonner';
import { TooltipProvider } from '@/components/ui/tooltip';
import { installHistoryGuard } from '@/hooks/use-unsaved-changes';
import { errorMessage, mutationErrorMessage } from '@/lib/errors';
import { createIdentityStore } from '@/lib/identity';
import { subscribeToken } from '@/lib/token';
import { ConfirmProvider } from './confirm-provider';
import { RealtimeProvider } from './realtime-provider';
import { SessionProvider } from './session-provider';

// 编辑页的「后退前确认」要抢在 Next.js 之前收到 popstate，必须在应用启动时注册。
installHistoryGuard();

const createQueryClient = () =>
  new QueryClient({
    defaultOptions: {
      queries: { staleTime: 15_000, retry: (count, error) => toProblem(error).status >= 500 && count < 2 },
    },
    // 已经有数据的查询在后台刷新失败时提示一次（界面继续显示旧数据）；首次加载失败由页面上的错误状态展示。
    // 登录失效（401）会直接回到登录页，不再提示。
    queryCache: new QueryCache({
      onError: (error, query) => {
        if (query.state.data !== undefined && toProblem(error).status !== 401) {
          toast.error(`刷新失败：${errorMessage(error)}`, { id: 'background-refetch-error' });
        }
      },
    }),
    // 所有写操作的错误统一提示（后端返回中文 title）；参数校验失败时直接列出具体原因。
    // 界面自己处理的错误（meta.handledError）不再重复提示；声明了 meta.successMessage 的写操作成功后统一提示。
    mutationCache: new MutationCache({
      onError: (error, _variables, _onMutateResult, mutation) => {
        if (mutation.meta?.handledError?.(error)) {
          return;
        }

        toast.error(mutationErrorMessage(error));
      },
      onSuccess: (_data, _variables, _onMutateResult, mutation) => {
        if (mutation.meta?.successMessage) {
          toast.success(mutation.meta.successMessage);
        }
      },
    }),
  });

export function Providers({ children }: { children: React.ReactNode }) {
  const [identities] = useState(() => createIdentityStore(createQueryClient));
  const { token, queryClient } = useSyncExternalStore(subscribeToken, identities.current, identities.initial);

  // 界面已经先显示了改动，但请求还没完成：这时关闭或刷新页面会丢掉还没发出的，让浏览器先问一句。
  useEffect(() => {
    const confirmLeaving = (event: BeforeUnloadEvent) => {
      if (queryClient.isMutating() > 0) {
        event.preventDefault();
      }
    };
    window.addEventListener('beforeunload', confirmLeaving);
    return () => window.removeEventListener('beforeunload', confirmLeaving);
  }, [queryClient]);

  return (
    <ThemeProvider attribute='class' defaultTheme='system' enableSystem disableTransitionOnChange>
      {/* 身份变化时整个界面重新挂载：填到一半的表单、选中的记录、筛选条件都属于上一个空间，留着会提交到新的空间。 */}
      <QueryClientProvider key={token} client={queryClient}>
        <SessionProvider token={token} identities={identities}>
          <RealtimeProvider>
            <TooltipProvider delayDuration={200}>
              <ConfirmProvider>{children}</ConfirmProvider>
            </TooltipProvider>
          </RealtimeProvider>
        </SessionProvider>
      </QueryClientProvider>
      <Toaster position='top-center' richColors />
    </ThemeProvider>
  );
}
