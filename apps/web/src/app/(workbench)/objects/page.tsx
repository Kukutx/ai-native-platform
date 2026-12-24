'use client';

import Link from 'next/link';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { EmptyState } from '@/components/app/empty-state';
import { PageHeader } from '@/components/app/page-header';
import { ErrorState } from '@/components/app/query-state';
import { useSession } from '@/components/app/session-provider';
import { Icons } from '@/components/icons';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Skeleton } from '@/components/ui/skeleton';
import { objectPaths } from '@/features/objects/data';
import { ObjectIcon } from '@/features/objects/icons';
import { objectTemplates } from '@/features/objects/templates';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';

export default function ObjectsPage() {
  const { can } = useSession();
  const queryClient = useQueryClient();
  const configure = can('objects.configure');
  const definitions = useQuery({ queryKey: queryKeys.objectDefinitionsWithCounts, queryFn: ({ signal }) => api.objects.definitions.list(true, signal) });
  const reorder = useMutation({
    mutationFn: (ids: string[]) => api.objects.definitions.reorder({ ids }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['objects'] }),
  });
  const list = definitions.data ?? [];
  const templates = objectTemplates.filter((t) => !list.some((d) => d.key === t.key));
  const move = (index: number, offset: number) => {
    const ids = list.map((d) => d.id);
    const [id] = ids.splice(index, 1);
    ids.splice(index + offset, 0, id);
    reorder.mutate(ids);
  };

  return (
    <div className='space-y-6 p-6'>
      <PageHeader
        title='业务对象'
        description={configure ? '按自己的业务登记任何东西：设备、租赁单、会员、预约、合同……字段自己定，不用写代码。' : '团队登记的各类记录，例如设备、租赁单、合同。'}
        actions={
          configure ? (
            <Button asChild>
              <Link href={objectPaths.define()}>
                <Icons.add />
                新建业务对象
              </Link>
            </Button>
          ) : null
        }
      />
      {definitions.isPending ? (
        <Skeleton className='h-48 w-full' />
      ) : definitions.isError && !definitions.data ? (
        <ErrorState query={definitions} />
      ) : list.length ? (
        <Card className='py-0'>
          <CardContent className='divide-y px-0'>
            {list.map((definition, index) => {
              return (
                <div key={definition.id} className='flex items-center gap-3 px-4 py-3'>
                  <Link href={objectPaths.list(definition.key)} className='group flex min-w-0 flex-1 items-center gap-3'>
                    <span className='bg-muted flex size-9 shrink-0 items-center justify-center rounded-lg'>
                      <ObjectIcon name={definition.icon} className='size-5' />
                    </span>
                    <span className='min-w-0'>
                      <span className='flex items-center gap-2'>
                        <span className='truncate font-medium group-hover:underline'>{definition.name}</span>
                        {definition.restricted ? (
                          <Badge variant='outline' className='font-normal'>
                            <Icons.lock />
                            限制访问
                          </Badge>
                        ) : null}
                      </span>
                      <span className='text-muted-foreground block truncate text-sm'>
                        {definition.recordCount ?? 0} 条记录
                        {definition.description ? ` · ${definition.description}` : null}
                      </span>
                    </span>
                  </Link>
                  {configure ? (
                    <div className='flex shrink-0 items-center'>
                      {list.length > 1 ? (
                        <>
                          <Button size='icon' variant='ghost' disabled={index === 0 || reorder.isPending} onClick={() => move(index, -1)} aria-label={`上移${definition.name}`}>
                            <Icons.chevronUp className='size-4' />
                          </Button>
                          <Button
                            size='icon'
                            variant='ghost'
                            disabled={index === list.length - 1 || reorder.isPending}
                            onClick={() => move(index, 1)}
                            aria-label={`下移${definition.name}`}
                          >
                            <Icons.chevronDown className='size-4' />
                          </Button>
                        </>
                      ) : null}
                      <Button size='icon' variant='ghost' asChild>
                        <Link href={objectPaths.define(definition.key)} aria-label={`设置${definition.name}`}>
                          <Icons.settings className='size-4' />
                        </Link>
                      </Button>
                    </div>
                  ) : null}
                </div>
              );
            })}
          </CardContent>
        </Card>
      ) : configure ? null : (
        <EmptyState title='还没有业务对象' description='空间管理员定义以后会显示在这里。' />
      )}
      {configure && definitions.data && templates.length ? (
        <section className='space-y-3'>
          <h2 className='text-muted-foreground text-sm font-medium'>{list.length ? '从模板添加' : '从模板开始，或者新建一个空白的'}</h2>
          <div className='grid gap-4 sm:grid-cols-2 xl:grid-cols-3'>
            {templates.map((template) => {
              return (
                <Link key={template.key} href={`${objectPaths.define()}?template=${template.key}`} className='group'>
                  <Card className='group-hover:border-primary/50 h-full transition-colors'>
                    <CardHeader>
                      <CardTitle className='flex items-center gap-2 text-base'>
                        <ObjectIcon name={template.icon} className='text-muted-foreground size-5' />
                        {template.name}
                      </CardTitle>
                      <CardDescription>{template.description}</CardDescription>
                    </CardHeader>
                    <CardContent className='text-muted-foreground text-xs'>{template.fields.map((f) => f.label).join('、')}</CardContent>
                  </Card>
                </Link>
              );
            })}
          </div>
        </section>
      ) : null}
    </div>
  );
}
