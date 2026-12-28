# M2.4 受限共享定义编辑后端

> **2026-12-28 更新**　本页保留早期限定试验设计。M2.6.0 已在含未指定原生标注的二级嵌套定义上完成共享写入、独立回读及一次撤销。 [专项操作](../deployment/approved-operations.md) · [首版报告](../../reports/09-first-release.md)

**写入默认关闭。** [SharedBlockBatch.cs](../../src/GcadAI.Operations/SharedBlockBatch.cs) 已接入主插件的受限路由。普通包只提供影响范围的读取。共享编辑会使直接和间接参照一起变化，只改选中实例时使用单独授权的 `isolate_block`。

## 入口与授权边界

调用方使用 GcadAI.Operations 命名空间的下列方法，所有访问均在宿主主线程、指定文档和指定事务中完成。

| 方法 | 用途 |
|---|---|
| SharedBlockBatch.Inspect(Document doc, Transaction tx, JsonElement args) | 输入 document_id、space、path。读取所有相关成员和参照，返回完整 JSON 清单 scope |
| SharedBlockBatch.Prepare(Document doc, Transaction tx, JsonElement args) | 重新解析和比对冻结的完整清单、定义句柄和名称、路径、单位与目标成员，返回 IPreparedWrite 兼容对象 |

协议使用 `inspect_shared_block` 与 `update_shared_definition`。共享修改仅在获准的 E 试验图内开放。主宿主集成时须独立控制可见性、测试路径、明确授权范围、计划单次使用和撤销资格。不得沿用普通实体、块插入或实例隔离权限。confirm_name 和 mode 只表达修改意图，不能据此判定用户已授权。外层必须冻结进程、会话、文档、完整路径、激活及变化序号、单位、空间、整个 scope、原始 updates、预演摘要与允许变更的成员和参照。内层只校验 document_id 及 if_revision 的格式，真实绑定由外层负责。

### 读取和预演参数

- Inspect 的 path 是从当前模型顶层参照到目标叶定义的参照句柄数组，1～8 级。普通块为一个参照句柄，嵌套块按实际父属关系逐层填写。输入 space 仅允许 Model。
- 返回 scope 含 graph、members、wcs。graph 包括文档标识、空间、图纸单位、路径、叶定义句柄 definition、名称 name、相关定义 definitions、图层摘要 layers、直接参照 direct、间接参照 indirect、顶层参照 roots 和各显示路径的 to_wcs 矩阵。成员、参照均按十六进制句柄索引。to_wcs 与 wcs 的键由从外到内的参照句柄用斜线连接。矩阵保持原生 Matrix3d.ToArray 顺序。文字方向和角度使用度。members 提供叶定义局部坐标与 etag。wcs 提供各实例实际线端点、文字位置、内容、方向和高度。
- direct_count 和 indirect_count 按驻留参照对象计数，root_count 是受影响的顶层参照数，instance_count 是叶定义在模型中的完整实例路径数。一个驻留子参照可能在多个顶层实例中出现。member_count 汇总所有相关定义的直接成员，包含嵌套参照。
- Prepare 必须携带 document_id、space、expected_insunits、if_revision、path、mode、definition、confirm_name、scope、updates。mode 固定为 shared_definition。definition 与 confirm_name 分别取自刚读取的 scope.graph.definition、scope.graph.name。scope 原样传回，包括静态实例、完整矩阵、成员和局部与世界坐标，不能只提供摘要或数量。普通 read_block 的 impact 不可替代该清单。
- 每个更新项仅含 handle、etag 和 set，handle 必须是 scope.members 中直属叶定义的唯一句柄。Line 的 set 只允许 start、end 中的一项或两项，值是定义内三维点；Text 的 set 只允许 text。禁止按 WCS 直接写入定义、隐式单位换算、移动子参照、改样式、改图层、改定义名称、增删成员或分解块。每个目标均须有实际变化。

以下为内部参数拼装示意。外层只有在获得上述具体范围的授权后才可使用这类参数。

```python
args = {
    "document_id": doc_id, "space": "Model", "expected_insunits": 4, "if_revision": revision,
    "path": scope["graph"]["path"], "mode": "shared_definition",
    "definition": scope["graph"]["definition"], "confirm_name": scope["graph"]["name"],
    "scope": scope,
    "updates": [
        {"handle": line, "etag": scope["members"][line]["etag"], "set": {"end": new_local_end}},
        {"handle": label, "etag": scope["members"][label]["etag"], "set": {"text": new_text}},
    ],
}
```

## 检查与恢复

1. 只读预检调用 Prepare 和 Preview()。预演列出变更前完整清单、scope_etag、changed_members、expected_members、expected_wcs、count 和 affected_count。count 是拟改成员数，affected_count 是顶层参照数。宿主须把所有直接和间接用户列入影响范围。不要缓存绑定原生对象的批次。
2. 正式执行在同一受控写事务内重新 Prepare，比较冻结计划和权限，Apply() 会在改动前再次重建清单。仅将批准的叶定义成员打开为写。既有祖先定义、其他成员、参照记录、符号表均不写。没有删除、分解、重绑、保存或备用通道。
3. 调用 Check(doc, tx) 逐项核对目标原生字段、未改成员指纹、所有参照的路径、变换、定义和实例几何，再由宿主核对外围身份及未选对象并决定是否提交。中止后在新事务调用 Restored(doc, tx2)，要求完整清单摘要恢复。
4. 提交后新只读事务调用 Check(doc, tx2)，再次从真实数据库重建清单并比较提交前后证据。只有独立回读通过才可调用 Receipt(planId)。回执包含前后摘要、顶层 handles、changed_members、直接与间接计数、实例数。提交后异常须按已提交待复查停写。
5. DetachProof() 返回只含值数据的 IChangeProof。宿主复核文档身份、路径、变化序号和撤销候选后，U 前在独立事务调用 Unchanged。仅在获准且检查通过后由宿主执行一次原生 U，再以新事务 Restored 核验原完整清单。内层不发起撤销。

## 限制和验证证据

- 限毫米或米、当前模型空间、静态本地定义、正向均匀比例、法向 WCS +Z 的普通参照。拒绝跨空间、属性、裁剪、动态、匿名、外参、未加载、代理和带复杂元数据的相关对象。数据库出现依赖定义、外参、未加载定义或代理时整个批次拒绝。按现有几何字段和图层摘要比较，不代替全图无关对象及全部样式库的监测。
- 全库扫描驻留对象，并逐个定义比对原生 GetBlockReferenceIds 的直接集合。每条上行路径必须可追溯到当前模型。遇到错误、孤立定义、循环、无关子定义、影响清单漂移或超限即拒绝。支持普通直线和默认对齐、无倾斜镜像的单行文字。数值校验容差 1e-7 图纸单位，完整指纹另作严格比对。
- 上限为扫描 50000 个驻留对象、512 个相关参照、512 个定义内成员、512 条实例路径、4096 个实例成员、64 个改动成员、512 KiB 清单。宿主需按整帧上限另行限制。不得拆小批绕过完整范围校验。
- [SharedBlockChecks.cs](../../tests/GcadAI.Operations.Offline/SharedBlockChecks.cs) 供独立回执核对。已有普通图块与嵌套标注实测，另用 `inspect_shared_block` 在 E 普通夹具核对一个直接参照、两个间接参照和两条路径。在未授权会话，预检返回 `SCOPE_DENIED`。未执行共享写入。
- M24 合成图的 M24_INNER 预期有一个直接子参照、两个间接顶层参照、两条可见路径。按夹具中两级实际旋转、比例和基点独立推导，定义点 (x,y,z) 在第一处为 (485−3x,1030−3y,3z)，在第二处为 (990+y,995−x,z)。这些是预期值，未在 CAD 内验证。
- 未来须验证原生反查在嵌套、复制和切图时的完整性，文字及各实例的图面刷新、一次 U、独立事务和失败回滚。当前世界坐标来自实际定义和变换链，不代表图形缓存已经刷新，须另用原生预览核对。若需要改写参照才能强制刷新，仍应保持关闭，先另行评估权限与范围。
