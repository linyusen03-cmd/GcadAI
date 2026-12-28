# GcadAI 本地协议 v2

适用范围为本项目当前协议实现。可用动作以本次 `capabilities` 为准，旧版 M2.1 即使同为 v2，也可能没有扩展方法。见[请求 Schema](../../schemas/request-v2.schema.json)、[响应 Schema](../../schemas/response-v2.schema.json)、[静态请求](../../examples/json/)、[Python 方法](operations-python.md)。示例的身份、路径、版本、游标及票据为占位值，无权授予写入。

## 管道与身份

Windows 本机双向字节管道 `GcadAI.v2.<登录会话号>.<PID>.<插件会话>`，插件会话为 32 位小写十六进制。离线服务前缀为 `GcadAITest.v2.`。客户端检查服务进程和登录会话，握手核对协议和实例。多端点不能默认选首个。每帧先发 4 字节小端无符号长度，再发无 BOM 的 UTF-8 JSON。帧体长度为 1 字节至 16 MiB。JSON 最大深度 32。连接内顺序收发，运行中查询和取消另开同一会话连接。

请求必含 `version=2`、`requestId`、`action`。编号由 1～80 个 ASCII 字母、数字、点、短横线或下划线组成。请求不得含重复字段、显式空值或动作无关字段。控制动作使用新的请求编号，并在 `referenceId` 指定原编号。响应含原编号、动作、进程、会话、版本、`channel=dotnet`、文档标识、路径、激活序号、空间、`ok`、`code`、`message`、`committed`、`saved` 和 `data`。没有绑定时文档相关字段可以为空。拒绝响应的目标来自请求，不能用作当前图身份证明。

| 输入 | 必须核对的内容 |
|---|---|
| `target` | 从 `status.data.active.target` 原样取出 `sessionId`、`documentId`、`expectedPath`、`activationId`、`space`。路径完整且不超过 512 字符，空间为 `model` 或 `layout` |
| `activationId` | 1 至 9007199254740991 的整数。切出再切回会改变。`documentId` 绑定本次打开实例，关图重开后另分配 |
| `active.revision` | 防止同一任务混用不同内容版本，映射至 `args.if_revision`。与激活序号、增量游标相互独立 |
| `coordinates` | 写入、预检及预览采用 `{"frame":"WCS","unit":"mm","angleUnit":"deg"}` 或将长度改为 `m`。按图纸实际单位，不能猜测 |
| `args` | 方法参数是对象，含与目标一致的 `document_id`、当前空间名称 `space` 和 `if_revision`。模型用 `Model`，布局用当前 CTAB 名称，布局查询要求 CVPORT=1。写入还需 `expected_insunits`。序号和游标均为 0 至 9007199254740991 的整数 |

原协议 v1、原 Bridge 的参数和回执不能直接混用。v2 角度用度。列式展开、摘要和命令行 `--binding` 属于客户端功能，不在请求顶层传递。

M3.6 受控版的 `controlledWrite=true`、`sandboxOnly=false`、`inspectionOnly=false`、`autoSave=false` 表示普通图受控读写。目标须为磁盘上已命名的当前 DWG。`testPaths` 为空，不能用该字段推断权限。`validate` 与 `apply` 必须绑定完整目标。`approvalMethods` 单列所有需逐项批准的操作，默认关闭。[操作字段和单次授权流程](../deployment/approved-operations.md)。

## 动作表

M2.3.6 起，单位由数据库单位与活动图 INSUNITS 共同确定。未知或冲突时拒绝写入，原有撤销凭据失效。文档未获授权或存在未核对的写入时不启动打印。未修改的可写模型使用原生离屏输出。已有对象修改位的模型使用原生 PNG 打印。离屏窗口为空时返回 `EMPTY_PREVIEW`。出图前后核对图层、选择集、布局、视图、单位、UCS、DBMOD 与后台打印设置。环境无法复查时返回 `PREVIEW_STATE_UNKNOWN` 和 `committed=null`，随后禁止写入及预览。只读会话不提供 `preview`。

| action | 附加参数及结果 |
|---|---|
| `capabilities` | 无。查看 `actions`、`methods`、`documentMethods`、`approvalMethods`、`prompts`、批量及帧上限、授权路径、`blocked` 和 `pendingWriteId` |
| `document` | `target, method, args`。受控版可显式选择 `activate_document`、`open_read_only`、`restore_document`。核对 `if_revision`、`if_dbmod` 和目标完整路径。恢复使用本次 `switch_id`，仅按明确要求关闭本次临时打开的只读图。详见[文档操作](documents.md) |
| `discover`、`documents`、`status` | 无。返回文档清单和活动图。无图时 `active=null`。`status` 在空闲时提供图层摘要。须核对唯一活动项、命名状态、完整路径与 `activeDatabasePath`、只读、命令、UCS、单位、布局和图层 |
| `read` | `target, method, args`。返回 `data.revision` 及 `data.result`。变化序号不符或读事务前后状态不一致时拒绝 |
| `subscribe` | `target`。按文档建立或复用变化记录，返回 `documentId, activationId, revision, sequence` |
| `changes` | `target, since`。按订阅游标拉取，见下节 |
| `query`、`verify` | 旧测试图模型查询。`target` 及可选 `handles`，verify 必须指定句柄。每次 1～64 个、不带前导零、大小写不区分且不重复的十六进制句柄，每个最多 16 位 |
| `validate` | `target, coordinates` 和一种批次。预检通过后返回 `validationId, revision`，扩展批次另有 `preview` |
| `apply` | 预检原批次与 `validationId`，使用新请求编号。扩展提交返回 `data.verified, changed, revision, receipt` |
| `undo` | `target, referenceId`。仅尝试撤销符合原目标、激活及状态要求的最近一笔插件写入。先核对 `status.data.undoableRequestId` 和独立保留的原编号 |
| `prompt` | `target, kind` 和可选 `options`。使用原生交互，见下节 |
| `preview` | `target, coordinates, window`。模型窗口为 `[xmin,ymin,xmax,ymax]`，在授权的可写模型空间输出原生 PNG。与写入预检区分 |
| `request_status`、`cancel` | `sessionId, referenceId`。返回 `phase, historical, cancelAccepted, result`。取消申请不代表撤销或回滚 |
| `acknowledge`、`verification_failed` | `sessionId, referenceId, receipt`。协议内部动作，分别确认已核实的提交或报告回读失败并停写 |

只读会话基础权限仅含四项发现和状态动作。扩展只读会话还可开放 `read`、`subscribe`、`changes`。交互、绘图、预检、提交和撤销限受控版或获准的专用试验。普通几何和图元写入限可写、空闲模型空间。当前布局纸空间可单独核验表格、视口和 PDF 请求，须满足 `CVPORT=1`。跨图使用显式文档动作，普通读取不自动切图或保存。

## 方法批次

`read.method` 支持 `get_layers`、`get_selection`、`query_entities`、`verify_entities`、`read_block`、`catalog`、`read_group`、`inspect_shared_block`、`read_table`、`read_viewports`、`plot_catalog`。按投影、分页、筛选及当前版本读取。预选集续页还需原 `selection_id`。`verify_entities` 的业务核对结果看 `data.result.ok`、`failed` 和 `results`，不能仅凭外层成功判断几何相符。

预检和提交的两种结构互斥。

- 兼容批次提供顶层 `operations`，1～32 项 `line`、`setLine` 或 `dimAligned`。仅 WCS XY 平面，Z 为 0。详见[原支架示例](../../examples/json/validate-rack.json)。
- 扩展批次提供 `method` 及 `args`。`create_entities_batch` 使用 `entities`，`update_entities_batch` 使用 `updates` 或单独的 `args.operations`，`create_layers_batch` 使用 `new_layers`，`update_layers_batch` 使用 `layer_updates` 及完整 `before`。修改按原句柄和 `etag` 绑定。当前实现新建上限 50000，普通修改 10000，变换操作 256，另受帧大小、影响量和具体方法限制。
- 读取 `capabilities.maxBlockReferences` 和 `maxBlockAttributes`。只读会话均为 0，受控版和隔离测试会话分别为 1000 和 2000。数量按单次事务的块参照及实际属性统计，包含定义提供的默认属性。超过任一限制均在执行前返回 `BATCH_LIMIT`，不会拆分或落图。[事件记录](../../reports/06-block-undo.md)
- `create_group`、`update_group` 使用 `group_id` 与 `parameters`。创建提供 `members`、`relations`，修改提供 `group_etag` 和按成员 `id` 指定的 `updates`。参数值另标单位。组成员数 1～128，关系数最多 512。`isolate_block` 限受控版或已获单独授权的隔离测试图 E，提供原路径 `path`、影响范围指纹 `impact_etag`、各级 `new_names` 和 `updates`。不会自动开放共享定义修改。

票据有效期短于 120 秒，新的预检替换旧计划。提交保留原目标、坐标约定、原参数及 JSON 顺序，不能重新选择对象。宿主重新核对内容版本和预演摘要，事务内检查后提交，再用独立事务回读。`data.receipt` 是业务结果，外层 `receipt` 是接收确认凭据，二者不可替换。Schema 描述结构和绑定字段，跨字段一致性、原值、具体方法参数、宿主权限及几何合法性还由运行时校验。

### M3 扩展

| 接口 | 空间与限定 |
|---|---|
| [`create_table`、`update_table`、`copy_table`、`trim_table`](tables-3.md) | 模型或当前布局纸空间，行列从 0 开始。删空尾列须单次授权 |
| [`create_block`、`copy_block`、`rename_block`、`switch_blocks`、`export_selection`](blocks-3.md) | 模型空间的局部静态定义、普通参照和新文件。改名和选集写出须单次授权 |
| [`reassociate_dimension`](detail-3.md) | 对齐标注、旧线和目标线都绑定本轮原值。须单次授权 |
| [`update_viewport`](viewports.md) | 绑定当前布局图号和浮动视口。核对中心、比例、显示锁以及非目标视口 |
| [`export_dxf`、`export_wmf`](../development/vector-export.md) | 模型或指定对象集。须核实字体、范围、输出和源图保护。须单次授权 |
| [`plot_pdf`](plot-pdf.md) | 毫米模型或纸空间。按明确页序写入全新 PDF。须单次授权 |

## 专项操作

普通 `apply` 不接受 `approval`。`capabilities.approvalMethods` 所列方法先使用 `validate` 取得 `data.approvalRequired=true`、`data.validationId`、`data.previewDigest` 和完整预演。经用户同意后，原 `apply` 请求额外提供 `approval` 对象，包含 `decision=approve_once`、`method`、`expectedPath`、`validationId`、`previewDigest`。不保留跨任务授权。预检可执行不代表有提交权限。未附授权返回 `APPROVAL_REQUIRED`，作用域不匹配返回 `APPROVAL_MISMATCH`。旧计划和过期计划拒绝提交。

存盘使用独立的文档锁，不进入图元修改事务。所有图元写入仍由单次预检、提交边界、独立回读和接收确认保护。`SAVE_UNKNOWN` 或 `SAVE_VERIFY_FAILED` 后须保留文件和日志，不能自动重试。授权字段、信任边界及备份行为见[专项操作说明](../deployment/approved-operations.md)。

## 增量与输入

`changes.data` 包含 `documentId, sequence, requiresReread, reason, changes`。每批包括 `sequence, source, requestId, objects`，来源为 `manual, plugin, undo, redo`，每个对象含 `handle` 与 `added, modified, deleted` 之一。用 `sequence` 继续读取严格晚于 `since` 的批次。默认历史 128 批，每批最多跟踪 1024 个候选对象。事件遗漏、游标过期、读取失败或待核清状态可能触发 `requiresReread=true`。此时即使外层成功且列表为空，也不能认定图纸未变。停止增量合并，在空闲时重新核实目标、订阅并全量读取。

`prompt.kind` 可选 `point`、`twoPoints`、`two_points`、`angle`、`distance`、`integer`、`real`、`string`、`keyword`、`entity`、`selection`。原 `point/twoPoints` 不带选项时返回 `frame, points`。扩展输入返回 `kind, value, used_default`，适用时另有 `frame, unit, count`。选项包括 `message`、两点的 `second_message`、`timeout_ms`、适用类型的 `default` 和 `min/max`、文字的 `allow_spaces/max_length`、关键字的 `keywords`。取消不采纳默认值。交互要求 UCS 与 WCS 重合，角度另要求十进制度、零基准和逆时针为正。超时检查不能强行终止原生交互。

## 故障与回执

`committed=true` 表示已越过提交边界，`null` 表示结果不确定。图元批次 `saved=false`。`save`、`save_as`、`export_selection`、`export_dxf`、`export_wmf` 和 `plot_pdf` 只有磁盘复核成功才返回 `saved=true`。检查回执 `source_saved` 判断源文件是否写回。`saved=null` 表示存盘结果未核清，停止写入。专用试验构建的 `export_copy` 只用于限定 D/G 试验，不在受控版公开。同编号相同请求命中保留记录时标出 `replayed=true`，不同内容会被拒绝。重复响应不是当前状态。历史查询 `phase=done` 时，原始结论在 `data.result`，`historical=true`。历史查询和缓存重放均不确认回执。

断线后先按原会话和原提交编号查询，禁止重发。需要恢复待确认提交时使用 `client.reconcile(reference_id, verify=独立回读函数)`。允许手动回到原图后激活序号不同，仍要求同一会话、打开实例、路径和空间。关闭重开或宿主已停写时不能借此解除限制。复核异常保留现场并停止写入。见 [SDK 恢复流程](operations-python.md)。
