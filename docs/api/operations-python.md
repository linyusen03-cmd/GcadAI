# Python 批量查询与预检计划

本页说明协议 v2 的 Python 方法适配。基础连接见[客户端说明](python-sdk.md)。**宿主是否开放某个方法，须同时核对当前会话的 `capabilities.actions`、`capabilities.methods` 和当前图权限。** 未声明方法的 M2.1 包只支持原有接口。下列示例展示调用方式，不能作为 2026 宿主验收记录。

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

`Operations(client, expected_path=None)` 调用 `client.current()` 绑定活动图，可显式传入预期完整路径。只支持模型空间。读取方法包括 `get_layers`、`query_entities`、`verify_entities`、`catalog`、`read_block`。传入当前宿主支持的 Bridge 格式业务参数，所有角度用度。旧版以弧度表示的输入需要先显式转换。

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

1. 调用 `plan = ops.validate(method, args)`，方法为 `create_entities_batch` 或 `update_entities_batch`。核对 `plan["preview"]` 中的对象、原值及影响范围。预检不提交图元。SDK 对写入另行注入 `expected_insunits` 和顶层 WCS 坐标约定，只接受已核对的毫米制或米制图纸。
2. 确认本批次授权后，通过 `ops.apply(plan["validationId"], request_id=original_id, verify=check)` 提交。提前记录本次提交专用的新编号 `original_id`。提交时只能引用原计划，不接收新参数或新选集。SDK 用内存中冻结的原始参数展开请求。新预检取代旧计划，最长有效期为 120 秒。切图、内容或单位变化、权限收回均会阻止提交。
3. `apply` 返回完整协议响应，须检查 `ok`、`committed`、`saved` 和 `data.receipt`。业务回执与协议顶层的接收凭据分开。`check(reply)` 在确认接收前执行，回读时按提交后的版本新建 `Operations`，对照事先保留的预期值。若不一致应抛出异常，客户端保留待核清状态。省略回调不提供调用端独立回读证据。
4. 无论成功、失败或超时，同一票据最多提交一次。结果不明时，用原会话和原提交编号查询 `client.request_status(original_id)`，保留现场，不重放写入。

业务参数禁止自行传入进程、图纸、版本、单位、计划编号和旧版 `dry_run`、`reuse_plan` 等控制字段。不要直接转发旧版请求。
