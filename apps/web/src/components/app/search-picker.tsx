'use client';

import { useDeferredValue, useEffect, useId, useState } from 'react';
import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { Icons } from '@/components/icons';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { cn } from '@/lib/utils';

export interface PickedRecord {
  id: string;
  name: string;
  hint?: string;
}

/**
 * 输入关键字搜索并选择一条记录。记录可能很多，不适合一次性放进下拉框；去哪里找由 search 决定。
 * 只有选中的才算数：离开时还没选，输入的文字会清掉，免得看起来像已经填好。
 */
export function SearchPicker({
  id,
  value,
  onChange,
  queryKey,
  search: find,
  placeholder,
  invalid,
}: {
  id?: string;
  value: PickedRecord | null;
  onChange: (record: PickedRecord | null) => void;
  queryKey: (term: string) => readonly unknown[];
  search: (term: string | undefined, signal: AbortSignal) => Promise<PickedRecord[]>;
  placeholder: string;
  invalid?: boolean;
}) {
  const listId = useId();
  const [search, setSearch] = useState('');
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(-1);
  const term = useDeferredValue(search.trim());
  const results = useQuery({
    queryKey: queryKey(term),
    queryFn: ({ signal }) => find(term || undefined, signal),
    enabled: open,
    placeholderData: keepPreviousData,
  });

  // Esc 只收起结果，不关掉外面的对话框：对话框在 document 的捕获阶段就处理按键，要在它之前（window）拦下。
  useEffect(() => {
    if (!open) {
      return;
    }

    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && !event.isComposing) {
        event.preventDefault();
        event.stopPropagation();
        setOpen(false);
        setActive(-1);
      }
    };
    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [open]);
  const close = () => {
    setSearch('');
    setOpen(false);
    setActive(-1);
  };
  const choose = (record: PickedRecord) => {
    onChange(record);
    close();
  };
  const options = results.data ?? [];

  if (value) {
    return (
      <div className='flex h-9 items-center justify-between rounded-md border px-3 text-sm'>
        <span className='truncate'>
          {value.name}
          {value.hint ? <span className='text-muted-foreground'> · {value.hint}</span> : null}
        </span>
        <Button type='button' size='icon' variant='ghost' className='size-6' onClick={() => onChange(null)} aria-label='清除'>
          <Icons.close className='size-4' />
        </Button>
      </div>
    );
  }

  return (
    <div className='relative'>
      <Icons.search className='text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2' aria-hidden />
      <Input
        id={id}
        role='combobox'
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete='list'
        aria-activedescendant={open && options[active] ? `${listId}-${active}` : undefined}
        aria-invalid={invalid || undefined}
        autoComplete='off'
        className='pl-8'
        value={search}
        onChange={(e) => {
          setSearch(e.target.value);
          setOpen(true);
          setActive(-1);
        }}
        onFocus={() => setOpen(true)}
        // 点击结果不会让输入框失去焦点（见下面的 onMouseDown），所以这里是真的离开了。
        onBlur={close}
        onKeyDown={(e) => {
          if (e.nativeEvent.isComposing) {
            return;
          }

          if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
            e.preventDefault();
            setOpen(true);
            if (options.length) {
              setActive((index) => (e.key === 'ArrowDown' ? (index + 1) % options.length : index <= 0 ? options.length - 1 : index - 1));
            }
          } else if (e.key === 'Enter' && open && options[active]) {
            // 只选中，不顺带提交表单。
            e.preventDefault();
            choose(options[active]);
          }
        }}
        placeholder={placeholder}
      />
      {open ? (
        <div id={listId} role='listbox' aria-label={placeholder} className='bg-popover absolute z-50 mt-1 max-h-64 w-full overflow-y-auto rounded-md border p-1 shadow-md'>
          {options.length ? (
            options.map((record, index) => (
              <button
                key={record.id}
                ref={index === active ? (node) => node?.scrollIntoView({ block: 'nearest' }) : undefined}
                id={`${listId}-${index}`}
                type='button'
                role='option'
                aria-selected={index === active}
                tabIndex={-1}
                className={cn('hover:bg-accent flex w-full flex-col items-start rounded-sm px-2 py-1.5 text-left text-sm', index === active && 'bg-accent')}
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => choose(record)}
              >
                <span>{record.name}</span>
                {record.hint ? <span className='text-muted-foreground text-xs'>{record.hint}</span> : null}
              </button>
            ))
          ) : (
            <p className='text-muted-foreground px-2 py-1.5 text-sm'>{results.isFetching ? '搜索中…' : '没有找到'}</p>
          )}
        </div>
      ) : null}
    </div>
  );
}
