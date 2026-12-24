'use client';

import { useIsMutating, useMutation, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import type { ToolCallDto } from '@ainative/api-client';
import { useActionTitles } from '@/components/app/raw-key';
import { Button } from '@/components/ui/button';
import { ActionSubject } from '@/features/objects/action-subject';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';

/** 助手提交的高风险操作：写明动作和参数，本人点「执行」才会运行。 */
export function ToolCallConfirm({ conversationId, messageId, call, disabled }: { conversationId: string; messageId: string; call: ToolCallDto; disabled?: boolean }) {
  const queryClient = useQueryClient();
  const title = useActionTitles()(call.actionKey) ?? call.actionKey;
  const mutationKey = ['confirm-tool-call', conversationId];
  const confirm = useMutation({
    mutationKey,
    mutationFn: (approve: boolean) => api.conversations.confirmToolCall(conversationId, { messageId, callId: call.callId, approve }),
    onSuccess: (done) => {
      if (done.status === 'succeeded') {
        toast.success(`已执行：${title}`);
      } else if (done.status !== 'declined') {
        toast.error(`没有执行成功：${(done.result as { error?: string } | undefined)?.error ?? title}`);
      }
    },
    // 失败也刷新：可能已在别的窗口处理过，或者对话已经继续。
    onSettled: () => queryClient.invalidateQueries({ queryKey: queryKeys.messages(conversationId) }),
  });
  // 一段对话一次只执行一个操作，执行期间其他卡片也先不能点。
  const locked = useIsMutating({ mutationKey }) > 0 || disabled;

  return (
    <section aria-label={`等你确认：${title}`} className='bg-background text-foreground mt-2 space-y-3 rounded-lg border p-3'>
      <div>
        <p className='font-medium'>{title}</p>
        <p className='text-muted-foreground text-xs'>还没有执行。核对下面的内容，没问题再点「执行」。</p>
      </div>
      {call.actionKey.startsWith('objects.') ? <ActionSubject input={call.arguments} /> : null}
      <pre className='bg-muted max-h-64 overflow-auto rounded-md p-3 font-mono text-xs whitespace-pre-wrap'>{JSON.stringify(call.arguments, null, 2)}</pre>
      <div className='flex gap-2'>
        <Button size='sm' disabled={locked} onClick={() => confirm.mutate(true)}>
          执行
        </Button>
        <Button size='sm' variant='outline' disabled={locked} onClick={() => confirm.mutate(false)}>
          不执行
        </Button>
      </div>
    </section>
  );
}
