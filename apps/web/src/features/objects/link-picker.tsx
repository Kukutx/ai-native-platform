'use client';

import { SearchPicker, type PickedRecord } from '@/components/app/search-picker';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';

/** 填写关联字段：在目标里按名称搜索并选择一条记录。 */
export function LinkPicker({
  id,
  target,
  value,
  onChange,
  placeholder = '搜索并选择',
  invalid,
}: {
  id?: string;
  target: string;
  value: PickedRecord | null;
  onChange: (record: PickedRecord | null) => void;
  placeholder?: string;
  invalid?: boolean;
}) {
  return (
    <SearchPicker
      id={id}
      value={value}
      onChange={onChange}
      placeholder={placeholder}
      invalid={invalid}
      queryKey={(term) => queryKeys.objectLinks(target, term)}
      search={async (term, signal) => (await api.objects.links.search(target, term, 20, signal)).map((option) => ({ id: option.id, name: option.title }))}
    />
  );
}
