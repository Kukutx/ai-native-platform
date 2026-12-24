'use client';

import { useState } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import type { ObjectDefinitionDto, ObjectRecordDto } from '@ainative/api-client';
import { CustomFieldInputs, toFormValues, toRequestValues, type CustomValues } from '@/components/app/custom-fields';
import { EditConflictAlert, isEditConflict, ReloadableForm, useEditVersion } from '@/components/app/edit-conflict';
import { FieldMessage, useFieldErrors } from '@/components/app/field-errors';
import type { PickedRecord } from '@/components/app/search-picker';
import { Button } from '@/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from '@/components/ui/dialog';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';
import { linkTitle } from './data';
import { LinkPicker } from './link-picker';

/** 从别的页面新建时预先填好的关联，例如在客户页里给这个客户新建租赁单。 */
export interface LinkDefault {
  field: string;
  record: PickedRecord;
}

/** record 为空时新建。 */
export function RecordFormDialog({
  open,
  definition,
  record,
  link,
  onOpenChange,
  onSaved,
}: {
  open: boolean;
  definition: ObjectDefinitionDto;
  record?: ObjectRecordDto | null;
  link?: LinkDefault;
  onOpenChange: (open: boolean) => void;
  onSaved?: (record: ObjectRecordDto) => void;
}) {
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className='max-h-[90vh] overflow-y-auto sm:max-w-2xl'>
        {open ? (
          <ReloadableForm entity={record ?? null}>
            {(current, reload, key) => (
              <RecordForm key={key} definition={definition} record={current} link={link} onReload={reload} onClose={() => onOpenChange(false)} onSaved={onSaved} />
            )}
          </ReloadableForm>
        ) : null}
      </DialogContent>
    </Dialog>
  );
}

function RecordForm({
  definition,
  record,
  link,
  onReload,
  onClose,
  onSaved,
}: {
  definition: ObjectDefinitionDto;
  record: ObjectRecordDto | null;
  link?: LinkDefault;
  onReload: (latest: ObjectRecordDto) => void;
  onClose: () => void;
  onSaved?: (record: ObjectRecordDto) => void;
}) {
  const queryClient = useQueryClient();
  const [title, setTitle] = useState(record?.title ?? '');
  const [values, setValues] = useState<CustomValues>(() =>
    record ? toFormValues(definition.fields, record.values) : link ? { [link.field]: link.record.id } : {},
  );
  // 关联字段存的是 ID，名称另外记着：已有的来自记录，新选的来自搜索结果。
  const [names, setNames] = useState<Record<string, string>>(() => ({
    ...Object.fromEntries(Object.values(record?.links ?? {}).map((l) => [l.id, linkTitle(l)])),
    ...(link ? { [link.record.id]: link.record.name } : {}),
  }));
  const edit = useEditVersion(record, () => {
    const id = record!.id;
    return queryClient.fetchQuery({ queryKey: queryKeys.objectRecord(definition.key, id), queryFn: ({ signal }) => api.objects.records.get(definition.key, id, signal), staleTime: 0 });
  });
  const save = useMutation({
    mutationFn: () => {
      const request = { title: title.trim(), values: toRequestValues(definition.fields, values), expectedUpdatedAt: edit.expected() };
      return record ? api.objects.records.update(definition.key, record.id, request) : api.objects.records.create(definition.key, request);
    },
    onSuccess: async (saved) => {
      await queryClient.invalidateQueries({ queryKey: ['objects'] });
      onSaved?.(saved);
      onClose();
    },
    meta: { handledError: isEditConflict },
    onError: (error) => {
      edit.onError(error);
      void queryClient.invalidateQueries({ queryKey: ['objects'] });
    },
  });
  const { formRef, errorOf, clearError } = useFieldErrors(save.error);
  const numbered = definition.numberPrefix !== '';

  return (
    <form
      ref={formRef}
      className='grid gap-4'
      onSubmit={(event) => {
        event.preventDefault();
        save.mutate();
      }}
    >
      <DialogHeader>
        <DialogTitle>
          {record ? '编辑' : '新建'}
          {definition.name}
        </DialogTitle>
        {definition.description ? <DialogDescription>{definition.description}</DialogDescription> : null}
      </DialogHeader>
      <div className='grid gap-2'>
        <Label htmlFor='record-title'>
          {definition.titleLabel}
          {numbered ? null : <span className='text-destructive'>*</span>}
        </Label>
        <Input
          id='record-title'
          value={title}
          onChange={(e) => {
            setTitle(e.target.value);
            clearError('title');
          }}
          aria-invalid={errorOf('title') ? true : undefined}
          required={!numbered}
          maxLength={200}
          placeholder={numbered && !record ? `留空自动编号，例如 ${definition.numberPrefix}-0001` : undefined}
        />
        <FieldMessage message={errorOf('title')} />
      </div>
      <CustomFieldInputs
        compactText
        className=''
        fields={definition.fields}
        values={values}
        onChange={(next, key) => {
          setValues(next);
          clearError(`values.${key}`);
        }}
        errors={(key) => errorOf(`values.${key}`)}
        renderLink={(field, id, onChange) => (
          <LinkPicker
            id={`custom-${field.key}`}
            target={field.linkTarget!}
            value={id ? { id, name: names[id] ?? '已选择' } : null}
            invalid={!!errorOf(`values.${field.key}`)}
            onChange={(picked) => {
              if (picked) {
                setNames((current) => ({ ...current, [picked.id]: picked.name }));
              }

              onChange(picked?.id ?? '');
            }}
          />
        )}
      />
      <EditConflictAlert edit={edit} subject={definition.name} onLoadLatest={onReload} onOverwrite={() => save.mutate()} disabled={save.isPending} />
      <DialogFooter>
        <Button type='button' variant='outline' onClick={onClose}>
          取消
        </Button>
        <Button type='submit' disabled={save.isPending || edit.conflict}>
          保存
        </Button>
      </DialogFooter>
    </form>
  );
}
