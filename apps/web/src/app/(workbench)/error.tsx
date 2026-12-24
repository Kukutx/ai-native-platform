'use client';

import { Button } from '@/components/ui/button';
import { Empty, EmptyContent, EmptyDescription, EmptyHeader, EmptyTitle } from '@/components/ui/empty';

/** 页面显示时出错：只替换内容区，侧边栏还在，可以重试或去别的页面，不会整个应用变成空白。 */
export default function WorkbenchError({ reset }: { error: Error; reset: () => void }) {
  return (
    <main className='flex flex-1 items-center justify-center p-6'>
      <Empty className='max-w-md'>
        <EmptyHeader>
          <EmptyTitle>这个页面出错了</EmptyTitle>
          <EmptyDescription>其他页面不受影响。可以重试；如果还是这样，请刷新浏览器。</EmptyDescription>
        </EmptyHeader>
        <EmptyContent>
          <Button onClick={reset}>重试</Button>
        </EmptyContent>
      </Empty>
    </main>
  );
}
