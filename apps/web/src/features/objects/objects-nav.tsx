'use client';

import { Suspense } from 'react';
import Link from 'next/link';
import { usePathname, useSearchParams } from 'next/navigation';
import { useSession } from '@/components/app/session-provider';
import { Icons } from '@/components/icons';
import { SidebarGroup, SidebarGroupContent, SidebarGroupLabel, SidebarMenu, SidebarMenuButton, SidebarMenuItem } from '@/components/ui/sidebar';
import { objectPaths, useObjectDefinitions } from './data';
import { ObjectIcon } from './icons';

/** 侧栏里的业务对象：每个对象一个入口，和内置模块一样直接打开。 */
export function ObjectsNav({ onNavigate }: { onNavigate: () => void }) {
  return (
    // useSearchParams 在静态导出时需要 Suspense 边界。
    <Suspense>
      <ObjectEntries onNavigate={onNavigate} />
    </Suspense>
  );
}

function ObjectEntries({ onNavigate }: { onNavigate: () => void }) {
  const { can } = useSession();
  const definitions = useObjectDefinitions().data ?? [];
  const inObjects = /^\/objects(\/|$)/.test(usePathname());
  const key = useSearchParams().get('key');
  const configure = can('objects.configure');
  if (!can('objects.view') || (!definitions.length && !configure)) {
    return null;
  }

  const current = inObjects ? definitions.find((d) => d.key === key) : undefined;
  return (
    <SidebarGroup>
      <SidebarGroupLabel>业务对象</SidebarGroupLabel>
      <SidebarGroupContent>
        <SidebarMenu>
          {definitions.map((definition) => {
            return (
              <SidebarMenuItem key={definition.id}>
                <SidebarMenuButton asChild isActive={definition === current} tooltip={definition.name}>
                  <Link href={objectPaths.list(definition.key)} onClick={onNavigate}>
                    <ObjectIcon name={definition.icon} />
                    <span>{definition.name}</span>
                  </Link>
                </SidebarMenuButton>
              </SidebarMenuItem>
            );
          })}
          {configure ? (
            <SidebarMenuItem>
              <SidebarMenuButton asChild isActive={inObjects && !current} tooltip='管理业务对象' className={definitions.length ? 'text-sidebar-foreground/70' : undefined}>
                <Link href={objectPaths.overview} onClick={onNavigate}>
                  <Icons.objects />
                  <span>{definitions.length ? '管理业务对象' : '添加业务对象'}</span>
                </Link>
              </SidebarMenuButton>
            </SidebarMenuItem>
          ) : null}
        </SidebarMenu>
      </SidebarGroupContent>
    </SidebarGroup>
  );
}
