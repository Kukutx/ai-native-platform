'use client';

import { useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import type { CrmRecordType } from '@ainative/api-client';
import { CustomFieldList, toFormValues, toRequestValues, type CustomValues } from '@/components/app/custom-fields';
import { catalogQueries } from '@/lib/catalogs';

export { CustomFieldInputs } from '@/components/app/custom-fields';

export function useCrmFields(recordType: CrmRecordType) {
  return useQuery(catalogQueries.crmFields(recordType));
}

/** 新建、编辑表单里的自定义字段状态。 */
export function useCustomFieldForm(recordType: CrmRecordType, stored?: Record<string, unknown>) {
  const fields = useCrmFields(recordType);
  const [edited, setEdited] = useState<CustomValues | null>(null);
  const values = edited ?? toFormValues(fields.data ?? [], stored);
  return {
    fields: fields.data ?? [],
    values,
    onChange: setEdited,
    // 字段定义还没加载时不提交，编辑时不会误把已有的值清空。
    request: () => (fields.data ? toRequestValues(fields.data, values) : undefined),
  };
}

/** 详情页资料卡里的自定义字段；没有定义字段时不显示。 */
export function CustomFieldValues({ recordType, values }: { recordType: CrmRecordType; values: Record<string, unknown> }) {
  const fields = useCrmFields(recordType);
  return <CustomFieldList fields={fields.data ?? []} values={values} />;
}
