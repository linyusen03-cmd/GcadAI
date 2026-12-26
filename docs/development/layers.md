# E02 图层更新

2026-12-26，内部方法 `update_layers_batch`。本模块只更改目标图层记录，使用主工程的文档绑定、预检、单次计划、写事务、独立回读和撤销保护。不设第二个命令或通信入口。协议开放状态以实际宿主 capabilities 和现场验收为准。

## 请求

通过 Operations 读取 get_layers，原样保留目标行。每个 layer_updates 项都包含 handle、name、before、set。handle 必须是查询返回的规范大写十六进制句柄。名称须保持原大小写。before 为完整原始行，包含 current、locked、hidden、off、frozen、dependent、plottable、color_index、color_method、lineweight、description、linetype 和原有 rgb 等。get_layers 对空说明统一返回空字符串。禁止从缓存拼接不同时间的原值。

```python
rows = ops.read("get_layers", {"names": ["M2_E02"]})["result"]["layers"]
if len(rows) != 1:
    raise ValueError("目标图层不唯一")
layer = rows[0]
args = {"layer_updates": [{
    "name": layer["name"], "handle": layer["handle"], "before": layer,
    "set": {"color_index": 3, "linetype": "Continuous", "lineweight": 25, "plottable": False},
}]}
plan = ops.validate("update_layers_batch", args)
```

样例止于预演。再次修改、开关图层或恢复临时状态时，先核对同一文档并新建 Operations，重新读取图层和变化序号。应把刚才的实测结果与已批准的目标值比较，不能用新的读取结果无条件覆盖其他操作造成的变化。

| set 字段 | 约束 |
|---|---|
| color_index | ACI 1～255。原为真彩色时显式指定 ACI 会替换 RGB；预演可见完整前后差异 |
| linetype | 已加载的本地图纸线型，禁止 ByLayer、ByBlock 和外参依赖项 |
| lineweight | CAD 标准枚举，单位 0.01 mm，可用默认值 −3，禁止 −1 和 −2 |
| plottable | 布尔值，控制是否打印 |
| off | 单独提交该层的开关状态。true 关层，false 开层，不与其他字段在同一 set 混用 |

每批 1～64 层，不允许重复名称、重复句柄、空修改或最终值完全相同。禁止修改当前层、0、Defpoints、保留名称、隐藏层、锁定层、冻结层、外参依赖层。禁止重命名、删除、切换当前层、解锁或解冻。已关闭而其他状态安全的非当前普通层只允许单项 `{"off":false}`，其余任何样式修改均拒绝。关层不等同于隐藏层，IsHidden 为真时仍然拒绝。

## 影响清单和恢复判据

- [WriteArguments](../../src/GcadAI.Operations/WriteArguments.cs) 检查入参结构、身份和显式前置值。[LayerUpdateBatch](../../src/GcadAI.Operations/LayerUpdateBatch.cs) 从真实图层表重新读取完整行并比较摘要，不信任调用端传入的保护标志。当前层、未选层和所有受影响对象的摘要随计划冻结。
- 预演和回执中的 affected_count、count 是图层数，layer_handles 是图层句柄，handles 为空。layers 中每项给出 name、handle、before 和 after。impact_count 为去重后的驻留对象数。预演的 impact.by_layer 按层列出 direct、affected 句柄和数量；impact.objects 按句柄列出类型、所属记录、空间或定义、所在图层、对象自身 visible 和原始 etag。impact.visibility 另列相应图层的 off、hidden、frozen 与 off_after。图元自身可见不代表所在图层已打开。
- 影响扫描遍历本地模型、各布局、块定义及属性，不通过当前视图或图形框选过滤。目标层上的块参照向下列出整个子树，目标层上的块成员向上追溯直接和间接参照，并与原生引用列表比对。结果是保守影响范围，同一个定义成员被多个实例引用只计一个驻留对象，不是屏幕可见数量或每个视口的实际打印效果。未计算独立视口替代属性。
- 遇外参、未加载定义、代理、不能核实的动态块或引用关系会拒绝。上限为扫描 100000 个对象和累计 4096 个图层与对象关联；主通道另有响应大小限制，禁止截断后放行。
- 正式提交前在原事务重算全层表及影响摘要，逐层写入显式字段，只打开目标图层为写。提交前和新事务中分别检查全部图层与影响对象，确认没有漏改或顺带改动。若中止则用新事务重查原摘要。分离的撤销证明在 U 前比较新状态，在 U 后比较原状态，包括刚关闭后再开启的层、其他层和影响清单。文档实例、激活序号、命令及未选对象外围保护由宿主负责。

## 验证记录

```powershell
. .\scripts\Environment.ps1
& $Dotnet build .\src\GcadAI.Operations -c Release
& $Dotnet run --project .\tests\GcadAI.Operations.Offline -c Release
```

Release 编译通过。Operations 中的图层用例覆盖原值漂移、重复项、锁定、冻结、隐藏、外参、当前层和可见性。实测 [ext05 更新](../../reports/runs/guards-ext05-layer_updates-1933a2b7bafa4548aa5c00cb7fa54882.jsonl)及 [ext11 保护层与同前缀样式](../../reports/runs/styles-ext11-standards-c9a1e16ccdb94fafae4d05c1f4fa9c1e.jsonl)均通过。未对所有打印机与外参组合做验证。
