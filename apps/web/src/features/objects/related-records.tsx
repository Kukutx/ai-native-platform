'use client';

import { useState } from 'react';
import Link from 'next/link';
import { useQuery } from '@tanstack/react-query';
import type { ObjectBacklinkDto, ObjectDefinitionDto } from '@ainative/api-client';
import { ListLimitNote } from '@/components/app/list-limit-note';
import { Icons } from '@/components/icons';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';
import { objectPaths, recordSummary, useObjectDefinitions } from './data';
import { ObjectIcon } from './icons';
import { RecordFormDialog } from './record-form-dialog';

/**
 * 详情页里的关联卡片：哪些业务对象的记录关联到了这条记录，例如某个客户名下的设备和租赁单，可以直接新建。
 * 没有任何对象关联这类记录时什么都不显示，也不发请求。
 */
export function RelatedRecords({ target, id, name }: { target: string; id: string; name: string }) {
  const definitions = useObjectDefinitions();
  const linked = definitions.data?.some((d) => d.fields.some((f) => f.linkTarget === target)) ?? false;
  const backlinks = useQuery({
    queryKey: queryKeys.objectBacklinks(target, id),
    queryFn: ({ signal }) => api.objects.links.backlinks(target, id, signal),
    enabled: linked,
  });

  return backlinks.data?.map((group) => {
    const definition = definitions.data?.find((d) => d.key === group.objectKey);
    // 同一个对象有几个字段都关联这类记录时，标题里带上字段名区分。
    const several = backlinks.data.filter((g) => g.objectKey === group.objectKey).length > 1;
    return definition && (group.total > 0 || definition.canManage) ? (
      <RelatedCard key={`${group.objectKey}.${group.fieldKey}`} definition={definition} group={group} several={several} record={{ id, name }} />
    ) : null;
  });
}

function RelatedCard({ definition, group, several, record }: { definition: ObjectDefinitionDto; group: ObjectBacklinkDto; several: boolean; record: { id: string; name: string } }) {
  const [adding, setAdding] = useState(false);
  return (
    <Card>
      <CardHeader className='flex flex-row items-center justify-between'>
        <CardTitle className='flex min-w-0 items-center gap-2'>
          <ObjectIcon name={definition.icon} className='text-muted-foreground size-4 shrink-0' />
          <span className='min-w-0 [overflow-wrap:anywhere]'>
            {definition.name}
            {several ? `（${group.fieldLabel}）` : null}
          </span>
          {group.total ? <span className='text-muted-foreground font-normal'>{group.total}</span> : null}
        </CardTitle>
        {definition.canManage ? (
          <Button size='sm' variant='outline' onClick={() => setAdding(true)}>
            <Icons.add />
            添加
          </Button>
        ) : null}
      </CardHeader>
      <CardContent>
        {group.records.length ? (
          <ul className='divide-y text-sm'>
            {group.records.map((r) => (
              <li key={r.id} className='py-2'>
                <Link href={objectPaths.record(definition.key, r.id)} className='block truncate font-medium hover:underline'>
                  {r.title}
                </Link>
                <p className='text-muted-foreground truncate text-xs'>{recordSummary(definition, r, group.fieldKey) || '—'}</p>
              </li>
            ))}
          </ul>
        ) : (
          <p className='text-muted-foreground text-sm'>还没有{definition.name}。</p>
        )}
        <ListLimitNote shown={group.records.length} total={group.total} />
      </CardContent>
      <RecordFormDialog open={adding} definition={definition} link={{ field: group.fieldKey, record }} onOpenChange={setAdding} />
    </Card>
  );
}
