'use client';

import Link from 'next/link';
import { usePathname, useRouter } from 'next/navigation';
import { useMutation, useQuery } from '@tanstack/react-query';
import { useTheme } from 'next-themes';
import { toast } from 'sonner';
import type { TenantSummaryDto } from '@ainative/api-client';
import { Icons } from '@/components/icons';
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from '@/components/ui/dropdown-menu';
import {
  Sidebar,
  SidebarContent,
  SidebarFooter,
  SidebarGroup,
  SidebarGroupContent,
  SidebarHeader,
  SidebarMenu,
  SidebarMenuBadge,
  SidebarMenuButton,
  SidebarMenuItem,
  SidebarTrigger,
  useSidebar,
} from '@/components/ui/sidebar';
import { Spinner } from '@/components/ui/spinner';
import { ObjectsNav } from '@/features/objects/objects-nav';
import { api } from '@/lib/api';
import { PRODUCT_NAME } from '@/lib/config';
import { queryKeys } from '@/lib/query-keys';
import { cn } from '@/lib/utils';
import { navigation, navigationEntryFor } from './navigation';
import { useSession } from './session-provider';
import { SidebarResizer } from './sidebar-resizer';

export function AppSidebar({ width, onWidthChange }: { width: number; onWidthChange: (width: number) => void }) {
  const pathname = usePathname();
  const router = useRouter();
  const { session, can, signOut, switchTenant } = useSession();
  const { isMobile, open, setOpenMobile } = useSidebar();
  const { resolvedTheme, setTheme } = useTheme();
  const active = navigationEntryFor(pathname);
  const pending = useQuery({
    queryKey: queryKeys.approvals('pending'),
    queryFn: ({ signal }) => api.approvals.list('pending', signal),
    enabled: can('approvals.view'),
  });
  // 只数自己能处理的：内容看不到的要由别人处理。
  const waiting = pending.data?.filter((approval) => !approval.contentHidden).length ?? 0;
  // 切换失败时由全局错误提示说明原因；成功后回到当前模块的首页，原来打开的记录属于上一个空间。
  const switching = useMutation({
    mutationFn: (tenant: TenantSummaryDto) => switchTenant(tenant.id),
    onSuccess: (switched, tenant) => {
      if (!switched) {
        return;
      }

      toast.success(`已切换到「${tenant.name}」`);
      router.push(active?.href ?? '/');
    },
  });
  const closeOnMobile = () => {
    if (isMobile) {
      setOpenMobile(false);
    }
  };

  return (
    <Sidebar collapsible='icon' mobileTitle='菜单' className='[&_[data-sidebar=menu-badge]]:opacity-[var(--sidebar-label-opacity,1)] [&_[data-sidebar=menu-button]>:not(:first-child)]:opacity-[var(--sidebar-label-opacity,1)]'>
      {/* 收起后按钮叠到标志下面，去掉页头下边和导航上边的留白，导航图标的位置就和展开时一样，不会往下跳。 */}
      <SidebarHeader className={cn('flex-row items-center gap-1 group-data-[collapsible=icon]:flex-col group-data-[collapsible=icon]:pb-0', isMobile && 'pr-11')}>
        <SidebarMenu className='min-w-0 flex-1'>
          <SidebarMenuItem>
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <SidebarMenuButton size='lg' disabled={switching.isPending} aria-label='切换空间' title={session?.tenant.name}>
                  <div className='bg-primary text-primary-foreground flex size-8 shrink-0 items-center justify-center rounded-lg'>
                    {switching.isPending ? <Spinner /> : <Icons.sparkles className='size-4' />}
                  </div>
                  <div className='grid flex-1 text-left text-sm leading-tight'>
                    <span className='truncate font-medium'>{switching.isPending ? '正在切换…' : (session?.tenant.name ?? '工作空间')}</span>
                    <span className='text-muted-foreground truncate text-xs'>{PRODUCT_NAME}</span>
                  </div>
                  <Icons.chevronsUpDown className='ml-auto size-4' />
                </SidebarMenuButton>
              </DropdownMenuTrigger>
              <DropdownMenuContent align='start' className='min-w-56'>
                <DropdownMenuLabel className='text-muted-foreground text-xs'>切换空间</DropdownMenuLabel>
                {session?.tenants.map((tenant) => {
                  const current = tenant.id === session.tenant.id;
                  return (
                    <DropdownMenuItem key={tenant.id} disabled={switching.isPending} onSelect={() => !current && switching.mutate(tenant)}>
                      {tenant.name}
                      {current ? <Icons.check className='ml-auto size-4' /> : null}
                    </DropdownMenuItem>
                  );
                })}
              </DropdownMenuContent>
            </DropdownMenu>
          </SidebarMenuItem>
        </SidebarMenu>
        {isMobile ? null : <SidebarTrigger aria-label={open ? '收起侧栏' : '展开侧栏'} title={open ? '收起侧栏' : '展开侧栏'} className='text-muted-foreground shrink-0' />}
      </SidebarHeader>
      <SidebarContent className='group-data-[collapsible=icon]:overflow-x-hidden group-data-[collapsible=icon]:overflow-y-auto group-data-[collapsible=icon]:[scrollbar-width:none]'>
        <SidebarGroup className='group-data-[collapsible=icon]:pt-0'>
          <SidebarGroupContent>
            <SidebarMenu>
              {navigation
                // 业务对象单独成组，每个对象一个入口。
                .filter((item) => item.href !== '/objects' && can(item.feature))
                .map((item) => (
                  <SidebarMenuItem key={item.href}>
                    <SidebarMenuButton asChild isActive={active?.href === item.href} tooltip={item.label}>
                      <Link href={item.href} onClick={closeOnMobile}>
                        <item.icon />
                        <span>{item.label}</span>
                      </Link>
                    </SidebarMenuButton>
                    {item.href === '/approvals' && waiting ? (
                      <SidebarMenuBadge aria-label={`${waiting} 个待审批`}>{waiting}</SidebarMenuBadge>
                    ) : null}
                  </SidebarMenuItem>
                ))}
            </SidebarMenu>
          </SidebarGroupContent>
        </SidebarGroup>
        <ObjectsNav onNavigate={closeOnMobile} />
      </SidebarContent>
      <SidebarFooter>
        <SidebarMenu>
          <SidebarMenuItem>
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <SidebarMenuButton size='lg' aria-label='账号菜单' title={session?.user.displayName}>
                  <div className='bg-muted flex size-8 shrink-0 items-center justify-center rounded-full text-sm font-medium'>
                    {session?.user.displayName.slice(0, 1) ?? '我'}
                  </div>
                  <div className='grid flex-1 text-left text-sm leading-tight'>
                    <span className='truncate font-medium'>{session?.user.displayName}</span>
                    <span className='text-muted-foreground truncate text-xs'>{session?.user.email}</span>
                  </div>
                </SidebarMenuButton>
              </DropdownMenuTrigger>
              <DropdownMenuContent align='end' side='top' className='min-w-56'>
                <DropdownMenuItem onSelect={() => setTheme(resolvedTheme === 'dark' ? 'light' : 'dark')}>
                  {resolvedTheme === 'dark' ? <Icons.sun className='size-4' /> : <Icons.moon className='size-4' />}
                  {resolvedTheme === 'dark' ? '浅色模式' : '深色模式'}
                </DropdownMenuItem>
                <DropdownMenuSeparator />
                <DropdownMenuItem onSelect={signOut}>
                  <Icons.logout className='size-4' />
                  退出登录
                </DropdownMenuItem>
              </DropdownMenuContent>
            </DropdownMenu>
          </SidebarMenuItem>
        </SidebarMenu>
      </SidebarFooter>
      <SidebarResizer width={width} onWidthChange={onWidthChange} />
    </Sidebar>
  );
}
