# GcadAI.Operations · 2026 源码适配记录

本模块将 Bridge 的实体读写能力移入 2026 主插件。2026-12-26 已完成离线编译和多轮合成图实测。公开权限分只读和受控试验两类，按连接时的 `capabilities` 判定。按方法核对[实测与限制](../../reports/04-integration.md)。

## 边界与来源

源文件来自项目内的 [AI-GCAD Bridge 0.8.0](../../AI-GCAD-Bridge-0.8.0-DevKit-win-x64/AI-GCAD-0.8.0/project/src/GcadBridge)。保留原件，独立适配到 [src/GcadAI.Operations](../../src/GcadAI.Operations)。兼容性检查引用本机 `GcCoreMgd.dll`、`GcDbMgd.dll`，文件版本均为 26.2.0.1226。构建继承根目录的 net8.0-windows、x64、C# 12、警告视为错误。移植的旧式可空值代码按文件关闭可空引用分析，新增入口和 JSON 接口使用可空分析。

| 来源 | 适配结果 |
|---|---|
| Cad/DrawingContext、Snapshot、Queries、QueryFilters、CurveTrace、Analysis、Catalog、Verification | 在指定文档及事务中读取。重新接入只读预选集，移除动态属性枚举及其克隆数据库、外参路径枚举、旧引线分解探测。新增 BlockReader 沿明确参照路径读取静态块 |
| Cad/Batch、Mutation、GeometryWriter、AnnotationWriter、ComplexWriter、StyleWriter | 预检、执行、检查、回执分离。仅可按句柄与 etag 修改目标。保留局部图层创建与现有块插入、属性更新。逐级拒绝外参、动态或裁剪块，限制深度与检查数量 |
| Cad/OperationBatch、TransformOperations | 移植移动、复制、旋转、镜像、比例、矩形与环形阵列、偏移、修剪、延伸。移除擦除、分解和其他未开放分支。保留圆/圆弧偏移半径保护及数量预算 |
| Protocol/Objects、Measurements | 保留 Obj、Fault、补偿求和与数值限制。移除旧 Request。新 Json、WriteArguments 使用 System.Text.Json、明确数字和重复字段检查、角度转换及 SHA-256 排序摘要；etag 不能与 2025 或其他协议版本互换 |
| 新 Engine、PreparedBatch、UndoProof | 无宿主启动、命令注册、会话、管道、主动选图、文档锁、事务开启/提交、保存、文件或外部调用入口。入口仅供同一程序集内部使用 |

不含 Bridge Host、Transport、CadService、DrawingState、GuardedWrites、EditorOperations、ReferenceOperations、SymbolOperations、BlockOperations、TableOperations 或旧 JSON 解析器。以 `BlockReference` 插入已有静态块，修改该实例的 `attributes`，不开放块定义重写、替换、动态化、表结构删除等操作。

## 主工程链接与约束

在主插件 .csproj 内按下式链接源文件。无需引用独立库，无第二个 NETLOAD 文件。只包含第一层 .cs 文件，排除 bin 和 obj。

```xml
<ItemGroup>
  <Compile Include="..\GcadAI.Operations\*.cs" Link="Operations\%(Filename)%(Extension)" />
</ItemGroup>
```

命名空间为 `GcadAI.Operations`。所有调用均由宿主在主线程完成。每次调用都应传入同一目标 Document 及其当前 Transaction。外围负责鉴别前台文档、双路径、进程、激活序号、变化序号、空间、UCS、系统变量、写授权、锁、命令环境、撤销组与取消边界。内部 `document_id` 和 `if_revision` 仅作格式检查，必须由外围核实其值。宿主负责给查询和预演补充同一快照的变化序号。

1. 读取调用 `Engine.Read(doc, tx, method, args)`，返回脱离宿主对象的 JsonElement。args 为 JsonElement 对象，必含 `document_id` 与 `space`（Model 或布局名）。
2. 预演调用 `Engine.Prepare(doc, tx, method, args)`，取 `Preview()` 和 `AffectedCount`，结束只读事务。只缓存冻结参数、绑定、影响清单和预演摘要。PreparedBatch 可能捕获事务内原生对象，禁止跨请求缓存或重用。
3. 执行入口复核目标及版本。写事务内用冻结参数重新 Prepare，核对计划、范围、配额和预演，调用一次 `Apply()` 和 `Check(doc, tx)`。后者同时保存目标指纹。外围再次核对文档和非目标改动后才可提交。失败由外围中止，另起只读事务调用 `Restored(doc, tx2)`，结合外围快照或事件记录确认回滚。
4. 提交后另起只读事务调用 `Check(doc, tx2)`，通过才可调用 `Receipt(planId)`。已提交后复核失败必须按已提交待复查处理。外层负责记录真实提交边界、停写、重复请求与断线恢复。不能把历史回执当作当前状态。
5. `CaptureProof()` 在提交前检查后即可取出。仅当独立回读通过时可由外围登记 UndoProof。原生 U 前在原文档调用 `Unchanged(doc, tx)`，U 后用新事务调用 `Restored(doc, tx2)`。证明只含绑定字符串、目标与来源句柄、可读字段摘要、新增图层摘要。实例隔离另含原定义、关联参照、复制后路径及新增句柄证明。它不覆盖全图、扩展字典、全部图层状态或未选对象，须配合主插件已有保护。
6. 错误用 `Fault.Kind`、`Message`、`Details` 映射到统一错误协议。保留主工程原生异常兜底。读写均不得在出错时切换文档或自动拆批。

## 方法及参数

| method | 参数与范围 |
|---|---|
| get_layers / catalog | 图层分页、按名称过滤；或读取线型、文字样式、标注样式、静态块目录及截断标志 |
| query_entities | handles、types、layers、block_names、attribute_equals、text_contains、linetypes、color_index、closed、length_range、area_range、bbox 等。支持 fields、limit、offset、count_only、summary、include_extents、stats。bbox 仅作 WCS XY 外包框相交/包含，不能等同 CAD 精确框选 |
| query_entities + analysis | 独立 analysis 对象。op 取 blocks、intersect、clearance、collision，后 3 项按 a、b 曲线句柄计算。净距指有界曲线三维距离，不代替实体碰撞检查 |
| read_block | path 为 1～8 级参照句柄数组，逐级校验父属关系。返回每级参照和定义句柄、to_parent、to_wcs（原生 Matrix3d.ToArray 顺序）、局部成员 local 和对应 wcs_points。字段投影作用于局部读数。非均匀缩放时不得把局部半径、长度、角度直接当作 WCS 值 |
| verify_entities | checks 按 handle、exists、expect 及可选 tolerance 对公开单位下的数据做子集校验，数组按顺序完整匹配 |
| create_entities_batch | entities 为创建数组，每项需 type、layer 和对应几何。可用 new_layers 只创建实际引用的新图层 |
| update_entities_batch | updates 每项含 handle、etag、set；或 operations 每项含 op、targets 等，二者互斥。每个目标必须提供原句柄和 etag。操作白名单为 move、copy、rotate、mirror、scale、array_rect、array_polar、offset、trim、extend |

写入额外要求 `expected_insunits`（1～255 且需与数据库一致）和 `if_revision`（非负整数）。旧 dry_run、plan_id、if_selection_id 不得混入内部 args。图层锁定、冻结、关闭、隐藏、依赖外部引用或目标含持久反应器时限制写入。依赖关系未查清时应拒绝扩大授权。

### M2.2 预选集与窗口

`get_selection` 调用只读 SelectImplied，返回 selection_status、selection_id、entities、count、offset、next_offset。OK、None 和 Error 保留宿主原始状态，后两者返回空数组，不能把 Error 视为有效的空选集。限定每页 5000、合计 250000，后续页必须携带相同 selection_id。签名包括空间、文档标识及有序句柄，外围应同时比对变化序号。返回页中遇到跨空间对象时拒绝该页。写入只接收冻结后的句柄与 etag，不再次选择。

`query_entities` 可用 `window` 四个 WCS XY 数值及 `window_mode` 进行几何筛选。示例内容是 args，文档标识需由主工程绑定。

```json
{"document_id":"d","space":"Model","types":["Line","Circle","Arc","Polyline","Point"],"window":[0,0,100,50],"window_mode":"crossing","fields":["handle","type","etag"]}
```

- within 要求整条线、圆周、圆弧或多段线落在闭矩形内。crossing 包括完全落入、穿越、端点接触和相切。使用 WCS XY 投影，点按位置、曲线按中心线，不把闭合轮廓当成实心区域，不依赖视图、实体可见性或当前 UCS。与 bbox 互斥。
- 线段按参数区间裁剪。圆弧包含检查端点与扫角内的四个极值，交叉检查端点及四条边的解析交点。多段线弧段使用原生中心、半径和带符号凸度扫角。圆弧边界计算使用相对半径 8×10⁻¹⁵ 的浮点余量。
- 支持 DBPoint、零厚度 Line、WCS +Z 零厚度 Circle/Arc 和零宽轻量 Polyline。对普通静态块递归变换成员与属性，最多 8 级、每个顶层对象最多 100000 项。直线按变换后的端点判断。圆弧仅在平面相似变换下作精确判定。文字及标注的外包范围完全落入或完全分离时可确定结论，擦边及局部重叠不足以认定字形命中。无法核定时返回 `UNSUPPORTED_WINDOW_ENTITY`，不猜测命中或漏选。

### M2.3 样板及建层

- `entities[].style_from` 或 `updates[].set.style_from` 接受同类图元的 handle 和 etag。继承 layer、color_index、linetype、linetype_scale、lineweight，文字另含 text_style，标注和普通引线另含 dim_style。显式字段优先，真彩样板须显式指定目标 ACI。样板不可兼作写目标。预演列出 style_sources。位置、高度、对齐、文字内容、样式局部覆盖等不自动继承。
- `create_layers_batch` 仅接收公共写绑定和 new_layers 数组，1～64 个。每项含 name，可选 color_index、linetype、lineweight、plottable、description。只使用已加载本地线型。单独建层时 affected_count 为图层数量，handles 为空，layer_handles 为图层记录句柄。撤销后同时确认原名称不存在且新建句柄消失。禁止切换当前图层和批量更改共享样式定义。
- 原有建实体时附带的 new_layers 只支持 name 和 color_index，必须实际被新图元使用。创建带其他属性的图层需使用单独建层方法，不能静默拆成两次提交。

### M2.4 影响范围与选中实例隔离

`read_block` 可显式增加 `include_impact:true`。沿叶定义向上读取每一级直接参照，按唯一数据库参照句柄返回 impact.direct、indirect、direct_count、indirect_count、definitions 和 impact_etag。每条记录包含参照、所属记录和定义句柄、布局名（嵌套时为空）、etag。共享祖先出现多次，叶参照记录仍只计一次。上限为 8 级指定路径、512 个关联定义、10000 个成员、10000 个参照，超限即拒绝。未强制装入延迟加载的外部对象。结果限本地静态参照，部分加载文件的完整性仍须现场验证。

`isolate_block` 只限在明确启用隔离能力的 E 副本运行。沿指定路径复制必要的块定义，未选实例和原定义保持原状。以下所有标识、指纹和名称均须来自本次读取及审批。

```json
{"document_id":"d","space":"Model","expected_insunits":4,"if_revision":12,"path":["1A","2B"],"impact_etag":"<impact_etag>","new_names":["支架_实例01","连接件_实例01"],"updates":[{"handle":"3C","etag":"<local.etag>","set":{"end":[20,10,0]}}]}
```

1. updates 使用叶定义内局部坐标和 local.etag。每级路径必须给出唯一、未占用的块名。重新计算影响摘要，先在原定义只读上下文验证每一项。支持局部线、圆、点、弧、轻量多段线、单行和多行文字、对齐或旋转线性标注的已有可写字段。拒绝含扩展数据、字段、关联反应器、复杂属性或未审核类型的复制目标。不可直接修改属性定义或内部子参照，不支持 style_from。
2. 在外层同一事务内从叶到根复制定义和成员。使用 DeepCloneObjects 和 IdMapping，核对新旧成员句柄、所有权、个数、几何及属性。仅重绑复制件内选中路径的子参照，再用复制件映射句柄修改叶成员，最后重绑原顶层参照。不重写任何原定义，不炸开，不删除。
3. 提交前与提交后核对顶层变换、属性、原始定义、其他旧参照、未选复制成员、目标字段和新定义的唯一参照链。affected_count 为一个顶层实例，count 为成员编辑数，预演另列 copy_member_count。回执提供 new_path 和 member_map。撤销后检查新增名称与已记录句柄均消失，原始路径影响摘要恢复。原生标注可能产生内部匿名记录，未纳入此模块的独立证明，仍须外围核查。
4. 普通包没有共享定义修改和删除的可用写入口。隔离构建及对应范围须独立授权，本轮未执行两项正向写入。离线未证明克隆图元与原定义之间的所有宿主内部关联均已安全隔离。

**输入输出单位。** 坐标为 WCS 三维点，坐标值直接使用图纸单位。轻量多段线已有标高或明确 elevation 时允许二维顶点。rotation、start_angle、end_angle、pattern_angle 直接对外用度，绝对角使用 [0, 360)；rotate 与 array_polar 的 angle 使用有符号度，范围 [-360, 360]。内部原生 API 和实体摘要仍使用弧度。查询、预演样本、verify_entities、Point3AngularDimension 与 LineAngularDimension2 的 measurement 和统计阈值均按度。属性标签、表格文本、bulges、向量和变换矩阵不做角度换算。宿主和客户端不要重复转换。

**新建候选类型共 20 种。** Line、Circle、Arc、Point、Polyline、Text、MText、BlockReference、Table、Hatch、AlignedDimension、RotatedDimension、RadialDimension、DiametricDimension、Point3AngularDimension、LineAngularDimension2、OrdinateDimension、ArcDimension、Leader、MLeader。类型可创建不代表可任意改写所有属性，编辑字段由 Writer.Allowed 限定。表格更新只允许受保护检查通过的普通文本单元格。

**数量含义。** Preview 和回执的 count 是请求条目数，affected_count 是预估或核验的新增及就地编辑顶层图元数。操作的 object_budget 另计来源，受限于 10000。普通批次另列 new_layers、attribute_count、cell_count，后两者为涉及的属性和单元格规模，可能包含未更改的项。代码中的批次、页长和响应上限属拒绝阈值，主工程须依据通信容量、权限、超时和实测进一步限制。

## 离线复现与现场缺口

```powershell
. .\scripts\Environment.ps1
& $Dotnet build .\src\GcadAI.Operations -c Release
& $Dotnet run --project .\tests\GcadAI.Operations.Offline -c Release
```

使用项目 SDK 8.0.424，Release 编译 0 警告、0 错误。M2.3.4 中 Operations 通过 121 项离线检查，含窗口几何反例、角度、图层、阵列、默认属性及块参照上限。

### 浩辰 2026 的实测与限制

- 已实测预选分页、空选择、切图、旋转 UCS、大坐标、闭合含弧轮廓、带宽弧段缩放、中文及标注读回、属性批改、二级嵌套块隔离、事务及一次 U。混合原生命令中的 U 和 REDO 可独立标记来源。
- `update_layers_batch` 要求完整原始图层行、句柄及名称。显式切换开关时不能混入样式更新。[图层更新](layers.md)列出受影响对象及保护条件。
- [块撤销事件](../../reports/06-block-undo.md)发生后，普通实体批次、变换及隔离复制均限制单批块参照数，使用 1000 个参照和 2000 个属性的双重上限。超限在准备阶段返回 `BATCH_LIMIT`。
- 共享定义写入、跨会话存盘、复杂表格、布局浮动视口与任意类型窗口未全面验收。偏移仅限已核验的几何条件。性能见[实测数据](../../reports/05-performance.md)。
