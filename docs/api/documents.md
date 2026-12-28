# S09　显式跨图选择与只读比对

适用于受控版 v2。先检查 `capabilities.actions` 包含 `document`，并核对 `documentMethods`。普通只读版和试验版不开放这组操作。常规绑定、查询和预检不会自动切图。

## Python

下面的 `cad` 是已按 PID 和会话编号选定的 `Client`。两张图都要给出 Windows 完整路径。示例路径须替换为获准的图纸。

```python
from gcadai.documents import comparing_document, select_document

current = r"D:\项目\新版\支架.dwg"
previous = r"D:\项目\旧版\支架.dwg"
source = cad.current(current)["active"]

# 旧图未打开，且本次明确允许退出比对时关闭新开的只读图。
with comparing_document(cad, current, previous,
                        open_read_only=True, close_temporary=True) as old:
    old_rows = old.read("query_entities")

restored = cad.current(current)["active"]
assert restored["target"]["documentId"] == source["target"]["documentId"]
assert restored["target"]["activationId"] > source["target"]["activationId"]
assert restored["dbmod"] == source["dbmod"]
```

如果旧图已打开，使用 `with comparing_document(cad, current, previous) as old`。该模式保留旧图本来的打开方式，提供 `old.read(method, args=None)`、模型空间的 `old.query(handles=None)` 和 `old.target`。两种查询返回值都带本次目标 `target`。记录对象时至少保留会话、文档编号、完整路径和句柄。同名图中即便句柄相同也可能是不同图元。

| 操作 | 行为 |
|---|---|
| `select_document(cad, current, previous)` | 仅选择清单中已打开的唯一目标，返回重新读取的 `active`。停留在目标图。 |
| `comparing_document(cad, current, previous)` | 默认只在已打开图中比对。退出时恢复原图，保留全部已打开图。 |
| `open_read_only=True` | 仅在目标未打开时调用浩辰原生只读打开。限本地固定磁盘上已存在、无路径重定向的 DWG。默认保留新图。 |
| 同时指定 `close_temporary=True` | 仅允许关闭此次新开的只读图。要求文档、激活序号和版本一致，DBMOD 全值为零。 |

比对期间请使用返回的只读接口，不要并发使用同一客户端切图或写入。每个会话只记录最近一次切图的返回信息，不支持嵌套比对。切图使原来的预检、撤销凭据和已冻结的请求失效。返回后须基于新激活序号创建新的操作对象。

## v2 请求与回执

`action=document`。外层 `target` 始终指向操作前已核实的活动图。公共 `args` 中，`document_id`、`if_revision`、`if_dbmod` 分别取自当前图的文档编号、内容版本和 DBMOD 全值。模型空间的 `space` 为 `Model`，图纸空间使用当前布局原名。布局视口内不切图。`path` 是即将前往的 DWG 完整路径。

| method | 公共参数外的必填项 | 核对规则 |
|---|---|---|
| `activate_document` | `target_document_id` | 当前文档清单中唯一匹配路径的编号。 |
| `open_read_only` | 无 | 目标不在清单中。原生打开后核对新对象、文档路径、数据库路径和只读状态。 |
| `restore_document` | `target_document_id`、`switch_id`、`close_temporary` | 指定原图编号、刚才切出的请求编号和明确的布尔关闭选择。外层目标是比对图，`path` 指回原图。 |

成功回执的外层身份仍对应请求。核对 `data.origin`、`data.method`、`data.switchId`、`data.openedReadOnly`、`data.closedTemporary`、`data.target` 和 `data.dbmod`。随后用 `status` 独立复核新活动图、数据库路径、图层摘要和新激活序号。切图不保存图纸，不产生绘图提交回执。重复请求的历史回执不能证明当前活动图。

## 失败时的处理

宿主在切出时可能写入视口表记录。切出过程临时跟踪原图对象事件，回执用 `departureEvents` 列出类型，用 `originRevision` 固定切出后的原图版本，用 `revision` 返回新活动图版本。返回原图时严格核对该基准和 DBMOD。保留真实版本增量，不重置原有计数。切出过程中出现图元增删改、未确认事件或无事件可解释的版本变化时，返回 `DEPARTURE_CHANGED` 并保留现场。

- 进入比对后即使读取报错，也会尝试恢复。核对通过后原异常继续向调用方传播。
- 用户另行切图、切走又切回、重开同一路径、改变内容或启动命令时，身份或状态检查失败并保留现场。不会按文件名寻找替代图，也不会强制切回。
- 跨图动作开始后不再接受取消。连接中断时按原 `requestId` 查询 `request_status`，再核对文档清单和活动图。遇到 `OPEN_UNVERIFIED`、`SWITCH_UNVERIFIED`、`RESTORE_UNVERIFIED` 或未收到完整回执时，原生动作可能已经发生。停止后续动作，禁止重放。
- `CLOSE_DENIED` 表示关闭条件不满足。已打开的用户图、身份不明或带有修改标记的图均不会被自动丢弃。

隔离验收入口为 [mdi3.py](../../tests/host/mdi3.py)。它要求已登记的独立试验进程、唯一活动的空图 A、已由 Lab 生成且尚未打开的 B 和 C。以 `reports/runs/mdi3-*.jsonl` 中逐次回执、独立读回和末行 `stage=pass` 判断结果。
