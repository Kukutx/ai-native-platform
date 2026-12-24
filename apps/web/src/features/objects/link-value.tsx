import Link from 'next/link';
import type { ObjectLinkDto } from '@ainative/api-client';
import { linkHref, linkTitle } from './data';

/** 关联字段的显示：能打开的给链接，已删除或没有权限的说明原因。 */
export function LinkValue({ link }: { link: ObjectLinkDto | undefined }) {
  if (!link) {
    return <span className='text-muted-foreground'>—</span>;
  }

  if (link.status !== 'found') {
    return <span className='text-muted-foreground italic'>{linkTitle(link)}</span>;
  }

  const href = linkHref(link.target, link.id);
  return href ? (
    <Link href={href} className='hover:underline'>
      {linkTitle(link)}
    </Link>
  ) : (
    linkTitle(link)
  );
}
