# M2 整合现场验收报告

**GCADAI-M2-REPORT · 2026-12-26 · 浩辰 CAD 2026 专业版 26.2.0.1226 x64**

本报告归档于 M2.3.6，保留当时的只读交付结论。普通 DWG 的受控读写以[后续 M2.4.0 验收报告](07-controlled.md)为准。

## 1. 交付结论

**M2.1 同进程跨图接入的核心用例已通过，交付只读候选版 `0.2.0-m2.3.6`。** 一次加载后可以开图、切图、关闭重开及重连。原任务不会自动迁移到另一张图，也不会在同一图切回时复用失效计划。关闭全部 DWG 后服务仍在，重启浩辰后需重新 NETLOAD。

本次按用户决定先交付已验证范围。30 项 P0 工作流中，25 项的规定样例在表列条件下通过，P01、O01 部分验证，S08、E03、B03 的高影响操作暂缓。P1 的 22 项已分列缺口。**M2 完整退出条件未满足，不切换生产写入通道。**

| 交付项 | 位置或校验值 |
|---|---|
| 唯一推荐便携包 | [GcadAI 只读 ZIP](../artifacts/delivery/GcadAI-0.2.0-m2.3.6-readonly-win-x64-fa02541c0059.zip) · [摘要文件](../artifacts/delivery/GcadAI-0.2.0-m2.3.6-readonly-win-x64-fa02541c0059.zip.sha256) |
| 工程内直接加载 | [GcadAI.Plugin.dll](../artifacts/m2-fa02541c0059/GcadAI.Plugin.dll) · [manifest.json](../artifacts/m2-fa02541c0059/manifest.json) |
| 程序集版本 | `0.2.0-m2.3.6+698ef1fb5f8c21480616637287ef3aaa27f995df` |
| DLL SHA-256 | `FA02541C0059FD4FCC4597F6374966E648AEC66B3802ED08E0FE39EAE49A7CE7` |
| ZIP SHA-256 | `424E70A41B187366BBA460A651F79E568297802972B2B56CC183AE1FC864E8BA` |
| 文档 | [使用说明](../README.md) · [迁移矩阵](../docs/migration/m2-validation.md) · [试验步骤](../docs/testing/integration.md) · [性能](05-performance.md) · [已知事件](06-block-undo.md) |

产品程序集和基础 SDK 以清单中的提交为准。后续版本库补充了工程扩展中空行地址的报告、试验助手和验收记录，没有替换已验收 DLL。便携包不包含工程扩展、Lab、授权标记、DWG、用户日志或 2025 程序集。普通 DLL 的 PE 元数据中 SaveAs 和 Erase 引用均为 0。另行进行过[条件编译检查](runs/offline-conditional-5af8e7b4f9d64f7caaa82586a4858c2d.txt)，专项构建未加载，不能用于日常部署。

## 2. 现场范围和判据

- 主工程以 GcadAI M1.6 为基础，按源文件移植 AI-GCAD Bridge 0.8.0 中适用的功能。宿主、调度、文档身份、权限、协议和事务入口统一为 2026 版本。旧 DevKit 只作来源，未运行其安装、自动注册或 COM 试验。
- 真实运行环境为 .NET 8.0.15、Windows CPython 3.13.9，使用同一 Windows 登录会话。基础客户端以 `-I -S -B -X utf8` 启动。最终发布测试在客户端内检查 win32com、pythoncom 都不可发现。可选工程算法另以受限导入方式使用表格和几何库。
- 图纸均为工程内合成 DWG。产品连接、查询和提交经 .NET 命名管道。Lab 只在隔离进程负责准备及独立读回。窗口操作只用于试验程序管理、第三方启动提示及原生输入，未用于绘制对象或核定图面。图面证据均为 CAD 原生 PNG。
- 证据分为宿主实测、客户端离线和源码检查。下表整合多次构建的实测结果。只有列明的实测版本和样例可作为相应结论的依据。未授权操作、单纯代码存在及 2025 旧记录均不计为现场通过。

## 3. V1.2 综合验收

| 项 | 结论 | 实测与限制 |
|---|---|---|
| A 连接与切图 | 核心通过 | [同名切换及重开](03-mdi.md)与[最终便携包](runs/release-release03-8e967af0741c4263b34a800714572c48.jsonl)均通过。指定路径、层样本及句柄一致。旧读写请求分别被拒绝 |
| B 参数绘图 | 通过 | [改高回归](runs/ops-ext08-rack-regression-33b3b5d2053f44d4bab8afb943f06bc8.json)新增三线一原生尺寸。右柱 3000→3600，斜梁同步，左柱、柱距 5000 和原句柄不变。另有[节点联动](runs/rack-nodes-ext08-edit-6088fd95ea7540608fa018bf35f20684.jsonl) |
| C 原生交互 | 通过，限实测输入 | [显式数值](runs/input-ext04-frame-fdd86610d1dd41abab7fc26ed3f951ca.jsonl)两点和柱高均非默认值，完成绘图后一次撤销。另测[第二点 Esc](runs/input-ext02-second-escape-78cdb00db4bb4a08bf58bd55e68752ff.json)、[越界](runs/input-ext04-range-4962249095bc4e7fb13ea740ea64f865.jsonl)、[超时](runs/prompt-ext03-timeout-693b42a6cdfd402db723ba2d3a2420fb.jsonl)和[多选取消](runs/input-ext10-cancel_selection-3b39d2d21c3342f0aabf49e4de13a1bd.jsonl)均无残留。两点由原生取点提示录入坐标 |
| D 批量属性 | 通过 | [1000 选 200](runs/lab-ext09-E-attributes-73a0c2a4f09f443cb439478016353ba5.jsonl)。逐一核对未选 800 个、KEEP、定义、插入位置和撤销后的原始摘要 |
| E 失败与恢复 | 核心样例通过，有已知上限 | 主通道中途故障用离线注入，另有[原生事务中止](runs/guards-ext05-abort-5e53bf540d3e44d58b684a2ed491a1de.jsonl)与[扩展写入后零字节断线](runs/recovery-ext08-89840ef5689149d893f668672492c8f0.jsonl)。原批次可查回，重复或跨图确认被拒绝。旧版万块撤销发生进程异常，不能认定任意负载都可恢复 |
| F 坐标及保存 | 部分 | [旋转 UCS 与大坐标](runs/ops-ext05-coords-check-1ec793011c2e4e8f9408c84e53900533.json)，以米计的直线长 5、矩形面积 24，Z=11.75。毫米及中文路径已实测。[无单位布局](runs/styles-ext11-layout-bdd9de8941d44079add9c96aded262b0.jsonl)拒绝写入。用户暂缓另存重开 |
| G 主通道独立性 | 部分 | [只读 ZIP 运行证据](runs/bundle-release03-ef7c7b3f626a43d68fe46682238d1254.json)及[隔离依赖检查](runs/engineering-isolated-final-0c900d7614f84e79acaaec292d6fcc25.txt)。未加载 COM 或 AutoLISP 作为主通道。全部 P0 尚未闭合，G 不能整体签收 |
| H 多实例与重连 | 通过 | [双进程同名](runs/mdi-ext11-parallel-87f3a2db37a64c9eb4a340b178896456.json)。不指定时拒绝猜选，两个客户端分别重连，进程与错误会话组合无法建立连接。进程关闭后原端点消失，另一进程仍可用 |
| I 独立备用 | M3 | 未执行备用通道演练，未以 COM 结果补齐主通道证据 |
| J 跨会话参数组 | 部分 | [内存中的组记录](runs/parameters-ext03-D-roundtrip-c69061e1be5742629c20acb957365cd2.jsonl)按持久角色进行 5000→6000→一次 U。右柱单独偏移 20 mm 后[旧记录被拒绝](runs/ops-ext03-manual-drift-77feb56674d84990969ffd423bc0787d.json)。未另存 G，未验证磁盘重开 |
| K 块内部编辑 | 部分 | [分支隔离](runs/lab-ext09-E-isolate-48891e2d6651467b916325190d6dead7.jsonl)验证两级路径、线、文字、尺寸与实例变换。定义内量测为 10，两处 WCS 跨度为 30 和 10。[共享影响分析](runs/ops-ext03-shared-read-dc3913a6805d475ea5f402bdc9c80adc.json)得到 1 个直接、2 个间接参照，未执行共享定义修改 |
| L 变化跟踪 | 部分 | [独立命令](runs/observer-ext08-6788889caf604491b984a75a04b18717.jsonl)依次创建、移动并改字、U、REDO，变化游标为 1～4。插件编号新增后 U 返回原 6 个句柄的移除。中止事务不报告已提交新增，缺口要求重读。尚未执行直接删除用例 |

## 4. 本轮关键修正

| 起因 | 处理及证据 |
|---|---|
| 同一数据库的托管包装对象不一定相同 | 使用文档身份、原生符号表标识和完整路径复核归属，保留事务中止后的独立核验 |
| 普通标注提交后比较失败 | 提交前重算原生尺寸块，记录字段差异。在[两个普通支架](runs/plain-ext04-C-roundtrip-ec4f98d9aa1c4d89a368f1515e0b460c.jsonl)中按指定句柄仅改一个，另一个及标记对象不变 |
| 旧版把外部嵌套撤销和重做归成普通编辑 | 按命令栈和实际变化来源分类，混合命令保守处理。外部改字后原预检返回 STALE_PLAN |
| 万块撤销进程退出 | [旧版事故](06-block-undo.md)。单批 1000 个块参照和 2000 个属性双限制。1001 与 10000 个块在预检被拒绝，未重发异常操作。根因仍未知 |
| 单位不一致可能误示可写 | 同时验证数据库与 INSUNITS。未知或不一致时关闭写入并清除旧撤销资格。布局读取仅在当前纸空间执行 |
| 未修改的图首次打印会变为已修改 | 在有标注的 B 和仅有直线的 F 中均观察到 DBMOD 0→1。[B 的逐项核对](runs/ops-ext10-preview-clean-review-f985869281274f029c5f7e29f5b0f5cb.json)与[F 的对照](runs/ops-ext10-plot-control-67847e57281d46d7af03de3b25160249.json)保留。新版在原生打印前[拒绝干净图](runs/styles-ext11-standards-c9a1e16ccdb94fafae4d05c1f4fa9c1e.jsonl)。已编辑副本可出图，[两对象选择和视图](runs/guards-ext11-selections-3aa9e0b446d24fb2940c2fde1c9bb260.jsonl)前后一致。出图状态不明则停写，不清除标记 |

## 5. 发布回归与现场结清

- [普通发布构建记录](runs/offline-20261226T034827131Z.txt)为零警告、零错误。707 项主机程序集引用名称匹配。分套件为 C# 核心 85，Python 集成 39，Operations 121，输入 42，跟踪 25，参数组 45，MCP 8。工程模块另有 24 项测试。不同套件的用例和断言口径不同，不合并为现场覆盖率。
- 直接从 ZIP 解压目录加载 DLL。进程内依次接入 A、B、切回 A、关闭重开 A、关闭全部图、打开 C 和 E。读到 E 中 1002 个参照，可按属性找到 ID-0500。两个相互独立的进程指定各自的会话重连通过。MCP 取得 8 项定义，6 项读取成功，2 项写工具返回只读拒绝。
- [本机基线清单](runs/baseline-audit-ad9ae63ebec54bb2b778c6f53e1d63b8.json)覆盖 21 个独立试验目录、88 份合成 DWG，末次散列全部匹配。20 个进程有正常停止记录，ext08 以异常退出结束。该轮留下的 10 份锁文件保留在原试验目录，不用于后续试验。测试实例均已退出。
- 本轮没有执行另存重开、指定圆删除、共享定义修改，没有覆盖业务图或更改全局自动加载配置。读取、预览和模板合成不能作为以上三项的通过证据。
