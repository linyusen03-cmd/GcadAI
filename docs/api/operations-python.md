# Python 批量查询与预检计划

**M3.6 RC1**　普通方法与专项方法分列。调用 `capabilities.approvalMethods` 中任一方法时，先核对预检，再根据用户明确同意传入 `op.apply(validation_id, approval=consent, request_id=ref, verify=verify)`。详见[作用范围与回执](../deployment/approved-operations.md)。

本页说明协议 v2 的 Python 方法适配。基础连接见[客户端说明](python-sdk.md)。**宿主是否开放某个方法，须同时核对当前会话的 `capabilities.actions`、`capabilities.methods` 或 `capabilities.approvalMethods`，以及当前图权限。** 未声明方法的 M2.1 包只支持原有接口。下列示例展示调用方式，不能作为 2026 宿主验收记录。

## 以同一变化序号读取

在项目根目录运行，已加载的插件须支持 `read` 和对应方法。

```python
import sys
from pathlib import Path

sys.path.insert(0, str(Path("src/gcadai-python").resolve()))
from gcadai import Client
from gcadai.operations import Operations
from gcadai.presentation import unpack

with Client.connect() as client:
    ops = Operations(client)
    page = ops.read("query_entities", {"fields": ["handle", "layer"], "limit": 40},
                    output="compact")
    rows = unpack(page["result"]["entities"])
    print(page["revision"], len(rows))
```

`Operations(client, expected_path=None)` 调用 `client.current()` 绑定活动图，可显式传入预期完整路径。按当前模型或纸空间绑定。读取方法包括 `get_layers`、`get_selection`、`query_entities`、`verify_entities`、`catalog`、`read_block`、`read_group`、`inspect_shared_block`、`read_table`、`read_viewports` 和 `plot_catalog`。传入当前宿主支持的 Bridge 格式业务参数，所有角度用度。旧版以弧度表示的输入需要先显式转换。

`ops.read(method, args=None, *, output="full")` 返回协议的 `data`，含 `revision` 和 `result`。每次在请求顶层传递原始 `target`，在 `args` 注入 `document_id`、`space="Model"`、`if_revision`。同一实例的每一页沿用首次读取的版本。翻页时保留相同过滤条件，使用服务端返回的下一页偏移量。版本变化时放弃本轮结果，重新获取状态后新建 `Operations`，从第一页开始。切图后须明确开始新任务，旧实例不会跟随新图。

## 列式数据与摘要

| 输出模式 | 行为 |
|---|---|
| `full` | 完整保留当前页 |
| `compact` | 仅在字段集合一致且 UTF-8 编码更短时转为列式。用 `unpack` 同时兼容普通数组和列式对象 |
| `summary` | 保留宿主的统计、异常数、缺测、分页和状态字段。`result.clientSummary.tables` 按表给出本页返回数、最多 8 条样本和未展示数。带 `ok` 的核对结果仅抽取失败行 |

`ops.last_read["result"]` 在内存中保留最近一次成功读取的完整明细。下一次读取成功后替换。如需留存多页，请在翻页前取出本页。摘要的 `returned` 只代表当前返回行数，完整匹配数量以宿主的 `count` 等统计为准。宿主未提供的数量不能按零处理。汇总整组时可按宿主能力显式传 `count_only=True` 或统计参数。三种模式均不自动改变过滤条件或分页范围。

`entities`、`updates` 和 `checks` 支持普通数组与等宽列式输入。例如独立核对同一图层中的两个对象时，可将 `verify_entities` 的 `args` 写成以下格式。实际使用时应替换为当前图的句柄和预期值。

```json
{
  "checks": {
    "columns": ["handle"],
    "common": {"expect": {"layer": "支架"}},
    "rows": [["1A"], ["2B"]]
  }
}
```

列名不能重复，公共字段和列名不得重叠。客户端展开后按普通对象数组传输，精简输出也只在收到完整响应后处理。管道单帧上限仍适用，过大批次会停止，不能自动拆分原子操作。

## 冻结并提交单次计划

仅在明确授权的测试副本中使用。调用顺序如下。

1. 调用 `plan = ops.validate(method, args)`，按会话能力选择 `create_entities_batch`、`update_entities_batch`、`create_layers_batch`、`update_layers_batch`、`create_group` 或 `update_group`。隔离块参照的 `isolate_block` 还需具备单独授权，目标与 `capabilities.isolationPath` 一致。核对 `plan["preview"]` 中的对象、原值及影响范围。预检不提交图元。SDK 对写入另行注入 `expected_insunits` 和顶层 WCS 坐标约定，只接受已核对的毫米制或米制图纸。 单批最多涉及 1000 个块参照、2000 个属性。检查宿主公布的限额，计入自动创建的默认属性。详见[图层实例](../development/layers.md)和[块上限说明](../../reports/06-block-undo.md)。
2. 确认本批次授权后，通过 `ops.apply(plan["validationId"], request_id=original_id, verify=check)` 提交。提前记录本次提交专用的新编号 `original_id`。提交时只能引用原计划，不接收新参数或新选集。SDK 用内存中冻结的原始参数展开请求。新预检取代旧计划，最长有效期为 120 秒。切图、内容或单位变化、权限收回均会阻止提交。
3. `apply` 返回完整协议响应，须检查 `ok`、`committed`、`saved` 和 `data.receipt`。业务回执与协议顶层的接收凭据分开。`check(reply)` 在确认接收前执行，回读时按提交后的版本新建 `Operations`，对照事先保留的预期值。若不一致应抛出异常，客户端停写并尝试报告宿主停写。省略回调不提供调用端独立回读证据。
4. 无论成功、失败或超时，同一票据最多提交一次。结果不明时，用原会话和原提交编号查询 `client.request_status(original_id)`，保留现场，不重放写入。

业务参数禁止自行传入进程、图纸、版本、单位、计划编号和旧版 `dry_run`、`reuse_plan` 等控制字段。不要直接转发旧版请求。

## 命令行示例

在项目根目录执行，以下示例使用 PowerShell 7。将 `$dwg` 设为已核实的活动图完整路径。多进程时在子命令前指定 `--pid` 和 `--session`。需要留存的响应使用本项目内未使用的文件名，文件应为完整 UTF-8 JSON。

```powershell
python -I -S -B -X utf8 scripts/gcad.py read get_layers --path $dwg --output compact
python -I -S -B -X utf8 scripts/gcad.py read query_entities --path $dwg --args '{"types":["Circle"],"fields":["handle","center","radius"],"limit":20}' | Out-File -Encoding utf8 -NoClobber page1.json
python -I -S -B -X utf8 scripts/gcad.py read query_entities --binding page1.json --args '{"types":["Circle"],"fields":["handle","center","radius"],"offset":20,"limit":20}' --output summary
```

只在上一页 `data.result.next_offset` 确实为 20 时使用示例中的偏移量。其余筛选条件由调用方保持一致，预选集还须带原 `selection_id`。非零偏移量需提供 `--binding`。工具按原进程、会话、文档、激活序号、空间及版本校验。布局读取还核对布局名称。命令行可读取宿主支持的当前布局，Python `Operations` 可在 `CVPORT=1` 时绑定当前布局，页间切换后须重新建立实例。

`--args-file` 可替换 `--args`，文件内只写业务参数对象，不含目标或绑定字段。完整协议请求另用 `send 文件名.json`，包括预检和提交。它不自动重绑，不为旧请求补写身份或票据。原测试图 `query` 和 `verify` 也支持 `--output full|compact|summary`。

### 订阅与增量

```powershell
python -I -S -B -X utf8 scripts/gcad.py subscribe --path $dwg | Out-File -Encoding utf8 -NoClobber subscription.json
python -I -S -B -X utf8 scripts/gcad.py changes --binding subscription.json | Out-File -Encoding utf8 -NoClobber delta1.json
python -I -S -B -X utf8 scripts/gcad.py changes --binding delta1.json
```

先订阅、再建立完整基线，后续按原目标拉取增量。默认使用上次 `data.sequence`，也可通过 `--since N` 明确指定原订阅游标。不要把 `revision` 当作 `sequence`。若 `requiresReread=true`，先检查 `reason`，重新核实当前图，订阅并重建完整基线。不能把缺口当成零变化。

### 原生输入

仅在已明确获准交互的专用测试会话执行。以下命令等待用户在 CAD 内选择关键字。

```powershell
python -I -S -B -X utf8 scripts/gcad.py --pid $cadPid --session $session --timeout 120 prompt --path $dwg --kind keyword --options '{"message":"选择方向","keywords":["东","西"],"default":"东","timeout_ms":90000}'
```

可改用 `--options-file`。原有 `point` 和 `twoPoints` 不带选项时保留 `points` 数组。扩展种类和返回值见[协议说明](protocol-v2.md)。管道时限用秒，交互选项时限用毫秒。超时不会强制打断 CAD 命令。

## 查询与显式恢复

`client.request_status(original_id)` 或 `scripts/gcad.py --session $session request_status $originalId` 仅读取历史，不自动确认回执。只有 `phase="done"` 且 `historical=true` 时才有历史结果。检查 `result.committed`、原文档、原激活和业务回执，不能据此认定当前图仍与当时相同。旧请求的缓存响应也不会确认回执。

确认原提交已成功、尚待回执且宿主未停写后，手动回到原会话的原文档，再通过 `client.reconcile(original_id, verify=check)` 显式复核。该方法允许切回后的新激活序号，拒绝已关闭重开的文档、路径变化及错误空间。回调必须独立读取当前图并对照事先保存的预期值。以下片段仅展示单个新建圆的恢复，`expected_circle` 为提交前冻结的圆类型、圆心、半径和图层，`client` 为原插件会话的 SDK 客户端。

```python
def check(reply):
    handles = reply["data"]["receipt"]["handles"]
    if len(handles) != 1:
        raise ValueError("提交对象数量异常")
    ops = Operations(client, expected_path=reply["expectedPath"])
    data = ops.read("verify_entities", {
        "checks": [{"handle": handles[0], "expect": expected_circle}],
        "tolerance": 1e-8,
    })
    result = data["result"]
    if result["ok"] is not True or result["checked"] != 1 or result["failed"] != 0:
        raise ValueError("原提交的圆与预期不一致")

confirmed = client.reconcile(original_id, verify=check)
```

回调抛出异常或明确返回 `False` 将触发停写保护。结果未知、预期记录不全、原图无法核实或回读失败时保留现场，禁止换号重发。CLI 不提供无回读的恢复命令。
