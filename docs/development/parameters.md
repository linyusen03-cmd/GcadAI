# DWG 参数化构件组 · M2.5

本模块面向 [V1.2](../../浩辰CAD2026_AI绘图插件需求说明书.md) 中 B、J 的参数化图形部分。2026-12-26 已完成本机 SDK 编译和纯数据演练。未接入 CAD、未读写 DWG，保存重开、原生回读和一次撤销仍待现场验证。普通图纸缺少本模块标识时，先由业务端识别几何和关系，按普通批次处理。模块不会自动接管或覆盖普通图元。

## 集成边界

主工程已链接 [Operations](operations-port.md) 的前提下，仅增加以下源文件。独立编译项目只用于兼容性检查，发布时不增加另一个插件。

```xml
<Compile Include="..\GcadAI.Parameters\*.cs" Link="Parameters\%(Filename)%(Extension)" />
```

命名空间为 `GcadAI.Parameters`。模块复用 Operations 的 DrawingContext、Writer、Mutation、快照和 Fault 类型。文档绑定、权限、计划缓存、文档锁、事务、未选对象保护和撤销资格均由宿主控制。所有 CAD 对象在主线程使用。

| 阶段 | 调用和证据 |
|---|---|
| 读 | `GroupEngine.Read(doc, tx, "read_group", args)` 返回 JsonElement，现场扫描标识并逐一读取实际几何 |
| 预演 | `GroupEngine.Prepare(doc, tx, method, args)` 返回 GroupBatch。取 Preview() 和 AffectedCount，冻结输入及外层绑定，丢弃批次对象 |
| 执行 | 用新请求编号和冻结参数重新 Prepare。核对变化序号及批准范围，Apply() 将几何和元数据置于同一宿主事务，随后 Check(doc, tx)。外层做最终校验并决定是否提交 |
| 中止后 | 外层另开只读事务调用 Restored(doc, tx2)。新建要求组记录、成员标记和已记录新增句柄均消失。更新要求原版本、元数据及实际图元与原摘要一致 |
| 提交后 | 新只读事务调用 Check(doc, tx2)，通过才允许 Receipt(planId)。回执含 group_etag、version、members、handles、committed=true 和 saved=false。若提交已经完成而复核异常，须停写并标记待复查 |
| 一次撤销 | CaptureProof() 获取不含宿主对象的 GroupProof。新事务内调用 Unchanged(doc, tx)，外围核对实例、激活、版本、当前命令及未选对象后才能执行获准的原生 U。随后调用 Restored(doc, tx2)。插件内部匿名标注记录及未选对象仍依赖宿主额外核查 |

## 数据格式

读请求必含 document_id、space、group_id，写请求另含 if_revision（非负整数）和 expected_insunits（实际图纸单位编号）。document_id 和 if_revision 须由外层真实核对。关闭重开或另存后先重新绑定文档，再按 group_id 重新读取，旧计划、原请求编号和旧文档标识均不可复用。组 ID 在当前 DWG 中唯一，成员 ID 在组内唯一。二者限 1～64 个英文字母、数字、下划线或连字符。创建时忽略大小写检测重复，读取和修改时须沿用原始拼写。

- `create_group` 含 parameters、relations、members。每项成员为 id、role、entity，entity 使用 Operations 创建参数。角色可用中文。关系使用 from、to、kind 表达有向关系，端点必须存在且不同。每个参数为数值 value 与单位 unit。
- `read_group` 返回 schema_version、group_id、version、group_etag、parameters、relations、insunits 和 members。每项含 id、role、handle、etag、actual。actual 来自新事务现场解析，包含几何、实际图层和样式。成员身份、原值或版本冲突时抛出带细节的 Fault。
- `update_group` 含上次有效读取的 group_etag、同键同单位的完整新 parameters 和逐个覆盖全部成员的 updates。每项仅含 id 和 set。未变化成员仍提交其目标几何，禁止重复、漏项、换角色、换关系、改成员数量和顺带删除。组版本从 1 开始，每次成功更新增加 1，schema_version 表示数据格式，二者独立。

坐标为 WCS 三维点，角度对外用度。图纸长度单位限 1=in、2=ft、4=mm、5=cm、6=m、7=km。参数可以使用图纸实际长度单位、deg 或无量纲 1。未知单位、长度单位不一致及变更单位均拒绝。业务端负责参数含义、关系约束和构件尺寸运算，C# 不猜测比例，不做结构设计。

成员类型限 Line、Circle、Arc、Point、Polyline、Text、MText、AlignedDimension、RotatedDimension。必须使用已存在的图层。文字明确指定 text_style，标注明确指定 dim_style，标注线性测量因子须等于 1 且使用自动尺寸文字。组内不接受 style_from。更新标注的 set 同时给出 start、end、dim_line_point，保持标注类型、旋转角及样式，重生成原生标注块。以 1e-7 图纸单位核对实际测量、界线端点、尺寸线法向偏移和标高，允许 CAD 沿同一尺寸线移动定义点。其他图元沿用 Operations 对应 set 字段与受保护对象规则。

## 持久化、检测及上限

- DWG 命名对象字典中每组独立使用 `GCADAI_GROUP_V1_<大写组ID>` Xrecord，记录格式版本、组版本、空间、单位、参数、关系、原始成员句柄和几何样式快照。每个成员的扩展字典写入 `GCADAI_MEMBER_V1` Xrecord，含组 ID、成员 ID、角色及版本。记录按 UTF-8 JSON 编码，采用 310 二进制分片，每段最多 127 字节。SHA-256 摘要用于检测内容差异，不提供身份认证。
- 每次独立读取都扫描当前数据库中的本地布局及块定义，跳过外参、依赖及未加载定义。对照每个成员的身份、所属空间、角色、版本、句柄和实际快照。未找到记录返回 GROUP_NOT_FOUND，孤立或重复标识返回 GROUP_CONFLICT，缺失成员返回 GROUP_MISSING，现场变化返回 GROUP_CHANGED 并附成员、字段和前后值。旧摘要返回 STALE_GROUP。记录已损坏或不支持的数据版本需人工检查，不自动修复或放宽匹配。
- 上限为每组 128 个成员、128 个参数、512 条关系、4096 个多段线顶点，单条记录含摘要不超过 256 KiB。单次标识扫描超过 250000 个对象或约 10 秒时拒绝，并非完整性放行。几何生成后实际记录超限时抛错，由外层中止整个事务，禁止拆批。
- 摘要覆盖当前支持的几何和样式字段，不声称覆盖图元所有内部数据、共享样式定义、所有匿名标注记录或跨图复制行为。重开时若宿主重算导致存储值和实际值不同，也会拒绝旧组。需先重新识别和复核，禁止直接覆盖。

## 离线演练与现场用例

使用项目根目录下的 PowerShell 环境。

```powershell
. .\scripts\Environment.ps1
& $Dotnet build .\src\GcadAI.Parameters -c Release
& $Python .\tests\GcadAI.Parameters.Offline\frame.py | & $Dotnet run --project .\tests\GcadAI.Parameters.Offline -c Release
```

SDK 8.0.424、浩辰 26.2.0.1226、net8.0-windows x64 独立编译 0 警告、0 错误。纯数据测试直接链接 GroupData、Json、Objects，共 45 项断言通过。覆盖参数单位、构件完整性、冲突与手改、版本、记录分片与损坏、尺寸线判别和两组 Python 支架样例。不加载宿主，不证明 Xrecord 已在真实 DWG 中持久保存。

[frame.py](../../tests/GcadAI.Parameters.Offline/frame.py) 生成两组完整的 create 和 update 参数示例。首组基点 [0,0,0]，第二组 [34500000,1200000,12]。两柱 p1、p2 分别高 2000 和 3000 mm，斜梁 b1 两端与柱顶重合，原生对齐标注 d1 量取柱脚距离。初始柱距 5000 mm，更新为 6000 mm。使用“支架”和“尺寸”图层及“测试标注”样式。样例中的离线文档标识、变化序号和 group_etag 仅是测试输入，不可直接用于现场。

现场须在获准专用副本上先核对图层、样式、单位和权限。预演不新增图元，提交后独立回读四个对象。经另行授权保存、关闭、重开并重新绑定，确认组标识可找回实际几何。更新柱距后复核柱脚、柱顶、斜梁、尺寸、参数版本和未选支架，再验证一次 U 恢复图元和两类记录。另测复制冲突、手改、成员缺失、中途失败回滚与断线恢复。未通过前不得按已验收能力开放。

## Python 支架示例与现场程序

[业务示例](../../examples/python/parametric_frame.py) 中的 Frame 使用 WCS 毫米制，参数包含插入点、两柱高度、柱距和标注偏距。默认使用组 rack-01、图层 0 和 ISO-25 标注样式，适配专用 D 图。直接运行仅输出 create_group 的业务参数，不连接任何进程。read_group 读取本次绑定的实际记录，update_group 要求参数、角色、关联关系、单位和实际几何一致，再按新的柱距或柱高重算四个对象。文档、变化序号和单位绑定由 Operations SDK 提供。

普通支架识别可将 query_entities 得到的完整实体列表交给 candidates。仅匹配同一 WCS XY 平面内的两根竖直柱、连接柱顶的直梁、下方量取柱脚距离的自动对齐标注。校验端点、图层、实体颜色与线型等样式、标注测量值及标注样式名，允许交换直线端点。结果含四个句柄、插入点、柱距、两柱高度和样式名。只依据几何列候选，不能据此认定对象未附加元数据。unique_candidate 对零个或多个匹配均报错。识别不会自动写入、重建或接管任何构件。

### 离线运行

```powershell
. .\scripts\Environment.ps1
& $Python -I -B -S -X utf8 .\examples\python\parametric_frame.py
& $Python -I -B -S -X utf8 .\tests\engineering\test_parameters.py -v
```

[离线测试](../../tests/engineering/test_parameters.py) 通过 9 个用例，覆盖反向端点、大坐标和非零标高、重复候选、样式不一致、手工修改、柱高与柱距联动、端点限制、空图与重开路径、独立回读失败后停止。使用真实 Operations SDK 和模拟端点，未接入 CAD。以下为现场程序用法，不是现场实测记录。

### 现场调用条件和顺序

[现场程序](../../tests/host/parameters.py) 要求指定本轮已确认的 run、进程 PID 和会话标识。只接受 sandbox/m2 下本轮 Lab 的同名测试.dwg，ready.json 进程与运行端点一致，且测试白名单精确为 A～F 或 A～G。目标必须已在前台，数据库路径一致，毫米制模型空间，写入时还须具备当前写权限和撤销记录。程序不打开、切换、关闭、保存或另存图纸。以下变量由本轮现场信息赋值，禁止用旧会话替代。

```powershell
. .\scripts\Environment.ps1
$common = @('-I','-B','-S','-X','utf8','tests/host/parameters.py','--run',$run,'--pid',$cadProcessId,'--session',$sessionId)
& $Python @common --alias D preview
```

| 模式 | 图纸 | 行为和结束状态 |
|---|---|---|
| inspect | D 或 G | 只读，列出普通几何候选和唯一性。最多读取 1000 个顶层模型图元，数据不完整时拒绝推断 |
| preview | D | 要求模型为空，校验 4 个拟建对象及标注样式，比较预演前后的图元、DBMOD 和变化序号，无提交 |
| create | D | 空模型预检并建组，独立读取组合记录和全部模型图元，停留在 5000 mm，供另行获准的保存步骤使用 |
| roundtrip | D | 空模型建组、独立回读、预演更新、联动至 6000 mm、独立回读、一次 U、再验 5000 mm。保留新建组，不撤销创建 |
| reopened | D 或 G | 要求当前图已有 5000 mm 的完整测试组且仅包含该组四个顶层模型图元，重新绑定读取后验证 6000 mm 并一次 U 恢复原始记录与原生图元。程序本身不能证明此前已关闭重开 |

获准后可执行 `& $Python @common --alias D roundtrip`。如实际流程需先保存创建结果，改用 `& $Python @common --alias D create`。两种模式只选一种，均不覆盖非空图。经单独授权完成保存、关闭重开并核实前台图后，用新的实际绑定信息执行 `& $Python @common --alias G reopened` 或指定 D。G 必须在该会话的测试白名单内。

每次调用在 reports/runs 下独占创建带 UUID 的 JSONL 记录，首行打印文件路径。参数组预演 dry_run 与原生图面预览不同，此程序不出图。提交与撤销均先记录请求编号，回执确认前另发 read_group 和 query_entities，比较对象句柄、指纹、坐标、图层、ISO-25、尺寸线偏距和测量值。撤销要求宿主当前可撤销编号精确匹配刚才的更新请求。异常时停止并保留现场，按原编号查询结果，不重发或追加撤销。
