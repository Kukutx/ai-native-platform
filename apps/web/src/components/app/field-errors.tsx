'use client';

import { useEffect, useRef, useState } from 'react';
import { toProblem } from '@ainative/api-client';

export type FieldErrors = Record<string, string[]>;

/** 接口返回的字段错误；没有时返回空对象（总体错误由全局提示显示）。 */
export function fieldErrorsOf(error: unknown): FieldErrors {
  return error ? (toProblem(error).errors ?? {}) : {};
}

/** 取某个字段的第一条错误，子项的错误也算在内（例如 headers[0].Value 归到 headers）。 */
export function fieldError(errors: FieldErrors, field: string) {
  const target = field.toLowerCase();
  for (const [key, messages] of Object.entries(errors)) {
    const name = key.replace(/^\./, '').toLowerCase();
    if (name === target || name.startsWith(`${target}[`) || name.startsWith(`${target}.`)) {
      return messages[0];
    }
  }

  return undefined;
}

/**
 * 表单里的字段错误：改过的字段不再显示上次保存时的错误，保存失败时跳到第一个出错的输入框。
 * formRef 放在表单上，出错的输入框要带 aria-invalid。
 */
export function useFieldErrors(error: unknown) {
  const formRef = useRef<HTMLFormElement>(null);
  const [edited, setEdited] = useState<{ error: unknown; fields: ReadonlySet<string> }>({ error, fields: new Set() });
  const fields = edited.error === error ? edited.fields : new Set<string>();
  const errors = fieldErrorsOf(error);
  useEffect(() => {
    if (error) {
      formRef.current?.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus();
    }
  }, [error]);

  return {
    formRef,
    errorOf: (field: string) => (fields.has(field) ? undefined : fieldError(errors, field)),
    /** 这个字段刚改过，旧的错误不再适用。 */
    clearError: (field: string) => setEdited({ error, fields: new Set([...fields, field]) }),
  };
}

export function FieldMessage({ message }: { message?: string }) {
  return message ? <p className='text-destructive text-xs'>{message}</p> : null;
}
