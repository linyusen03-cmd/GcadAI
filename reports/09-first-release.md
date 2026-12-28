# GcadAI 首版验收报告

**GCADAI-M2-ACCEPT · 2026-12-28 · 0.2.0-m2.6.0 · 协议 v2**

## 1. 结论

按[需求 V1.2](../浩辰CAD2026_AI绘图插件需求说明书.md)和[已确认整合大纲](../docs/development/m2-integration-plan.md)，M2 首版 30 项 P0 工作流的规定样例累计通过。上轮 25 项已有证据，本轮完成剩余 5 项，并重验切图、读写权限、属性批次和外部编辑增量。结论限明示条件下的工程验收样例，尚未对生产图和其他电脑作兼容性验收。

本版本可在已验证的浩辰 2026 上使用受控读写。默认不自动保存。原位保存、另存新副本、删除和共享定义修改须获得本次授权。[操作说明和授权边界](../docs/deployment/approved-operations.md)适用于 Windows 客户端和 Python SDK。

| 核对项 | 记录 |
|---|---|
| 产品 | [GcadAI.Plugin.dll](../artifacts/delivery/M2.6.0/GcadAI.Plugin.dll) · 757760 字节，740 KiB |
| DLL SHA-256 | `39E2CFE0C30F77A2B33151A54301E88E835A197A2C0B57C60F4DA34B2CD4116C` |
| 产品源码 | `2694acb5f9ffe3525d7c010cbcea9791e355e9b0`，现场测试驱动及文档另有后续提交 |
| 版本证据 | [构建清单](../artifacts/m2-39e2cfe0c30f/manifest.json) · [发布索引](../docs/deployment/verified-release.json) · [现场摘要](runs/m26-acceptance-audit.json) |
| 实测环境 | Windows x64，浩辰 CAD 2026 专业版 26.2.0.1226，主发布实测 .NET 8.0.15，SDK 8.0.424，本地 CPython 3.13.9 |
| 测试方法 | 独立进程，仅用本次项目合成文件。产品经本地 .NET 接口，另用隔离助手从原生数据库复核。未调用 CAD COM、pywin32 或 AutoLISP。图像均为浩辰原生输出 |
| 证据跨度 | [逐项表](../docs/migration/m2-validation.md) · [首版前整合测试](04-integration.md) · [普通 DWG 读写](07-controlled.md) · [前版单 DLL](08-portable.md) |

## 2. 新完成的 5 项

### S08  文件保存与另存

在本轮新建的 D 图中创建两柱一梁和原生标注。指向已存在的 A 图被拒绝。以新路径输出 G 图后，D 的完整路径、原文件摘要和 DBMOD=1 均未改变。G 文件由新的数据库重新打开，原生几何与组摘要一致。

原位保存另行预检。由本轮新建的 G 构造一个已存在的测试 BAK。没有归档确认时返回 `BACKUP_EXISTS`。在本次授权内保留该备份及原 DWG，再写回本轮 D。D 的 DBMOD 从 1 变为 0，磁盘几何、成员、参数正确。缺少授权、错误路径和错误摘要均被拒绝。[另存回执](../reports/runs/first-p0c03-copy-85b8358fd34e42c3989b8f7f1a38da0d.jsonl) · [原位保存与归档](../reports/runs/first-p0c03-save-76c9ea1e75d84d3e9829d5be08bf741a.jsonl) · [切出再切回后的旧另存计划](../reports/runs/first-p0c04-mdi-3fe6a28f2ca9485389beb2cf698d8323.jsonl)

### P01  持久参数组

[创建支架](../reports/runs/first-p0c03-create-c384b8e54e8247b08e1227baee202ba4.jsonl)后另存、打开、关闭并重新打开 G，在新的文档绑定中以 `rack-01` 找回四个成员。柱距由 5000 改为 6000 mm，柱梁端点、原生对齐标注、参数和原句柄符合预期。一次原生 U 恢复基准。[重开与联动回读](../reports/runs/first-p0c03-reopen-7143ddd4ee2d48569def717fe87e0b7b.jsonl)。

在第二个浩辰进程中从只有一个 DLL 的目录加载，打开 G 原字节副本。移除测试命令搜索路径中的 Python，Windows 客户端发现两个实例，不带目标时拒选。显式指定后，完整组摘要和四个成员与首进程一致，离屏预览保持 DBMOD=0。[独立进程记录](../reports/runs/standalone-3792-704aed96cf4145b88fc0aa8ee58560aa.jsonl) · [支架原生 PNG](../artifacts/validation/首版复测%20solo26/客户端/6d2f9cba295d4ac19483e419eadb20e1/sandbox/previews/653c4984b4a64b57974053eb00dbef24.png)。普通图双架识别、檩托和拉杆联动、手改后拒用旧记录分别见[双架](runs/plain-ext04-C-roundtrip-ec4f98d9aa1c4d89a368f1515e0b460c.jsonl)、[节点](runs/rack-nodes-ext08-edit-6088fd95ea7540608fa018bf35f20684.jsonl)、[手改拒绝](runs/ops-ext03-manual-drift-77feb56674d84990969ffd423bc0787d.json)。

### E03  删除、配套动作和恢复

- 当前单 DLL 删除一个指定圆、给第二个圆改色、补一个闭合框。独立回读非目标直线不变，通知中的删除、修改和新增句柄与结果一致。一次撤销恢复三个原始对象。重复目标、错误数量以及缺少或错误授权均未写入。[组合事务记录](../reports/runs/first-p0c03-erase-d11c50951aa84b48b13fd6d721575af9.jsonl)
- 专项构建在第一圆已擦除、第二圆未执行时主动抛出 `TEST_ABORT_AFTER_ERASE`。原事务未提交。新事务检查两个圆和直线的句柄及原值，变化序号仍为 0，无假删除。随后正常删除、复核及撤销成功。[中途失败记录](../reports/runs/privileged-p0e01-erase-4a05db0f4e034077b81275c1e254d8e7.jsonl)。注入代码仅存在于独立试验构建，产品 DLL 未提供此开关。
- 外部变化由独立 .NET 测试命令触发，走原生命令栈和数据库，未通过人工鼠标操作。按顺序核对新增、移动与改字、撤销、重做、删除文本标记、撤销删除、重做删除，游标为 1～7。同一句柄的后三项分别返回 `deleted`、`added`、`deleted`。切图后旧预检和旧激活序号均不能继续使用。[变化明细](../reports/runs/first-p0c04-observe-7ef34a0195374b878e7fdc03ac397eb1.jsonl)

### B03  共享与实例隔离

二级嵌套样本含直线、单行文字和原生对齐标注。第一次改共享定义的线端点和文字，确认 1 个直接参照、2 个间接顶层参照。两处 WCS 终点分别为 (440,1024,0) 和 (992,980,0)。未指定标注及实例变换不变。撤销后再隔离一个实例修改文字，逐级克隆并核对原定义、另一实例和属性。两轮还对照了 1000 行无关块属性并验证撤销后整图审计摘要。[共享](../reports/runs/first-p0c03-shared-cf4badff524c4fd0b975b95c5abe7dde.jsonl) · [隔离](../reports/runs/first-p0c03-isolate-932204e41be546acb0512cc3030b062f.jsonl) · [另测 1000 选 200 批量属性](../reports/runs/first-p0c03-attributes-bbe898ba7e4a4ca289206b3d64330dc7.jsonl)

### O01  未改图原生预览

在有锁定、冻结、关闭层和中文文字的 B 图中，成功生成 1600 × 1200 PNG，可见中文多行文字、直径和公差符号、5000 mm 标注。指定无图元窗口返回 `EMPTY_PREVIEW`。成功和失败两条路径均核对了修改标记、图层、预选、视图、布局、样式及对象状态。已修改模型沿用原生打印，见原图框和引线样例。[复核记录](../reports/runs/first-p0c03-standards-1cb955207b0440c6a77fe1b5bd05446f.jsonl) · [未改图 PNG](../sandbox/m2/p0c03/clients/6d2f9cba295d4ac19483e419eadb20e1/sandbox/previews/bce2ffcab6df4667a8df297552c522ee.png) · [已编辑图框与引线](runs/sheet-ext10-edit-preview-970b6d61f06f4045bc9b95f946c3e5a9.jsonl)

## 3. 综合验收与证据层级

| V1.2 | 结论 | 范围 |
|---|---|---|
| A、H | 通过 | [同名切换、重开、关闭全部图再恢复](../reports/runs/first-p0c04-mdi-3fe6a28f2ca9485389beb2cf698d8323.jsonl)，[新进程并存](../reports/runs/standalone-3792-704aed96cf4145b88fc0aa8ee58560aa.jsonl)，以及[双进程同名重连](03-mdi.md) |
| B、C | 通过 | 构件创建和参数化联动见本报告。原生点选、数值输入、Esc、越界及超时沿用[综合实测](04-integration.md)和[M1 记录](02-host.md)，本轮不模拟人工按键 |
| D | 通过 | [1000 个参照中修改 200 个](../reports/runs/first-p0c03-attributes-bbe898ba7e4a4ca289206b3d64330dc7.jsonl)，检查另 800 个与未选字段 |
| E | 通过 | 本轮实际中止删除和一次撤销，结合[断线](runs/recovery-ext08-89840ef5689149d893f668672492c8f0.jsonl)、[重复提交](runs/mdi-ext05-write_undo-04a6cc03bc864410b28849f02530b0c5.jsonl)及离线故障用例 |
| F、J | 通过 | 本轮磁盘闭环、重开与联动，非零 UCS 和大坐标沿用[坐标验收](runs/ops-ext05-coords-check-1ec793011c2e4e8f9408c84e53900533.json) |
| G | 首版范围通过 | 首版 30 项样例累计有据可查。主客户端以 `-I -S -B` 隔离 Python 环境，另有无 Python 搜索路径的单 DLL 验证。未卸载系统备用组件，也未用备用通道补测 |
| K、L | 通过 | 见 B03 及 E03。L 的外部操作来自独立原生命令，缺口处理另有离线覆盖 |
| I | M3 | 未执行备用通道切换和恢复。其余 22 项 P1 保留各自缺口，不计入首版通过数 |

[离线报告](runs/offline-20261228T070711164Z.txt)中构建零错误、零警告，745/745 个引用名称匹配，25 个嵌入资源齐全。核心 88、Python 集成 40、Operations 121、原生输入 42、变化跟踪 25、参数 45、MCP 9 项均通过。另核工程模块 24 项、JSON Schema 及代码格式。各套件口径不同，未将断言数相加视作现场用例数。

## 4. 迭代与收尾

- 首轮 `Wblock` 漏掉组记录，报 `GROUP_CONFLICT` 并在发布前停止。[原始记录](runs/privileged-p0a01-copy-ea57d8a3c6804844a8356eea7a025dd0.jsonl)。现改用完整数据库非改名保存，再独立重读和校验。
- [试验打印](runs/styles-p0a02-standards-9adb298adcba432b9977bb8bcb988c00.jsonl)证明事务回滚仍可能改变修改标记。最终离屏实现使用独立的原生设备、视图、颜色表和内容检查，不清除 DBMOD，不采集桌面画面。
- 首次旧计划回归在活动图重新绑定前已触发 `WRONG_DOCUMENT`。未写入。补上重新绑定后用新预检重新切图，返回 `STALE_ACTIVATION`，目标目录无输出。
- [审计摘要](runs/m26-acceptance-audit.json)核对了 14 个本轮独立试验进程的正常停止记录、磁盘内容和最终程序摘要。早期仅为处理试验窗口退出提示使用过界面工具。后续试验图由原生助手核对状态后关闭。未接管业务图、修改注册表、信任路径、全局规则或自动加载设置。
- 单批最多 1000 个块参照、2000 个属性。保留[旧版超量撤销异常及处置](06-block-undo.md)。不要用超限提交探索生产环境的承载能力。
- 本次验收覆盖已列对象、原生接口及样例。外部程序代为传递授权，插件不做真人身份认证。真实图纸仍需核对影响范围。M3 的替代验收与 M4 部署切换另行开展。
