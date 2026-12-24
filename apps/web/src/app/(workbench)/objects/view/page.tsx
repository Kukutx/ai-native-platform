'use client';

import { Suspense, useState } from 'react';
import Link from 'next/link';
import { useRouter, useSearchParams } from 'next/navigation';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { ObjectDefinitionDto } from '@ainative/api-client';
import { useConfirm } from '@/components/app/confirm-provider';
import { CustomFieldList } from '@/components/app/custom-fields';
import { DetailState } from '@/components/app/query-state';
import { Icons } from '@/components/icons';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { objectPaths, targetOf, useObjectDefinitions } from '@/features/objects/data';
import { ObjectIcon } from '@/features/objects/icons';
import { LinkValue } from '@/features/objects/link-value';
import { RecordFormDialog } from '@/features/objects/record-form-dialog';
import { RelatedRecords } from '@/features/objects/related-records';
import { useDocumentTitle } from '@/hooks/use-document-title';
import { api } from '@/lib/api';
import { formatTime } from '@/lib/labels';
import { queryKeys } from '@/lib/query-keys';

export default function ObjectRecordPage() {
  return (
    <Suspense>
      <ObjectRecord />
    </Suspense>
  );
}

function ObjectRecord() {
  const params = useSearchParams();
  const key = params.get('key');
  const id = params.get('id');
  const definitions = useObjectDefinitions();
  const definition = definitions.data?.find((d) => d.key === key);
  if (!definition) {
    return <DetailState id={definitions.data ? null : key} query={definitions} subject='业务对象' back={{ href: objectPaths.overview, label: '业务对象' }} />;
  }

  return <RecordDetail key={id} definition={definition} id={id} />;
}

function RecordDetail({ definition, id }: { definition: ObjectDefinitionDto; id: string | null }) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const [editing, setEditing] = useState(false);
  const detail = useQuery({
    queryKey: queryKeys.objectRecord(definition.key, id ?? ''),
    queryFn: ({ signal }) => api.objects.records.get(definition.key, id!, signal),
    enabled: !!id,
  });
  const record = detail.data;
  useDocumentTitle(record?.title);
  const remove = useMutation({
    mutationFn: () => api.objects.records.delete(definition.key, id!),
    onSuccess: async () => {
      router.push(objectPaths.list(definition.key));
      queryClient.removeQueries({ queryKey: queryKeys.objectRecord(definition.key, id!) });
      await queryClient.invalidateQueries({ queryKey: ['objects'] });
    },
  });

  if (!record) {
    return <DetailState id={id} query={detail} subject={definition.name} back={{ href: objectPaths.list(definition.key), label: definition.name }} />;
  }

  return (
    <div className='space-y-6 p-6'>
      <Link href={objectPaths.list(definition.key)} className='text-muted-foreground hover:text-foreground inline-flex items-center gap-1 text-sm'>
        <Icons.chevronLeft className='size-4' />
        {definition.name}
      </Link>
      <div className='flex flex-wrap items-start justify-between gap-4'>
        <h1 className='flex min-w-0 items-center gap-3 text-2xl font-semibold tracking-tight'>
          <ObjectIcon name={definition.icon} className='text-muted-foreground size-6 shrink-0' />
          <span className='min-w-0 [overflow-wrap:anywhere]'>{record.title}</span>
        </h1>
        {definition.canManage ? (
          <div className='flex gap-2'>
            <Button variant='outline' onClick={() => setEditing(true)}>
              <Icons.edit />
              编辑
            </Button>
            <Button
              variant='outline'
              disabled={remove.isPending}
              onClick={() =>
                void confirm({ title: `删除${definition.name}「${record.title}」？`, description: '其他记录里关联它的字段会显示为已被删除，不能恢复。', confirmLabel: '删除' }).then(
                  (ok) => ok && remove.mutate(),
                )
              }
            >
              <Icons.trash />
              删除
            </Button>
          </div>
        ) : null}
      </div>
      <div className='grid gap-6 lg:grid-cols-3'>
        <Card className='h-fit lg:col-span-2'>
          <CardHeader>
            <CardTitle>资料</CardTitle>
          </CardHeader>
          <CardContent className='space-y-4 text-sm'>
            <CustomFieldList
              className=''
              fields={definition.fields}
              values={record.values}
              renderLink={(field) => (record.links[field.key] ? <LinkValue link={record.links[field.key]} /> : null)}
            />
            <p className='text-muted-foreground border-t pt-3 text-xs'>
              {record.createdBy.name ?? '系统'} 创建于 {formatTime(record.createdAt)}
              {record.updatedAt !== record.createdAt ? `，更新于 ${formatTime(record.updatedAt)}` : null}
            </p>
          </CardContent>
        </Card>
        <div className='space-y-6'>
          <RelatedRecords target={targetOf(definition.key)} id={record.id} name={record.title} />
        </div>
      </div>
      <RecordFormDialog open={editing} definition={definition} record={record} onOpenChange={setEditing} />
    </div>
  );
}
