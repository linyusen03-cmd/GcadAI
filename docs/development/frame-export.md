# 参数支架专用 DWG 副本导出（仅 Lab 编译）

> **2026-12-28 更新**　本页记录原方案。现场发现 `Wblock` 不保留组字典，已改用整库非改名保存并独立重读。新方案已完成 G 重开与持久标识联动。下文的 Wblock 流程不能用于当前交付。 [专项操作](../deployment/approved-operations.md) · [首版报告](../../reports/09-first-release.md)

[FrameExport.cs](../../src/GcadAI.Parameters/FrameExport.cs) 和 [DrawingContext 的独立数据库构造](../../src/GcadAI.Operations/DrawingContext.cs) 仅在定义 `GCADAI_LAB_IO` 时编译。未在本模块注册插件、命令、协议端点或权限。普通编译不包含这条导出路径。

**验证状态**　2026-12-26 使用项目 SDK 8.0.424、浩辰 CAD 2026 26.2.0.1226 的 GcCoreMgd、GcDbMgd，net8.0-windows x64 Release 离线编译通过，0 警告、0 错误。未运行 CAD、未执行 Wblock、未保存或读取任何 DWG、未生成 G 图或摘要。编译只能确认公开接口及签名可用。

```powershell
. .\scripts\Environment.ps1
& $Dotnet build .\src\GcadAI.Parameters -c Release -p:DefineConstants=GCADAI_LAB_IO
```

## 接口与授权

```csharp
internal static object FrameExport.NewCopy(
    Document doc, string source, string destination, string groupId,
    string groupEtag, Action confirmBeforeExport, Action beginExport)
```

- 由宿主在主线程、没有悬挂事务时调用。外层负责专用 Lab 授权、白名单、进程、会话、实例、激活与变化序号、当前任务状态和调度。仅定义编译符号或传入路径不代表取得导出许可。
- source 和 destination 必须为同一 `sandbox/m2/<run>` 目录内的绝对规范路径，分别指向 `D/同名测试.dwg` 和 `G/同名测试.dwg`。G 目录须已由本轮授权流程创建。拒绝重解析路径、目标文件已存在或同名 .sha256 已存在。当前活动文档名和数据库文件名必须同时匹配 D。
- 仅接受 `groupId = "rack-01"`。groupEtag 取自当前源文档重新执行 read_group 得到的 group_etag，不能用文件摘要或旧请求代替。
- confirmBeforeExport 为可重复调用的外层检查。初始、整库复制前、进入文件导出前、独立回读后正式发布前各调用一次。最后一次检查允许 G 下存在暂存子目录，但目标 DWG 和摘要文件此时仍须不存在。beginExport 只调用一次，在进入暂存目录创建和文件输出前设置外层任务阶段。任一检查失败均停止流程。

## 三次独立数据来源

1. **已打开的 D**　核对活动文档、完整路径、DBMOD、原生块表与图层表身份、无活动事务。独立只读事务按原组摘要校验真实对象。后续复制后、暂存文件保存后、发布前及发布后均再检查源对象、路径、DBMOD 与句柄。没有向 D 调用 SaveAs。
2. **整图旁库**　调用 D 的 Database.Wblock()。要求托管对象及原生块表、图层表、命名对象字典与源库不同。只读事务在旁库自身取得模型空间、图层、命名对象字典和构件扩展字典。通过严格核对后才会对旁库调用 SaveAs，格式为 AC1032，暂存文件为 `G/<随机GUID>/frame.dwg`。不切换全局工作数据库。
3. **实际暂存文件**　释放复制库后，新建无默认图形的独立数据库，以 ReadDwgFile 只读载入暂存文件并 CloseInput。校验库身份、真实文件名、元数据和句柄。再次确认源图和暂存文件摘要未变化，才允许正式发布。

三处均使用 [GroupStore](../../src/GcadAI.Parameters/GroupStore.cs) 校验组记录、逐构件标识、数据版本、单位、原始几何快照、对象 etag 和完整组摘要。模型空间须恰有四个可见的 0 层图元。p1、p2 两柱从 (0,0,0)、(5000,0,0) 起，高度为 2000 和 3000 mm。b1 的端点须为两柱顶。d1 须为 ISO-25 自动尺寸的对齐标注，实际柱距为 5000 mm，尺寸线偏距为 −500 mm。参数中的七个长度值、四条 supports / dimensioned_by 关系、成员角色和句柄均须匹配。若 Wblock 重新编号、漏掉 NOD 或成员 Xrecord，或保存后重新计算导致组摘要不同，导出失败，不补写或重建元数据。

## 文件发布与异常

- 暂存文件大小须大于 6 字节且小于 4 MiB，与 Lab 重新登记的检查一致。通过 SHA-256 校验后，使用同卷 `File.Move(temp, destination, overwrite: false)`。正式图再核对摘要。摘要文件使用 FileMode.CreateNew，内容为 64 字节的大写 ASCII 十六进制字符串，无 BOM、无换行。
- 返回对象含 source、destination、path、sha256、groupId、groupEtag、count、handles、dbmodBefore、dbmodAfter、verified、exported 和 sourceSaved。成功表示已创建并核实副本，sourceSaved 为 false。此结果不证明宿主已经将 G 作为活动文档打开或取得其写权限。
- 发布 DWG 和创建摘要文件是两步，无法整体原子提交。发布后任何后续检查失败均抛出 EXPORT_INCOMPLETE，需保留现场并查清 G、摘要及源文档状态，禁止重试覆盖。失败前可能留下暂存文件，成功后可能保留空暂存目录。本模块没有删除、自动清理或回退覆盖路径。临时文件使用随机新目录并在 SaveAs 前检查不存在，原生 SaveAs 不提供 .NET FileMode.CreateNew 的排他语义，因此暂存区仍需由宿主控制，禁止并发外部写入。
- 仍待取得明确许可后在专用试验中验证 Wblock 的实际元数据保留、旁库标注读数、独立文件名、原文档状态和图内持久关系。完成后仍需单独进行 Lab 登记、打开 G、重新绑定、read_group 和获准范围内的联动与撤销验收。
