# GcadAI M3 综合用例 I　备用核查与主通道恢复验收

**2026-12-28　｜　受控候选版 0.3.0-m3.6.0-rc.1　｜　运行批次 `m3irecoveryrc`**

**三项演练最终均通过。** 插件离线、读取能力缺失、提交后未读取响应三种场景中，均由明确选用的 COM 备用工具只读核查现场，再由 .NET 使用新编号读取并核对结果。离线场景第一次备用检查被拒绝，随后重新核实成功。全程只有断线演练中的原始 .NET 请求提交了一次模型修改，未重复写入，未保存 DWG。

## 范围与判据

按 [M3.6 用例 I](../docs/development/m3-plan.md) 核对。对象限定为隔离目录 `sandbox/m2/m3irecoveryrc/A/同名测试.dwg`。各阶段按完整路径、进程及启动时刻核实身份。恢复使用新进程时重新核对图纸，不能沿用旧进程身份。

- [.NET 主通道](../tests/recovery/dotnet_trial.py)负责发现、能力核验、故障触发、查询原请求状态、确认回执和恢复后的新请求。仅断线场景包含一次受控写入。
- [COM 备用工具](../tests/recovery/standby_read.py)在单独进程中明确启动，仅核对活动实例、图纸、变量、图层和模型实体。三份成功记录均显示 `readOnly=false`，该字段表示 DWG 以可写方式打开。备用操作本身只读，均未提交或保存。
- 恢复须满足现场与备用读数一致、无待确认写入、主通道写入资格恢复，并用新编号完成一次 `query_entities` 读取。该读取不得改变图纸。用例 I 的 COM 记录不计入用例 G 的主通道独立运行证据。

## 三组实测

| 场景 | 故障触发 | COM 只读核查 | .NET 恢复结果 |
|---|---|---|---|
| 插件离线 | 在进程 31412 未发现 v2 服务，返回 `NO_V2_ENDPOINT`，未自动切换 | 首次拒绝，随后同一进程核实仅打开 A，模型 0 个对象，DBMOD 为 0 | 进程 8788 重新绑定同一路径，新请求读到空模型，无待确认项 |
| 读取能力缺失 | 能力清单中没有试验读取方法 `unavailable_fixture_reader`，调用返回 `BAD_METHOD`，前后快照一致 | 模型 0 个对象，DBMOD 为 0 | 保持同一进程、文档和激活状态，使用已支持的读取方法成功，未重发缺失方法 |
| 提交后断线 | 原始写入只发送一次。查询确认已提交后关闭原连接，原连接读取响应 0 字节，状态为 `RESPONSE_NOT_READ` | 仅见 1 条直线，句柄 `2A8`，位于 0 层，DBMOD 为 1 | 按原编号查历史并核对直线，确认回执后待确认项清空。新编号仍只读到同一条直线 |

### 离线场景首次拒绝

按本机时间，16:59:47 记录离线，16:59:56 首次备用核查未满足通过条件，日志为 `refused`、`RuntimeError`，没有具体失败字段。17:00:08 的第二次核查通过。两次备用检查对应同一进程和同一启动时刻。17:00:44，新进程中的 .NET 恢复读取成功。首次拒绝记录保留，不推断具体原因，也不将此次恢复描述为原进程内热重连。

### 断线后的原编号处置

1. 空白 A 上预检一条直线，预检未改变模型。主通道为原写入编号 `434668137ed94a58b320aab0aac4b7bf` 留存发出记录，发送一次 720 字节请求。另一路状态查询确认提交后关闭原连接，未读取原连接的响应。
2. 原编号处于待确认状态，写入资格暂停。COM 读到 0 层直线 `2A8`，起点 (100, 40, 0)，终点 (420, 40, 0)，单位毫米。原请求历史、备用核查与主通道独立回读的句柄和坐标一致。
3. .NET 通过 `request_status` 查回原编号，核实 `committed=true`、`saved=false`，再经 `acknowledge` 确认。新读取编号 `b49434f1d9d24b0c83753929cbffbdf0` 返回同一条直线，`pending=null`。恢复摘要中的 `committed=false` 指这次新读取，不改变原请求已提交的事实。

## 证据索引

| 场景 | 主通道触发 | 备用核查 | 主通道接管 |
|---|---|---|---|
| 离线 | [未发现服务](runs/i3-m3irecoveryrc-offline-A-trigger-3b7f0d88bb194b18b24509e1435799b5.jsonl) | [首次拒绝](runs/i3-m3irecoveryrc-offline-A-standby-aed89a1651cd4300b3366ef08c733c51.jsonl) · [复核通过](runs/i3-m3irecoveryrc-offline-A-standby-f8cefe2aff144c41956b9d5bc6e8def1.jsonl) | [恢复过程](runs/i3-m3irecoveryrc-offline-A-recover-b0c14574d8a64c3baa17eaee087efce6.jsonl) · [最终摘要](runs/i3-m3irecoveryrc-offline-A-recovered.json) |
| 能力缺失 | [方法拒绝及快照](runs/i3-m3irecoveryrc-missing-A-trigger-f6fe29f3bdac464ba87ac4f2c03ccf4b.jsonl) | [只读核查](runs/i3-m3irecoveryrc-missing-A-standby-c8ab332ed9b44d5daff1fa92c9b56e5e.jsonl) | [恢复过程](runs/i3-m3irecoveryrc-missing-A-recover-ce61b7b92bdf4111a444cfe4b8a20e09.jsonl) · [最终摘要](runs/i3-m3irecoveryrc-missing-A-recovered.json) |
| 提交后断线 | [单次发出及断开](runs/i3-m3irecoveryrc-lost-A-trigger-a19d68ba63fb47a694066ab97948b4da.jsonl) | [直线核查](runs/i3-m3irecoveryrc-lost-A-standby-618e09a79a864b1e934d1a2b92d62e1b.jsonl) | [历史查询与确认](runs/i3-m3irecoveryrc-lost-A-recover-d2256a4976fa4ce183a22219ddbe4856.jsonl) · [最终摘要](runs/i3-m3irecoveryrc-lost-A-recovered.json) |

## 文件核对与限制

[本轮加载记录](../sandbox/m2/m3irecoveryrc/start.json)对应产品源码标识 `2911b2fda67dba34b81b7805cf048c0d0c49081e`。实测 DLL 的 SHA-256 为 `9B9F00B6BC9E3804F03A2CD0A73F0F5285D401B197EC4B9125C7C2E1A63742EA`，与加载记录一致。

[试验前](../sandbox/m2/m3irecoveryrc/standby.json)和[关闭后](../sandbox/m2/m3irecoveryrc/closed.json)的 A 文件摘要与本次磁盘复核一致，SHA-256 均为 `7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54`。[最终状态](../sandbox/m2/m3irecoveryrc/final.json)显示该实例已无打开文档。

本次覆盖一个已知目标和一笔结果可查的单线写入。未验证宿主崩溃后原历史丢失、复杂业务图或 COM 代写。原编号、提交状态或对象对应关系无法核实时，应保持停写并保留现场，不自动重放。
