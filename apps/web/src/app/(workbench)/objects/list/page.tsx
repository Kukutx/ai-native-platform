'use client';

import { Suspense, useState } from 'react';
import Link from 'next/link';
import { useRouter, useSearchParams } from 'next/navigation';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import type { ObjectDefinitionDto, ObjectFieldDto, ObjectRecordDto } from '@ainative/api-client';
import { formatCustomValue } from '@/components/app/custom-fields';
import { EmptyState } from '@/components/app/empty-state';
import { PageHeader } from '@/components/app/page-header';
import { Pager } from '@/components/app/pager';
import { DetailState, ErrorState } from '@/components/app/query-state';
import { useSession } from '@/components/app/session-provider';
import { Icons } from '@/components/icons';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Skeleton } from '@/components/ui/skeleton';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { objectPaths, recordSummary, useObjectDefinitions } from '@/features/objects/data';
import { LinkValue } from '@/features/objects/link-value';
import { decodeFilters, encodeFilters, RecordFilters } from '@/features/objects/record-filters';
import { RecordFormDialog } from '@/features/objects/record-form-dialog';
import { useSearchText, useUrlState } from '@/hooks/use-url-state';
import { api } from '@/lib/api';
import { formatTime } from '@/lib/labels';
import { queryKeys } from '@/lib/query-keys';
import { cn } from '@/lib/utils';

const PAGE_SIZE = 50;

export default function ObjectListPage() {
  return (
    <Suspense>
      <ObjectList />
    </Suspense>
  );
}

function ObjectList() {
  const key = useSearchParams().get('key');
  const definitions = useObjectDefinitions();
  const definition = definitions.data?.find((d) => d.key === key);
  if (!definition) {
    return <DetailState id={definitions.data ? null : key} query={definitions} subject='业务对象' back={{ href: objectPaths.overview, label: '业务对象' }} />;
  }

  // 换一个对象时重新开始：搜索框、筛选和对话框都不沿用。
  return <Records key={definition.key} definition={definition} />;
}

function Records({ definition }: { definition: ObjectDefinitionDto }) {
  const { can } = useSession();
  const router = useRouter();
  const [creating, setCreating] = useState(false);
  const [{ q: term, f: filterText, sort, asc, page }, setState] = useUrlState({ q: '', f: '', sort: '', asc: false, page: 1 });
  const [search, setSearch] = useSearchText(term, (q) => setState({ q, page: 1 }));
  const filters = decodeFilters(filterText, definition);
  const columns = definition.fields.filter((f) => f.showInList);
  const sortBy = ['title', 'updated_at', ...definition.fields.map((f) => f.key)].includes(sort) ? sort : undefined;
  const query = { search: term || undefined, filters, sortBy, descending: !asc, page, pageSize: PAGE_SIZE };
  const records = useQuery({
    queryKey: queryKeys.objectRecords(definition.key, query),
    queryFn: ({ signal }) => api.objects.records.query(definition.key, query, signal),
    placeholderData: keepPreviousData,
  });
  const narrowed = !!term || filters.length > 0;
  // 同一列依次：升序、降序、恢复默认（最新的在前）。
  const toggleSort = (column: string) => setState(sortBy !== column ? { sort: column, asc: true, page: 1 } : asc ? { asc: false, page: 1 } : { sort: '', asc: false, page: 1 });
  // 手机上只留标题一列，其余字段并成标题下面的一行摘要，不用横着滑。
  const heading = (column: string, label: string, numeric = false) => (
    <TableHead
      key={column}
      className={cn(column !== 'title' && 'hidden md:table-cell', numeric && 'pr-6 text-right')}
      aria-sort={sortBy === column ? (asc ? 'ascending' : 'descending') : undefined}
    >
      <button type='button' className='group/sort hover:text-foreground inline-flex items-center gap-1' onClick={() => toggleSort(column)}>
        {label}
        {sortBy !== column ? (
          <Icons.chevronsUpDown className='size-3.5 opacity-40 group-hover/sort:opacity-100' />
        ) : asc ? (
          <Icons.arrowUp className='size-3.5' />
        ) : (
          <Icons.arrowDown className='size-3.5' />
        )}
      </button>
    </TableHead>
  );

  return (
    <div className='space-y-6 p-6'>
      <PageHeader
        title={definition.name}
        description={definition.description || undefined}
        actions={
          <>
            <Input value={search} onChange={(e) => setSearch(e.target.value)} placeholder='搜索' aria-label={`搜索${definition.name}`} className='w-full sm:w-56' />
            {can('objects.configure') ? (
              <Button variant='outline' asChild>
                <Link href={objectPaths.define(definition.key)} aria-label={`设置${definition.name}`}>
                  <Icons.settings />
                  <span className='max-sm:hidden'>设置</span>
                </Link>
              </Button>
            ) : null}
            {definition.canManage ? (
              <Button onClick={() => setCreating(true)}>
                <Icons.add />
                新建{definition.name}
              </Button>
            ) : null}
          </>
        }
      />
      {/* 一条记录都没有时，筛选没有用处。 */}
      {records.data?.total === 0 && !narrowed ? null : (
        <RecordFilters definition={definition} filters={filters} records={records.data?.items ?? []} onChange={(next) => setState({ f: encodeFilters(next), page: 1 })} />
      )}
      {records.isPending ? (
        <Skeleton className='h-48 w-full' />
      ) : records.isError && !records.data ? (
        <ErrorState query={records} />
      ) : records.data?.items.length ? (
        <Card>
          <CardContent>
            <Table>
              <TableHeader>
                <TableRow>
                  {heading('title', definition.titleLabel)}
                  {columns.map((field) => heading(field.key, field.label, field.type === 'number'))}
                  {heading('updated_at', '更新时间')}
                </TableRow>
              </TableHeader>
              <TableBody>
                {records.data.items.map((record) => (
                  <TableRow key={record.id}>
                    <TableCell className='max-w-0 truncate max-md:w-full md:max-w-xs'>
                      <Link href={objectPaths.record(definition.key, record.id)} className='font-medium hover:underline max-md:block max-md:truncate'>
                        {record.title}
                        <span className='text-muted-foreground block truncate text-xs font-normal md:hidden'>
                          {recordSummary(definition, record) || formatTime(record.updatedAt)}
                        </span>
                      </Link>
                    </TableCell>
                    {columns.map((field) => (
                      <TableCell key={field.key} className={cn('hidden md:table-cell', field.type === 'number' ? 'pr-6 text-right tabular-nums' : 'max-w-60 truncate')}>
                        <FieldCell field={field} record={record} />
                      </TableCell>
                    ))}
                    <TableCell className='text-muted-foreground hidden text-xs md:table-cell'>{formatTime(record.updatedAt)}</TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
            <Pager page={page} pageSize={PAGE_SIZE} total={records.data.total} onChange={(next) => setState({ page: next })} />
          </CardContent>
        </Card>
      ) : (
        <EmptyState
          title={narrowed ? '没有符合条件的记录' : `还没有${definition.name}`}
          description={narrowed ? '换个关键字，或者去掉一些筛选条件。' : definition.canManage ? '新建第一条，也可以在对话里让智能体登记。' : undefined}
        >
          {!narrowed && definition.canManage ? (
            <Button variant='outline' onClick={() => setCreating(true)}>
              <Icons.add />
              新建{definition.name}
            </Button>
          ) : null}
        </EmptyState>
      )}
      <RecordFormDialog open={creating} definition={definition} onOpenChange={setCreating} onSaved={(record) => router.push(objectPaths.record(definition.key, record.id))} />
    </div>
  );
}

function FieldCell({ field, record }: { field: ObjectFieldDto; record: ObjectRecordDto }) {
  const value: unknown = record.values[field.key];
  if (field.type === 'link') {
    return <LinkValue link={record.links[field.key]} />;
  }

  if ((field.type === 'select' || field.type === 'multi_select') && value) {
    return (
      <span className='flex flex-wrap gap-1'>
        {(Array.isArray(value) ? value : [value]).map((option) => (
          <Badge key={String(option)} variant='outline' className='font-normal'>
            {String(option)}
          </Badge>
        ))}
      </span>
    );
  }

  return formatCustomValue(field, value) ?? <span className='text-muted-foreground'>—</span>;
}
