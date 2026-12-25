# 浩辰 CAD 2026 宿主接口核验

M0 离线核验，2026-12-25。对应 V1.2 第 2、4、5、7、8 节。本文区分本机文件证据、拟用方案和隔离测试条件。未运行宿主，未加载厂商程序集或插件，未访问图纸。下述方法签名只说明接口可见，不能证明当前插件已实现、能安全调用或已通过验收。

## 1. 本机证据

目录为 `C:\浩辰CAD\浩辰CAD 2026\`。用 PowerShell 7 和 `System.Reflection.PortableExecutable.PEReader` 只读文件，通过 `GetMetadataReader()` 检查类型、继承关系、属性适用范围、方法访问级别、签名、枚举和程序集引用。对宿主文件未使用 `Assembly.Load*`。下面列出 SHA-256 前 16 位供快速区分同名文件，发布校验应比较完整摘要。

| 文件 | 程序集版本 | 文件版本 | SHA-256 前缀 |
|---|---|---|---|
| gcad.exe | — | 26.2.0.1226 | 04E38EC2EC4CD498 |
| GcCoreMgd.dll | 1.0.9491.39742 | 26.2.0.1226 | 06F347FFEADF76CA |
| GcDbMgd.dll | 3.5.0.39680 | 26.2.0.1226 | DFB1C7B558023491 |
| GcMgd.dll | 1.0.9491.39804 | 26.2.0.1226 | 3B84F8511E893FC3 |

三份程序集的 PE 机器类型均为 AMD64，引用 `System.Runtime 8.0.0.0`。安装目录的 `GcCoreMgd.runtimeconfig.json` 声明 `net8.0`、`Microsoft.NETCore.App` 和 `Microsoft.WindowsDesktop.App` 8.0.0。插件以 x64 和 `net8.0-windows` 为候选目标，厂商引用关闭复制到输出目录。实际运行时补丁版本和插件加载兼容性留待 M1。

以下省略共同前缀 `Gssoft.Gscad.`。表中只列本任务涉及的类型。

| 程序集 | 命名空间及接口 |
|---|---|
| GcDbMgd | `Runtime.IExtensionApplication`、`Runtime.ExtensionApplicationAttribute`、`DatabaseServices` 下的数据库、事务、图元及打印设置，`Geometry` 下的点、向量和矩阵 |
| GcCoreMgd | `Runtime.CommandClassAttribute`、`Runtime.CommandMethodAttribute`、`Runtime.CommandFlags`、`ApplicationServices.Core.Application`、`ApplicationServices.DocumentCollection`、`Document`、`DocumentLock`、`EditorInput.Editor`、`PlottingServices` 下的打印引擎 |
| GcMgd | `ApplicationServices.Application` 派生自 `ApplicationServices.Core.Application`。本文用 `App` 代表后者，避免名称冲突 |

本机帮助通过离线解包指定 HTML 条目查阅。命令依据为 `Help\gcad_gcr.chm` 的 `GCAD_GCR/GCR_NETLOAD.htm`、`GCR_UNDO.htm`、`GCR_PNGOUT.htm`。系统变量依据为 `Help\gcad_gsv.chm` 的 `GCAD_GSV/<变量名>.htm`。这些条目描述命令和变量，未规定 .NET 宿主回调的线程、顺序和坐标语义。

## 2. 入口、命令与调度

| 元数据已确认 | 拟用方式 |
|---|---|
| `IExtensionApplication` 有 `void Initialize()`、`void Terminate()` | 初始化只注册事件、建立请求队列和本地服务。退出时停止收件、使排队请求失效、解绑事件、释放自有资源。异常退出可能没有清理回调 |
| `ExtensionApplicationAttribute(Type)`、`CommandClassAttribute(Type)` 均作用于程序集。方法级 `CommandMethodAttribute(string globalName, CommandFlags flags)` 及单字符串重载可见 | 标明入口类与命令类。只注册固定命令。写批次不选 `Transparent`、`NoInternalLock`、`NoUndoMarker`。普通 `Modal` 的值为 0 |
| `App.Idle` 为静态 `EventHandler` 事件，另有 `App.DocumentManager`、`App.IsQuiescent`、`App.GetSystemVariable(string) → object` | 管道线程仅处理协议、排队和已缓存的回执。初始化时订阅 Idle，用宿主回调取任务。禁止后台线程访问文档或编辑器 |
| `DocumentCollection.IsApplicationContext`、`void ExecuteInApplicationContext(ExecuteInApplicationContextCallback, object)`，代理为 `void(object)` | 区分应用上下文和命令上下文。未证实此方法可由任意后台线程调用，不把它当线程安全的跨线程入口 |
| `DocumentCollection.ExecuteInCommandContextAsync(Func<object, Task>, object) → DocumentCollection.ExecutionResult` | 在宿主上下文中测试调度原生交互与命令。其返回类型实现 `INotifyCompletion`，具有 `GetAwaiter()`、`IsCompleted`、`OnCompleted(Action)` 和 `void GetResult()`，不能直接当作 `Task` 传给等待工具 |
| `Editor.Command(object[]) → void`、`CommandAsync(object[]) → Editor.CommandResult` | 后者有同类等待接口。只允许预先验证的命令及结构化参数。完成后核对结束事件、命令状态和实际结果 |

**调度约束。** 每次只允许一个宿主操作进入执行，防止 Idle 嵌套或重入。进入回调、获取锁后及提交前分别复核目标和取消状态。回调边界捕获异常并记录真实阶段，不向宿主抛出未处理异常。禁止阻塞宿主等待管道响应，禁止跨异步挂起点保留锁、事务或已打开图元。Idle 是否在无鼠标活动时持续触发、上下文切换后的线程和命令标志、异常和取消后的可恢复性均待测。

**首次加载。** 本机 NETLOAD 帮助确认由用户在“选择.Net程序集”对话框中选择程序集。仅限另行明确授权、已核对路径的独立测试进程和测试图。无自动加载、信任路径变更或生产图试载。该帮助未说明可安全热卸载。恢复时按隔离方案退出测试进程，重启后验证旧端点和旧文档标识均失效。

## 3. 文档、状态与锁

1. 从 `App.DocumentManager` 枚举文档并读取 `MdiActiveDocument`。以进程会话和本次打开实例的独立标识绑定，核对 `Document.IsActive`、`Name`、`Database.Filename` 和 `DWGTITLED`。文档未命名、路径不唯一、切换或重开均拒绝旧写请求。M1.3 实测发现该宿主版本的 `Document.IsNamedDrawing` 直接抛出 `NotImplementedException`，M1.4 起不再使用，见[现场记录](../../reports/02-host.md)。
2. 读取 `Document.IsReadOnly`、`CommandInProgress`、`Editor.IsQuiescent`、`App.IsQuiescent`、`CMDACTIVE`、`CMDNAMES`。本机帮助列出 CMDACTIVE 位值 1、2、4、8、16，覆盖普通命令、透明命令、脚本、对话框、DDE 或 LISP。发起前要求空闲和该值为 0。进入命令回调后再读，若宿主把插件自身计作活动命令，先在隔离环境证明来源和状态组合。未知位、混入其他命令、无法区分自身时一律拒写，不强制结束用户命令。
3. `Document.LockDocument() → DocumentLock`，另有 `LockDocument(DocumentLockMode, string globalCommandName, string localCommandName, bool promptIfFails)`。锁实现 `IDisposable`，`Document.LockMode()` 和 `LockMode(bool bIncludeMyLocks)` 可见。应用上下文写入须验证显式锁，普通命令的自动锁行为单测，避免重复锁定。锁失败时退出，禁止等待用户输入期间占用写事务。
4. 读取 `Database.CurrentSpaceId`、`TileMode`、`LayoutManager.Current.CurrentLayout`、`CTAB`、`CVPORT`，区分模型、布局及浮动视口。核对 `Database.Insunits`、`Measurement`、样式和输入声明。帮助中 INSUNITS 0 表示未指定，4 为毫米，6 为米。它控制插入缩放，仍需确认工程坐标单位。
5. `DBMOD` 位值 1、4、8、16、32 分别表示对象数据库、数据库变量、窗口、视图和字段修改。保留原始值，不能只查对象位，也不能凭该变量断言本请求已保存。保存须单独授权，候选接口为 `Database.Save()`、`SaveAs(string, DwgVersion)`。对当前文档路径、格式、备份及未保存改动的影响待测。磁盘复核可试用独立数据库的 `ReadDwgFile`、`CloseInput`，须验证确实从目标文件重读。

## 4. 事务与几何

| 任务 | 已见签名及约束 |
|---|---|
| 读写 | `Database.TransactionManager.StartTransaction() → DatabaseServices.Transaction`。另有 `ApplicationServices.TransactionManager` 派生自 `DatabaseServices.TransactionManager`。使用 `GetObject(ObjectId, OpenMode)`，先 `ForRead`，通过预检才 `ForWrite`。不强开锁定图层 |
| 定位 | `Database.GetObjectId(bool createIfNotFound, Handle objHandle, int identifier)`、`Handle(long)`、`ObjectId.IsValid`、`IsErased`、`DBObject.OwnerId`、`Handle`。查找不创建，核对库、空间、类型、原值与关联范围。句柄仅在绑定的图纸中解释 |
| 标准 | `Database.LayerTableId`、`LinetypeTableId`、`TextStyleTableId`、`DimStyleTableId`、`Clayer`、`Textstyle`、`Dimstyle`。检查 `LayerTableRecord.IsLocked/IsOff/IsFrozen` 和所属定义的 `IsFromExternalReference/IsFromOverlayReference` |
| 新增 | `Entity.SetDatabaseDefaults(Database)` 后显式指定样式和图层。`BlockTableRecord.AppendEntity(Entity) → ObjectId`，接着 `Transaction.AddNewlyCreatedDBObject(DBObject, true)`。同批所有对象在同一事务内校验后 `Commit()`，提交前异常或取消则 `Abort()` |
| 支架 | `Line(Point3d, Point3d)`，可写 `StartPoint/EndPoint`。`AlignedDimension(Point3d, Point3d, Point3d, string dimensionText, ObjectId dimensionStyle)`。不覆盖实测值。回读 `XLine1Point/XLine2Point/DimLinePoint`、`DimensionStyle`、`DimensionText` 和 `Measurement`，验证实际图形及标注 |
| 修改 | `Entity.TransformBy(Matrix3d)`、`Polyline.SetPointAt(int, Point2d)`、`GetPoint3dAt(int)`。二维顶点写入须另核对象平面和标高，包围盒只用于初筛 |
| 块与属性 | `BlockReference.BlockTableRecord` 可设置，`BlockTransform`、`AttributeCollection`、`AttributeReference.Tag` 和继承的 `DBText.TextString` 可读取。`BlockTableRecord.GetBlockReferenceIds(bool directOnly, bool forceValidity)`、`Database.DeepCloneObjects` 为影响分析与路径隔离候选，须实测嵌套矩阵顺序、间接参照覆盖和未选对象不变 |
| 持久标识 | `DBObject.CreateExtensionDictionary()`、`ExtensionDictionary`、`DBDictionary.GetAt/SetAt`、`Xrecord.Data` 可用于保存版本化构件关系。须验证复制后冲突、另存重开和撤销重做一致性 |

提交后结束原事务，另开读事务按实际 Handle 复核。复核失败仍报告已提交，停止后续写入与保存。打印、保存和原生命令各自独立执行。默认内存提交不存盘。

## 5. 原生交互与坐标

`Editor.GetPoint(string)` 和 `GetPoint(PromptPointOptions)` 均返回 `PromptPointResult`，继承的 `Status` 为 `PromptStatus`，成功后读取 `Point3d Value`。`PromptPointOptions` 有 `UseBasePoint` 及继承的 `BasePoint`。另见 `GetDistance/GetAngle/GetInteger/GetDouble/GetString/GetKeywords/GetEntity/GetNestedEntity/GetSelection`、`SelectImplied/SelectWindow/SelectCrossingWindow` 和 `SelectionSet.GetObjectIds()`。只在成功状态取值。Esc、空输入、关键字和错误分别处理。未见上述点选签名有超时或取消令牌参数。到期后禁止继续写入，若原生提示仍未返回，保留忙碌状态，待实际退出再解锁调度。不能把客户端超时报告成宿主已取消。

`Editor.CurrentUserCoordinateSystem` 返回 `Geometry.Matrix3d`，有 `Point3d.TransformBy(Matrix3d)` 与 `Matrix3d.Inverse()`。签名不足以确定取点、基点或选择窗口的坐标系。隔离测试用已知 WCS 端点，将 UCS 平移并旋转 90°，再加非零标高。分别记录 `UCSORG/UCSXDIR/UCSYDIR/ELEVATION`、矩阵、原始点及正逆变换值，核对键入、捕捉和第二点基点。确认后才固定转换方向，避免重复转换。交换统一用 WCS 三维点，角度按协议用度，宿主角度单位和方向通过已知几何校准。

## 6. 区域原生预览

安装缓存 `UserDataCache\Plot\` 中有 `PublishToWeb PNG.pc3` 和 `DWG To PDF.pc3`。运行时设备、介质名、可用驱动和输出质量仍须实测。帮助中的 PNGOUT 会显示文件对话框，取图范围依赖绘图窗口。优先试验以下原生打印到文件方案。

1. 确认 `PlotFactory.ProcessPlotState == ProcessPlotState.NotPlotting`。读当前布局，以 `new PlotSettings(layout.ModelType)` 和继承的 `CopyFrom` 建临时设置。通过 `PlotSettingsValidator.Current` 的 `GetPlotDeviceList()`、`SetPlotConfigurationName`、`RefreshLists`、`GetCanonicalMediaNameList` 核对设备和纸张。禁止静默退回实体打印机。
2. `Editor.GetCurrentView()` 可读 `Target/ViewDirection/ViewTwist/CenterPoint`。试验将 WCS 窗口角点转到打印窗口所需坐标，再取二维范围。通过旋转视图和角点标记验证裁切。调用 `SetPlotWindowArea(PlotSettings, DatabaseServices.Extents2d)` 和 `SetPlotType(PlotSettings, DatabaseServices.PlotType.Window)`。注意 `PlottingServices.PlotType` 是另一个枚举。预览可测试居中、`StdScaleType.ScaleToFit`，不能推断实际出图比例。
3. 配置 `PlotInfo.Layout` 和 `OverrideSettings`，执行 `PlotInfoValidator.Validate(PlotInfo)`。用 `PlotFactory.CreatePublishEngine()`，依次 `BeginPlot`、`BeginDocument(PlotInfo, string, object, int, bool plotToFile, string fileName)`、`BeginPage`、`BeginGenerateGraphics`。只允许文件输出和未占用的新目标路径。对成功进入的阶段逆序结束，异常路径也须释放引擎。
4. 核对原生任务完成、文件新鲜度、格式、内容范围、中文字体、标注及线宽。记录 `BACKGROUNDPLOT`，不得只凭发起成功认定已导出。比较前后布局、视图、UCS、图层、选择集和修改状态。默认不更改持久配置。设备或范围不可靠时返回能力缺口，不截图替代。

## 7. 一次撤销与事件

`Database.StartUndoRecord`、`Undo`、`Redo`、`HasUndo` 和 `HasRedo` 的方法或取值器访问级别为 **Assembly**。公开的 `Database.UndoRecording` 只给出状态。禁止依赖反射调用非公开成员或 `Internal.Utils`。事务提交与用户一次撤销的边界应分别验证。

帮助中 `UNDOCTL` 位值 1 表示启用，2 表示只能撤销一条，4 表示自动编组，8 表示已有活动编组。关闭、存在外部活动组或模式未经验证时暂停写入。先测一个固定普通命令内完成一个批次，再测管道经宿主调度的真实路径。若两者结果不同，不能外推。命令帮助提供 UNDO 开始和结束编组，但不证明可在回调内安全嵌套。禁止关闭用户编组或以 UNDO 代替事务失败回滚。

| 事件源 | 可见事件与可用字段 |
|---|---|
| `DocumentCollection` | `DocumentCreated/DocumentActivated/DocumentBecameCurrent/DocumentToBeDeactivated/DocumentToBeDestroyed` 可取事件参数中的文档。`DocumentDestroyed` 参数提供 `FileName`，销毁前须完成身份映射失效和解绑 |
| `Document` | `CommandWillStart/CommandEnded/CommandCancelled/CommandFailed`，事件参数有 `GlobalCommandName` |
| `Database` | `ObjectAppended/ObjectModified/ObjectErased/ObjectUnappended/ObjectReappended`。事件参数提供 `DBObject`，删除事件另有 `Erased`。保存相关事件有 `BeginSave/SaveComplete/AbortSave` |

事件处理只缓存稳定标识和待核对线索，禁止持有回调对象跨线程。自有事务在提交后比对实际状态，回滚丢弃临时记录。手工操作、撤销和重做须在宿主稳定后与已知状态核对再发布变化序号。命令结束事件不能单独证明提交。若对象标识无法取得、未建立基线、事件缺失或回调顺序无法确认，要求全量重读并使旧预检失效。

## 8. 另行授权后的实测条件

| 次序 | 最小判据 |
|---|---|
| 只读启动 | 用户手动 NETLOAD 后可握手，宿主仍响应。空闲、忙碌、对话框、切图和关闭均可区分。记录线程、上下文、锁、命令和事件时序，验证后台队列不接触宿主对象 |
| 输入 | 验证非零 UCS、米与毫米、大坐标、中文、第二点 Esc 和超时。确认交互退出前后零残留，忙碌时拒写 |
| 支架 | 校验零新增，执行新增 3 条线和 1 个原生标注。柱距 5000 mm，修改柱高后核对斜梁端点及样式。中途故障零部分写入，独立回读可复现 |
| 撤销与监听 | 在批次前放置独立基准操作，执行一次撤销只恢复该批并保留基准，重做后再核。对照事件与实际几何，验证回滚无虚假通知 |
| 导出与恢复 | 区域原生文件范围和标注正确，故意选择无效设备验证恢复。退出测试进程后旧连接、文档及请求不能复用 |

以上是接口相关的实测条件。M1 的运行结果、M2 全部 P0 以及 M3 迁移清单验收须另行记录。
