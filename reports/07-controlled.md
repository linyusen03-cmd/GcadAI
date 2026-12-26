# 浩辰 CAD 2026 受控读写版验收记录

**GCADAI-RW-01 · 2026-12-26 · 0.2.0-m2.4.0 · 协议 v2**

## 交付决定

交付已打开普通 DWG 的受控读写能力。按明确的绘图和改图请求操作，必须核实当前目标、预检、冻结计划、独立回读。插件不调用源文件保存、另存、删除或共享块定义写入。实例隔离只复制必要的定义，原共享定义保持不变。保留原只读构建，不自动安装、不改启动配置。

| 项目 | 核对值 |
|---|---|
| 主程序 | 浩辰 CAD 2026 专业版 `26.2.0.1226` x64 |
| 源码提交 | `a15e0aa54ac6aabb80601937e4f80a8aa79871c8` |
| [DLL](../artifacts/m2-b27f1453aa79/GcadAI.Plugin.dll) | `B27F1453AA79E35098425FE49756258DAE59817FFC538A9921DC0F826FB9E151` |
| [便携包](../artifacts/delivery/GcadAI-0.2.0-m2.4.0-controlled-win-x64-b27f1453aa79.zip) | `9782D4EB36DB76FB8C2C2FDD45115018458D252940B6E40AE7B041553846AB79` |
| 版本说明 | [操作手册](../docs/deployment/controlled.md) · [构建清单](../artifacts/m2-b27f1453aa79/manifest.json) · [发布索引](../docs/deployment/verified-release.json) |

## 普通图纸试验

在独立目录中复制一份已知初始内容的合成 DWG，命名为 `普通图纸-受控读写.dwg`。使用单独的浩辰进程，仅从 ZIP 解压目录 NETLOAD 一份产品 DLL，没有加载 Lab、没有试验授权文件。SDK 与 MCP 从同一解压目录运行。普通发布模式明确报告 `controlledWrite=true`、`inspectionOnly=false`、`sandboxOnly=false`、`testPaths=[]`、`autoSave=false`。

1. 读取七个已有对象及样式。锁定、冻结、关闭层上对象的三个修改预检分别拒绝。
2. 预演零新增，正式提交三条原生线和一个对齐标注。读回十一项，原七个对象未变，柱距实测 5000 mm。
3. 右柱从 3000 改到 3600 mm，斜梁端点同步。原有标记线从 500 改到 800 mm 并改色，同时修改已有中文文字。按四个句柄逐项回读，其他七项保持不变。
4. 原生 U 一次恢复全部十一项。出图后比较完整模型。原生图面可见 5000 mm 标注，线段连接正确。
5. 通过 `--controlled` MCP 适配器读取当前图，预检、复用冻结计划为一个既有对象改色，独立核对其余十项，再由 SDK 发起一次 U。整图回到相同基线。
6. 结束前按进程启动时刻、路径和十一项内容盘点。正常关闭该合成副本，选择不保存。关闭后的文件摘要与初始摘要相同。

[普通图纸完整记录](runs/ordinary-rw-78db2e20027a48d89e1b6327bdcf70b1.jsonl) · [原生 PNG](../artifacts/validation/controlled-0181f427318a4760b71a0e8d4695e98f/sandbox/previews/9f551600e2a049bbbd31e25e82f2376e.png) · [MCP 实测](runs/mcp-controlled-3e999c07c1824c8f8a65dfc17b3d9b44.jsonl) · [关闭前状态](runs/ordinary-final-96d90b26b8174871b069ecfb4736f92e.json)

## 多图与保护边界

另一独立进程使用相同的发布 DLL，加载试验助手只用于准备合成图、切换文档与独立审计。产品没有读取试验白名单。共 13 个脚本场景通过。

- 同名不同路径、切出切回、同路径重开后，原申请均未落图。只读方式打开时拒绝修改。无单位纸空间可以读取，禁止按模型空间写入。
- 成功创建和核验直线、圆、圆弧、开闭多段线、单行文字和多行文字，验证新增图层及撤销。切换到 B 后直接修改已有标记线并还原。
- 1000 个同名块中只修改指定的 200 个编号，逐项比较另外 800 个及未指定属性。对二级嵌套块只改选中实例的文字，核对未选实例、原定义、原生尺寸和一次撤销。
- 对另存、删除和修改共享定义仅测试权限拒绝，未执行正向操作。未开放的填充写入也被拒绝。所有正式提交均明确返回未保存。

[across](runs/controlled-rw01-across-5a62d943a84c4c40b88b7b805f6e00e9.jsonl) · [attributes](runs/controlled-rw01-attributes-8f0771b29b484e09bbdefdeb45557ded.jsonl) · [blocks](runs/controlled-rw01-blocks-29baa3935bb3458887c9cb1c734c20fc.jsonl) · [isolate](runs/controlled-rw01-isolate-8a8a06110ced41b1915accd51fb88a8a.jsonl) · [layers](runs/controlled-rw01-layers-69a702afe0f04b9fa8626b6049d58c95.jsonl) · [layout](runs/controlled-rw01-layout-59296cffa27342a28bbee73c59e3fd1c.jsonl) · [ordinary_edit](runs/controlled-rw01-ordinary_edit-07116555fa10469f9fe8b166b8700e30.jsonl) · [protected](runs/controlled-rw01-protected-a53068990fa14831918b8aa6fa858a91.jsonl) · [readonly](runs/controlled-rw01-readonly-62697525ec1942f8acf65da8cd1a8b89.jsonl) · [reopen](runs/controlled-rw01-reopen-65d2980c90e64ef69e2eaa417c352dd3.jsonl) · [return_to_a](runs/controlled-rw01-return_to_a-5a5875dd797b417fa25fa8302dd76baa.jsonl) · [shapes](runs/controlled-rw01-shapes-8d9ebe6702dc415989f3dc6b37940543.jsonl) · [write_undo](runs/controlled-rw01-write_undo-f37693f96fa4410ea3d4c7188663e657.jsonl)

[多图关闭前核对](runs/session-rw01-final-001e1c7104ec470bb319205c4f95f3f6.json) · [六份 DWG 及包摘要](runs/controlled-rw01-audit.json) · [离线检查](runs/offline-20261226T041655657Z.txt)

## 范围说明

编译 0 警告、0 错误。主机引用 707 项匹配，核心 87 项、Python 集成 40 项、Operations 121 项、输入 42 项、跟踪 25 项、参数组 45 项、MCP 9 项分别通过。离线断言与现场测试分开统计。两次实际加载均未使用 CAD COM 和 AutoLISP，未打开业务图。窗口操作只涉及第三方升级提示和本轮试验文件退出，图面取自原生 PNG。

[万块撤销事件](06-block-undo.md)的根因仍未定位。保留单批 1000 个块参照和 2000 个属性上限。不支持给未产生数据库修改标记的图直接出图。仅支持本机已核实版本的已命名、已存在、可写、空闲的毫米或米制 DWG 模型空间。自动加载未启用。本次放行不表示 30 项 P0 全部通过，原[迁移清单](../docs/migration/m2-validation.md)的专项暂缓项不变。
