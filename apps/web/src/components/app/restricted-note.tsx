import { Icons } from '@/components/icons';

/** 这里有限制访问的业务对象的内容，当前登录的人看不到时，说明原因，不留一块空白。 */
export function RestrictedNote({ children }: { children: string }) {
  return (
    <p className='text-muted-foreground flex items-start gap-2 text-sm'>
      <Icons.lock className='mt-0.5 size-4 shrink-0' aria-hidden />
      {children}
    </p>
  );
}
