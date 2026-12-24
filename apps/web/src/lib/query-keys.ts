/** 查询键集中定义，实时通道按实体失效对应的键。 */
export const queryKeys = {
  session: ['session'] as const,
  authOptions: ['auth-options'] as const,
  agents: ['agents'] as const,
  agent: (id: string) => ['agents', id] as const,
  orgChart: ['agents', 'org-chart'] as const,
  /** 任务列表：缓存的都是分页结果（PagedResultOfWorkItemDto）。 */
  workItems: (filters?: object) => ['work-items', filters ?? {}] as const,
  workItem: (id: string) => ['work-item', id] as const,
  /** 最近一次改状态后保存下来的任务（不含评论、子任务等详情）。 */
  savedWorkItem: (id: string) => ['saved-work-item', id] as const,
  runs: (agentId?: string) => ['runs', agentId ?? 'all'] as const,
  run: (id: string) => ['run', id] as const,
  approvals: (status?: string) => ['approvals', status ?? 'all'] as const,
  conversations: ['conversations'] as const,
  messages: (id: string) => ['messages', id] as const,
  members: ['members'] as const,
  roles: ['roles'] as const,
  modules: ['modules'] as const,
  usage: ['usage'] as const,
  models: ['models'] as const,
  knowledgeDocuments: (search?: string) => ['knowledge', 'documents', search ?? ''] as const,
  knowledgeDocument: (id: string) => ['knowledge', 'document', id] as const,
  knowledgeSearch: (query: string) => ['knowledge', 'search', query] as const,
  knowledgeStatus: ['knowledge', 'status'] as const,
  memories: (filters?: object) => ['memories', filters ?? {}] as const,
  apiKeys: ['api-keys'] as const,
  actions: ['actions'] as const,
  workflows: ['workflows'] as const,
  workflow: (id: string) => ['workflows', id] as const,
  workflowCatalog: ['workflows', 'catalog'] as const,
  workflowRuns: (filters?: object) => ['workflow-runs', filters ?? {}] as const,
  workflowRun: (id: string) => ['workflow-run', id] as const,
  projects: (filters?: object) => ['projects', filters ?? {}] as const,
  project: (id: string) => ['project', id] as const,
  projectSchedule: (id: string) => ['project', id, 'schedule'] as const,
  // 客户管理的数据互相关联（金额、计数、最近往来），任何 crm_* 变化都整体失效 ['crm']。
  crmPipeline: (ownerUserId?: string) => ['crm', 'pipeline', ownerUserId ?? 'all'] as const,
  crmStages: ['crm', 'stages'] as const,
  crmFields: (recordType?: string) => ['crm', 'fields', recordType ?? 'all'] as const,
  crmCompanies: (filters?: object) => ['crm', 'companies', filters ?? {}] as const,
  crmCompany: (id: string) => ['crm', 'company', id] as const,
  crmContacts: (filters?: object) => ['crm', 'contacts', filters ?? {}] as const,
  crmContact: (id: string) => ['crm', 'contact', id] as const,
  crmDeals: (filters?: object) => ['crm', 'deals', filters ?? {}] as const,
  crmDeal: (id: string) => ['crm', 'deal', id] as const,
  crmActivities: (filters: object) => ['crm', 'activities', filters] as const,
  // 进销存同理：订单会改库存，库存会改产品列表里的数量，任何 erp_* 变化都整体失效 ['erp']。
  erpSummary: ['erp', 'summary'] as const,
  erpProducts: (filters?: object) => ['erp', 'products', filters ?? {}] as const,
  erpProduct: (id: string) => ['erp', 'product', id] as const,
  erpCategories: ['erp', 'categories'] as const,
  erpWarehouses: ['erp', 'warehouses'] as const,
  erpStock: (filters?: object) => ['erp', 'stock', filters ?? {}] as const,
  erpMovements: (filters?: object) => ['erp', 'movements', filters ?? {}] as const,
  erpSalesOrders: (filters?: object) => ['erp', 'sales-orders', filters ?? {}] as const,
  erpSalesOrder: (id: string) => ['erp', 'sales-order', id] as const,
  erpPurchaseOrders: (filters?: object) => ['erp', 'purchase-orders', filters ?? {}] as const,
  erpPurchaseOrder: (id: string) => ['erp', 'purchase-order', id] as const,
  erpStockDocuments: (filters?: object) => ['erp', 'stock-documents', filters ?? {}] as const,
  // 经营分析：指标数据随业务变化失效（实时通道里限流），报表列表随报表变化失效。
  analyticsMetrics: ['analytics', 'metrics'] as const,
  analyticsOverview: (range: string) => ['analytics', 'data', 'overview', range] as const,
  analyticsQuery: (request: object) => ['analytics', 'data', 'query', request] as const,
  analyticsReports: ['analytics', 'reports'] as const,
  analyticsReport: (id: string) => ['analytics', 'report', id] as const,
  // 业务对象：记录之间互相关联（标题、反向关联），任何变化都整体失效 ['objects']。
  objectDefinitions: ['objects', 'definitions'] as const,
  objectDefinitionsWithCounts: ['objects', 'definitions', 'counts'] as const,
  objectKeys: ['objects', 'definitions', 'keys'] as const,
  objectRecords: (key: string, query?: object) => ['objects', 'records', key, query ?? {}] as const,
  objectRecord: (key: string, id: string) => ['objects', 'record', key, id] as const,
  objectLinkTargets: ['objects', 'link-targets'] as const,
  objectLinks: (target: string, search: string) => ['objects', 'links', target, search] as const,
  objectBacklinks: (target: string, id: string) => ['objects', 'backlinks', target, id] as const,
  mcpServers: ['integrations', 'mcp-servers'] as const,
  mcpServer: (id: string) => ['integrations', 'mcp-server', id] as const,
  secrets: ['integrations', 'secrets'] as const,
};

/** 业务数据变化时要刷新的经营分析数据。 */
const analyticsData = ['analytics', 'data'] as const;

/** 实体变化 → 需要失效的查询前缀。 */
export const invalidationMap: Record<string, (id: string) => readonly (readonly unknown[])[]> = {
  agent: () => [['agents'], ['runs']],
  // 任务变化会改变项目和里程碑的进度。
  work_item: (id) => [['work-items'], ['work-item', id], ['projects'], ['project'], analyticsData],
  // 删除项目或里程碑会把任务移出来，任务列表一并刷新。
  project: (id) => [['projects'], ['project', id], ['work-items'], analyticsData],
  run: (id) => [['runs'], ['run', id], ['agents'], analyticsData],
  approval: () => [['approvals']],
  // 消息一并刷新：在别的窗口或设备上确认过的操作，这里的卡片也要跟着变。
  conversation: (id) => [['conversations'], ['messages', id]],
  module: () => [['modules'], ['session'], ['actions'], ['workflows', 'catalog'], ['analytics']],
  knowledge_document: () => [['knowledge']],
  memory: () => [['memories'], ['knowledge', 'search'], ['knowledge', 'status']],
  workflow: () => [['workflows']],
  // 运行状态变化也会改变列表里的"最近一次运行"。
  workflow_run: (id) => [['workflow-runs'], ['workflow-run', id], ['workflows'], analyticsData],
  // 订单上显示客户、联系人和商机的名称，这几类变化也刷新进销存。
  crm_company: () => [['crm'], ['erp'], analyticsData],
  crm_contact: () => [['crm'], ['erp']],
  crm_deal: () => [['crm'], ['erp'], analyticsData],
  crm_activity: () => [['crm'], analyticsData],
  crm_stage: () => [['crm'], analyticsData],
  crm_field: () => [['crm']],
  // 对象的定义变化时，角色编辑器里的权限清单也跟着变。
  object_definition: () => [['objects'], ['modules']],
  object_record: () => [['objects']],
  erp_product: () => [['erp'], analyticsData],
  erp_warehouse: () => [['erp']],
  erp_stock: () => [['erp'], analyticsData],
  erp_sales_order: () => [['erp'], analyticsData],
  erp_purchase_order: () => [['erp'], analyticsData],
  erp_stock_document: () => [['erp'], analyticsData],
  analytics_report: (id) => [['analytics', 'reports'], ['analytics', 'report', id]],
  // 外部服务的工具就是动作：服务变化时动作目录和工作流里的动作列表一并刷新。
  mcp_server: (id) => [['integrations', 'mcp-servers'], ['integrations', 'mcp-server', id], ['actions'], ['workflows', 'catalog']],
  tenant_secret: () => [['integrations', 'secrets']],
  // 空间名称或时区变化：会话里的空间信息和按时区统计的数据都要刷新。
  tenant: () => [['session'], ['analytics']],
};
