# 部署

## 组成

- **一个应用镜像**（仓库根目录的 `Dockerfile`）：ASP.NET Core 后端，同时提供接口、实时通道（SignalR）、MCP 服务和 Web 工作台。Web 工作台以静态导出放在镜像的 `wwwroot` 里，页面和接口同源，不需要跨域配置，也不需要单独的 Web 服务器。容器监听 8080，以非 root 用户运行。
- **PostgreSQL 19 + pgvector**。

静态资源在构建镜像时预先压缩成 br 和 gzip，按浏览器支持直接发送；文件名带哈希的脚本和样式永久缓存，页面每次向服务器确认是否有新版本，升级后刷新即可拿到新界面。

## 用 Docker Compose 部署

需要 Docker（含 Compose 插件）。

```bash
git clone <仓库地址> ai-native-platform
cd ai-native-platform/deploy
cp .env.example .env      # 填写 POSTGRES_PASSWORD 和 Auth__SigningKey
docker compose up -d --build
docker compose logs -f app
```

日志里出现 `Application started` 后打开 `http://服务器:8080`，注册第一个空间。首次启动会自动建表（数据库迁移）。

生成密钥：

```bash
openssl rand -hex 24      # 数据库密码
openssl rand -base64 48   # 令牌签名密钥
```

对公网提供服务前，请先完成下面的 HTTPS 和「关闭自助注册」两步。

### 换成自己的产品名

产品名在构建时写进页面，默认「AI 原生工作台」。用 Compose 从源码构建时在 `deploy/.env` 里设 `PRODUCT_NAME`，再重新构建（`docker compose up -d --build`）；直接构建镜像时用 `docker build --build-arg PRODUCT_NAME=名称 .`。手机端和桌面端的名称分别在 `apps/mobile/app.json` 的 `expo.name` 和 `apps/desktop/src-tauri/tauri.conf.json` 的 `productName`、窗口 `title`。

## 配置

所有配置都可以用环境变量覆盖，层级之间用两个下划线：`Auth:SigningKey` 写成 `Auth__SigningKey`，数组写成 `Cors__AllowedOrigins__0`。Compose 部署时把变量写进 `deploy/.env` 即可，应用容器会原样读取。

| 变量 | 说明 |
| --- | --- |
| `Auth__SigningKey` | **必填**。登录令牌的签名密钥，至少 32 个字符。缺失、太短或沿用仓库里的开发密钥时拒绝启动。更换后所有成员需要重新登录（API 密钥不受影响）；没有设置 `Secrets__MasterKey` 时，「集成」里已保存的密钥也会解不开。 |
| `Auth__AllowRegistration` | 是否允许自助注册新空间，默认 `true`。私有部署建好自己的空间后设为 `false`，之后由管理员在「设置 → 成员」里添加成员（可设置初始密码）。 |
| `Auth__DefaultCurrency` | 新空间的默认货币，3 位字母代码，默认 `CNY`。每个空间之后可以在「设置 → 空间」里改。 |
| `Auth__AccessTokenLifetime` | 登录有效期，默认 `7.00:00:00`（7 天）。`POST /api/auth/refresh` 可换发新令牌；修改密码会让之前签发的令牌全部失效。 |
| `Auth__RateLimitPerMinute` | 每个客户端 IP 每分钟最多调用登录、注册、修改密码的次数，默认 `20`，`0` 表示不限。部署在反向代理后面时要打开 `ASPNETCORE_FORWARDEDHEADERS_ENABLED`，否则所有人共用代理的 IP。 |
| `Auth__LoginThrottle__MaxFailures` | 同一邮箱在 `Auth__LoginThrottle__Window`（默认 15 分钟）内连续输错密码达到这个次数（默认 `10`）后暂时拒绝登录，`0` 表示不限。 |
| `ConnectionStrings__Postgres` | 数据库连接字符串。Compose 里已按 `POSTGRES_PASSWORD` 拼好。 |
| `Database__MigrateOnStartup` | 启动时自动迁移数据库。开发环境默认开，其他环境默认关；示例 Compose 里打开。 |
| `ANTHROPIC_API_KEY` | Claude 的密钥。不配置任何模型时使用内置演示模型。 |
| `Ai__Providers__<名称>__Kind` / `__BaseUrl` / `__ApiKey` / `__Models__0` | 增加模型供应商。`Kind` 为 `anthropic` 或 `openai`（OpenAI 及兼容端点，如 DeepSeek、通义、Ollama、vLLM）。`anthropic` 也可以设 `BaseUrl`，经由企业网关或代理访问 Claude（例如 `Ai__Providers__anthropic__BaseUrl`）；网关不认识提示缓存和推理绑定设置、请求都返回 400 时，加 `__ClaudeExtensions=false`。容器里连宿主机上的 Ollama 见下文。 |
| `Ai__DefaultProvider` / `Ai__DefaultModel` | 新智能体和对话的默认模型。 |
| `Ai__Providers__<名称>__Fallbacks__0__Provider` / `__Model` | 这个供应商的模型出错（限流、欠费、故障）或迟迟没有回应时，按顺序改用的供应商和模型，默认没有。对话和资料会发给备用的供应商，只想用本地模型的不要配。 |
| `Ai__FallbackAfter` | 模型多久没有任何回应就改用备用模型，默认 `00:02:00`，`0` 为不限。要比 `Workflows__LlmTimeout` 短，否则工作流先超时。 |
| `Ai__FallbackRest` | 模型出故障后，多久之内先用备用模型，默认 `00:01:00`。 |
| `Ai__Embeddings__Provider` / `Ai__Embeddings__Model` | 知识库语义检索用的向量模型（协议须为 `openai`）。不配置时只用关键词与字面相似检索。 |
| `Ai__Embeddings__RequestDimensions` | 请求时要求模型输出的维度，只有部分模型支持（例如 OpenAI `text-embedding-3` 系列），默认不传。无论模型输出多少维，入库前都统一到 1024 维。 |
| `Ai__Embeddings__BatchSize` | 每次请求向量化的片段数，默认 64。服务对单次请求的条数有限制时调小。 |
| `Ai__Embeddings__MaxDistance` | 向量检索的相关性门槛（余弦距离，0 最相似），默认 `0.8`。不同模型的距离分布不同，检索结果里不相关的内容偏多时调小。 |
| `Ai__Pricing__<模型>__InputPerMillion` / `__OutputPerMillion` | 自定义模型单价（美元 / 百万 token），用于预算和用量统计。内置了 Claude 各模型的单价；其他模型不配单价时花费按 0 记，月度预算对它不起作用，启动日志会逐个提醒。免费的本地模型把单价配成 0 即可消除提醒。读取提示缓存另有价格的加 `__CachedInputPerMillion`；输入很长时涨价的加 `__LongPromptTokens`（超过多少 token）和 `__LongPromptFactor`（乘以几）。 |
| `Scheduler__MaxConcurrentRuns` | 每个实例同时执行的智能体数量上限，默认 4。 |
| `Scheduler__Enabled` / `Workflows__Enabled` | 本实例是否执行智能体 / 工作流，默认都是 `true`。多实例部署时可以让部分实例只承担接口流量。 |
| `Scheduler__PollInterval` | 没有唤醒信号时的兜底轮询间隔，默认 `00:00:10`。 |
| `Agents__MaxStepsPerRun` | 智能体一轮执行里最多与模型往返的次数，默认 16。 |
| `Agents__MaxOutputTokens` | 智能体每次调用模型的最大输出 token，默认 16000。 |
| `Agents__RunTimeout` | 一轮执行的最长时间，超时按「超时」结束，默认 `00:20:00`。 |
| `Agents__CheckoutLease` | 任务领取锁的有效期，执行崩溃没能释放时，过期后可被其他执行接手，默认 `00:30:00`。 |
| `Approvals__ExpiresAfter` | 审批申请多久没人处理就自动关闭（动作不执行，申请的智能体会得到通知），默认 `30.00:00:00`（30 天），`0` 表示不过期。 |
| `Workflows__MaxConcurrentRuns` | 每个实例同时执行的工作流运行数量上限，默认 8。 |
| `Workflows__MaxLoopItems` | 「遍历」步骤一次最多处理的列表项数，超出时该步骤失败，默认 100。 |
| `Workflows__LlmTimeout` / `Workflows__LlmMaxOutputTokens` | 工作流「模型」步骤单次调用的超时和最大输出 token，默认 `00:03:00`、8000。 |
| `Workflows__MaxTriggerDepth` | 工作流步骤引发的事件再触发工作流的最大层数，防止互相触发形成循环，默认 3。 |
| `OutboundNetwork__AllowPrivateNetworkRequests` | 是否允许工作流的「HTTP 请求」步骤和接入的外部 MCP 服务访问内网和本机地址，默认 `false`。需要调用同一内网里的服务时再打开。（旧名 `Workflows__AllowPrivateNetworkRequests` 已不再生效。） |
| `Workflows__MaxEventRunsPerMinute` | 单个工作流每分钟最多被事件或 Webhook 触发的次数，默认 30。 |
| `Secrets__MasterKey` | 加密「集成 → 密钥」的主密钥，32 字节随机数的 Base64，用 `openssl rand -base64 32` 生成。不设置时由 `Auth__SigningKey` 派生，能用，但之后再更换签名密钥会让已保存的密钥全部解不开，所以生产环境建议设置。主密钥不进数据库，请和数据库备份分开保存。 |
| `Secrets__PreviousMasterKeys__0` | 更换主密钥时把旧主密钥放这里，旧密钥照样能解开；在界面上重新保存一遍各个密钥后就可以去掉。先用派生密钥、后来才设置 `Secrets__MasterKey` 的部署不需要这一项（派生的那把总会参与解密，只要签名密钥没换）。 |
| `Integrations__McpConnectTimeout` / `Integrations__McpCallTimeout` | 连接外部 MCP 服务、调用一次外部工具的超时，默认 `00:00:30`、`00:01:00`。 |
| `Integrations__MaxToolResultChars` | 外部工具返回文本的最大长度，超出部分截断，默认 50000。 |
| `Integrations__McpMaxResponseBytes` | 外部 MCP 服务单个响应（工具列表、工具结果）的最大字节数，超出按出错处理，默认 16777216（16 MB）。 |
| `Cors__AllowedOrigins__N` | 允许跨域访问的来源。默认已包含桌面端（Tauri）的来源；镜像自带的 Web 页面同源，不需要配置。只有把 Web 单独部署到另一个域名时才需要加。 |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | 信任反向代理传来的 `X-Forwarded-For` / `X-Forwarded-Proto`。示例 Compose 里已打开，此时应用端口只应通过反向代理访问。 |
| `Serilog__MinimumLevel__Default` | 日志级别，默认 `Information`。日志写到标准输出，用 `docker compose logs` 查看。 |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | 填了才导出追踪和指标，见[追踪与指标](#追踪与指标)。 |

### 接入其他模型

接入 OpenAI 兼容端点的例子（写进 `deploy/.env`）：

```bash
Ai__Providers__deepseek__Kind=openai
Ai__Providers__deepseek__BaseUrl=https://api.deepseek.com/v1
Ai__Providers__deepseek__ApiKey=sk-...
Ai__Providers__deepseek__Models__0=deepseek-chat
Ai__DefaultProvider=deepseek
Ai__DefaultModel=deepseek-chat
# 按供应商价目表填写单价（美元 / 百万 token），预算和用量统计才准确
Ai__Pricing__deepseek-chat__InputPerMillion=<输入单价>
Ai__Pricing__deepseek-chat__OutputPerMillion=<输出单价>
```

连宿主机上运行的 Ollama 时，容器里的 `localhost` 指的是容器自己，要写成 `host.docker.internal`：

```bash
Ai__Providers__ollama__Kind=openai
Ai__Providers__ollama__BaseUrl=http://host.docker.internal:11434/v1
Ai__Providers__ollama__Models__0=qwen3
Ai__DefaultProvider=ollama
Ai__DefaultModel=qwen3
# 本地模型免费，单价配成 0（不配会在启动日志里提醒预算不起作用）
Ai__Pricing__qwen3__InputPerMillion=0
Ai__Pricing__qwen3__OutputPerMillion=0
```

Docker Desktop（Windows、macOS）自带 `host.docker.internal`；Linux 上要在 `docker-compose.yml` 的 `app` 服务里打开已经写好的 `extra_hosts` 注释。Ollama 默认只监听 `127.0.0.1`，还要设置环境变量 `OLLAMA_HOST=0.0.0.0` 让它接受来自容器的连接（只在内网或有防火墙时这样做）。

## HTTPS 与反向代理

登录令牌和 API 密钥都放在请求头里，公网访问必须走 HTTPS。在应用前面放一个反向代理终止 TLS，同时把应用端口只绑定到本机：在 `.env` 里写 `APP_PORT=127.0.0.1:8080`。

工作流的 Webhook 地址（`/api/hooks/workflows/…`）需要能从外部系统访问到，反向代理不要拦截这个路径。

需要转发的除了普通请求，还有 WebSocket（`/hubs/realtime`，实时刷新）和流式响应（对话回复、`/mcp`）。应用对流式响应带了 `X-Accel-Buffering: no`，nginx 不会缓冲它们。

nginx 示例（上传文件最大 20 MB，请求体上限要比它大；实时通道的登录令牌在查询串里，访问日志只记路径）：

```nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}

log_format ainative '$remote_addr - [$time_local] "$request_method $uri $server_protocol" $status $body_bytes_sent $request_time';

server {
    listen 443 ssl;
    http2 on;
    server_name ai.example.com;
    ssl_certificate     /etc/ssl/ai.example.com/fullchain.pem;
    ssl_certificate_key /etc/ssl/ai.example.com/privkey.pem;
    access_log /var/log/nginx/ai.example.com.log ainative;

    # 知识库上传文件最大 20 MB、CRM 导入文件最大 10 MB，再留出表单编码的余量
    client_max_body_size 25m;

    location / {
        proxy_pass http://127.0.0.1:8080;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        # 智能体长时间执行时保持实时连接和流式回复
        proxy_read_timeout 1h;
    }
}
```

Caddy 会自动申请证书，WebSocket 和流式响应无需额外配置：

```
ai.example.com {
    reverse_proxy 127.0.0.1:8080
}
```

## 客户端接入

- **Web**：直接打开站点地址。
- **桌面端**：打包时指定后端地址，例如 `NEXT_PUBLIC_API_URL=https://ai.example.com pnpm build:desktop`。地址在构建时写进 Web 静态导出，安装后不能修改，换服务器需要重新打包；不指定时是 `http://localhost:5080`，只适合本机开发。内网用 `http://` 明文地址也可以（桌面端的 CSP 允许 `http:`/`ws:`）。后端默认允许桌面端的跨域来源。详见 [apps/desktop/README.md](../apps/desktop/README.md)。
- **移动端**：登录页填写服务器地址（例如 `https://ai.example.com`），也可以在构建时用 `EXPO_PUBLIC_API_URL` 设置默认值。安卓正式版（release 构建）默认禁止明文 HTTP，分发给用户的安装包必须连接 `https://` 地址；`http://` 局域网地址只在开发构建和 Expo Go 里可用。
- **MCP 客户端**：服务地址是 `https://ai.example.com/mcp`。在「设置 → API 密钥」创建密钥时，对话框里给出的命令已经带上当前站点的完整地址。

## 数据库

- **迁移**：示例 Compose 打开了 `Database__MigrateOnStartup`，升级后启动时自动执行；多个实例同时启动时在数据库锁下排队，只执行一次。想在发布流程里单独迁移，关掉这个开关，在源码目录生成幂等脚本后用 psql 执行：

  ```bash
  cd backend
  dotnet ef migrations script --idempotent --project AiNative.Infrastructure --startup-project AiNative.Api -o migrate.sql
  ```

- **使用已有的 PostgreSQL**：需要 PostgreSQL 17 或更高版本和 pgvector 扩展（自动测试用的是 19）。迁移会执行 `CREATE EXTENSION vector`，数据库用户没有建扩展的权限时，请先由管理员在目标库里建好。连接字符串通过 `ConnectionStrings__Postgres` 传入，此时可以去掉 Compose 里的 `postgres` 服务。

## 备份与恢复

数据全部在 PostgreSQL 里（包括知识库文档），备份数据库即可：

```bash
cd deploy
docker compose exec -T postgres pg_dump -U ainative -Fc ainative > ainative-$(date +%F).dump

# 恢复到当前库（会覆盖现有数据）
docker compose exec -T postgres pg_restore -U ainative -d ainative --clean --if-exists < ainative-2026-10-12.dump
```

## 升级

```bash
git pull
cd deploy
docker compose up -d --build
```

新镜像启动时自动迁移数据库。升级前建议先备份。个别版本要重写整张表（例如 2026-12 的对话消息表），消息有几百万条时要等几分钟，期间对话会卡住，请在空闲时升级。

### 从 PostgreSQL 17 换到 19

示例 Compose 现在用 PostgreSQL 19。大版本之间数据文件不通用，已有数据要导出再导入一次；直接启动时数据库会报错并停住，旧数据不会被改动。

```bash
cd deploy
# 1. 更新代码之前，用旧版本导出
docker compose exec -T postgres pg_dump -U ainative -Fc ainative > ainative-17.dump
docker compose down

# 2. 更新代码，换一个新的数据卷（旧卷保留，确认没问题后再删）
git pull
#    在 docker-compose.yml 里把 postgres-data 改名，例如 postgres-data-19

# 3. 只启动数据库，导入，再启动全部
docker compose up -d --wait postgres
docker compose exec -T postgres pg_restore -U ainative -d ainative < ainative-17.dump
docker compose up -d --build
```

旧容器停止时，应用最多用 30 秒收尾：把执行中的智能体运行标记为已取消、交还工作流运行和领取的任务。示例 Compose 把 `stop_grace_period` 设成了 40 秒（Docker 默认只等 10 秒就强制结束）；用别的编排工具部署时，也请把停止宽限期设到 30 秒以上。

## 健康检查

- `/health/live`：进程存活。镜像自带的 Docker 健康检查用它。
- `/health/ready`：能连上数据库，适合负载均衡或 Kubernetes 的就绪探针。

## 追踪与指标

把 `OTEL_EXPORTER_OTLP_ENDPOINT` 指向任何支持 OpenTelemetry（OTLP）的后端，例如 Grafana、Jaeger、Aspire 面板或各家云监控，就能看到一次对话、一次智能体运行或一次工作流执行里依次调用了哪些模型和动作、各用了多久和多少 token、错在哪一步。协议、请求头和服务名用标准变量：`OTEL_EXPORTER_OTLP_PROTOCOL`、`OTEL_EXPORTER_OTLP_HEADERS`、`OTEL_SERVICE_NAME`（默认 `ainative`）。不填则完全关闭。

导出的只有编号、模型名、动作名、路由模板、主机名、数据库名、SQL 模板、用量、耗时和错误类别。提问、回答、动作参数、错误详情、具体网址、令牌、成员的 IP 都不导出，也没有打开它们的开关；日志不走这里。静态文件、健康检查和后台轮询不进追踪，只计入指标。

## 多实例部署

应用可以同时运行多个实例，提高可用性、分担智能体和工作流的执行。实例之间只通过 PostgreSQL 协调，不需要 Redis；负载均衡用普通轮询即可，不需要会话保持（客户端的实时通道是一条 WebSocket 长连接）。

仓库带了一个示例：在单实例 Compose 的基础上把应用扩到两个副本，前面放 nginx。

```bash
cd deploy
docker compose -f docker-compose.yml -f docker-compose.cluster.yml up -d --build
```

副本数用 `APP_REPLICAS` 调整（写进 `.env`）。对外端口仍是 `APP_PORT`，由 nginx 监听；公网访问同样要在前面终止 HTTPS（或者直接在 `deploy/nginx.cluster.conf` 里配置证书）。用自己的负载均衡时注意三点：转发 WebSocket（`/hubs/realtime`）、关闭流式响应的缓冲、读超时留足（示例是 1 小时）。

行为说明：

- 每个实例都执行智能体和工作流，谁有空谁领取；新工作入队时广播通知所有实例。只想让某些实例承担接口流量，给它们设置 `Scheduler__Enabled=false`、`Workflows__Enabled=false`。
- 实例正常停止（滚动升级、缩容）时：工作流运行交还给其他实例接着执行；正在执行的智能体运行会被取消，智能体下次被唤醒时继续。
- 实例崩溃或与数据库失联：超过 `Cluster__InstanceTimeout`（默认 60 秒）后，存活的实例接手它留下的工作——智能体运行标记失败并重新排队唤醒，工作流运行从中断的步骤继续，批准后没写回结果的审批标记为结果未知。失联的实例自己在半个超时后就会停下手里的运行，不会与接手的实例重复执行。
- 报到间隔是 `Cluster__HeartbeatInterval`（默认 10 秒），超时至少要是它的三倍。
- 每个实例占用一条常驻的数据库连接用于接收广播，规划 PostgreSQL 的 `max_connections` 时算上。

## 当前限制

- 应用本身不存文件，容器可以随时重建；需要持久化的只有数据库卷。

## 上线检查清单

- [ ] `Auth__SigningKey` 是新生成的随机值，`POSTGRES_PASSWORD` 足够强
- [ ] 要在「集成」里保存令牌时，设置了 `Secrets__MasterKey`，并和数据库备份分开保存
- [ ] 通过 HTTPS 访问，应用端口只绑定本机（`APP_PORT=127.0.0.1:8080`）
- [ ] 数据库端口没有暴露到公网（示例 Compose 默认不映射）
- [ ] 建好自己的空间后设置 `Auth__AllowRegistration=false`
- [ ] 配置了模型密钥，并为智能体设置了月度预算
- [ ] 定期备份数据库，并验证过恢复
