# M2.2 文档变化跟踪

面向 V1.2 第 4 节变化监听及验收 L。扩展只读模式可订阅并主动拉取变化。每个文档独立维护游标，主插件负责生命周期、身份与权限检查。

## 接入

1. 在稳定的宿主线程中为每个订阅文档实例创建一个 GcadAI.Tracking.CadChanges(doc, documentId)，文档标识取自 DocumentRegistry。仅对已授权文档附加监听。首次订阅应先确认无未完成命令且已取得基线。
2. 切图时保留监听，切换通知沿用 DocumentRegistry 的激活与文档序号。关闭时在宿主对象仍有效时 Dispose 并移出映射，终止时全部解绑。相同路径重开必须使用新的 documentId。若监听中断，在原实例调用 Gap("detached")；若重建跟踪器则必须同时使旧游标失效，不允许同一标识下将序号重置为 0。路径改名、身份可疑或宿主事件异常也应主动标记缺口。
3. 在已核实的写命令执行前调用 BeforeJob(requestId, undo)。在 Job.Run 完成后调用 AfterJob(response.Committed, response.Ok)。只对修改和原生撤销使用此配对。异常无法取得结果时传 null 和 false。仅已确认回滚或没有开始写入可传 false 作为 committed。取消请求本身不能证明回滚。
4. 在每次宿主 Idle 对当前活动且已获授权的跟踪器调用 Flush()，包括没有客户端请求时。应当先处理上次命令的回读，再响应查询或安排下一次写入。所有入口在宿主线程调用，管道线程只转发已经构造完毕的数据。
5. 查询和预检同时给出文档标识及 Sequence。Changes(documentId, since) 返回严格大于 since 的批次。沿用原始 Revision 作为即时失效保护；它可能包括临时对象变动。Activation 用于切出又切回时识别旧写请求。两者均不可代替变化游标或原值复核。

## 变化页

| 字段 | 语义 |
|---|---|
| DocumentId、Sequence | 对应文档实例和目前的变化游标。一次已证明的非空净变更推进一格；检测到缺口也会推进游标，避免旧游标跨越缺口。 |
| RequiresReread、Reason | 为 true 时不返回局部历史。pending 需等命令结束并回读后重新查询。expired、document_changed、closed、invalid_cursor、事件缺失或回读不可靠时重新取得正确文档及完整基线。不能直接跳到新序号。 |
| Changes | 最多保留 128 个批次。每批含 Sequence、Source、RequestId、Objects。Source 为 plugin、manual、undo 或 redo。手工命令的 RequestId 为空。 |
| Objects | 每项包含原 Handle 与 Kind，分别为 added、modified 或 deleted。只在对应实例内解释句柄。单次最多暂存 1024 个不同句柄，超限整批失效。 |

## 证据边界

- 打开和切换不扫描图元。事件处理只保留字符串、标志和前值摘要。监听 Entity 的打开修改、新增、删除与反删除、修改、撤销追加和重新追加。数据库内部非图元记录不在增量清单中。命令嵌套按栈配对，插件调用的原生 U 归入外层撤销批次。
- 活动文档静止且无外层事务后，按候选句柄借助 TryGetObjectId 和只读事务回读。删除须有对应删除事件并核实已擦除或失去映射。新增要求当前存在。修改须有打开修改时的前值和可辨别的前后差异。临时新建后删除的对象不发布。确认回滚直接丢弃候选，结果未知或复核失败使增量失效。
- 前值摘要覆盖类型、图层、颜色索引及部分几何属性。支持线、圆、弧、最多 4096 顶点的普通多段线、文字、多行文字、块参照变换、对齐与旋转标注。无法证明修改、命令边界缺失或没有完整回读时要求重取。完全没有宿主通知的变化无法仅靠该模块发现。
- 实机 `ext08` 的独立试验命令依次得到 manual、manual、undo、redo 四批通知。原命令调用嵌套 U 或 REDO 时根据实际修改阶段判断来源。插件发起的批次保留原请求号。独立中止的两条临时线未进入结果，返回 `unscoped_event` 要求重读。专门删除的正向验收仍待授权。

## 离线复现

在项目根目录使用 PowerShell 7。Release 只做含 2026 接口的编译检查。Debug 只包含纯数据实现及用例，无厂商程序集依赖。

    . .\scripts\Environment.ps1
    Invoke-ProjectDotnet build tests\GcadAI.Tracking.Offline -c Release "-p:CheckHost=true" "-p:RestoreLockedMode=true"
    Invoke-ProjectDotnet build tests\GcadAI.Tracking.Offline -c Debug "-p:RestoreLockedMode=true"
    Invoke-ProjectDotnet tests\GcadAI.Tracking.Offline\bin\Debug\net8.0-windows\GcadAI.Tracking.Offline.dll

离线程序通过 25 项检查，含跨图、提交与回滚、嵌套撤销与重做、混合命令、临时对象、游标过期和事件不一致。现场证据见[整合报告](../../reports/04-integration.md)和[独立命令脚本](../../tests/host/observer.py)。
