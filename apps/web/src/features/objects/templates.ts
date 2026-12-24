import type { SaveObjectFieldItem } from '@ainative/api-client';

export interface ObjectTemplate {
  key: string;
  name: string;
  icon: string;
  titleLabel: string;
  numberPrefix: string;
  description: string;
  fields: SaveObjectFieldItem[];
}

type Extra = Partial<Omit<SaveObjectFieldItem, 'key' | 'label' | 'type'>>;

const field = (key: string, label: string, type: SaveObjectFieldItem['type'], extra: Extra = {}): SaveObjectFieldItem => ({
  key,
  label,
  type,
  options: [],
  required: false,
  description: '',
  showInList: type !== 'long_text',
  ...extra,
});

const note = field('note', '备注', 'long_text');

/** 常见业务的起点，选了以后照样可以改。关联的模块没有启用时，那个字段不会带上。 */
export const objectTemplates: ObjectTemplate[] = [
  {
    key: 'equipment',
    name: '设备',
    icon: 'tool',
    titleLabel: '设备名称',
    numberPrefix: '',
    description: '公司的设备和资产：在哪里、谁保管、能不能用。',
    fields: [
      field('code', '资产编号', 'text'),
      field('status', '状态', 'select', { options: ['在库', '使用中', '维修中', '已报废'], required: true }),
      field('keeper', '保管人', 'link', { linkTarget: 'member' }),
      field('bought_on', '购入日期', 'date'),
      field('price', '购入价格', 'number'),
      note,
    ],
  },
  {
    key: 'rental_order',
    name: '租赁单',
    icon: 'receipt',
    titleLabel: '单号',
    numberPrefix: 'ZL',
    description: '租给谁、租什么、什么时候还。',
    fields: [
      field('customer', '客户', 'link', { linkTarget: 'crm_company' }),
      field('item', '租赁物', 'text', { required: true }),
      field('status', '状态', 'select', { options: ['待交付', '租赁中', '已归还', '已取消'], required: true }),
      field('starts_on', '开始日期', 'date', { required: true }),
      field('ends_on', '归还日期', 'date'),
      field('amount', '租金', 'number'),
      field('handler', '经办人', 'link', { linkTarget: 'member' }),
      note,
    ],
  },
  {
    key: 'membership',
    name: '会员',
    icon: 'badge',
    titleLabel: '姓名',
    numberPrefix: '',
    description: '会员的等级、有效期和联系方式。',
    fields: [
      field('phone', '手机', 'text', { required: true }),
      field('level', '等级', 'select', { options: ['普通', '银卡', '金卡'], required: true }),
      field('joined_on', '入会日期', 'date'),
      field('expires_on', '到期日期', 'date'),
      field('balance', '储值余额', 'number'),
      note,
    ],
  },
  {
    key: 'appointment',
    name: '预约',
    icon: 'calendar',
    titleLabel: '预约号',
    numberPrefix: 'YY',
    description: '谁在什么时间来、由谁接待。',
    fields: [
      field('contact', '联系人', 'link', { linkTarget: 'crm_contact' }),
      field('visits_on', '日期', 'date', { required: true }),
      field('time_slot', '时间段', 'text', { description: '例如 14:00–15:00' }),
      field('status', '状态', 'select', { options: ['已预约', '已到店', '已取消', '未到'], required: true }),
      field('staff', '接待人', 'link', { linkTarget: 'member' }),
      note,
    ],
  },
  {
    key: 'contract',
    name: '合同',
    icon: 'certificate',
    titleLabel: '合同名称',
    numberPrefix: '',
    description: '合同的对方、金额和到期时间。',
    fields: [
      field('counterparty', '对方', 'link', { linkTarget: 'crm_company' }),
      field('status', '状态', 'select', { options: ['起草', '审批中', '履行中', '已结束'], required: true }),
      field('amount', '金额', 'number'),
      field('signed_on', '签订日期', 'date'),
      field('expires_on', '到期日期', 'date'),
      field('owner', '负责人', 'link', { linkTarget: 'member' }),
      note,
    ],
  },
  {
    key: 'service_ticket',
    name: '服务单',
    icon: 'clipboard',
    titleLabel: '单号',
    numberPrefix: 'FW',
    description: '客户报修、投诉和咨询的处理过程。',
    fields: [
      field('customer', '客户', 'link', { linkTarget: 'crm_company' }),
      field('kind', '类型', 'select', { options: ['报修', '投诉', '咨询'], required: true }),
      field('status', '状态', 'select', { options: ['待处理', '处理中', '已解决', '已关闭'], required: true }),
      field('assignee', '处理人', 'link', { linkTarget: 'member' }),
      field('due_on', '要求完成日期', 'date'),
      field('content', '问题描述', 'long_text', { required: true }),
    ],
  },
];
