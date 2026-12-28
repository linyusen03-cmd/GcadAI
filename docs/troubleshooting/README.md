# 故障排查

先记录时间、包名、PID、会话标识、请求编号、图纸路径和错误码。任何异常先停止新写入。只使用命名管道、原生查询和本地运行记录，不通过界面模拟或 COM 补偿。

| 现象 | 优先核对 | 处理 |
|---|---|---|
| 系统 `dotnet` 没有 SDK | `dotnet --list-sdks`、`config/dotnet.local` | 指向已有 x64 8.0.4xx SDK 的 `dotnet.exe`，无需安装到系统 |
| 构建报告宿主文件不符 | `config/host-2026.json`、实际路径和文件版本 | 停止构建，按新宿主重新核验，不跳过指纹检查 |
| 发现结果为空 | 是否由用户在测试进程成功 NETLOAD、是否同一 Windows 用户及会话、`logs` 有无初始化或管道错误 | 保留宿主原始提示及日志。未加载时无可发现端点 |
| 发现多个端点 | 各端点返回的 PID、会话和文档 | 按两项标识明确选择，不取第一项 |
| `active` 为空 | 专用图路径、是否已命名、是否处于当前模型空间 | 检查是否误开了原始模板、同名副本或生产图。不要重命名生产图 |
| `CAD_BUSY` 或 `QUEUE_TIMEOUT` | CMDACTIVE、CMDNAMES、已有命令、是否为模态窗口 | 等待用户完成当前操作，核对原编号。不要连续发送命令 |
| `NO_LOCK`、`UNDO_UNAVAILABLE`、`OUTER_TRANSACTION` | `context` 日志的实际命令、锁、UNDOCTL、UndoRecording | 记录版本和宿主状态，停止试画，不放宽写入条件 |
| `STALE_UNDO` | 原始写入编号、`status.data.undoableRequestId`、中间的命令和图纸变化 | 已拒绝执行。只读核对当前图，不能改用最新编号盲退 |
| `UNDO_UNKNOWN` | 原撤销请求、当前图元和修改前快照 | 已封锁后续写入。禁止再次撤销或自动补画 |
| `WRONG_FIXTURE` | 标准模板摘要、测试图是否曾保存、是否重解析路径 | 保留异常副本并确认基线恢复方式 |
| 交互超时 | CAD 是否仍在原生点选 | 用户按 Esc 退回。另开连接按编号查询或请求取消，禁止模拟按键 |
| `DISPATCH_PENDING` | `dispatchStalled`、旧命令是否返回 | 不复用槽位。退出并重新隔离测试前先核对原请求 |
| `RECEIPT_PENDING` | `capabilities.pendingWriteId` 和原始业务回执 | 查历史不会确认接收。回原文档后先独立回读，再用 `reconcile` 明确核对，禁止跨图确认或重发 |
| `BATCH_LIMIT` | 当前权限、`maxBlockReferences`、`maxBlockAttributes` 及任务总量 | 试验每批最多 1000 个块参照、2000 个属性。超限整批拒绝，不自动拆分。[事件记录](../../reports/06-block-undo.md) |
| `EMPTY_PREVIEW` | 离屏输出无可见图形 | 检查 WCS 窗口、单位和可见层，不人为修改图纸 |
| `APPROVAL_REQUIRED`、`APPROVAL_MISMATCH` | 单次操作授权 | [核对预检与授权](../deployment/approved-operations.md)，不要复用授权 |
| `BACKUP_EXISTS`、`OUTPUT_EXISTS` | 旧备份或预期输出已存在 | 核实备份归档方案或另选全新目标，不强制覆盖 |
| `SAVE_UNKNOWN`、`SAVE_VERIFY_FAILED` | 保存结果、磁盘状态、备份与暂存位置 | 保留文件和原请求号。仅查状态，禁止自动重放、切换写入通道或拿撤销代替磁盘恢复 |
| `PREVIEW_STATE_UNKNOWN` | 图层、预选、视图、布局、UCS、DBMOD | 停止后续写入和预览，不主动清除状态。先核实原图与已有输出 |
| `UNVERIFIED_DOCUMENT`、`STALE_ACTIVATION`、`STALE_READ` | 两条完整路径、激活序号、版本号 | 新任务重新绑定，旧分页重取，已发送的写入查询原编号 |
| `COMMIT_UNKNOWN`、`ROLLBACK_UNKNOWN`、`VERIFY_FAILED` | 实际对象、原始请求、本地错误及命令日志 | 禁止再写、保存或自动撤销。保留现场并由用户决定恢复 |
| `NO_DEVICE`、`NO_PREVIEW`、`BAD_PREVIEW` | 虚拟 PNG 设备、后台打印、视图、目标路径和生成文件 | 不更改打印机、信任设置或默认出图方式，保留文件作诊断 |

## 记录的位置

- `logs/<PID>-<sessionId>.jsonl` 记录初始化、命令上下文、收件、响应及异常。系统崩溃或文件不可写时可能不完整。
- `sandbox/runs/<requestId>.jsonl` 第一行记录写前快照和请求。第二行只在示例收到结果后追加核验结论。只有首行时须查询原编号，不能认定写入失败。
- `reports/runs/probe-*.json` 是只读探针证据。`reports/runs/offline-*.txt` 是离线构建测试记录。`sandbox/previews/*.png` 只保留原生输出。
- `artifacts/intermediate` 可能含早期离线构建，只供追溯。不要加载该目录的 DLL。

完整错误码见[协议文档](../api/protocol-v1.md)。正常退出、完全卸载及回退步骤见[加载手册](../deployment/manual-load.md)。
