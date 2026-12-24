'use client';

import { useState } from 'react';
import { useRouter } from 'next/navigation';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { toast } from 'sonner';
import type { CustomFieldType, ObjectDefinitionDto, ObjectLinkTargetDto, SaveObjectDefinitionRequest } from '@ainative/api-client';
import { useConfirm } from '@/components/app/confirm-provider';
import { EditConflictAlert, isEditConflict, useEditVersion } from '@/components/app/edit-conflict';
import { fieldError, FieldMessage, fieldErrorsOf, type FieldErrors } from '@/components/app/field-errors';
import { Icons } from '@/components/icons';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import { Textarea } from '@/components/ui/textarea';
import { useUnsavedChangesGuard } from '@/hooks/use-unsaved-changes';
import { api } from '@/lib/api';
import { customFieldType } from '@/lib/labels';
import { queryKeys } from '@/lib/query-keys';
import { cn } from '@/lib/utils';
import { objectPaths, targetOf } from './data';
import { ObjectIcon, objectIcons } from './icons';
import type { ObjectTemplate } from './templates';

const MAX_FIELDS = 60;

interface DraftField {
  /** 只用于界面里区分各行。 */
  uid: string;
  /** 已经保存过的字段：标识、类型和关联目标不能再改。 */
  saved: boolean;
  key: string;
  label: string;
  type: CustomFieldType;
  options: string;
  required: boolean;
  description: string;
  linkTarget: string;
  showInList: boolean;
}

interface Draft {
  key: string;
  name: string;
  description: string;
  icon: string;
  titleLabel: string;
  numberPrefix: string;
  restricted: boolean;
  fields: DraftField[];
}

const uid = () => crypto.randomUUID();
const hasOptions = (type: CustomFieldType) => type === 'select' || type === 'multi_select';
const lines = (text: string) => [...new Set(text.split('\n').map((line) => line.trim()).filter(Boolean))];

function toDraft(source: ObjectTemplate | ObjectDefinitionDto | null | undefined, saved: boolean): Draft {
  return {
    key: source?.key ?? '',
    name: source?.name ?? '',
    description: source?.description ?? '',
    icon: source?.icon || 'table',
    titleLabel: source?.titleLabel ?? '名称',
    numberPrefix: source?.numberPrefix ?? '',
    restricted: source && 'restricted' in source ? source.restricted : false,
    fields: (source?.fields ?? []).map((f) => ({
      uid: uid(),
      saved,
      key: f.key,
      label: f.label,
      type: f.type ?? 'text',
      options: (f.options ?? []).join('\n'),
      required: f.required ?? false,
      description: f.description ?? '',
      linkTarget: f.linkTarget ?? '',
      showInList: f.showInList ?? true,
    })),
  };
}

/** 模板里关联的模块没有启用时，那个字段选不到目标，直接不带。 */
function fromTemplate(template: ObjectTemplate | null | undefined, targets: ObjectLinkTargetDto[], objectKeys: readonly string[]) {
  const draft = toDraft(template, false);
  return { ...draft, key: draft.key && suggestKey(draft.key, 'object', objectKeys), fields: draft.fields.filter((f) => f.type !== 'link' || targets.some((t) => t.key === f.linkTarget)) };
}

/** 没被占用的标识：名称是英文时取名称，否则按序号。 */
function suggestKey(name: string, prefix: string, taken: readonly string[]) {
  const base = name
    .trim()
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '_')
    .replace(/^[^a-z]+|_+$/g, '')
    .slice(0, 36);
  if (base && !taken.includes(base)) {
    return base;
  }

  for (let n = base ? 2 : 1; ; n++) {
    const key = `${base || prefix}_${n}`;
    if (!taken.includes(key)) {
      return key;
    }
  }
}

const RESERVED = ['id', 'title', 'created_at', 'updated_at'];

/** 没填标识的字段在保存时补上。 */
function toRequest(draft: Draft, definition: ObjectDefinitionDto | null, objectKeys: readonly string[]): Omit<SaveObjectDefinitionRequest, 'expectedUpdatedAt'> {
  const taken = [...RESERVED, ...draft.fields.map((f) => f.key.trim()).filter(Boolean)];
  return {
    key: definition?.key ?? (draft.key.trim() || suggestKey(draft.name, 'object', objectKeys)),
    name: draft.name.trim(),
    description: draft.description.trim(),
    icon: draft.icon,
    titleLabel: draft.titleLabel.trim(),
    numberPrefix: draft.numberPrefix.trim().toUpperCase(),
    restricted: draft.restricted,
    fields: draft.fields.map((f) => {
      const key = f.key.trim() || suggestKey(f.label, 'field', taken);
      taken.push(key);
      return {
        key,
        label: f.label.trim(),
        type: f.type,
        options: hasOptions(f.type) ? lines(f.options) : [],
        required: f.type !== 'checkbox' && f.required,
        description: f.description.trim(),
        linkTarget: f.type === 'link' ? f.linkTarget : undefined,
        showInList: f.showInList,
      };
    }),
  };
}

const snapshot = (draft: Draft) => JSON.stringify(draft, (key, value: unknown) => (key === 'uid' ? undefined : value));

/**
 * 业务对象的定义：名称、编号方式、访问范围和字段，整体保存。
 * definition 为空时新建，可以从 template 开始。
 */
export function DefinitionEditor({
  definition,
  template,
  objectKeys,
  targets,
}: {
  definition: ObjectDefinitionDto | null;
  template?: ObjectTemplate | null;
  /** 已经用掉的对象标识。 */
  objectKeys: readonly string[];
  /** 关联字段可以指向哪些记录。 */
  targets: ObjectLinkTargetDto[];
}) {
  const router = useRouter();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const [draft, setDraft] = useState<Draft>(() => (definition ? toDraft(definition, true) : fromTemplate(template, targets, objectKeys)));
  const [baseline, setBaseline] = useState(() => snapshot(draft));
  const [stored, setStored] = useState(definition);
  const set = (patch: Partial<Draft>) => setDraft((d) => ({ ...d, ...patch }));
  const setField = (id: string, patch: Partial<DraftField>) => setDraft((d) => ({ ...d, fields: d.fields.map((f) => (f.uid === id ? { ...f, ...patch } : f)) }));

  const edit = useEditVersion(definition, async () => {
    const list = await queryClient.fetchQuery({ queryKey: queryKeys.objectDefinitions, queryFn: ({ signal }) => api.objects.definitions.list(false, signal), staleTime: 0 });
    const latest = list.find((d) => d.id === definition!.id);
    if (!latest) {
      throw new Error('这个业务对象已经被删除。');
    }

    return latest;
  });
  const save = useMutation({
    mutationFn: () => {
      const request = { ...toRequest(draft, definition, objectKeys), expectedUpdatedAt: edit.expected() };
      return definition ? api.objects.definitions.update(definition.id, request) : api.objects.definitions.create(request);
    },
    onSuccess: async (saved) => {
      setBaseline(snapshot(draft));
      await queryClient.invalidateQueries({ queryKey: ['objects'] });
      toast.success(definition ? '已保存' : `业务对象「${saved.name}」已创建`);
      router.push(objectPaths.list(saved.key));
    },
    meta: { handledError: isEditConflict },
    onError: edit.onError,
  });
  const remove = useMutation({
    mutationFn: () => api.objects.definitions.delete(definition!.id),
    onSuccess: async () => {
      setBaseline(snapshot(draft));
      router.push(objectPaths.overview);
      await queryClient.invalidateQueries({ queryKey: ['objects'] });
    },
  });
  useUnsavedChangesGuard(snapshot(draft) !== baseline && !save.isSuccess && !remove.isSuccess);
  const errors = fieldErrorsOf(save.error);
  const busy = save.isPending || remove.isPending;

  const submit = async () => {
    // 删掉的字段和选项会带走记录里的值，保存前再确认一次。
    const lost = (stored?.fields ?? []).flatMap((before) => {
      const after = draft.fields.find((f) => f.saved && f.key === before.key);
      if (!after) {
        return [`字段「${before.label}」`];
      }

      const options = lines(after.options);
      return before.options.filter((o) => !options.includes(o)).map((o) => `「${before.label}」的选项「${o}」`);
    });
    if (
      !lost.length ||
      (await confirm({ title: '保存并清除相关内容？', description: `去掉了${lost.join('、')}，记录里已经填的这些内容会一并清除，不能恢复。给选项改名也算去掉旧的。`, confirmLabel: '保存' }))
    ) {
      save.mutate();
    }
  };

  const move = (index: number, offset: number) => {
    const next = [...draft.fields];
    const [item] = next.splice(index, 1);
    next.splice(index + offset, 0, item);
    set({ fields: next });
  };

  return (
    <form
      className='grid gap-6'
      onSubmit={(event) => {
        event.preventDefault();
        void submit();
      }}
    >
      <Card>
        <CardHeader>
          <CardTitle>基本信息</CardTitle>
        </CardHeader>
        <CardContent className='grid gap-4 sm:grid-cols-2'>
          <div className='grid gap-2 sm:col-span-2'>
            <Label htmlFor='object-name'>
              名称<span className='text-destructive'>*</span>
            </Label>
            <div className='flex gap-2'>
              <IconPicker value={draft.icon} onChange={(icon) => set({ icon })} />
              <Input id='object-name' value={draft.name} onChange={(e) => set({ name: e.target.value })} required maxLength={50} placeholder='例如：设备、租赁单、预约' />
            </div>
            <FieldMessage message={fieldError(errors, 'name')} />
          </div>
          <div className='grid gap-2 sm:col-span-2'>
            <Label htmlFor='object-description'>说明</Label>
            <Textarea
              id='object-description'
              rows={2}
              value={draft.description}
              onChange={(e) => set({ description: e.target.value })}
              maxLength={1000}
              placeholder='登记的是什么、什么时候新建。同事和智能体都会看到。'
            />
            <FieldMessage message={fieldError(errors, 'description')} />
          </div>
          <div className='grid gap-2'>
            <Label htmlFor='object-title-label'>
              标题字段的名称<span className='text-destructive'>*</span>
            </Label>
            <Input id='object-title-label' value={draft.titleLabel} onChange={(e) => set({ titleLabel: e.target.value })} required maxLength={50} placeholder='例如：设备名称、单号' />
            <p className='text-muted-foreground text-xs'>每条记录都有一个标题，列表和关联里显示的就是它。</p>
            <FieldMessage message={fieldError(errors, 'titleLabel')} />
          </div>
          <div className='grid gap-2'>
            <Label htmlFor='object-prefix'>自动编号前缀</Label>
            <Input
              id='object-prefix'
              value={draft.numberPrefix}
              onChange={(e) => set({ numberPrefix: e.target.value.toUpperCase() })}
              maxLength={10}
              pattern='[A-Z][A-Z0-9]*'
              title='大写字母开头，只能包含大写字母和数字'
              placeholder='不需要就留空'
            />
            <p className='text-muted-foreground text-xs'>{draft.numberPrefix ? `标题留空时自动编号：${draft.numberPrefix}-0001、${draft.numberPrefix}-0002…` : '适合单据；填了以后，标题可以留空自动编号。'}</p>
            <FieldMessage message={fieldError(errors, 'numberPrefix')} />
          </div>
          {definition ? null : (
            <div className='grid gap-2 sm:col-span-2'>
              <Label htmlFor='object-key'>标识</Label>
              <Input
                id='object-key'
                value={draft.key}
                onChange={(e) => set({ key: e.target.value })}
                maxLength={40}
                pattern='[a-z][a-z0-9_]*'
                title='小写字母开头，只能包含小写字母、数字和下划线'
                placeholder='留空自动生成'
                className='font-mono'
              />
              <p className='text-muted-foreground text-xs'>
                接口、自动化和智能体用它指代这个对象，例如 equipment。创建后不能修改。{draft.restricted ? '标识不保密，不要用它写敏感的内容。' : ''}
              </p>
              <FieldMessage message={fieldError(errors, 'key')} />
            </div>
          )}
          <div className='flex items-center justify-between gap-6 rounded-md border px-3 py-2 sm:col-span-2'>
            <div className='grid gap-1'>
              <Label htmlFor='object-restricted'>限制访问</Label>
              <p className='text-muted-foreground text-xs'>
                {draft.restricted
                  ? '只有角色或智能体单独得到这个对象的权限后才能看到它，在「设置 › 角色」里分配。以后用到它的执行记录和审批单也一样。'
                  : '能使用业务对象的成员都能看到。工资、合同这类内容可以打开限制。'}
              </p>
            </div>
            <Switch id='object-restricted' checked={draft.restricted} onCheckedChange={(restricted) => set({ restricted })} />
          </div>
        </CardContent>
      </Card>
      <Card>
        <CardHeader>
          <CardTitle>字段</CardTitle>
          <CardDescription>除了标题以外要登记的内容，按这里的顺序显示。字段保存后不能再改类型和关联哪类记录，需要时新增一个字段。</CardDescription>
        </CardHeader>
        <CardContent className='grid gap-3'>
          {draft.fields.map((field, index) => (
            <FieldRow
              key={field.uid}
              field={field}
              index={index}
              count={draft.fields.length}
              targets={targets}
              selfTarget={definition ? targetOf(definition.key) : undefined}
              errors={errors}
              onChange={(patch) => setField(field.uid, patch)}
              onMove={(offset) => move(index, offset)}
              onRemove={() => set({ fields: draft.fields.filter((f) => f.uid !== field.uid) })}
            />
          ))}
          <FieldMessage message={errors.fields?.[0]} />
          <Button
            type='button'
            variant='outline'
            className='w-fit'
            disabled={draft.fields.length >= MAX_FIELDS}
            onClick={() =>
              set({
                fields: [
                  ...draft.fields,
                  { uid: uid(), saved: false, key: '', label: '', type: 'text', options: '', required: false, description: '', linkTarget: '', showInList: true },
                ],
              })
            }
          >
            <Icons.add />
            添加字段
          </Button>
        </CardContent>
      </Card>
      <EditConflictAlert
        edit={edit}
        subject='业务对象'
        onLoadLatest={(latest) => {
          const next = toDraft(latest, true);
          setDraft(next);
          setBaseline(snapshot(next));
          setStored(latest);
          save.reset();
        }}
        onOverwrite={() => save.mutate()}
        disabled={busy}
      />
      {/* 字段多时页面很长，保存始终够得着。 */}
      <div className='bg-background/95 sticky bottom-0 z-10 -mx-1 flex flex-wrap items-center gap-2 border-t px-1 py-3 backdrop-blur'>
        <Button type='submit' disabled={busy || edit.conflict}>
          {save.isPending ? <Icons.spinner className='animate-spin' /> : null}
          {definition ? '保存' : '创建'}
        </Button>
        <Button type='button' variant='outline' onClick={() => router.push(definition ? objectPaths.list(definition.key) : objectPaths.overview)}>
          取消
        </Button>
        {definition ? (
          <Button
            type='button'
            variant='outline'
            className='ml-auto'
            disabled={busy}
            onClick={() =>
              void confirm({
                title: `删除业务对象「${definition.name}」？`,
                description: `${definition.recordCount ? `它的 ${definition.recordCount} 条记录会一并删除` : '它的定义和全部记录会一并删除'}，不能恢复。`,
                confirmLabel: '删除',
              }).then((ok) => ok && remove.mutate())
            }
          >
            <Icons.trash />
            删除这个业务对象
          </Button>
        ) : null}
      </div>
    </form>
  );
}

function FieldRow({
  field,
  index,
  count,
  targets,
  selfTarget,
  errors,
  onChange,
  onMove,
  onRemove,
}: {
  field: DraftField;
  index: number;
  count: number;
  targets: ObjectLinkTargetDto[];
  selfTarget?: string;
  errors: FieldErrors;
  onChange: (patch: Partial<DraftField>) => void;
  onMove: (offset: number) => void;
  onRemove: () => void;
}) {
  const [more, setMore] = useState(false);
  const id = `field-${field.uid}`;
  const error = (property: string) => fieldError(errors, `fields[${index}].${property}`);
  const name = field.label || `第 ${index + 1} 个字段`;
  // 关联的模块后来停用了：目标不在清单里，但仍然要显示出来。
  const known = targets.some((t) => t.key === field.linkTarget);
  return (
    <div className='grid gap-3 rounded-md border p-3'>
      <div className='flex flex-wrap items-start gap-2'>
        <div className='grid min-w-40 flex-1 gap-1'>
          <Input aria-label='字段名称' value={field.label} onChange={(e) => onChange({ label: e.target.value })} required maxLength={50} placeholder='字段名称，例如：状态' />
          <FieldMessage message={error('label')} />
        </div>
        <Select
          value={field.type}
          onValueChange={(type) => onChange({ type: type as CustomFieldType, showInList: type !== 'long_text' && field.showInList })}
          disabled={field.saved}
        >
          <SelectTrigger className='w-32' aria-label={`${name}的类型`}>
            <span>{customFieldType[field.type].label}</span>
          </SelectTrigger>
          <SelectContent>
            {(Object.keys(customFieldType) as CustomFieldType[]).map((type) => (
              <SelectItem key={type} value={type}>
                {customFieldType[type].label}
                <span className='text-muted-foreground text-xs'>{customFieldType[type].hint}</span>
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <div className='flex items-center'>
          <Button type='button' size='icon' variant='ghost' disabled={index === 0} onClick={() => onMove(-1)} aria-label={`上移${name}`}>
            <Icons.chevronUp className='size-4' />
          </Button>
          <Button type='button' size='icon' variant='ghost' disabled={index === count - 1} onClick={() => onMove(1)} aria-label={`下移${name}`}>
            <Icons.chevronDown className='size-4' />
          </Button>
          <Button type='button' size='icon' variant='ghost' onClick={onRemove} aria-label={`删除${name}`}>
            <Icons.trash className='size-4' />
          </Button>
        </div>
      </div>
      {hasOptions(field.type) ? (
        <div className='grid gap-1'>
          <Label htmlFor={`${id}-options`} className='text-muted-foreground text-xs font-normal'>
            选项，每行一个{field.saved ? '。改名等于去掉旧选项，记录里已经填的会清除' : ''}
          </Label>
          <Textarea id={`${id}-options`} rows={3} value={field.options} onChange={(e) => onChange({ options: e.target.value })} placeholder={'在库\n使用中\n维修中'} />
          <FieldMessage message={error('options')} />
        </div>
      ) : null}
      {field.type === 'link' ? (
        <div className='grid gap-1'>
          <Label htmlFor={`${id}-target`} className='text-muted-foreground text-xs font-normal'>
            关联哪类记录
          </Label>
          <Select value={field.linkTarget} onValueChange={(linkTarget) => onChange({ linkTarget })} disabled={field.saved}>
            <SelectTrigger id={`${id}-target`} className='w-full sm:w-72'>
              <SelectValue placeholder='请选择' />
            </SelectTrigger>
            <SelectContent>
              {targets.map((t) => (
                <SelectItem key={t.key} value={t.key}>
                  {t.name}
                  {t.key === selfTarget ? <span className='text-muted-foreground text-xs'>（自己）</span> : null}
                </SelectItem>
              ))}
              {field.linkTarget && !known ? <SelectItem value={field.linkTarget}>{field.linkTarget}（现在不可用）</SelectItem> : null}
            </SelectContent>
          </Select>
          <FieldMessage message={error('linkTarget')} />
        </div>
      ) : null}
      <div className='flex flex-wrap items-center gap-x-6 gap-y-2 text-sm'>
        {field.type !== 'checkbox' ? (
          <label className='flex items-center gap-2'>
            <Switch checked={field.required} onCheckedChange={(required) => onChange({ required })} />
            必填
          </label>
        ) : null}
        <label className='flex items-center gap-2'>
          <Switch checked={field.showInList} onCheckedChange={(showInList) => onChange({ showInList })} />
          列表里显示
        </label>
        <Button type='button' size='sm' variant='ghost' className='text-muted-foreground' aria-expanded={more} onClick={() => setMore(!more)}>
          更多
          <Icons.chevronDown className={cn('size-4 transition-transform', more && 'rotate-180')} />
        </Button>
      </div>
      {more || error('key') || error('description') ? (
        <div className='grid gap-3 sm:grid-cols-2'>
          <div className='grid gap-1'>
            <Label htmlFor={`${id}-description`} className='text-muted-foreground text-xs font-normal'>
              填写提示
            </Label>
            <Input id={`${id}-description`} value={field.description} onChange={(e) => onChange({ description: e.target.value })} maxLength={500} />
            <FieldMessage message={error('description')} />
          </div>
          <div className='grid gap-1'>
            <Label htmlFor={`${id}-key`} className='text-muted-foreground text-xs font-normal'>
              标识（接口、自动化和智能体用，创建后不能修改）
            </Label>
            <Input
              id={`${id}-key`}
              value={field.key}
              onChange={(e) => onChange({ key: e.target.value })}
              disabled={field.saved}
              maxLength={40}
              pattern='[a-z][a-z0-9_]*'
              title='小写字母开头，只能包含小写字母、数字和下划线'
              placeholder='留空自动生成'
              className='font-mono'
            />
            <FieldMessage message={error('key')} />
          </div>
        </div>
      ) : null}
    </div>
  );
}

function IconPicker({ value, onChange }: { value: string; onChange: (icon: string) => void }) {
  return (
    <Select value={Object.hasOwn(objectIcons, value) ? value : 'table'} onValueChange={onChange}>
      <SelectTrigger className='w-20 shrink-0' aria-label='图标'>
        <ObjectIcon name={value} className='size-4' />
      </SelectTrigger>
      <SelectContent>
        {Object.entries(objectIcons).map(([key, { label, icon: Icon }]) => (
          <SelectItem key={key} value={key}>
            <Icon className='size-4' />
            {label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  );
}
