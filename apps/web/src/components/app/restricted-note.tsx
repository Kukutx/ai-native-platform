import { Icons } from '@/components/icons';

/** 这里有限制访问的业务对象的内容，当前登录的人看不到时，说明原因，不留一块空白。 */
/** 列表里的一行：内容隐藏时代替摘要。 */
export function RestrictedLabel() {
  return (
    <span className='text-muted-foreground inline-flex items-center gap-1'>
      <Icons.lock className='size-3.5 shrink-0' aria-hidden />
      内容限制访问
    </span>
  );
}

export function RestrictedNote({ children }: { children: string }) {
  return (
    <p className='text-muted-foreground flex items-start gap-2 text-sm'>
      <Icons.lock className='mt-0.5 size-4 shrink-0' aria-hidden />
      {children}
    </p>
  );
}
