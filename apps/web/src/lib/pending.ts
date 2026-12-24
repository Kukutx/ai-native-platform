import { useMutationState, type MutationKey, type QueryClient } from '@tanstack/react-query';

/**
 * 还没完成的变更的参数，按提交顺序。
 *
 * 乐观更新的做法：缓存里始终只放服务端的数据，界面显示时把这些变更叠加上去。失败时变更自己消失，不需要保存快照再回滚；
 * 期间列表刷新、连续操作几次，也不会互相覆盖。成功时在 onSuccess 里把服务端的答复写进缓存，变更结束时不会闪回旧值。
 */
export function usePendingVariables<T>(mutationKey: MutationKey) {
  return useMutationState({ filters: { mutationKey, status: 'pending' }, select: (mutation) => mutation.state.variables as T });
}

/** 等排队提交的变更（useMutation 的 scope）全部完成，不论成功还是失败。 */
export function whenSubmitted(queryClient: QueryClient) {
  const cache = queryClient.getMutationCache();
  const queued = () => cache.find({ status: 'pending', predicate: (mutation) => !!mutation.options.scope });
  return new Promise<void>((resolve) => {
    if (!queued()) {
      resolve();
      return;
    }

    const stop = cache.subscribe(() => {
      if (!queued()) {
        stop();
        resolve();
      }
    });
  });
}
