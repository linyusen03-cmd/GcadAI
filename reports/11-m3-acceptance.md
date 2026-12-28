# GcadAI M3.6 RC1 验收报告

**GCADAI-M3-RC1 · 2026-12-28 · 受控单 DLL · 协议 v2**

本机浩辰 CAD 2026 规定的 **30 项 P0 回归及 22 项 P1 样例均通过**。综合用例 A～L 已逐项核查。C 和 T07 包含用户实际输入。I 使用独立备用工具，不计入 G。结论限于本次试验条件。跨通道性能对照按用户收尾时限缩减，未覆盖的速度项目单列，不能据此认定所有生产图纸都可无条件替换旧流程。

[交付文件](../artifacts/delivery/M3.6.0-rc.1/GcadAI.Plugin.dll) · [版本索引](../docs/deployment/verified-release.json) · [52 项证据](../docs/migration/m3-validation.md) · [结果 CSV](../docs/migration/m3-validation.csv) · [证据摘要](m3-acceptance.json) · [复测说明](../docs/testing/m3-verification.md) · [性能](12-m3-performance.md) · [备用演练](13-m3-recovery.md)

## 1. 版本和边界

| 项目 | 核验值 |
|---|---|
| 交付版本 | `0.3.0-m3.6.0-rc.1`，1091584 字节，约 1.04 MiB |
| 产品源码 | `2911b2fda67dba34b81b7805cf048c0d0c49081e`。后续验收驱动、记录和文档单独提交 |
| SHA-256 | `9B9F00B6BC9E3804F03A2CD0A73F0F5285D401B197EC4B9125C7C2E1A63742EA` |
| 已测宿主 | 浩辰 CAD 2026 专业版 x64，文件版本 `26.2.0.1226`。Windows 本机 .NET 8.0.15，SDK 8.0.424 |
| 内嵌客户端 | `1483897d7e3a4df0a9b51ae67fe1c32a`。CLI 的 SHA-256 为 `94CDAB659F325432146C6A7175639796559AEE32D4DB1400CC7F3DFD54EE6F6B` |
| 运行模式 | `controlledWrite=true`、`sandboxOnly=false`、`inspectionOnly=false`、`autoSave=false`。11 项敏感方法均按本图、本方法和一次预检摘要逐次授权 |
| 现场范围 | 仅项目内独立进程与本轮合成图。未在业务图、用户工作簿或原有脚本上试写。未配置自动加载、信任目录、注册表或默认接入通道 |
| 兼容性结论 | 未实测其他电脑、其他浩辰补丁和第三方 CAD，也未取得实际生产总图副本。单 DLL 无须额外复制 Python 客户端，特定工程计算仍需相应 Python 环境及可选依赖 |

核对[构建清单](../artifacts/m3-9b9f00b6bc9e/manifest.json)和[离线报告](runs/offline-20261228T084203167Z.txt)。产品构建匹配宿主 865 个引用名称。C# 核心 90、Python 回环 40、操作模块 121、输入 42、变化跟踪 25、参数组 45 及 MCP 9 项检查均通过。套件统计口径不同，不把断言总数当作实际工作流数量。兼容性探针和早期失败见[接口核验](../docs/development/m3-compatibility.md)。

## 2. 综合验收

| 编号 | 规定样例与独立核对 | 结论与主要证据 |
|---|---|---|
| A | B、C 图同名，图元均为 `2A8`，实际分别位于 M2_B 和 M2_C，起点 X 分别为 2000、3000。切出切回、只读比较、读失败、外部改选及临时文档的恢复均检查原图身份 | 通过。[记录](runs/mdi3-m3rctab-33103aff5545467db6db4e9e9ca10871.jsonl) · [B 导出](runs/m36-comparison-B.csv) · [C 导出](runs/m36-comparison-C.csv) |
| B | 参数预检不新增，正式建立双柱、斜梁和原生标注。柱距 5000 调至 6000，右柱高 3000 调至 3600，核对几何、样式和出图 | 通过。[综合计时与四个独立样本](runs/bench-frame-summary-c0f30160c92e42f9955cbf31574aa0da.json) · [节点复核](runs/extra-p0-m3rcnodes-nodes-8098f8d8475c443ca28ef5a575647c26.jsonl) |
| C | 真人在命令行输入两点并确认高度。第二点 Esc、12000 越界、迟到输入分别得到取消、越界、超时，均无残留。有效点为 (100,100,0)、(5100,100,0)，柱高 3000，回读 4 个原生对象及 5000 的量测值，单次撤销 | 通过。[输入及回读](runs/extra-p0-m3ha02-field-6769e3efcfd647249651bf7a7f9f8260.jsonl) · [多选](runs/input-m3ha02-selection-532124cca68341b887f84c0e42854c66.jsonl) · [点号 CSV](runs/extra-p0-m3ha02-vertices-e842e33297224b369f3f0421453cf48e.csv) |
| D | 1000 个双属性参照只改 200 个 ID。逐项比较 800 个未选参照、其他属性、块定义和配套对象。再单改一台设备的容量、标签和线路 | 通过。[复测](runs/p0-m3assets02-blocks-3de5a14fce2e4b28ae26f39355f2bd2c.jsonl) |
| E | 预检拒绝、同编号冲突、事务中止、提交后断开和一次撤销均独立验证。选择性删圆后在同批改色补框，拒绝未授权和摘要错配 | 通过。[原号恢复](runs/extra-p0-m3rcbridge-recover-ed5865d2c947471398a5a74116e13b8d.jsonl) · [产品删改](runs/extra-p0-m3rcerase-erase-07d7b0a393e44bb189602bdb23689761.jsonl) · [独立故障注入](runs/privileged-m3lababort-erase-e1e110cb96f5440fa77ecb92c138d54e.jsonl) |
| F | 验证米制旋转 UCS、毫米 WCS、大坐标和非零标高、无单位拒写与中文路径。新 D 保存前保留备份，G 只写新文件，另核文件摘要和参数组 | 通过。[坐标](runs/p0-m3rccurves-curves-f9b8dd9da7c54d969e1fc4057e123062.jsonl) · [旋转 UCS](runs/extra-p0-m3rcgrid-grid-686a2f3b30e04434ae68744c6bcfaad6.jsonl) · [保存](runs/extra-p0-m3rcpersist-save-6f4f357ffacd42409f79009f1e983c43.jsonl) |
| G | 覆盖全部 52 项，主通道验收使用固定候选 DLL、分离的客户进程、实际宿主请求记录和独立回读。扫描 10 万对象，改 1 万个圆再撤销，逐页对照摘要 | 通过。[索引](m3-acceptance.json) · [十万对象](runs/extra-p0-m3large01-large-286beea474e14376a999ed081945ac70.jsonl) |
| H | 指定两个同名空图中的一个写入，另一进程保持空白。断开重连查原请求后只撤销一次。目标进程退出，重新启动后拒绝旧会话与旧文档编号 | 通过。[双实例](runs/h3-pair-m3ha01-d678bd1b366040449b61e17ce5787df7.jsonl) · [重启](runs/h3-restart-m3ha02-c8cf08b406934fd480458866fa9d8a44.jsonl) |
| I | 插件离线、能力缺失、提交后断线均先停止自动写入，经明确选择的备用通道只读核查，再由 .NET 以新编号接管。断线只产生一条直线 | 通过。[独立演练](13-m3-recovery.md) |
| J | 普通双架只修改选中架。持久组经 G 重开，5000 改至 6000 后撤销。独立 Lab 在原参数服务之外将一根柱从 2000 调至 2050，旧请求被拒绝，重新读取组也报告 `GROUP_CHANGED` | 通过。[普通架](runs/extra-p0-m3rcplain-plain-612a03f5a98d4d33a40e2dc3440410b0.jsonl) · [重开](runs/extra-p0-m3rcpersist-reopen-0c8592df39fc472792e844a86bda68fb.jsonl) · [独立变更](runs/extra-p0-m3drift01-drift-5b5318786a874438a14117e0a87a4395.jsonl) |
| K | 读取嵌套路径、内部文字、尺寸和 WCS 位置。共享修改核实直接及间接影响，隔离编辑核实原定义和其他实例、属性及变换不变 | 通过。[共享](runs/extra-p0-m3rcshared-shared-dd8f9d55c74b424d8f05cc39bfc65fc6.jsonl) · [隔离](runs/extra-p0-m3rcshared-isolate-c0c22adca04d48bb8e9a5c0043a28577.jsonl) |
| L | 独立原生命令依次新增、移动改字、撤销和重做、删除、恢复与再次删除。核对序号 1～7、原句柄及切图后旧订阅失效。没有用鼠标模拟操作 | 原生命令场景通过。[外部增量](runs/extra-p0-m3rcobserve-observe-ee83a96683cb401689bf2e47a86c133f.jsonl) |

## 3. 主、备用通道怎样隔离

1. [产品元数据检查](../tests/GcadAI.Offline/PluginMetadata.cs)核对引用、资源及受控构建的命令表。故障注入方法不编入交付 DLL。测试启动脚本只用于在专用宿主加载指定 DLL 和独立助手。工作流通过本机管道调用原生接口，受限原生命令由宿主同步执行。
2. [主通道驱动](../tests/host/candidate3.py)使用 `-I -S -B`，起始环境没有 pywin32，另拦截 COM 模块导入。核实加载 DLL 的 SHA-256、客户端来源、服务标识、受控开关和执行模块。H 使用独立的 [C# 客户端](../tests/GcadAI.MultiHost/HTrial.cs)。工程几何、台账及离线嵌表检查可按需使用调用端库。
3. [审计工具](../scripts/Audit-M3.py)按[试验配置](../docs/testing/m3-rc1.json)逐项核对 43 个主通道会话及 57 份客户端执行记录、宿主日志的 `channel=dotnet`、试验原图摘要、完成回执及关闭记录。I、故障注入和计时使用各自的证据。协议字段只能证明本次调用路径，不代表系统内其他应用从未使用 COM。
4. 测试助手没有随产品交付。J、L 的外部变更由助手的独立 .NET 操作产生，C、T07 的点、数值、Esc 和多选来自本轮真人操作。原生交互超时在宿主返回后识别过期输入，不能保证超时即刻自动退出宿主命令。

## 4. 失败记录及修正

- **千块比对误报。** 第一次脚本把已修改的第一个参照的版本字段也当作块定义内容。保留[原始失败](runs/p0-m3assets01-blocks-c2e4676d004948ebbfa146ef680e3e03.jsonl)，用[独立核查](runs/m3assets01-after-check.json)查明实际只改了指定属性，原生 U 后全图摘要一致。修正测试以未改实例核对块定义，在独立新图重跑通过。
- **标注重绑。** 早期直接重绑仅改变显示，旧反应器仍在。改成先解绑、核实、再绑定两端。候选版[一次撤销](runs/dimmore-m3rcd05u-5c8443db995f4bf2a16209e90d762d18.jsonl)及[保存重开](runs/dimmore-m3rcd05g-b476a2a3c982424ab91020adf0d3f6c6.jsonl)均核对未选的 2040 标注。
- **视口与出图。** 直接调整显示中心与比例可能没有修改标记。正式候选用原生 `MVIEW` 按明确选集恢复显示锁，核实数据库变量修改位。打印非活动布局曾改变默认纸张，已用独立可丢弃事务恢复。禁止纸空间代印模型窗口。发布前拦截缺内容流的页面，另由[独立 PDF 校核](../tests/host/check_pdf3.py)核验图号、方向、颜色与比例。
- **图层与分页。** 单独建测试层时曾返回 `DIRTY_FLAG_MISSING`，未提交，原图层和图元均已复核。线文实测另按建层与图元同批进行。分页遇 `STALE_READ` 后，废弃整轮，核实全图及窗口摘要，再从第一页重测。详见[性能记录](12-m3-performance.md)。
- **回滚。** 在同一源码提交的独立试验包中，第一圆被擦除后主动触发异常。两个圆和对照线仍在，增量序号为 0。交付 DLL 另测授权、成功删除和恢复，未携带注入开关。

## 5. 使用边界和回退

- 同一进程加载一次，切换文档必须重新确认。授权在具体图纸和本次操作内有效。文件操作不能用图元 U 恢复。保存、另存、清理空列、删除、修改共享定义等仍按[单次授权说明](../docs/deployment/approved-operations.md)执行。
- WMF 有字体与字符集约束，曲线会折线化。绘图程序 `FILEDIA=1` 时产品拒绝无人值守 WMF 输出。仅本次隔离进程按授权临时切换，两次均核实恢复为 1。嵌表仅验证[合成 DXF](../sandbox/q05-281afedfa5654701b6a6a0e10a24d616/embedded-table.dxf)的嵌入 OOXML，不执行 Office、宏或外链。
- 每笔 1000 块参照、2000 个属性的上限不变。万块单事务及生产总图未测。受时间约束，10 万条 COM 全图只完成预热，未形成正式速度比。完整旧通道写入对照及 AutoLISP 等价测速未完成。
- 回退时先正常处理用户图纸，退出该浩辰进程后在新进程中只加载 [M2.6.0](../artifacts/delivery/M2.6.0/GcadAI.Plugin.dll) 或 [M3.1.1](../artifacts/delivery/M3.1.1/GcadAI.Plugin.dll)。本轮未开启 M4 自动加载、全局规则替换和自动通道切换。
