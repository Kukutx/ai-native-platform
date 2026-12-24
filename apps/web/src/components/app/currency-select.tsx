'use client';

import { useMemo } from 'react';
import { useSession } from '@/components/app/session-provider';
import { Select, SelectContent, SelectGroup, SelectItem, SelectLabel, SelectSeparator, SelectTrigger, SelectValue } from '@/components/ui/select';
import { cn } from '@/lib/utils';

const COMMON = ['CNY', 'USD', 'EUR', 'HKD', 'JPY', 'GBP'];

let known: string[] | undefined;

/** 浏览器认识的货币；取不到时只列常用的。金额保存到两位小数，所以不列要用三位小数的（科威特第纳尔等）。 */
function allCurrencies() {
  try {
    known ??= Intl.supportedValuesOf('currency').filter((currency) => (new Intl.NumberFormat('en', { style: 'currency', currency }).resolvedOptions().maximumFractionDigits ?? 2) <= 2);
    return known;
  } catch {
    return COMMON;
  }
}

/** 选货币：空间的默认货币和常用的排在最前，下面是全部；打开后可以直接敲代码跳到那一项。 */
export function CurrencySelect({
  id,
  value,
  onChange,
  disabled,
  className,
}: {
  id?: string;
  value: string;
  onChange: (currency: string) => void;
  disabled?: boolean;
  className?: string;
}) {
  const { session } = useSession();
  const preferred = session?.tenant.defaultCurrency;
  const { common, others, nameOf } = useMemo(() => {
    const first = [...new Set([preferred, ...COMMON, value].filter((c): c is string => !!c))];
    const names = new Intl.DisplayNames('zh-CN', { type: 'currency', fallback: 'none' });
    return { common: first, others: allCurrencies().filter((c) => !first.includes(c)), nameOf: (c: string) => names.of(c) };
  }, [preferred, value]);
  const item = (currency: string) => (
    <SelectItem key={currency} value={currency} textValue={currency}>
      <span className='w-9'>{currency}</span>
      <span className='text-muted-foreground'>{nameOf(currency)}</span>
    </SelectItem>
  );

  return (
    <Select value={value} onValueChange={onChange} disabled={disabled}>
      <SelectTrigger id={id} className={cn('w-24', className)} aria-label={id ? undefined : '货币'}>
        <SelectValue>{value}</SelectValue>
      </SelectTrigger>
      <SelectContent>
        <SelectGroup>
          <SelectLabel>常用</SelectLabel>
          {common.map(item)}
        </SelectGroup>
        {others.length ? (
          <>
            <SelectSeparator />
            <SelectGroup>
              <SelectLabel>全部</SelectLabel>
              {others.map(item)}
            </SelectGroup>
          </>
        ) : null}
      </SelectContent>
    </Select>
  );
}
