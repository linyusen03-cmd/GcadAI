# GcadAI 本地协议 v1

适用于 `0.1.0-m1.5` 和 `0.1.0-m1.6`。结构定义见[请求 Schema](../../schemas/request-v1.schema.json)和[响应 Schema](../../schemas/response-v1.schema.json)。另有[静态请求示例](../../examples/json/)。这些例子内的目标和 Handle 均为占位值，实际调用请从本次会话读取。

## M1.6 单图只读模式

以 `capabilities.data.actions` 判断本会话可用操作。`inspectionOnly=true` 时，`operations` 为空，仅允许发现、列出绑定文档、查询能力和读取状态。其他已识别操作均在进入宿主队列前返回 `INSPECTION_ONLY`。下文的图元查询、交互、预览和写入示例限专用测试图模式。

`discover` 与 `documents` 只返回绑定图的文档信息。`status` 在空闲时额外使用只读事务返回 `data.summary`，含 `currentLayer`、`currentLocked`、`layerCount` 和最多 8 个图层名 `sample`。`active.isReadOnly` 描述 DWG 在宿主中的打开状态，与管道所授予的操作范围无关。切图失效后返回 `WRONG_DOCUMENT` 或 `NO_DOCUMENT`。读取期间状态变化返回 `STALE_DOCUMENT`，应重新核对。

## 帧与连接

- 本机 Windows 命名管道名为 `GcadAI.v1.<Windows 会话号>.<PID>.<32 位小写十六进制插件会话>`。使用双向字节流。每帧前 4 字节为小端长度，随后是无 BOM 的 UTF-8 JSON。帧体为 1 至 131072 字节，JSON 深度不超过 16。非法长度会断开当前连接。
- 一个连接按发送顺序逐条收发。最多 6 个服务实例。帧读取超时 90 秒，发送超时 5 秒，等待进入宿主执行的队列时限 6 秒。SDK 默认单次通信时限 12 秒。交互建议单独使用长超时和第二条控制连接。这些时限不会终止 CAD 用户命令。
- 字段名区分大小写。不接受未知字段、重复键、显式空值或无关参数。`version` 固定为整数 1。`requestId`、操作 `id` 和控制引用均使用 1 到 80 个 ASCII 字母、数字、点、下划线或短横线。SDK 默认用 32 位随机十六进制编号。
- 每个请求都有 `version`、`requestId`、`action`。每个新操作使用新编号。确认旧写入结果时使用原编号作为 `referenceId`。请求编号不得兼作验证编号。

## 操作清单

| action | 附加参数 | 类别 | 主要结果 |
|---|---|---|---|
| `capabilities` | 无 | 控制读取 | 支持的动作、图元操作、上限、封写状态及待确认写入编号 |
| `discover`、`status`、`documents` | 无 | 宿主读取 | 进程、会话、版本、文档清单、测试图活动状态和目标。SDK 的 `discover()` 负责逐个端点发起此请求 |
| `query` | `target`，可选 `handles` | 图纸读取 | 模型总数、变化序号、图层、标注样式、关联文字样式、图元及缺失标识 |
| `verify` | `target`、`handles` | 独立读取 | 与 query 同样的字段，调用端必须检查缺失项及值是否符合预期 |
| `prompt` | `target`、`kind` | 原生交互 | `point` 或 `twoPoints`，返回 WCS 三维点列表。仅接受与 WCS 重合的 UCS |
| `validate` | `target`、`coordinates`、`operations` | 预检 | `validationId`、`revision`、原模型空间数量、操作数。零写入 |
| `apply` | 同预检，再加 `validationId` | 原子写入 | 新增、修改、删除数量，逐项 `id`、`handle`、`status` 和实际图元字段 |
| `undo` | `target`、`referenceId` | 原生撤销 | 退回最近一次已核验的插件批次。返回 `undone`、`referenceId`、`modelCount` 和 `verified` |
| `preview` | `target`、`coordinates`、`window` | 文件输出 | `[xmin,ymin,xmax,ymax]` 指定 WCS 窗口，返回 PNG 路径、宽高、大小和设备 |
| `request_status` | `sessionId`、`referenceId` | 控制读取 | `phase`、原结果 `result`。未完成时结果为空 |
| `cancel` | `sessionId`、`referenceId` | 控制变更 | `cancelAccepted` 仅表示已接受取消申请，最终状态仍按原编号核对 |
| `acknowledge` | `sessionId`、`referenceId`、`receipt` | 回执确认 | SDK 内部使用。按原请求编号确认已收到该提交结果 |

`target` 必须从 `status.data.active.target` 取得，包含 `sessionId`、`documentId`、`expectedPath` 和 `space`。只允许 `model`。`active` 为空表示当前未识别出专用测试图。切图或重开后必须重新绑定。`handles` 是 1 至 64 个无前导零且互不重复的十六进制字符串，大小写按同一 Handle 处理。

`coordinates` 为 `{"frame":"WCS","unit":"mm","angleUnit":"deg"}` 或将单位改为 `m`。坐标与实际图纸单位一致，不自动换算。M1 测试支架另要求毫米。三维点为 `[x,y,0]`，每个数须有限，绝对值不超过 10¹⁰。窗口两方向跨度须大于 10⁻⁶。打印仅支持未旋转俯视图。

## 批次字段

每批 1 至 32 项，模型空间最多 128 个图元。每项必须给出唯一 `id`、`op` 和已存在的 `layer`。样式及图层名称按读取结果原样传回。两端距离须大于 10⁻⁷ 图纸单位。

| op | 必填字段 | 可选字段及限制 |
|---|---|---|
| `line` | `start`、`end` | 仅创建原生直线 |
| `setLine` | `handle`、`expectedStart`、`expectedEnd`、`start`、`end` | 目标必须属于模型空间且图层和原值匹配。同批不得重复指向同一 Handle |
| `dimAligned` | `a`、`b`、`linePoint`、`style` | `scale` 为大于 0 且不超过 10000 的整体比例，省略时使用样式。尺寸线定位点应偏离测量直线，不允许文字替代尺寸值 |

预检和执行只改变 `requestId`、`action` 并新增 `validationId`。预检票据只使用一次，120 秒后失效。大批次应由调用方明确设计分批与核验办法，插件不自动拆单。

## 撤销一笔插件写入

1. 由调用方保留上次成功 `apply` 的 `requestId`，完成回读和接收确认。保持文档空闲，不插入其他 CAD 命令。`prompt` 和 `preview` 都使用 CAD 命令。
2. 查询 `status.data.undoableRequestId`，只在与预期批次相同时继续。`status`、`query` 和 `verify` 可用于复核。禁止直接取当前候选编号代替业务端原本需要撤销的编号。
3. 新建一个 `undo` 请求，使用本次 `target`，将预期的 `apply` 编号填入 `referenceId`。接口仅尝试一次原生 U。成功后按写入结果确认回执，再以独立查询对照修改前的几何。DBMOD 可能依然非零。
4. 断线时查询此次 `undo` 自己的请求编号。禁止换编号重试或退回第二笔。若 `status` 无候选，或收到 `STALE_UNDO`，重新读取并保留现场。

## 结果含义

`ok` 表示本次操作是否达到协议层预期。`committed=true` 表示本次 `apply` 的图纸事务已提交，或 `undo` 已执行并通过宿主回读。`null` 表示状态未知。`saved` 在 M1 恒为 `false`。顶层 `channel` 为 `dotnet`，还返回 `requestId`、`processId`、`sessionId`、`action`、`documentId`、`expectedPath`、`code`、`message` 和 `data`。涉及目标的标识来自请求，拒绝时请用 `status` 核对实际图纸。无法解析编号时可为空字符串。

`request_status` 自身是只读操作，原请求的提交结论在 `data.result.committed`。`queued`、`running`、`committing`、`verifying`、`exporting` 都是进行中，`done` 才是终态。原始成功写响应含 `receipt`，SDK 完成确认后移除它。纯 JSON 客户端也必须按提交结果发送回执。未完成或状态未知时禁止盲目重放。

## 错误处理

| 代码 | 处理 |
|---|---|
| `BAD_REQUEST`、`BAD_VERSION`、`UNSUPPORTED`、`BAD_OPERATION`、`BAD_TARGET` | 核对版本、参数和支持范围，禁止改用脚本补齐 |
| `BAD_COORDINATES`、`BAD_GEOMETRY`、`BAD_HANDLES`、`BAD_WINDOW` | 更正坐标、几何和对象标识 |
| `BATCH_LIMIT`、`MODEL_LIMIT`、`RESULT_LIMIT`、`HISTORY_FULL` | 返回上限，停止当前批次。结果过大还要单独核对提交状态 |
| `NO_DOCUMENT`、`WRONG_DOCUMENT`、`STALE_SESSION`、`WRONG_FIXTURE`、`WRONG_SPACE` | 检查测试进程、图纸路径及初始模板，重新绑定 |
| `READ_ONLY`、`NO_STATE`、`NO_LOCK`、`OUTER_TRANSACTION`、`WRONG_THREAD`、`UNDO_UNAVAILABLE` | 暂停写入，保留环境及上下文日志 |
| `UNIT_MISMATCH`、`BAD_LAYER`、`BAD_STYLE`、`UNSUPPORTED_UCS` | 从现场读取单位、图层、样式和坐标系，不能猜测 |
| `NEED_VALIDATION`、`STALE_PLAN`、`STALE_OBJECT` | 原预检或原值失效，重新读图并核实范围 |
| `STALE_UNDO` | 未执行 U。来源编号、命令顺序、文档、变化序号或写后快照与受保护的最近一笔不符 |
| `UNDO_UNKNOWN` | 已进入原生撤销阶段但结果无法确认。停止写入，只读核对，禁止再次撤销 |
| `BUSY`、`CAD_BUSY`、`IN_PROGRESS`、`CANCELLED`、`QUEUE_TIMEOUT`、`STOPPED` | 确认原任务状态。不要取消用户正在进行的命令 |
| `DISPATCH_PENDING`、`DISPATCH_UNKNOWN` | 旧命令回调未核清，检查宿主及日志，暂停调度 |
| `UNKNOWN_REQUEST`、`ID_CONFLICT`、`BAD_RECEIPT`、`RECEIPT_PENDING` | 核对原编号及会话，查询实际结果。不可据此推断失败 |
| `COUNT_MISMATCH`、`GEOMETRY_MISMATCH`、`UNEXPECTED_CHANGE` | 提交前核验异常，核对图纸现场与批次 |
| `COMMIT_UNKNOWN`、`ROLLBACK_UNKNOWN`、`VERIFY_FAILED`、`WRITE_BLOCKED` | 停止写入与保存，保留现场。不得自动回退或重发 |
| `PLOT_BUSY`、`NO_DEVICE`、`WRONG_DEVICE`、`BAD_OUTPUT`、`UNSUPPORTED_VIEW`、`NO_PREVIEW`、`BAD_PREVIEW` | 检查虚拟设备、视图及文件。不向实体打印机降级 |
| `HOST_ERROR`、`ENCODING_FAILED` | 查本地日志和原请求。不能仅凭传输失败认定图纸不变 |
| `TRANSPORT`、`CLIENT_ERROR`、`CLIENT_CHECK_FAILED`、`EXAMPLE_STOPPED` | 客户端异常。核对请求记录、原提交结论和独立读取结果 |
