# M2 独立现场辅助程序

M2.6.0 的独立标记删除、重做、已存盘 D 的复核与试验副本退出见[整合验证手册第 6 节](../../docs/testing/integration.md)。仅本项目合成数据适用，日常部署只复制产品 DLL。

`fixturebounds B` 为互斥的 B 变种。仅在 A 以未修改的空白模板打开时生成，保留 M2_B 标记线，增加静态空块和空文字。以 `fields=["handle","layer","bounds"]`、`include_extents=true` 读取，另给相同范围的 `bbox` 比较缺测数。ext12 的两个无范围对象分别保留原句柄与空值。本变种不开放自动关闭。

## 外部命令和增量通知

以下为原有四步观察用例。仅在当前进程唯一一张未修改的空白 A 图上运行 `tests/host/observer.py --run <run> --pid <pid> --session <session>`。脚本绑定 A，启动订阅，依次让独立试验程序集新建一条线和一项文字、上移直线并改字、原生 U、原生 REDO。每一步由固定命令执行，仅可按顺序运行一次。不能提供自定义命令、对象或路径。图纸、已知句柄、内容、执行顺序、时间或撤销环境不符即停止。在两次编辑之间预检的文字修改必须在执行时遭拒。

外部命令用于模拟非 GcadAI 的原生编辑来源。它们不属于产品，也不用于替代人工删除验收。结果不明时只查 `externalstatus A` 和实际图元，不重发、补按 U 或继续写入。不会对普通图或已加载其他文档的进程启用。

仅适用于本机 2026 专用测试进程。Lab 不在解决方案、发布包、正式协议或自动加载流程内。离线编译及 Python 语法检查无法证明现场通过。任何实际加载、启动和测试操作均须符合当次授权。需要用户手动 NETLOAD 时只加载现场负责人核验过的 DLL。

## 离线构建

在项目根目录使用 PowerShell 7。先对照 config/host-2026.json 检查安装文件，安装目录固定为 C:\浩辰CAD\浩辰CAD 2026，文件版本 26.2.0.1226。GcCoreMgd、GcDbMgd、GcMgd 均不复制，第三个程序集提供逐图关闭扩展。

    . .\scripts\Environment.ps1
    Invoke-ProjectDotnet build tests\GcadAI.Lab -c Release "-p:RestoreLockedMode=true"
    Get-FileHash tests\GcadAI.Lab\bin\Release\net8.0-windows\GcadAI.Lab.dll

编译时绑定项目根目录。更换项目路径必须重新编译。仅在隔离的本机可信目录使用，不允许重解析点、硬链接、共享写权限或其他程序并发改动测试文件。Lab 并非对同一 Windows 用户下恶意代码的安全隔离。

## 一次性现场目录

每进程必须使用全新 sandbox/m2/<run>/，run 为 1～64 位英数字、下划线或短横线。各进程的文件、身份和令牌不得混用。预先创建 lab、A 和清单列出的目标目录。A/同名测试.dwg 为 config/host-2026.json 对应公制模板的字节副本，B、C、E、F 的 DWG 和 .sha256 均不得已存在。G 仅限下述显式启用的重开测试。D 以及 H～Z 可选，仅允许与 A 同摘要的字节副本。每份清单最多 8 图，别名必须是单个大写字母，路径为别名、正斜杠、1～64 位字母汉字数字下划线短横线及小写 .dwg。

复制已核验的 GcadAI.Lab.dll 到该 run 的 lab 目录。在专用进程打开 A 后，核对 PID 与完整路径，加载前在 DLL 旁创建 UTF-8 lab.json。仅允许以下四个字段，示意值不能直接投入使用。

    {"pid":0,"startTicks":0,"token":"独立随机32字节的64位十六进制字符串","drawings":{"A":"A/同名测试.dwg","B":"B/同名测试.dwg","C":"C/同名测试.dwg"}}

startTicks 为该进程 StartTime.ToUniversalTime().Ticks 的整数，注意保留全部精度。令牌可用 Python secrets.token_hex(32) 在写文件时直接生成，勿在日志、终端或报告中展示。初始化验证安装路径与版本、PID、启动时刻、清单及模板摘要，成功后新建 ready.json。无此文件时停止，不在其他进程重试。

## 操作与证据

使用项目根目录下的 Python 标准库客户端，每次仅运行一条。例如 run 为 case01，状态符合预期后再执行下一条。

    python tests/GcadAI.Lab/lab.py case01 status
    python tests/GcadAI.Lab/lab.py case01 fixture B
    python tests/GcadAI.Lab/lab.py case01 fixture C
    python tests/GcadAI.Lab/lab.py case01 open B
    python tests/GcadAI.Lab/lab.py case01 status
    python tests/GcadAI.Lab/lab.py case01 activate A
    python tests/GcadAI.Lab/lab.py case01 status
    python tests/GcadAI.Lab/lab.py case01 close A
    python tests/GcadAI.Lab/lab.py case01 status

- fixture 只在 A 活动时接受 B、C、E 或 F。B 和 C 的制备方式如下。读取 A 的磁盘模板到独立 Database，在其中新建 M2_B 或 M2_C 层和一条线，X 分别为 2000 或 3000，Y 从 0 到 500，Z 为 0。仅对该独立库在全新 GUID 目录内 SaveAs AC1032，移动至目标时禁止覆盖，用 CreateNew 写入同名 .dwg.sha256（64 位大写十六进制，无换行）。Lab 只信任本次生成时记下的摘要。保留中间目录和异常现场。授权范围不包含保存任何文档。
- A～D 的 status 返回所有已开白名单路径、活动文档及其模型空间前景数据，包括图层、DBMOD、只读状态、最多 128 个图元的类型、句柄、图层以及直线、圆和对齐标注特征。超限则拒绝。无图时 active 和 model 均为 null。其他文档的模型需在明确激活后独立读取。
- open、activate、close 返回 requested 仅表示调用已发起，必须再用 status 核实实际状态。close 只接受当前活动副本，检查双路径、磁盘摘要、命令空闲、模型基准与 DBMOD 全值。仅当 DBMOD 反复读取均为零且模型与预期相符时才调用 CloseAndDiscard。撤销后 DBMOD 非零也不得关闭，留给现场负责人处理。
- 每条请求通过 Application.Idle 在初始化线程和应用上下文核验。任何额外文档、未命名图、目标不明、命令忙碌或模板变化都拒绝。没有通用命令、任意路径、脚本、保存活动图或退出入口。
- 文件按序号成对保留在 lab 下，N.req 为 HMAC-SHA256 签名请求，N.json 为回执。只支持单客户端串行。请求超过 5 秒未开始会拒绝。客户端超时（目标为 E、F 时 60 秒，其他 15 秒）只表示结果未知，不会取消已发起的操作。遇到疑似卡顿、失败、回执缺失或状态不符立即停止并保留现场，勿重发。宿主空闲回调和无图状态的实际行为须单独验证。

## E、F 合成图

New-Run.ps1 默认预留 A～F。旧清单可以省略 E、F。新增样本的生成流程同 B、C，目标为 E/同名测试.dwg 或 F/同名测试.dwg。必须预先保留空目录。每个 DWG 仍限制在 4 MiB 以下，超限或生成异常时保留暂存现场。E、F 一律禁用 close，即使 DBMOD 为 0 也不自动关闭。所有数值均为设计基准，须由真实宿主加载后独立核对。

A 活动时逐条执行 fixture E、fixture F，再按需执行 open E、status、audit E。F 图同理。audit 只读且限于指定的当前活动图。status 的 result.model 与 audit 的 result 均有 count、unit、ucs、digest、samples 和 paths。digest 按模型遍历顺序对所列字段的逐行 JSON 字节计算 SHA-256，无法覆盖未列字段。另有磁盘文件摘要 .dwg.sha256。两者用途不同。Lab 的摘要与核对不计入主插件读取计时。

### E 图（毫米）

- 模型预期 1002 个静态块参照。audit E 的 rows 应有 1000 条 M24_TAGGED，含 handle、name、definition（定义句柄）、position、layer、id、keep、idHandle 和 keepHandle。attributeCount 是带属性的块数量。第 i 个参照（i 从 0 起）位置为 (100×(i mod 40), 30×floor(i/40), 0)，ID 从 ID-0001 到 ID-1000，KEEP 从 KEEP-0001 到 KEEP-1000。逐项检查时按句柄关联，不能依赖返回顺序。
- 另有两个顶层参照，均引用 M24_OUTER。该定义仅有一个 M24_INNER 参照，局部平移 (20,10,0)、旋转 90°、均匀缩放 2。叶定义含直线 (1,2,0) 至 (11,2,0) 和插入点为 (2,5,0) 的文字 LEAF。paths 含从外到内的参照句柄、定义名称与句柄、逐层变换矩阵和 members。成员位置依次应用内外两层变换，便于独立对照主插件的组合矩阵结果。

| 顶层插入点 | 旋转 | 缩放 | WCS 直线起点 | WCS 直线终点 | WCS 文字位置 |
|---|---:|---:|---|---|---|
| (500,1000) | 90° | 1.5 | (482,1024) | (452,1024) | (479,1015) |
| (1000,1000) | 180° | 0.5 | (992,994) | (992,984) | (995,993) |

表中 Z 均为 0。旋转数值应使用浮点容差比较。隔离后重新核对目标路径的定义、成员变化与另一条路径保持不变，禁止自动修改原共享定义。

### F 图（米）

旁库设米制和非零 UCS。原点 (10,20,3)，局部 X 轴沿世界 +Y，局部 Y 轴沿世界 −X。写入模型空间的 10000 条 WCS 直线为 (i,j,0) 至 (i+0.75,j+0.25,0)，i、j 均为 0～99 的整数。audit F 输出顺序摘要与前 3 个及第 10000 个样本，避免回传全部明细。核实 unit 与编辑器实际 ucs 后才可认定单位和非零 UCS 生效。

## G 图专用重开测试（可选）

此流程仅用于另获授权的 D 图参数化支架导出测试。Lab 不保存 D，不创建 G 图及其摘要文件，也不改变现有 A～F 的处理方式。离线编译不能证明另存、重开或关闭已通过现场验收。

- 默认不配置 G。首次绑定新进程时，只有明确获得另存新副本授权才可使用 New-Run.ps1 的 -EnableReopen 参数。它与 -EnableBlockIsolation 独立，可同时指定。绑定时创建全新的空 G 目录，并向清单添加 G/同名测试.dwg，在 lab/export.local 以 ASCII 无换行写入 pid:startTicks:G。已有配置、标记或 G 目录均拒绝覆盖。
- Lab 初始化要求该 G 图与 .dwg.sha256 均不存在。必须由另行授权的主插件在 D 活动时完成新副本导出，独立生成同路径追加 .sha256 的侧车文件，仅含 64 位大写十六进制摘要，无 BOM 和换行。禁止使用重解析路径及硬链接。
- 保持 D 活动且 G 未打开。通过 lab.py <run> register G 发送带签名的单次登记请求。Lab 核对导出标记、白名单、文件摘要，以只读旁库读取毫米制的四个构件，并在读后再次核对文件摘要。成功回执含 path、sha256、count 和 frameDigest。登记只在当前进程有效。未登记不能 open G，也不能通过 fixture G 生成文件。
- 登记后可按需使用 open G、status、activate D、activate G。切换后必须重新读取状态，核实活动图完整路径与模型。模型基线为 0 层的两根柱、斜梁和 ISO-25 对齐标注，柱距 5000，柱高 2000 和 3000，尺寸线位于柱脚下方 500。Lab 核对句柄、几何、图层、颜色索引、线型、线宽及标注属性。参数化关系和持久记录由主插件独立读取。
- 仅 G 活动且 DBMOD 全值反复读取为零、磁盘摘要和四构件基线均匹配时，close G 才可发起。撤销后 DBMOD 非零也拒绝关闭。关闭后使用 status 核实文档清单，不自动保存或丢弃改动。现场状态不符时停止操作并保留证据。

## B 图只读打开与 A 图选择、回滚探针

所有动作仍须在本次 PID、启动时刻、签名、文档清单、双路径、磁盘摘要、应用上下文和命令空闲条件均通过时执行。以下是各自独立的命令格式，不应串联运行。只读 B 必须尚未打开，其他四条命令均要求 A 已在前台。

    python tests/GcadAI.Lab/lab.py case01 openreadonly B
    python tests/GcadAI.Lab/lab.py case01 inspectselection A
    python tests/GcadAI.Lab/lab.py case01 pickfirst A
    python tests/GcadAI.Lab/lab.py case01 clearfirst A
    python tests/GcadAI.Lab/lab.py case01 abort A

- openreadonly 仅限本轮由 fixture B 新建并登记摘要的 B。调用浩辰公开的 DocumentCollectionExtension.Open 并传入只读标志，不改文件属性。检查返回文档只读状态和两条完整路径。后续以 status 和主插件文档列表复核；若宿主未按只读方式打开则报错，保留现场，不自行关闭。
- inspectselection 读回当前原生预选集、PICKFIRST 原值、视图中心及目标、方向、宽高、视图扭角、透视模式、布局、当前图层和 DBMOD。最多 16 个对象，句柄按字符串排序。selectionStatus 返回原状态。与项目的选择读取方式一致，SelectImplied 返回 None 或 Error 且 Value 为空时按空集处理。取消、未知状态、无效对象和超限均拒绝。
- pickfirst、clearfirst 限可写 A 模型空间及 PICKFIRST=1。模型中须恰有两条 0 层可见普通直线或两条 0 层可见轻量多段线，不接受混合类型。只在原选择为空时预选两个对象。清空时文档实例、两对象身份与实际选择集都必须匹配上次由 Lab 设置的集合。操作后再查询实际选择。不会改动 PICKFIRST 设置。
- abort 适用于干净的 A 毫米制模型空间，须先于其他写入测试执行。要求 DBMOD=0、当前图层为可写的 0 层、PICKFIRST=1、无选择、无外层事务和未擦除模型图元。空的 Defpoints 等其他图层不计入模型图元数。锁定文档并再次核验后，在同一原生事务中临时追加两条 WCS 直线，端点分别为 (100,100,0) 到 (500,100,0) 和 (100,200,0) 到 (500,200,0)。在 finally 中始终显式 Abort，释放事务及写锁后另开只读事务检查零残留。该动作没有 Commit、U、删除或保存调用。
- abort 回执记录临时句柄、前后模型数量及 DBMOD。临时句柄不得当成已提交图元；DBMOD 变化也不得强行复位。观察主插件的变化序号时，若宿主只发出无命令归属的事件，允许提示重新读取，但不能将两条临时直线发布为已提交新增。回执异常或超时应停止并核对现场。
- 本轮已执行独立编译和客户端静态语法检查，未在 CAD 内执行这些探针。

## E 的可选标注变种

使用全新的独立试验轮次，A 须在前台。E 文件和对应的 .sha256 均须不存在。在生成 E 时，以下命令与原 fixture E 二选一。两个命令共用同一个目标路径，不覆盖已有样本。

    python tests/GcadAI.Lab/lab.py case01 fixtureannotated E

普通 fixture E 保持 Line、Text 两成员。fixtureannotated E 在同一生成流程的独立旁库里仅给 M24_INNER 增加一个原生 AlignedDimension，回执含 expectedMembers=3。直接指定两个界线点和尺寸线位置，不关联直线、不切换工作数据库，不改变产品权限。要求旁库独立、毫米制、当前公制样式 ISO-25，活动 A 的 DBMOD 不变。任何条件不满足时停止，不自动改样式或切换数据库。

打开 E 后用 audit E 读取两条路径的 members。标注字段包括 start、end、dimLinePoint、measurement、style、scale、factor、text、layer 以及 wcsStart、wcsEnd、wcsDimLinePoint。以下为独立推导的验收值，点坐标的 Z 均为 0。

| 坐标系 | 第一界线点 | 第二界线点 | 尺寸线点 | 界线点间距 |
|---|---|---|---|---:|
| 叶定义局部 | (1,0) | (11,0) | (6,-4) | 10 |
| 顶层 (500,1000) 的 WCS | (482,1030) | (452,1030) | (467,1042) | 30 |
| 顶层 (1000,1000) 的 WCS | (990,994) | (990,984) | (986,989) | 10 |

两个实例共享的原生标注测量值均为 10，WCS 端点间距随插入比例变化。tests/host/block_cases.py 的 inspect 自动识别原始两成员或新增三成员版本，日志中的 leaf_baseline 应分别为 2 或 3。仅在已有独立授权时使用 isolate。该用例仍只改指定路径的 Text，核对克隆标注除新句柄和指纹外的字段及 WCS 均未变化，并核对另一实例、原定义和一次 U 恢复后的状态。若宿主出现关联数据或克隆约束，保留失败证据，不绕过保护。`ext06` 已在 26.2.0.1226 通过 inspect 与 isolate。表内为构造点，浩辰将尺寸线点沿同一条尺寸线投影至第二界线，现场读回值依次为 (11,−4)、(452,1042)、(986,984)。验收核对垂直偏移、实际回读点的完整坐标变换、测量值和界线点。

## 可选 B 图标准样本与 C 图布局样本

本节为待现场验收的基准。原 fixture B、fixture C 继续生成单条标记线。新变种共用原有目标路径，每个别名只能选择一种生成方法。要求新轮次中已绑定的空白 A 在前台，模型空间无图元、DBMOD 全值为 0。两图可在打开其他图之前分别生成。仅对新建独立旁库写入，目标 DWG 及 .sha256 均须尚不存在，拒绝覆盖和切换工作数据库。

    python tests/GcadAI.Lab/lab.py case01 fixturestandards B
    python tests/GcadAI.Lab/lab.py case01 fixturelayout C

主流程确认相应图已打开并处于活动状态后，每次仅对该图运行对应的只读检查。

    python tests/GcadAI.Lab/lab.py case01 auditstandards B
    python tests/GcadAI.Lab/lab.py case01 auditlayout C

### B 图预期

毫米模型空间共 7 个图元，保留 M2_B 标记线。新增三层，M2_LOCKED 锁定、M2_FROZEN 冻结、M2_OFF 关闭。各有一条普通直线，X 从 0 到 1000，Y 依次为 1000、2000、3000，Z 为 0。按原生图层状态读取，冻结或关闭的线不要求在图面上可见。

- M2_TX_01、M2_TX_02 从旁库自身文字样式复制，固定高度为 0。M2_DIM_01、M2_DIM_02 从同一旁库 ISO-25 复制，使用同后缀文字样式。文字高度、整体比例分别为 (2.5, 50)、(3.5, 25)，线性比例均为 1。
- 0 层新增非关联原生对齐标注。两界线点为 (0,0,0)、(5000,0,0)，尺寸线点为 (2500,-500,0)，样式为 M2_DIM_01。原始覆盖文字“复核 <> mm”保留测量占位符，实际量测值 5000，模型文字高度预期 125。
- 0 层 DBText 位置 (2400,1800,0)，高度 125，内容“%%c20 %%p2”。MText 位置 (2400,1400,0)，高度 125、宽度 1800，原始内容为“第一行\P第二行”。分开核对原生文本、格式字符串和实际显示。建议原生预览 WCS 窗口 [-500,-1000,5500,3500]。Lab 不发起预览。

### C 图预期

模型空间保留 M2_C 线。旁库单位设为 Undefined（INSUNITS=0）。仅当模板已有纸空间为空或只含原生视口时，尝试在该旁库设 TileMode=false，不切换宿主工作数据库、布局或应用设置。生成回执的 paperSelection 可能为 PAPER_REQUESTED、NO_CLEAN_PAPER、TILEMODE_UNSUPPORTED 或 PAPER_UNCONFIRMED。PAPER_REQUESTED 只说明保存前旁库已选中纸空间。打开后仍须核对 tileMode=false、layout 与 paperLayout 一致、cvport=1 以及 insunits=0。若布局未持久化，记录现场缺口，不修改宿主设置。

### 证据字段

- 生成时返回 path、sha256、alias、expectedCount、expectedInsunits、paperSelection。只读审计返回 path、dbmod、readOnly、insunits、unit、tileMode、layout、cvport、currentLayer 和 paperLayout、paperCount、paperClean。paperCount 包含模板已有视口，count 和 entities 始终对应模型空间。
- entities 每项给出 handle、type、layer、feature。Line 提供 start、end。DBText 提供 text、position、style、height。MText 另有 contents、width。AlignedDimension 提供 start、end、dimLinePoint、text、measurement、style、scale、factor 和 textHeight。
- layers 列出句柄、名称、locked、frozen、off、current、hidden、dependent、plottable、colorIndex。textStyles 列出文字样式及字体文件、固定高度等，dimStyles 包含 textStyle、textHeight、scale、factor、current 等字段。关闭入口保持原单标记保护，不对多图元或已修改样本放宽条件。
