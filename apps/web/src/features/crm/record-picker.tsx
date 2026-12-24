'use client';

import { SearchPicker, type PickedRecord } from '@/components/app/search-picker';
import { api } from '@/lib/api';
import { queryKeys } from '@/lib/query-keys';

export type { PickedRecord };

/** 按名称搜索并选择一个客户或联系人。 */
export function RecordPicker({
  kind,
  value,
  onChange,
  companyId,
  placeholder,
}: {
  kind: 'company' | 'contact';
  value: PickedRecord | null;
  onChange: (record: PickedRecord | null) => void;
  /** 选联系人时只在这个客户下找。 */
  companyId?: string;
  placeholder?: string;
}) {
  return (
    <SearchPicker
      value={value}
      onChange={onChange}
      placeholder={placeholder ?? (kind === 'company' ? '搜索客户名称' : '搜索联系人')}
      queryKey={(search) => (kind === 'company' ? queryKeys.crmCompanies({ search, picker: true }) : queryKeys.crmContacts({ search, companyId, picker: true }))}
      search={async (term, signal) => {
        if (kind === 'company') {
          const page = await api.crm.companies.list(term, undefined, undefined, 1, 8, signal);
          return page.items.map((c) => ({ id: c.id, name: c.name, hint: c.industry || undefined }));
        }

        const page = await api.crm.contacts.list(term, companyId, undefined, undefined, 1, 8, signal);
        return page.items.map((c) => ({ id: c.id, name: c.name, hint: [c.companyName, c.title].filter(Boolean).join(' · ') || undefined }));
      }}
    />
  );
}
