# GcadAI Python SDK 与命令行

M3.6 RC1 · `gcadai 0.3.0a1` · 协议 v2 · Windows CPython 3.11 及以上。基础客户端仅使用标准库，连接同一 Windows 登录会话已加载的插件。不会启动 CAD 或调用 COM。手动切图后要重新绑定，显式跨图比对见[文档操作](documents.md)。

受控读写版请使用 `Operations(client, dwg)` 明确传入已核对的完整路径。`current` 可读取普通活动图的 `writeEnabled`，需要同时核对 `controlledWrite` 和实际读写状态。普通调用见[方法示例](operations-python.md)。M3.6 需要逐项授权的操作见[专项说明](../deployment/approved-operations.md)。

## 接入当前图

以下命令在项目根目录执行。用户须事先在获准的测试进程中手动加载对应版本的插件。进程内开图、切图和关图不需要重复加载。

```powershell
python -I -S -B -X utf8 scripts/gcad.py current
python -I -S -B -X utf8 scripts/probe.py
```

- `current` 先握手再读取状态。仅在 `ok=true` 且 `verified=true` 时认定已核实接入。返回进程、会话、`data.active.target`、文档清单、活动图状态和 `data.summary` 图层摘要。允许同时打开多份文档，也可核实只读图和布局空间。
- `probe.py` 连续核对两次活动图及图层，期间有变化即停止。只打印 JSON，不生成文件、不查询图元、不确认回执。支持 `--pid`、`--session`、`--path` 和 `--timeout`。
- 核对依据包括唯一活动项、已命名状态、文档标识、激活序号、完整路径、数据库文件名、只读状态、命令状态和图层样本。无图、未命名、路径不一致、命令忙或图层信息不足时保留可读取的状态和错误信息。请手动切换到指定图并等待空闲。
- 输出为 UTF-8 JSON。成功退出码为 0，失败为 2。`--timeout` 指单次通信时限，默认 12 秒。超时不会取消 CAD 用户命令。

### 指定进程和图纸

```powershell
python -I -S -B -X utf8 scripts/gcad.py discover
python -I -S -B -X utf8 scripts/gcad.py --pid $cadPid --session $session documents
python -I -S -B -X utf8 scripts/gcad.py --pid $cadPid --session $session status
python -I -S -B -X utf8 scripts/gcad.py --pid $cadPid --session $session current --path $dwg
```

将 `$cadPid` 和 `$session` 设为已确认候选的 `processId`、`sessionId`，`$dwg` 设为完整路径。全局参数放在子命令之前。`discover` 逐端点返回 `instances`，至少一个成功时 `ok=true`，另列失败数 `failed`。即使某个候选连接失败，存在多个匹配端点时也返回 `AMBIGUOUS_ENDPOINT`，不自动挑选。`--path` 仅核实活动图，不激活后台文档。无图时 `status` 可返回 `active=null`。

## Python 调用

从项目根目录运行下例，或将本项目的 `src/gcadai-python` 加入应用的模块搜索路径。

```python
from pathlib import Path
import sys

sys.path.insert(0, str(Path("src/gcadai-python").resolve()))
from gcadai import Client, GcadError, TransportError

try:
    with Client.connect() as client:
        data = client.current()
        print(data["active"]["target"])
        print(data["summary"])
except GcadError as exc:
    print(exc.response)
except TransportError as exc:
    print(exc.session_id, exc.request_id, str(exc))
```

| 方法 | 适用范围 |
|---|---|
| `discover(timeout=9, pid=None, session_id=None)` | 枚举并握手，逐项返回完整响应或连接错误 |
| `Client.connect(pid=None, session_id=None, timeout=12)` | 仅连接唯一匹配端点，核对进程、会话和协议 |
| `client.current(expected_path=None)` | 返回已核实的状态数据，固定本次任务目标 |
| `client.bind(expected_path)` | 核对指定完整路径，返回状态中的 `active` |
| `client.rebind_current(expected_path=None)` | 明确开始新任务，核实成功后替换绑定。未决写入须先核清 |
| `client.reconnect()` | 仅重新握手原端点，不清除任务绑定和未决编号 |
| `client.call(action, **fields)` | 返回响应的 `data`，业务失败抛出 `GcadError` |
| `client.send(request, verify=None)` | 返回完整响应。使用 `make_request` 构造 v2 请求，提交成功时可在确认回执前执行独立复核 |
| `client.request_status(reference_id)`、`client.cancel(reference_id)` | 仅限声明该能力的受控或隔离测试会话。查询和取消均不会确认回执。运行中查询或取消使用同一会话的另一条连接 |
| `client.reconcile(reference_id, *, verify)` | 在原会话、原文档的当前激活中独立复核，再确认待收回执。成功返回原提交响应，不包含回执凭据 |

原始 `status`、`documents` 和 `discover` 可观察当前状态，不改变任务绑定。文档标识在同一打开实例中保持不变。切出再切回将改变 `activationId`，关闭重开将改变 `documentId`。任务按会话、文档实例、激活序号、完整路径和空间固定目标。旧目标失效后，新任务需重新读取及预检。不得替换旧请求的目标继续提交。

## 权限、恢复与兼容

只读版 `inspectionOnly=true`，可使用 `capabilities`、`discover`、`documents` 和 `status`。如握手的 `actions` 另行列出 `read`、`changes` 或 `subscribe`，可对绑定目标使用相应只读操作。即使图纸本身可写，也不构成改图授权。专项测试构建要求完整路径在 `testPaths` 内。普通受控版须核对 `controlledWrite=true` 和活动图 `writeEnabled=true`，此条件适用于模型。纸空间表格和视口操作还要核实 `CVPORT=1` 和相应权限。按 `approvalMethods` 验证各专项操作的单次授权。宿主会再次校验权限、激活序号和操作条件。

- `send 文件名.json` 发送完整 v2 请求。所有图纸操作必须携带原始 `target`，包括正整数 `activationId`，范围为 1 至 9007199254740991。预检和提交必须保留相同目标。
- [支架样例](../../examples/python/rack.py)仅用于已获准的 `sandbox/rack-demo.dwg` 毫米制模型空间。默认只预检。后续修改、回读、预览及撤销后核对要求原记录的编号、目标和激活序号全部匹配。不得把旧记录转给重新打开的副本。
- 断线、超时或回执不符时停止新写入。用 `scripts/gcad.py --session $session request_status $requestId` 查询原编号。完成记录标有 `data.historical=true`，`data.result` 保留原文档、原激活序号和提交结论。查询和带有 `replayed=true` 的重复请求都不会解除待确认状态。未知时保留现场，禁止自动重发。宿主重启后旧会话无法继续查询。
- 只有首次成功响应可由 SDK 自动确认。恢复时切回原图，调用 `client.reconcile(request_id, verify=check)`。SDK 核实原会话、文档实例、完整路径和空间，允许切回后的新激活序号。关闭重开即使同路径也拒绝。同步回调 `check(original)` 应使用 `client.bind(original["expectedPath"])["target"]` 获取当前目标，按原句柄独立回读并与预期核对。核对失败须抛出异常或返回 `False`。SDK 再次核实当前绑定后才确认回执。不得用空回调、历史结果或旧目标代替回读。
- 首次提交和恢复时的独立复核失败均报告 `CLIENT_CHECK_FAILED`，已提交的操作仍为 `committed=true`。SDK 向主机发送 `verification_failed`，主机确认后整会话停写至重启。查询、重连和其他客户端均不能解除。若报告发送失败，当前客户端维持停写，宿主状态未知，须保留现场并人工复核。
- 客户端仅发现 `GcadAI.v2.`，离线回环仅使用 `GcadAITest.v2.`。不尝试旧管道，不替旧请求补目标。M1.5、M1.6 和 Bridge 的 v1 客户端使用各自原包与原授权范围。
