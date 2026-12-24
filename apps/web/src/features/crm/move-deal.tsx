'use client';

import { useMemo, useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import type { CrmDealDto, CrmPipelineDto, CrmStageDto } from '@ainative/api-client';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Label } from '@/components/ui/label';
import { Textarea } from '@/components/ui/textarea';
import { api } from '@/lib/api';
import { usePendingVariables } from '@/lib/pending';

export interface MoveRequest {
  deal: CrmDealDto;
  stage: CrmStageDto;
  note?: string;
}

const moveKey = ['move-deal'] as const;

/** 推进商机。看板上的卡片立即挪过去（见 usePendingMoves），失败时自动复原。 */
export function useMoveDeal() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationKey: moveKey,
    // 按操作顺序逐个提交：连续推进同一个商机时，最后停在最后一次选的阶段。
    scope: { id: 'move-deal' },
    mutationFn: ({ deal, stage, note }: MoveRequest) => api.crm.deals.move(deal.id, { stageId: stage.id, note }),
    onSuccess: (_deal, move) => {
      queryClient.setQueriesData<CrmPipelineDto>({ queryKey: ['crm', 'pipeline'] }, (pipeline) => pipeline && applyMove(pipeline, move));
    },
    // 不等刷新完成：下一次推进紧接着就提交。
    onSettled: () => void queryClient.invalidateQueries({ queryKey: ['crm'] }),
  });
}

/** 叠加还没保存完的推进。 */
export function usePendingMoves(pipeline: CrmPipelineDto | undefined) {
  const moves = usePendingVariables<MoveRequest>(moveKey);
  return useMemo(() => pipeline && moves.reduce(applyMove, pipeline), [pipeline, moves]);
}

function applyMove(pipeline: CrmPipelineDto, { deal: { id }, stage }: MoveRequest): CrmPipelineDto {
  const from = pipeline.stages.find((column) => column.deals.some((d) => d.id === id));
  const deal = from?.deals.find((d) => d.id === id);
  // 刷新后的数据可能已经包含这次推进。
  if (!from || !deal || from.stage.id === stage.id) {
    return pipeline;
  }

  const moved = { ...deal, stageId: stage.id, stageName: stage.name, probability: stage.probability };
  return {
    ...pipeline,
    stages: pipeline.stages.map((column) => {
      if (column === from) {
        return { ...column, dealCount: column.dealCount - 1, deals: column.deals.filter((d) => d.id !== id) };
      }

      return column.stage.id === stage.id ? { ...column, dealCount: column.dealCount + 1, deals: [moved, ...column.deals] } : column;
    }),
  };
}

/** 赢单、输单时请对方写下原因（可留空），会记入阶段变化。 */
export function CloseDealDialog({ request, onCancel, onConfirm }: { request: MoveRequest | null; onCancel: () => void; onConfirm: (note: string) => void }) {
  return (
    <Dialog open={request !== null} onOpenChange={(open) => !open && onCancel()}>
      <DialogContent className='sm:max-w-md'>
        {request ? <CloseDealForm key={`${request.deal.id}:${request.stage.id}`} request={request} onCancel={onCancel} onConfirm={onConfirm} /> : null}
      </DialogContent>
    </Dialog>
  );
}

function CloseDealForm({ request, onCancel, onConfirm }: { request: MoveRequest; onCancel: () => void; onConfirm: (note: string) => void }) {
  const [note, setNote] = useState('');
  const won = request.stage.kind === 'won';

  return (
    <form
      className='grid gap-4'
      onSubmit={(event) => {
        event.preventDefault();
        onConfirm(note.trim());
      }}
    >
      <DialogHeader>
        <DialogTitle>
          {won ? '赢单' : '输单'}：{request.deal.title}
        </DialogTitle>
        <DialogDescription>移到「{request.stage.name}」。说明会记入跟进记录，方便以后复盘。</DialogDescription>
      </DialogHeader>
      <div className='grid gap-2'>
        <Label htmlFor='close-note'>{won ? '赢单原因' : '输单原因'}（可选）</Label>
        <Textarea
          id='close-note'
          value={note}
          onChange={(e) => setNote(e.target.value)}
          rows={3}
          placeholder={won ? '例如：价格和交付周期都满足要求' : '例如：预算削减，项目推迟到明年'}
          autoFocus
        />
      </div>
      <DialogFooter>
        <Button type='button' variant='outline' onClick={onCancel}>
          取消
        </Button>
        <Button type='submit'>确定</Button>
      </DialogFooter>
    </form>
  );
}
