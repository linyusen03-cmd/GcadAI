# M2 首版工作流验收对照

**GCADAI-M2-TRACE · 2026-12-28**　[CSV 明细](m2-validation.csv) · [M0 原始清单](workflows.csv) · [首版综合报告](../../reports/09-first-release.md) · [测试步骤](../testing/integration.md)

| 范围 | 结论 |
|---|---|
| P0 | 30 项规定样例累计通过。新增的 5 项为保存与另存、删除、共享定义、参数化重开和无损预览 |
| P1 | 22 项列入 M3。2 项部分实测，4 项已移植待验，12 项部分实现，4 项尚未覆盖 |
| 发布 | M2.6.0 受控单 DLL。一般绘图只改内存。保存、另存、删除和共享定义修改须按图逐次授权 |

“样例通过”只对应列出的场景、版本和数据。M2.6.0 在本机浩辰 2026 的合成副本上复验新增能力和相关风险项，未改动模块沿用前版证据。失败注入只在独立试验构建执行。所有案例的原始验收描述保留在 CSV 第四列。此表不能替代业务图审查和用户验收。

## P0 · 30 项首版工作流

| 编号 | 原工作 | 状态 | 实际结果和边界 | 证据 |
|---|---|---|---|---|
| S01 | 附着既有宿主、枚举文档、按路径核对活动图及忙闲、只读、已修改状态 | 样例通过 | 异路径同名、只读和无图恢复通过。A 切 B、切回 A、关闭重开分别拒绝旧请求，已附专项授权的另存计划也在切图后失效。多个进程拒绝猜选。未命名拒绝为离线证据。 | [1](../../reports/runs/first-p0c04-mdi-3fe6a28f2ca9485389beb2cf698d8323.jsonl) · [2](../../reports/runs/standalone-3792-704aed96cf4145b88fc0aa8ee58560aa.jsonl) · [3](../../reports/runs/release-release03-8e967af0741c4263b34a800714572c48.jsonl) · [4](../../reports/runs/mdi-ext11-parallel-87f3a2db37a64c9eb4a340b178896456.json) · [5](../../reports/runs/guards-ext05-readonly-821d2d4a45314d4d9269a0eda9e94b9d.jsonl) |
| S02 | 自检能力，读取单位、系统变量、空间、图面范围 | 样例通过 | 米与毫米、旋转 UCS、WCS 大坐标和标高实测。无单位图纸定位到布局1，返回 unknown 及两个视口，拒绝按模型写入。 | [1](../../reports/runs/ops-ext05-coords-check-1ec793011c2e4e8f9408c84e53900533.json) · [2](../../reports/runs/styles-ext11-layout-bdd9de8941d44079add9c96aded262b0.jsonl) · [3](../../reports/runs/lab-ext05-F-inspect-de2ae68cee334a36b605ed132a4789e9.jsonl) |
| S03 | 按类型统计模型空间并读取图层、线型、文字和标注样式 | 样例通过 | 独立对照六层、两个同前缀文字样式及两个标注样式。四页读取七个对象，锁定、冻结和关闭层均可识别。 | [1](../../reports/runs/first-p0c03-standards-1cb955207b0440c6a77fe1b5bd05446f.jsonl) · [2](../../reports/runs/styles-ext11-standards-c9a1e16ccdb94fafae4d05c1f4fa9c1e.jsonl) |
| S04 | 读取预选和指定 Handle，零预选照实返回 | 样例通过 | 空预选、两对象预选、无效句柄、分页和游标失效均已验证，读取与出图前后预选相同。 | [1](../../reports/runs/guards-ext11-selections-3aa9e0b446d24fb2940c2fde1c9bb260.jsonl) |
| S05 | 窗口包含、交叉窗口、按类型图层块名筛选，按字段批读 | 样例通过 | 穿过窗口的线、空心圆内部窗口、属性块、嵌套块均按几何与句柄核对。无法确定的部分字形及特殊曲线会拒绝。 | [1](../../reports/runs/geometry-ext02-shapes-afc42c31d2b3499dbef3b8e99eed8630.jsonl) · [2](../../reports/runs/guards-ext05-blocks-4c8e1334106d4fbc8f315b1ee0ae8f75.jsonl) · [3](../../reports/runs/release-release03-8e967af0741c4263b34a800714572c48.jsonl) |
| S06 | 导出 Handle、几何、图层、颜色、块与坐标，支持大图分批 | 样例通过 | 1 万直线与 10 万对象分页逐句柄核对。客户端换图和原图发生新增再撤销后，旧页均不续读。 | [1](../../reports/runs/lab-ext05-F-inspect-de2ae68cee334a36b605ed132a4789e9.jsonl) · [2](../../reports/runs/large-ext02-ae77c989b0b34a068c8d85d22e4ab7eb.jsonl) · [3](../../reports/runs/ops-ext10-stale-offset-d15200f3799e4dc4966b7216b0384dd5.json) |
| S07 | 发送、等待、收取结果文件和实际回读，处理失败及重复请求 | 样例通过 | 外部命令新增、移动、改字、删除、撤销、重做七次增量与独立读回一致，切图后拒绝旧游标。断线、重复请求、结果查询及回滚沿用独立证据。 | [1](../../reports/runs/first-p0c04-observe-7ef34a0195374b878e7fdc03ac397eb1.jsonl) · [2](../../reports/runs/privileged-p0e01-erase-4a05db0f4e034077b81275c1e254d8e7.jsonl) · [3](../../reports/runs/guards-ext05-abort-5e53bf540d3e44d58b684a2ed491a1de.jsonl) · [4](../../reports/runs/mdi-ext05-write_undo-04a6cc03bc864410b28849f02530b0c5.jsonl) · [5](../../reports/runs/recovery-ext08-89840ef5689149d893f668672492c8f0.jsonl) |
| S08 | 按授权另存或保存，回读状态及几何，区分内存和磁盘 | 样例通过 | 中文路径模型支持明确授权的另存新副本和原位保存。拒绝已有目标、无授权及串图授权，验证原文件备份、旧 BAK 归档、另存前后 DBMOD、磁盘摘要、构件和独立进程读回。另存不切换当前路径。 | [1](../../reports/runs/first-p0c03-copy-85b8358fd34e42c3989b8f7f1a38da0d.jsonl) · [2](../../reports/runs/first-p0c03-save-76c9ea1e75d84d3e9829d5be08bf741a.jsonl) · [3](../../reports/runs/first-p0c03-reopen-7143ddd4ee2d48569def717fe87e0b7b.jsonl) · [4](../../reports/runs/standalone-3792-704aed96cf4145b88fc0aa8ee58560aa.jsonl) · [5](../../reports/runs/first-p0c04-mdi-3fe6a28f2ca9485389beb2cf698d8323.jsonl) |
| Q01 | 读取文字、多行文字、原生标注、图签属性和原始格式码 | 样例通过 | 读到中文多行原文与换行、%%c 和 %%p、带 <> 占位的尺寸覆盖及独立测量值 5000。已通过原生输出核对符号与显示。块属性另有实测。 | [1](../../reports/runs/styles-ext11-standards-c9a1e16ccdb94fafae4d05c1f4fa9c1e.jsonl) · [2](../../sandbox/previews/cdd7903638a9420cabfb0d69c7b3d36e.png) · [3](../../reports/runs/lab-ext09-E-attributes-73a0c2a4f09f443cb439478016353ba5.jsonl) |
| Q02 | 读包围盒、顶点、弧凸度、段宽、长度、面积和闭合状态 | 样例通过 | 旋转矩形中心、闭合含弧轮廓与开放折线的长度、面积、凸度与段宽均已核对。空块和空文字均带句柄且 bounds 为 null，范围统计列明两项缺测。 | [1](../../reports/runs/curves-ext08-create-1d856137d2964eba8d7d2cfc9244797a.jsonl) · [2](../../reports/runs/sheet-ext05-export-f55892353d2b4c848b84515211b8c3bd.jsonl) · [3](../../reports/runs/curves-ext08-vertices-9499e04c6bca404da70d3964e981c68b.jsonl) · [4](../../reports/runs/ops-ext12-bounds-b302b765351c4384af3e8251f87eea48.json) |
| Q04 | 选集快照、标注和块边界采集，导出表格化结果 | 样例通过 | 同一张九对象图按类型与区域提取，CSV 经逐列回读。预选快照和块边界另作独立对照。 | [1](../../reports/runs/sheet-ext05-export-f55892353d2b4c848b84515211b8c3bd.jsonl) · [2](../../reports/runs/guards-ext11-selections-3aa9e0b446d24fb2940c2fde1c9bb260.jsonl) · [3](../../reports/runs/guards-ext05-blocks-4c8e1334106d4fbc8f315b1ee0ae8f75.jsonl) |
| D01 | 直线、圆、圆弧、矩形和开闭多段线，沿用线型、宽度与图层 | 样例通过 | 已验证直线、圆、90° 圆弧、矩形、开闭多段线和非零标高。按原生读回核对端点、圆心、闭合与尺寸。 | [1](../../reports/runs/geometry-ext02-shapes-afc42c31d2b3499dbef3b8e99eed8630.jsonl) · [2](../../reports/runs/ops-ext05-coords-check-1ec793011c2e4e8f9408c84e53900533.json) · [3](../../reports/runs/curves-ext08-create-1d856137d2964eba8d7d2cfc9244797a.jsonl) |
| D02 | 新建单行、多行文字，修改原文、位置、对齐、高度、旋转、样式 | 样例通过 | 同层中文标题、非默认右对齐、旋转 3°、高度及改字已核对。不含换行符的中文段落在受限宽度下排成三行，原生出图查看无遮挡。 | [1](../../reports/runs/sheet-ext10-edit-3f326f68abda4f02a2f1ecfaa93b7f7e.jsonl) · [2](../../reports/runs/ops-ext12-wrapping-457aa5f392594ba79b08365cd6810921.json) · [3](../../sandbox/previews/0dc51f0fe457460dafc99cae1d2dd490.png) · [4](../../sandbox/previews/36d37f8eb257465695ffbcef1a443017.png) |
| D03 | 对齐和旋转标注，编辑尺寸界线端点、文字位置、比例及样式 | 样例通过 | 对齐及旋转标注的实际尺寸、比例、文字位置与界线核验。5000→6000 后一次 U 恢复，普通图未采用文字冒充尺寸。 | [1](../../reports/runs/sheet-ext10-edit-3f326f68abda4f02a2f1ecfaa93b7f7e.jsonl) · [2](../../reports/runs/plain-ext04-C-roundtrip-ec4f98d9aa1c4d89a368f1515e0b460c.jsonl) · [3](../../reports/runs/rack-nodes-ext08-edit-6088fd95ea7540608fa018bf35f20684.jsonl) |
| E01 | 移动、复制、旋转、缩放、改直线端点和多段线顶点，保留凸度及线宽 | 样例通过 | 旋转、缩放、移动、复制、改端点及折线顶点。含弧段的方向、两端宽度、长度及非目标均按原句柄核对。 | [1](../../reports/runs/curves-ext08-transform-9b0f4cb62e414e5ba7a88801b1e6e91c.jsonl) · [2](../../reports/runs/curves-ext08-vertices-9499e04c6bca404da70d3964e981c68b.jsonl) · [3](../../reports/runs/geometry-ext02-transforms-85e4a77da3f3432e9ddd1357af32f134.jsonl) |
| E02 | 新建和读取层，修改颜色、线型、线宽、打印与可见状态，恢复临时切换 | 样例通过 | 图层创建、更新、关闭、重新打开和撤销后回到基线。锁定、冻结、关闭与重名均拒绝非法预检。失败预览保留环境。 | [1](../../reports/runs/guards-ext05-layer_updates-1933a2b7bafa4548aa5c00cb7fa54882.jsonl) · [2](../../reports/runs/styles-ext11-standards-c9a1e16ccdb94fafae4d05c1f4fa9c1e.jsonl) · [3](../../reports/runs/guards-ext11-selections-3aa9e0b446d24fb2940c2fde1c9bb260.jsonl) |
| E03 | 按冻结清单删除、改标记、改色、补框，关联对象纳入同批，允许一次撤销 | 样例通过 | 按句柄及原值冻结删除、改色与闭合框，一次 U 恢复。隔离构建于第一圆删后第二圆删前注入失败，整批回滚且无虚假增量。独立原生命令删除文本标记并撤销、重做。 | [1](../../reports/runs/first-p0c03-erase-d11c50951aa84b48b13fd6d721575af9.jsonl) · [2](../../reports/runs/privileged-p0e01-erase-4a05db0f4e034077b81275c1e254d8e7.jsonl) · [3](../../reports/runs/first-p0c04-observe-7ef34a0195374b878e7fdc03ac397eb1.jsonl) |
| B01 | 插入已有块，设比例、角度、位置和属性，核对块定义及实例变换 | 样例通过 | 不同角度和比例的三处插入，六个中文及编号属性的位置与文字均已核对，原有 1002 个顶层对象不变。 | [1](../../reports/runs/ops-ext09-insert3-check-f344c713e0e7440baa00a72db41a6ffc.json) · [2](../../reports/runs/ops-ext09-insert3-pass-569c6da3c2a14219a43206cb23c27eea.json) |
| B02 | 按块名、属性与句柄筛选，只写指定参照的目标 Tag | 样例通过 | 同名 1000 个参照中只改指定 200 个编号。其余 800 个、位置、KEEP 及原定义均核对，撤销恢复。 | [1](../../reports/runs/first-p0c03-attributes-bbe898ba7e4a4ca289206b3d64330dc7.jsonl) · [2](../../reports/runs/lab-ext09-E-attributes-73a0c2a4f09f443cb439478016353ba5.jsonl) · [3](../../reports/runs/block-limits-ext09-ce2f2296c37945de89c835b46b075cb8.jsonl) |
| B03 | 读取普通和嵌套定义，沿参照路径隔离实例更改或明确授权修改共享定义 | 样例通过 | 含线、文字、原生标注的二级嵌套块在同一试验图分两轮验证。共享修改覆盖 1 个直接及 2 个间接参照，单实例隔离仅改指定路径。标注、变换、其他 1000 条属性记录及撤销后摘要逐一核对。 | [1](../../reports/runs/first-p0c03-shared-cf4badff524c4fd0b975b95c5abe7dde.jsonl) · [2](../../reports/runs/first-p0c03-isolate-932204e41be546acb0512cc3030b062f.jsonl) |
| T04 | 表格坐标画圆，选择圆或多段线取圆心、矩形中心，导出带行号明细 | 样例通过 | 显式 B 列 Y、C 列 X，保留空白第 3 行地址与原始行号。核对负坐标、重号、重复点、旋转矩形和不适用曲线，回读三维圆心。 | [1](../../reports/runs/engineering-ext12-A-piles-9cba921f62eb4c6b861e7168a5c8c895.jsonl) · [2](../../reports/runs/curves-ext08-create-1d856137d2964eba8d7d2cfc9244797a.jsonl) · [3](../../reports/runs/blank-rows-ext10-819e3041fb264f01afb41c860f1ff57f.json) |
| T07 | 交互多选多段线，逐线分组、跨线连续编号，导出顶点坐标并生成线号和点号文字 | 样例通过 | 原生多选一开一闭两线，逐点回读，按开口线优先连续编号 1～6。CSV 和六条文字对照后一次撤销，另测多选 Esc 零残留。 | [1](../../reports/runs/input-ext05-selection-9c81097396274f03935837652b7befc9.jsonl) · [2](../../reports/runs/vertices-ext05-29b5d05d36c149538803d2cac21af0b0.jsonl) · [3](../../reports/runs/input-ext10-cancel_selection-3b39d2d21c3342f0aabf49e4de13a1bd.jsonl) |
| P01 | 沿用样板绘制支架，联动调整柱梁、檩托和拉杆节点及原生尺寸 | 样例通过 | 普通图双架识别和节点联动沿用已验样例。参数支架保存重开后按持久标识把柱距 5000 改到 6000 mm，柱梁、标注、参数及句柄核对，原生 U 一次恢复。新进程单 DLL 读回同一组，人工偏移旧记录拒绝。 | [1](../../reports/runs/first-p0c03-create-c384b8e54e8247b08e1227baee202ba4.jsonl) · [2](../../reports/runs/first-p0c03-copy-85b8358fd34e42c3989b8f7f1a38da0d.jsonl) · [3](../../reports/runs/first-p0c03-reopen-7143ddd4ee2d48569def717fe87e0b7b.jsonl) · [4](../../reports/runs/standalone-3792-704aed96cf4145b88fc0aa8ee58560aa.jsonl) · [5](../../reports/runs/plain-ext04-C-roundtrip-ec4f98d9aa1c4d89a368f1515e0b460c.jsonl) · [6](../../reports/runs/rack-nodes-ext08-edit-6088fd95ea7540608fa018bf35f20684.jsonl) · [7](../../reports/runs/parameters-ext03-D-roundtrip-c69061e1be5742629c20acb957365cd2.jsonl) · [8](../../reports/runs/ops-ext03-manual-drift-77feb56674d84990969ffd423bc0787d.json) |
| P03 | 按分区筛选、复制、移动及分层，单双串按选定方案回读计数 | 样例通过 | 共边两区之间复制短串和移动长串，核对数量、颜色、位置和保护对象，按原基线撤销。 | [1](../../reports/runs/engineering-ext10-A-strings-73cb4050e621442f8a517a5bed58a030.jsonl) |
| P04 | 按块及标签核对组串和设备，按清单调整容量属性、标识和电缆线顶点 | 样例通过 | 两台设备共用块名，只改指定容量属性、标签和电缆。原生同批核对三个对象，另 1003 个不变。容量为模拟字段。 | [1](../../reports/runs/equipment-ext10-7cb5de8cd9c84483a5696c20a742e8a2.jsonl) · [2](../../reports/runs/engineering-ext10-E-equipment-d8630c859f864befa10e6bb70d8068da.jsonl) |
| P06 | 更新文字、颜色、分区顶点和标记，保留对象标识并导出差异 | 样例通过 | 共边 X 从 15000 调整到 15100，核对两侧共用端点、指定编号、目标颜色和未选对象。 | [1](../../reports/runs/engineering-ext10-A-zones-e32adc2bdabe4ca0a0ccafee314c8845.jsonl) |
| P07 | 读取折线、改路径、补横担、按已有样板布支架和圆点，批量回读 | 样例通过 | 直段、拐点、三通、横担及标记演练通过。沿用样板联动调整已有支路、圆点和横担，撤销后 22 个对象回到基线。 | [1](../../reports/runs/engineering-ext10-A-tray-4ef10c5e289b4d149b042aac26b2bdaa.jsonl) · [2](../../reports/runs/tray-ext08-edit-c8d70a7588684ea4a9df6601ba2f3538.jsonl) |
| P08 | 导出路径与支架，检查归属后按句柄改色，前后快照复查 | 样例通过 | 按三维几何区分唯一归属、冲突和断开。只给 6 个唯一归属对象改色，冲突点和断开点不动。 | [1](../../reports/runs/engineering-ext10-A-colors-def71e30ab3446889713581f1771ecb8.jsonl) |
| P10 | 导出桩、地形坡度、支架端点及方阵几何，交由表格或建模端使用 | 样例通过 | 两排支架的轴线、端点、轮廓和坡度落成四行 CSV。第 2、5 行重号，第 4 行缺坡度，0° 与空值区分，三维坐标及来源句柄保留。 | [1](../../reports/runs/exchange-ext10-b215002fe4df460291c3802a4d903034.jsonl) |
| O01 | 按句柄或窗口重生成、原生区域预览并恢复临时视图、选择和层状态 | 样例通过 | 已修改模型用原生打印核对图框、引线及标注。未改模型用浩辰离屏设备输出中文与尺寸，空窗口明确失败，前后图层、选择、视图、几何及修改标记一致。可写模型空间内验证，未开放只读图打印。 | [1](../../reports/runs/first-p0c03-standards-1cb955207b0440c6a77fe1b5bd05446f.jsonl) · [2](../../reports/runs/standalone-3792-704aed96cf4145b88fc0aa8ee58560aa.jsonl) · [3](../../reports/runs/sheet-ext10-edit-preview-970b6d61f06f4045bc9b95f946c3e5a9.jsonl) · [4](../../reports/runs/guards-ext11-selections-3aa9e0b446d24fb2940c2fde1c9bb260.jsonl) |

## P1 · 22 项后续验收

P1 的“部分实测”只涉及表中明确列出的子功能。“已移植待验”表示已存在调用路径或代码，不能计为业务流程通过。本轮未将任何一项 P1 计入 M2 的通过数。

| 编号 | 原工作 | 状态 | 已有基础与缺口 |
|---|---|---|---|
| S09 | 显式选择已有多文档，按需只读打开指定旧版，比对后恢复目标 | 部分实现 | 可以列出已开文档并绑定当前图，试验驱动可只读打开 B。生产端未开放主动开图、激活和恢复窗口。 |
| Q03 | 精确相交、净距、越界、重叠及多边形归属筛查 | 部分实现 | 已在调用端计算归属与容差，曲线轨迹及区域初筛可用。擦边、重叠和复杂多边形净距仍需同图复核。 |
| Q05 | 从 DXF 定位 OLE2FRAME 并读取嵌入内容供离线核查 | 尚未覆盖 | 没有完成嵌入对象内容导出和脱敏文件对账。 |
| D04 | 创建半径、直径和角度标注 | 已移植待验 | 已移植径向、直径、角度类标注创建代码。未完成 R10、直径 20 及 30° 三组原生图面验收。 |
| D05 | 解绑错配标注、重建几何关联并独立检查 | 尚未覆盖 | 目前按几何联动更新端点，保护持久反应器，未提供原生关联解绑及重建。 |
| D06 | 创建单引线与多重引线，修改折点、箭头、文字和落点 | 部分实测 | 引线与箭头比例已有 PNG。多引线分支、落点和兄弟分支隔离未完整验证。 |
| D07 | 椭圆、二维实填面和图案填充含边界、角度及比例 | 已移植待验 | 含椭圆、填充等实现，缺少轴测孔、实填面、边界开闭及面积组合验收。 |
| E04 | 镜像构件、按距离偏移边界 | 部分实测 | 圆的镜像与安全偏移已在混合变换中测试。非对称构件和凹边界多解待测。 |
| E05 | 裁切、合并及重建闭合轮廓，保留几何和样式 | 部分实现 | 有限类型支持修剪、延伸。闭合轮廓合并、孔洞、重复边及保样式的组合未完成。 |
| B04 | 从指定图元新建块定义，复制内容、重命名、切换已有参照 | 部分实现 | 选中嵌套实例可逐级复制定义，尚不支持任意三对象成块及单双串参照切换的完整流程。 |
| B05 | 按明确范围写出独立 DWG，保持源图绑定不变 | 部分实现 | 仅有受限的专用图整体导出候选实现。缺少授权的选集写出、基点和重开核对。 |
| T01 | 原生表格按零基行列读取原文、行高、列宽、格式和定位信息 | 已移植待验 | 表格范围读取、尺寸及摘要有实现。模型与布局双表、合并单元格、空值及格式对照待验。 |
| T02 | 新建表格、解除合并、设单元格样式、对齐、字高、行高及列宽 | 已移植待验 | 存在表格创建和单元格设置代码。样式、解除合并、尺寸及图面未全验。 |
| T03 | 复制模板、定位、填单元格、清尾部空列、修正指定值，保留其他列 | 部分实现 | 限制单元格覆盖并核对格式，未完成模板复制、定位、清尾和保护非空列的实际任务。 |
| T05 | 图块、文字、分区轮廓和坐标表与 Excel 或 WPS 双向核对，按行修订指定 CAD 表 | 部分实现 | 可按工作簿摘要核对标识和图元，未通过 CAD 表格、外部台账双向修订的完整样例。 |
| T06 | 图签归页，标注、明细、说明和汇总交叉检查，定位差异并按原生区域复核 | 尚未覆盖 | 未完成跨页图签归属、明细和小计交叉核验。 |
| P02 | 按模板修改宽厚、圆弧、尺寸文字和材料表，核对小计 | 部分实现 | 已有圆弧、文字、原生尺寸等基础能力。缺少抱箍规格与材料表联动实例。 |
| P05 | 比对布局坐标表、块属性和文本，按方案移动设备及关联图形 | 部分实现 | 已验证标签、属性与电缆端点联动。跨台账坐标系的箱变整体移位未验。 |
| P09 | 按边界划分区域，生成闭合轮廓、面积文字及分层标记 | 部分实现 | 可在调用端处理区域关系。带孔征租地及直埋叠加的面积守恒、标注和分层验收未完成。 |
| O02 | 导出 DXF 与 WMF 原生文件，支持模型或指定范围 | 尚未覆盖 | 已有模型窗口 PNG，未完成 DXF、WMF 的指定范围输出及再解析。 |
| O03 | 定位视口、调整比例及中心、恢复显示锁，复核布局归属和图号 | 部分实现 | 能读取布局和当前空间。没有开放视口比例、中心和锁定状态的写入及恢复。 |
| O04 | 读取设备、纸张和打印样式，按窗、图框或布局输出并恢复设置 | 部分实现 | 模型区域可使用专用 PNG 设备输出。缺少多布局、彩色黑白、纸张、样式与缺失设备的批量打印回归。 |
