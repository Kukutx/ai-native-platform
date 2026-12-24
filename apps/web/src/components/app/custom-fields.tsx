'use client';

import type { CustomFieldType } from '@ainative/api-client';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { formatDate } from '@/lib/labels';
import { cn } from '@/lib/utils';
import { FieldMessage } from './field-errors';

/** 自定义字段的定义，客户管理的字段和业务对象的字段都满足。 */
export interface CustomFieldSpec {
  key: string;
  label: string;
  type: CustomFieldType;
  options: string[];
  required: boolean;
  description: string;
}

/** 表单里的自定义字段值：文本、数字、日期、单选、关联（对方的 ID）为字符串，多选为数组，是否为布尔。 */
export type CustomValues = Record<string, string | string[] | boolean>;

const NONE = '__none__';

/** 记录里存的值转成表单值。 */
export function toFormValues(fields: CustomFieldSpec[], stored: Record<string, unknown> | undefined): CustomValues {
  const values: CustomValues = {};
  for (const field of fields) {
    const value = stored?.[field.key];
    if (value === undefined || value === null) {
      continue;
    }

    if (field.type === 'multi_select') {
      values[field.key] = Array.isArray(value) ? value.map(String) : [String(value)];
    } else if (field.type === 'checkbox') {
      values[field.key] = value === true;
    } else {
      values[field.key] = String(value);
    }
  }

  return values;
}

/**
 * 表单值转成接口提交的内容：只带当前定义的字段，空值不提交。
 * 编辑时接口按整体替换处理，没带的字段会被清空，所以这里总是带上全部有值的字段。
 */
export function toRequestValues(fields: CustomFieldSpec[], values: CustomValues): Record<string, unknown> {
  const result: Record<string, unknown> = {};
  for (const field of fields) {
    const value = values[field.key];
    if (typeof value === 'string' ? value.trim() : Array.isArray(value) ? value.length : value) {
      result[field.key] = typeof value === 'string' ? value.trim() : value;
    }
  }

  return result;
}

/** 表单里的自定义字段输入区；没有定义字段时不显示。 */
export function CustomFieldInputs<T extends CustomFieldSpec>({
  fields,
  values,
  onChange,
  errors,
  renderLink,
  compactText = false,
  className = 'border-t pt-4',
}: {
  fields: T[];
  values: CustomValues;
  /** key 是刚改的那个字段。 */
  onChange: (values: CustomValues, key: string) => void;
  /** 接口返回的字段错误，按字段标识取。 */
  errors?: (key: string) => string | undefined;
  /** 关联字段的输入框由调用方提供：要知道去哪里找对方。 */
  renderLink?: (field: T, value: string, onChange: (id: string) => void) => React.ReactNode;
  /** 文本字段只占一行（内容变长时自动增高），有单独的长文本类型时使用。 */
  compactText?: boolean;
  className?: string;
}) {
  if (!fields.length) {
    return null;
  }

  const set = (key: string, value: string | string[] | boolean) => onChange({ ...values, [key]: value }, key);
  return (
    <div className={cn('grid gap-4 sm:grid-cols-2', className)}>
      {fields.map((field) => {
        const id = `custom-${field.key}`;
        const error = errors?.(field.key);
        const invalid = error ? true : undefined;
        const wide = (field.type === 'text' && !compactText) || field.type === 'long_text' || field.type === 'multi_select';
        const label = (
          <Label htmlFor={id}>
            {field.label}
            {field.required ? <span className='text-destructive'>*</span> : null}
          </Label>
        );
        const hint = field.description ? <p className='text-muted-foreground text-xs'>{field.description}</p> : null;

        if (field.type === 'checkbox') {
          return (
            <div key={field.key} className='flex items-center justify-between gap-3 rounded-md border px-3 py-2'>
              <div className='grid gap-1'>
                {label}
                {hint}
              </div>
              <Switch id={id} checked={values[field.key] === true} onCheckedChange={(checked) => set(field.key, checked)} />
            </div>
          );
        }

        let input: React.ReactNode;
        if (field.type === 'select') {
          const value = typeof values[field.key] === 'string' && values[field.key] ? (values[field.key] as string) : NONE;
          input = (
            <Select value={value} onValueChange={(v) => set(field.key, v === NONE ? '' : v)}>
              <SelectTrigger id={id} className='w-full' aria-invalid={invalid}>
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={NONE}>未选择</SelectItem>
                {field.options.map((option) => (
                  <SelectItem key={option} value={option}>
                    {option}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          );
        } else if (field.type === 'multi_select') {
          const selected = Array.isArray(values[field.key]) ? (values[field.key] as string[]) : [];
          input = (
            <div id={id} role='group' aria-label={field.label} className='flex flex-wrap gap-2'>
              {field.options.map((option) => {
                const on = selected.includes(option);
                return (
                  <Button
                    key={option}
                    type='button'
                    size='sm'
                    variant={on ? 'default' : 'outline'}
                    aria-pressed={on}
                    onClick={() => set(field.key, on ? selected.filter((o) => o !== option) : [...selected, option])}
                  >
                    {option}
                  </Button>
                );
              })}
            </div>
          );
        } else if (field.type === 'link') {
          input = renderLink?.(field, (values[field.key] as string | undefined) ?? '', (linked) => set(field.key, linked));
        } else if (field.type === 'text' || field.type === 'long_text') {
          const long = field.type === 'long_text';
          input = (
            <Textarea
              id={id}
              rows={long ? 5 : compactText ? 1 : 2}
              aria-invalid={invalid}
              className={!long && compactText ? 'min-h-9 resize-none py-1.5' : undefined}
              maxLength={long ? 20000 : 2000}
              value={(values[field.key] as string | undefined) ?? ''}
              onChange={(e) => set(field.key, e.target.value)}
            />
          );
        } else {
          input = (
            <Input
              id={id}
              type={field.type === 'date' ? 'date' : 'text'}
              aria-invalid={invalid}
              inputMode={field.type === 'number' ? 'decimal' : undefined}
              value={(values[field.key] as string | undefined) ?? ''}
              onChange={(e) => set(field.key, e.target.value)}
            />
          );
        }

        return (
          <div key={field.key} className={cn('grid content-start gap-2', wide && 'sm:col-span-2')}>
            {label}
            {input}
            {hint}
            <FieldMessage message={error} />
          </div>
        );
      })}
    </div>
  );
}

/** 资料卡里的自定义字段；没有定义字段时不显示。 */
export function CustomFieldList<T extends CustomFieldSpec>({
  fields,
  values,
  renderLink,
  className = 'border-t pt-3',
}: {
  fields: T[];
  values: Record<string, unknown>;
  renderLink?: (field: T) => React.ReactNode;
  className?: string;
}) {
  if (!fields.length) {
    return null;
  }

  return (
    <dl className={cn('grid grid-cols-[minmax(0,6rem)_1fr] gap-x-3 gap-y-2', className)}>
      {fields.map((field) => (
        <div key={field.key} className='contents'>
          <dt className='text-muted-foreground truncate' title={field.label}>
            {field.label}
          </dt>
          <dd className='min-w-0 [overflow-wrap:anywhere] whitespace-pre-wrap'>
            {(field.type === 'link' ? renderLink?.(field) : formatCustomValue(field, values[field.key])) ?? <span className='text-muted-foreground'>—</span>}
          </dd>
        </div>
      ))}
    </dl>
  );
}

export function formatCustomValue(field: CustomFieldSpec, value: unknown): string | null {
  if (value === undefined || value === null || value === '' || (Array.isArray(value) && !value.length)) {
    return field.type === 'checkbox' ? '否' : null;
  }

  switch (field.type) {
    case 'checkbox':
      return value === true ? '是' : '否';
    case 'multi_select':
      return Array.isArray(value) ? value.join('、') : String(value);
    case 'date':
      return formatDate(String(value));
    case 'number':
      return typeof value === 'number' ? value.toLocaleString('zh-CN', { maximumFractionDigits: 6 }) : String(value);
    default:
      return String(value);
  }
}
