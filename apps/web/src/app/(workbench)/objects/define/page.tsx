'use client';

import { Suspense } from 'react';
import Link from 'next/link';
import { useSearchParams } from 'next/navigation';
import { useQuery } from '@tanstack/react-query';
import { EmptyState } from '@/components/app/empty-state';
import { PageHeader } from '@/components/app/page-header';
import { DetailState } from '@/components/app/query-state';
import { useSession } from '@/components/app/session-provider';
import { Icons } from '@/components/icons';
import { objectPaths } from '@/features/objects/data';
import { DefinitionEditor } from '@/features/objects/definition-editor';
import { objectTemplates } from '@/features/objects/templates';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';

export default function ObjectDefinePage() {
  return (
    <Suspense>
      <ObjectDefine />
    </Suspense>
  );
}

function ObjectDefine() {
  const params = useSearchParams();
  const key = params.get('key');
  const template = key ? null : objectTemplates.find((t) => t.key === params.get('template'));
  const { can } = useSession();
  const definitions = useQuery({ queryKey: queryKeys.objectDefinitionsWithCounts, queryFn: ({ signal }) => api.objects.definitions.list(true, signal) });
  const targets = useQuery({ queryKey: queryKeys.objectLinkTargets, queryFn: ({ signal }) => api.objects.links.targets(signal) });
  const keys = useQuery({ queryKey: queryKeys.objectKeys, queryFn: ({ signal }) => api.objects.definitions.keys(signal), enabled: !key && can('objects.configure') });
  const definition = key ? definitions.data?.find((d) => d.key === key) : null;

  if (!can('objects.configure')) {
    return (
      <div className='p-6'>
        <EmptyState title='没有设置业务对象的权限' description='需要时请联系空间管理员。' />
      </div>
    );
  }

  if (!definitions.data || !targets.data || definition === undefined || (!key && !keys.data)) {
    return <DetailState id={definition === undefined && definitions.data ? null : 'loading'} query={!definitions.data ? definitions : !targets.data ? targets : keys} subject='业务对象' back={{ href: objectPaths.overview, label: '业务对象' }} />;
  }

  const back = definition ? { href: objectPaths.list(definition.key), label: definition.name } : { href: objectPaths.overview, label: '业务对象' };
  return (
    <div className='mx-auto w-full max-w-3xl space-y-6 p-6'>
      <Link href={back.href} className='text-muted-foreground hover:text-foreground inline-flex items-center gap-1 text-sm'>
        <Icons.chevronLeft className='size-4' />
        {back.label}
      </Link>
      <PageHeader title={definition ? `设置「${definition.name}」` : '新建业务对象'} description={definition ? undefined : '定义好以后就能登记、查找和关联记录，自动化和智能体也能直接使用。'} />
      <DefinitionEditor
        key={definition?.id ?? template?.key ?? 'new'}
        definition={definition}
        template={template}
        objectKeys={keys.data ?? []}
        targets={targets.data}
      />
    </div>
  );
}
