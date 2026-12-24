'use client';

import { Suspense, useState } from 'react';
import Link from 'next/link';
import { useQuery } from '@tanstack/react-query';
import type { CrmDealDto, CrmPipelineStageDto, CrmStageDto } from '@ainative/api-client';
import { PageHeader } from '@/components/app/page-header';
import { ErrorState } from '@/components/app/query-state';
import { useSession } from '@/components/app/session-provider';
import { StatCard } from '@/components/app/stat-card';
import { Icons } from '@/components/icons';
import { Button } from '@/components/ui/button';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Skeleton } from '@/components/ui/skeleton';
import { Tabs, TabsList, TabsTrigger } from '@/components/ui/tabs';
import { CrmNav } from '@/features/crm/crm-nav';
import { DealFormDialog } from '@/features/crm/deal-form-dialog';
import { DealList } from '@/features/crm/deal-list';
import { FieldSettingsDialog } from '@/features/crm/field-settings-dialog';
import { CloseDealDialog, useMoveDeal, usePendingMoves, type MoveRequest } from '@/features/crm/move-deal';
import { StageSettingsDialog } from '@/features/crm/stage-settings-dialog';
import { isOverdue } from '@/features/crm/utils';
import { useUrlState } from '@/hooks/use-url-state';
import { api } from '@/lib/api';
import { catalogQueries } from '@/lib/catalogs';
import { formatAmount, formatDate, formatTotals } from '@/lib/labels';
import { queryKeys } from '@/lib/query-keys';
import { cn } from '@/lib/utils';

const DRAG_TYPE = 'application/x-crm-deal';

export default function CrmDealsPage() {
  return (
    <Suspense>
      <CrmDeals />
    </Suspense>
  );
}

/** 商机：看板和列表两种视图，「我负责的」两边共用；视图和筛选条件记在地址里。 */
function CrmDeals() {
  const { can, session } = useSession();
  const [filters, setFilters] = useUrlState({ view: 'board', mine: false, q: '', stage: '', status: '', page: 1 });
  const view = filters.view === 'list' ? 'list' : 'board';
  const mine = filters.mine;
  const [creating, setCreating] = useState<string | null>(null);
  const [configuring, setConfiguring] = useState(false);
  const [configuringFields, setConfiguringFields] = useState(false);
  const [closing, setClosing] = useState<MoveRequest | null>(null);
  const [dropTarget, setDropTarget] = useState<string | null>(null);
  const ownerUserId = mine ? session?.user.id : undefined;
  const currency = session?.tenant.defaultCurrency ?? '';
  const pipeline = useQuery({ queryKey: queryKeys.crmPipeline(ownerUserId), queryFn: ({ signal }) => api.crm.deals.pipeline(ownerUserId, signal), enabled: view === 'board' });
  const board = usePendingMoves(pipeline.data);
  // 阶段设置需要阶段列表：看板从销售漏斗里取，列表视图从阶段目录取。
  const stageCatalog = useQuery({ ...catalogQueries.crmStages(), enabled: view === 'list' });
  const move = useMoveDeal();
  const manage = can('crm.manage');

  const requestMove = (deal: CrmDealDto, stage: CrmStageDto) => {
    if (deal.stageId === stage.id) {
      return;
    }

    // 结束商机前请对方补一句原因。
    if (stage.kind === 'open') {
      move.mutate({ deal, stage });
    } else {
      setClosing({ deal, stage });
    }
  };
  const findDeal = (id: string) => board?.stages.flatMap((s) => s.deals).find((d) => d.id === id);
  const stages = board?.stages.map((s) => s.stage) ?? stageCatalog.data ?? [];

  return (
    <div className='flex min-h-0 flex-1 flex-col gap-6 p-6'>
      <PageHeader
        title='客户'
        documentTitle='商机'
        description={
          view === 'board'
            ? '销售看板：拖动商机卡片推进阶段，阶段变化会自动记入跟进记录，也可以触发自动化。'
            : '全部商机，最近更新的排在前面；可以按阶段、状态筛选。'
        }
        actions={
          <>
            <Tabs value={view} onValueChange={(next) => setFilters({ view: next, page: 1 })}>
              <TabsList aria-label='视图'>
                <TabsTrigger value='board'>
                  <Icons.board />
                  看板
                </TabsTrigger>
                <TabsTrigger value='list'>
                  <Icons.list />
                  列表
                </TabsTrigger>
              </TabsList>
            </Tabs>
            <Select value={mine ? 'mine' : 'all'} onValueChange={(v) => setFilters({ mine: v === 'mine', page: 1 })}>
              <SelectTrigger className='w-32' aria-label='负责人'>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value='all'>全部商机</SelectItem>
                <SelectItem value='mine'>我负责的</SelectItem>
              </SelectContent>
            </Select>
            {can('crm.configure') ? (
              <>
                <Button variant='outline' onClick={() => setConfiguring(true)} disabled={!stages.length}>
                  <Icons.settings />
                  阶段设置
                </Button>
                <Button variant='outline' onClick={() => setConfiguringFields(true)}>
                  <Icons.forms />
                  字段设置
                </Button>
              </>
            ) : null}
            {manage ? (
              <Button onClick={() => setCreating('')}>
                <Icons.add />
                新建商机
              </Button>
            ) : null}
          </>
        }
      />
      <CrmNav />
      {view === 'list' ? (
        <DealList filters={filters} onChange={setFilters} ownerUserId={ownerUserId} />
      ) : pipeline.isPending ? (
        <Skeleton className='h-64 w-full' />
      ) : pipeline.isError && !board ? (
        <ErrorState query={pipeline} />
      ) : board ? (
        <>
          <div className='grid gap-4 sm:grid-cols-3'>
            <StatCard label='进行中' value={formatTotals(board.openTotals, currency)} />
            <StatCard label='加权预测' hint='按各阶段成交概率折算' value={formatTotals(board.weightedTotals, currency)} />
            <StatCard label='本月赢单' value={formatTotals(board.wonThisMonth, currency)} />
          </div>
          <div className='flex min-h-0 flex-1 gap-4 overflow-x-auto pb-2'>
            {board.stages.map((column) => (
              <div
                key={column.stage.id}
                className={cn(
                  'bg-muted/40 flex w-72 shrink-0 flex-col rounded-xl p-2 transition-colors',
                  dropTarget === column.stage.id && 'bg-primary/10 ring-primary/40 ring-2',
                )}
                onDragOver={(event) => {
                  if (manage && event.dataTransfer.types.includes(DRAG_TYPE)) {
                    event.preventDefault();
                    setDropTarget(column.stage.id);
                  }
                }}
                onDragLeave={(event) => {
                  if (!event.currentTarget.contains(event.relatedTarget as Node | null)) {
                    setDropTarget(null);
                  }
                }}
                onDrop={(event) => {
                  event.preventDefault();
                  setDropTarget(null);
                  const deal = findDeal(event.dataTransfer.getData(DRAG_TYPE));
                  if (deal) {
                    requestMove(deal, column.stage);
                  }
                }}
              >
                <ColumnHeader column={column} closedWindowDays={board.closedWindowDays} currency={currency} />
                <div className='flex min-h-16 flex-col gap-2 overflow-y-auto'>
                  {column.deals.map((deal) => (
                    <DealCard key={deal.id} deal={deal} stages={stages} draggable={manage} onMove={(stage) => requestMove(deal, stage)} />
                  ))}
                  {column.dealCount > column.deals.length ? (
                    <p className='text-muted-foreground px-2 py-1 text-xs'>还有 {column.dealCount - column.deals.length} 个未显示</p>
                  ) : null}
                  {manage && column.stage.kind === 'open' ? (
                    <Button variant='ghost' size='sm' className='text-muted-foreground justify-start' onClick={() => setCreating(column.stage.id)}>
                      <Icons.add />
                      新建
                    </Button>
                  ) : null}
                </div>
              </div>
            ))}
          </div>
        </>
      ) : null}
      <DealFormDialog open={creating !== null} defaults={{ stageId: creating || undefined }} onOpenChange={(open) => !open && setCreating(null)} />
      <StageSettingsDialog open={configuring} stages={stages} onOpenChange={setConfiguring} />
      <FieldSettingsDialog open={configuringFields} recordType='deal' onOpenChange={setConfiguringFields} />
      <CloseDealDialog
        request={closing}
        onCancel={() => setClosing(null)}
        onConfirm={(note) => {
          if (closing) {
            move.mutate({ ...closing, note: note || undefined });
          }

          setClosing(null);
        }}
      />
    </div>
  );
}

function ColumnHeader({ column, closedWindowDays, currency }: { column: CrmPipelineStageDto; closedWindowDays: number; currency: string }) {
  return (
    <div className='space-y-0.5 px-2 py-1.5'>
      <div className='flex items-center justify-between text-sm font-medium'>
        <span className='flex items-center gap-1.5'>
          {column.stage.kind === 'won' ? <Icons.circleCheck className='text-success size-4' /> : null}
          {column.stage.kind === 'lost' ? <Icons.circleX className='text-muted-foreground size-4' /> : null}
          {column.stage.name}
        </span>
        <span className='text-muted-foreground'>{column.dealCount}</span>
      </div>
      <p className='text-muted-foreground truncate text-xs tabular-nums'>
        {formatTotals(column.totals, currency, true)}
        {column.stage.kind === 'open' ? ` · ${column.stage.probability}%` : ` · 近 ${closedWindowDays} 天`}
      </p>
    </div>
  );
}

function DealCard({
  deal,
  stages,
  draggable,
  onMove,
}: {
  deal: CrmDealDto;
  stages: CrmStageDto[];
  draggable: boolean;
  onMove: (stage: CrmStageDto) => void;
}) {
  const overdue = isOverdue(deal.expectedCloseDate, deal.status);

  return (
    <div
      draggable={draggable}
      onDragStart={(event) => {
        event.dataTransfer.setData(DRAG_TYPE, deal.id);
        event.dataTransfer.effectAllowed = 'move';
      }}
      className={cn('bg-card hover:border-foreground/30 group relative rounded-lg border p-3 text-sm shadow-xs transition-colors', draggable && 'cursor-grab')}
    >
      <Link href={`/crm/deals/view?id=${deal.id}`} className='block space-y-1'>
        <p className='line-clamp-2 pr-6 font-medium'>{deal.title}</p>
        {deal.companyName ? <p className='text-muted-foreground truncate text-xs'>{deal.companyName}</p> : null}
        <div className='text-muted-foreground flex items-center justify-between gap-2 pt-1 text-xs'>
          <span className='text-foreground font-medium tabular-nums'>{formatAmount(deal.amount, deal.currency, true)}</span>
          {deal.expectedCloseDate ? <span className={cn(overdue && 'text-destructive')}>{formatDate(deal.expectedCloseDate)}</span> : null}
        </div>
        {deal.owner?.name ? <p className='text-muted-foreground text-xs'>{deal.owner.name}</p> : null}
      </Link>
      {draggable ? (
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button
              size='icon'
              variant='ghost'
              className='absolute top-2 right-2 size-6 opacity-0 transition-opacity group-hover:opacity-100 focus-visible:opacity-100 data-[state=open]:opacity-100'
              aria-label='移动到'
            >
              <Icons.dots className='size-4' />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align='end'>
            <DropdownMenuLabel className='text-muted-foreground text-xs'>移动到</DropdownMenuLabel>
            <DropdownMenuSeparator />
            {stages.map((stage) => (
              <DropdownMenuItem key={stage.id} disabled={stage.id === deal.stageId} onSelect={() => onMove(stage)}>
                {stage.name}
              </DropdownMenuItem>
            ))}
          </DropdownMenuContent>
        </DropdownMenu>
      ) : null}
    </div>
  );
}
