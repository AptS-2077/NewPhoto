# NewPhoto V1 API

业务前缀 `/api/v1`；健康检查为根路径 `/health/live`、`/health/ready`。
同源 Cookie 会话；除登录外的写请求还需 `Origin` 和从 `/auth/me` 得到的
`X-CSRF-Token`。登录也校验 Origin。默认会话绝对 8 小时、空闲 2 小时。
所有权限、角色、模型授权均在每次请求重新读取，不相信客户端声明。

## 路由

| 方法 | 路径 | 权限与行为 |
|---|---|---|
| POST | /auth/login | `{username,password}`；限流；返回 user、csrf_token，设置 HttpOnly Cookie |
| GET | /auth/me | 当前 user 与 csrf_token |
| POST | /auth/logout | 撤销当前会话，清 Cookie |
| GET/PATCH | /me | GET 同当前身份；PATCH 仅 `{display_name,revision}` |
| GET | /entry-formats | `{registry_revision,items,image_input:{enabled,max_bytes}}`；入口包含 `capabilities` 和 `image_input` |
| GET | /models?entry_format_id=… | 获授权且启用的配置；不含地址、上游密钥 |
| POST | /assets/inputs | multipart 单个 `image`；返回资产 ID、格式、尺寸 |
| POST | /images/reference | 上传一张参考图，multipart 字段为 `image`；成功返回 201 和 `reference_id` |
| POST | /tasks | 必须带 `Idempotency-Key`，见下文；返回 202 |
| GET | /tasks | 本人任务；管理员可显式 `all_users=true`，留审计 |
| GET | /tasks/{id} | `{task,server_now}`；含状态、生成图、按提交顺序排列的参考图和上游用量 |
| GET | /tasks/{id}/upstream-requests | 各阶段脱敏 HTTP 记录 |
| GET | /images | 生成结果；与任务相同的读取规则 |
| GET | /usage | 本人本周期配额，见“生成配额” |
| GET | /assets/{id}/preview?result=true | 仅生成结果：授权 WebP 预览，不可用时返回 PNG 缩略图，不回退原图 |
| GET | /assets/{id}/preview?thumb=true | 授权图片/缩略图；禁止静态旁路 |
| GET | /assets/{id}/download | 下载权限；正确图片 Content-Type、attachment 文件名 |
| GET/POST | /admin/users | 管理员列表/创建用户 |
| GET/PATCH/DELETE | /admin/users/{id} | 详情、原子修改授权、软删除 |
| POST | /admin/users/{id}/reset-password | `{password,revision}`；撤销目标所有会话 |
| GET | /admin/quotas | 全部用户的配额与用量；`search` 匹配用户名、显示名或用户 ID，另返回 `server_now` |
| PUT | /admin/users/{id}/quota | `{count_period_limit,count_period?,metering_mode?}`；设定长期上限 |
| POST | /admin/users/{id}/quota/grant | `{amount,reason}`；仅为本周期追加次数 |
| GET/POST | /admin/models | 管理员列表/创建模型 |
| GET/PATCH/DELETE | /admin/models/{id} | 详情、修改、软删除；密钥仅 has_secret 和掩码 |
| POST | /admin/models/{id}/test | 与创建任务同结构，加 `confirm_cost:true`，正常任务链路，不扣配额 |
| GET/PATCH | /admin/settings | 管理员读取或更新图生图开关和单张大小上限，PATCH 需 `revision` |
| GET | /admin/plugins | 包信息、期望/生效状态、注册表版本 |
| POST | /admin/plugins/install | multipart `package`，无认证入口另需 `approve_no_auth=true` |
| GET/PATCH/DELETE | /admin/plugins/{id} | 详情、允许配置修改、无引用时软移除 |
| POST | /admin/registry/refresh | 指定变更原子发布；见下文 |

普通用户读他人资源 404；缺少功能权限 403；无有效会话 401。
管理员读取他人记录或全站列表写审计。管理写操作需 revision；两个配额写接口例外，由数据库行锁串行并在审计中记录旧值与新值。

## 列表与错误

列表接受 `page`（默认 1）、`per_page`（默认 20，最大 100）、`search`。
返回 `items,page,per_page,has_more`。入口发现接口返回完整的小型注册表快照。
错误按真实 HTTP 状态返回，例如：

```json
{"error":{"code":"PERMISSION_DENIED","message":"当前账号没有执行此操作的权限","request_id":"req_…","field_errors":[]}}
```

错误类别包括 UNAUTHENTICATED、PERMISSION_DENIED、NOT_FOUND、VALIDATION_ERROR、
MODEL_UNAVAILABLE、REGISTRY_CHANGED、PLUGIN_IN_USE、UPSTREAM_HTTP_ERROR、
SUBMISSION_UNKNOWN、RESULT_UNAVAILABLE。任务详情的 `error_code` 保存终态机器错误码，上游失败在通信记录中独立保存；
本地创建任务 202 不表示上游 202。

| 图生图错误码 | HTTP | 含义 |
|---|---|---|
| `VALIDATION_ERROR` | 422 | 图片格式、大小、尺寸、数量或权重不合法 |
| `IMAGE_INPUT_DISABLED` | 409 | 管理员关闭了图生图 |
| `IMAGE_INPUT_UNSUPPORTED` | 422 | 入口未声明 `image.input` |
| `IMAGE_INPUT_REQUIRED` | 422 | 当前插件要求显式使用图生图 |
| `REFERENCE_QUOTA` | 409 | 参考图上传总量达到 100 MiB |
| `REFERENCE_UPLOAD_TIMEOUT` | 408 | 参考图上传超时 |
| `PERMISSION_DENIED` | 403 | 创建任务时引用了其他账号的图片 |
| `NOT_FOUND` | 404 | 参考图不存在，或当前账号无权直接预览该图片 |

## 创建任务

```json
{
  "entry_format_id":"openai.images.edit",
  "model_config_id":"<UUID>",
  "model_revision":1,
  "registry_revision":1,
  "prompt":"保留主体，将背景改为海边",
  "input_asset_ids":["<本人输入资产 UUID>"],
  "output":{"size":"1024x1024","count":1}
}
```

尺寸以模型 `capabilities.sizes` 为准。省略 `mode` 的旧请求仍可使用 generate，旧 edit 入口继续接受单个 `input_asset_ids`。
相同用户同键同请求回放原任务；同键不同内容 409；回放优先于新模型版本校验。
再次生成用新的 key，可带 `parent_task_id`，可能再次计费。

### 图生图

通过 `POST /api/v1/images/reference` 上传带有实际媒体类型的 PNG、JPEG 或 WebP。
服务端流式接收并校验文件头、解码结果和像素数，默认单张 10 MiB，平台像素上限为 40 MP。
管理员可将上限设为 256 KiB 到 25 MiB，任务另受插件与模型限制。上传返回
`reference_id`、`mime`、`width`、`height`、`byte_size`、`preview_url` 和 `download_url`。
也可直接引用本人 `GET /api/v1/images` 返回的生成图 ID。

创建新任务时设置 `mode:"i2i"`，并提供 1 到 4 张参考图，例如
`"references":[{"id":"<UUID>","weight":0.75}]`。数组顺序对应上游的图片顺序。
支持权重的入口使用 0 到 1 的单图强度，默认 0.75。对其他入口省略 `weight`。
任务、图片历史及详情中的 `reference_assets` 包含参考图信息和已应用的权重，
`assets` 仍用于返回生成图。上游提供用量时，`usage` 只保留输入、输出和总 token 数。

新上传的参考图与缩略图使用主密钥加密。每个账号的参考图上传总量上限为 100 MiB。
未被任务引用的上传在 24 小时后进入定期清理，已引用资产随任务历史保留。
声明 URL 传输的插件收到 10 分钟有效的签名地址，生产环境配置上游可访问的 HTTPS
`NEWPHOTO_PUBLIC_ORIGIN`。地址可用于读取对应参考图，按凭据处理。

管理员可使用 `PATCH /api/v1/admin/settings` 提交 `{"enabled":true,"max_bytes":10485760,"revision":1}`。
开关作用于新上传、新图生图任务和尚未提交上游的显式图生图任务。

任务状态：queued → preparing → submitting → saving → succeeded；失败为 failed、
submission_unknown 或 result_unavailable。可能已经提交时禁止自动重发；
已有完整持久回执只恢复解码/下载/入库。未提交任务在权限/账号/模型/密钥
失效后终止。浏览器前台每 2 秒轮询、后台每 10 秒、终态停止。

## 生成配额

每位用户每个 UTC 自然月可创建的任务数有上限，周期边界取数据库时钟。默认上限由
`NEWPHOTO_QUOTA_DEFAULT_COUNT` 配置（0–1000000，未设置时为 100），修改后重启生效，
只影响管理员未单独设定过的用户。管理员自己的普通任务同样计数。

`metering_mode` 取值 `count` 或 `tokens`，两者互斥。V1 只支持 `count`，`tokens` 为保留值。

```json
{"metering_mode":"count","field":"count","used":3,"limit":15,"base_limit":10,"granted":5,"period":"month","resets_at":"2027-01-01T00:00:00Z"}
```

`limit` 是本周期实际可用上限，等于长期上限 `base_limit` 加本周期增发 `granted`。
`metering_mode` 为 `tokens` 时，`used`、`limit`、`base_limit` 和 `granted` 为 null。

- 一次任务计 1 次，扣减与任务创建在同一事务。幂等回放不重复扣减，被拒绝的请求不产生任务。
- 扣减、修改上限与增发先锁定同一用户，再按数据库时间确定 UTC 月份。任务创建时间和扣减周期取自同一时刻，跨月等待锁的请求按获锁后的时间计入。
- 只有 `failed` 退还，每个任务最多一次，退回创建时所属的周期。`submission_unknown` 和
  `result_unavailable` 时上游可能已执行，不退还。
- 任务的 `quota_period_start` 是扣减所属周期，为空表示未计配额；`quota_refunded_at` 是退还时间。
- 管理员的修改和增发对下一次请求立即生效。增发随周期结束失效，不改变 `base_limit`。
- 生成页在前台时随现有的 15 秒轮询刷新用量，额度恢复后自动重新检查提交条件，无需重载页面。
- 新上限加本周期增发后不得低于已用量。`amount` 须为正整数，`reason` 必填且不超过 500 字符。
- 审计类别为 `quota.update` 和 `quota.grant`，与额度变更在同一事务写入 `audit_logs`。

| 配额错误码 | HTTP | 含义 |
|---|---|---|
| `QUOTA_COUNT_EXCEEDED` | 429 | 本周期次数已用完 |
| `QUOTA_METERING_NOT_IMPLEMENTED` | 501 | 用户的计量方式尚未开放，不会按次数处理 |
| `QUOTA_METERING_UNSUPPORTED` | 400 | 管理员提交了 `tokens`，或向该类用户增发 |
| `QUOTA_LIMIT_BELOW_USED` | 409 | 新的可用上限低于已用量 |

前两个错误的 `error.details` 与 `/usage` 结构相同；`QUOTA_LIMIT_BELOW_USED` 返回 `used` 和 `granted`。

## 用户与模型写入

用户：username（新建后不可改）、display_name、password（仅新建）、role
（admin/user）、status（enabled/disabled）、permissions、model_access
（selected/all_enabled）、model_ids。生成和下载都依赖 task.read_own。
权限和模型授权在同一事务保存。最后管理员由事务锁保护；禁止当前会话自降级、
自停用、自删除。删除保留历史归属。

模型：display_name、entry_format_id、upstream_model、api_base_url、
capabilities（sizes、input_mimes、max_input_bytes、max_pixels）、defaults、enabled。
credential_action 明确为 keep/replace/clear；replace 同时提交 credential。
defaults 只接受 `size`（须在 capabilities.sizes 内）和 `count:1`；其他字段明确拒绝。
密钥 AES-256-GCM 加密。普通更新影响新任务；任务保留非敏感快照。

## 发布注册表

```json
{"expected_registry_revision":1,"request_id":"<unique id>","changes":[{"id":"<installation UUID>","revision":1}]}
```

只发布指定项。候选快照全部校验成功后提交持久指针并更新内存快照。
相同 request_id 同内容幂等；版本冲突 409 REGISTRY_CHANGED；失败保持旧快照。
installed_pending 跨 F5、登录、服务重启保持，不自动激活。
包 ID+版本+摘要不可变；同版本不同摘要 409；旧任务固定包摘要与注册表 revision。

定义格式见 `schemas/manifest-v1.json`、`schemas/entry-definition-v1.json`。
仅允许受限字段来源、结构化常量、multipart 资产槽、RFC 6901 响应映射，
恰好一个 URL/Base64/二进制成果；无脚本、任意文件、远程 Schema 或私网旁路。

## 生成结果预览

生成页只请求 `?result=true`。不带参数的 `/preview`、图库 `?thumb=true` 和 `/download` 的行为不变；同时指定两种预览时优先缩略图。结果预览遵循相同的所有权、权限和管理员审计规则，非结果资产返回 404。

默认无需配置。如需修改，在 `NEWPHOTO_DATA_DIR` 下创建 `preview.toml`（容器内 `/app/data/preview.toml`），或用 `NEWPHOTO_CONFIG_FILE` 指定 TOML 文件路径，重启后生效。显式指定的文件必须存在。未指定的字段使用以下默认值：

```toml
[image.preview]
enabled = true
format = "webp"
max_width = 1280
max_height = 1280
quality = 75
min_quality = 40
target_size_kb = 200
```

目前仅支持 WebP。宽、高分别为 1–4096，质量为 1–100 且最低质量不超过初始质量，目标为 1–25600 KiB。保存结果时复用原图解码，在原有并发限制内等比缩小、不放大；先逐步降低质量，再降低分辨率，最多编码 10 次，进一步缩放时长边不小于 256 像素。目标不是硬上限，仍超标时取已编码的最小版本。

预览独立存入 `previews/{id}.webp`，不更改原图或图库缩略图。读取不触发编码；历史图片、关闭功能、编码或写入失败时使用已有 PNG 缩略图。调整参数仅影响新生成的预览。后台清理删除孤立原图时一并删除对应预览，手动移走原图后在下次清理时移除残余预览。
