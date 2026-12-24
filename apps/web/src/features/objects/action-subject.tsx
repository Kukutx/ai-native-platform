'use client';

import Link from 'next/link';
import { useQuery } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';
import { objectPaths, useObjectDefinitions } from './data';

/**
 * 审批单里的动作涉及哪个业务对象、哪条记录。参数里只有标识和 ID，审批的人看到名称、能点开记录才好判断。
 * 找不到（已被删除、没有权限）时什么都不显示，参数仍然在下面。
 */
export function ActionSubject({ input }: { input: unknown }) {
  const { object, recordId } = (input ?? {}) as { object?: unknown; recordId?: unknown };
  const definitions = useObjectDefinitions().data ?? [];
  // 智能体可以写标识，也可以写名称。
  const definition = definitions.find((d) => d.key === object) ?? definitions.find((d) => d.name === object);
  const id = typeof recordId === 'string' ? recordId : '';
  const record = useQuery({
    queryKey: queryKeys.objectRecord(definition?.key ?? '', id),
    queryFn: ({ signal }) => api.objects.records.get(definition!.key, id, signal),
    enabled: !!definition && !!id,
    retry: false,
  }).data;
  if (!definition) {
    return null;
  }

  return (
    <div>
      <p className='text-muted-foreground mb-1 text-xs'>涉及</p>
      <p>
        {definition.name}
        {record ? (
          <>
            {' · '}
            <Link href={objectPaths.record(definition.key, record.id)} className='font-medium underline'>
              {record.title}
            </Link>
          </>
        ) : null}
      </p>
    </div>
  );
}
