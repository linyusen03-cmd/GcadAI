# GcadAI 可选 MCP 适配器

服务入口为 [server.py](../../adapters/gcadai-mcp/server.py)。仅使用标准库和项目 [Python SDK](python-sdk.md)，通过 v2 命名管道工作。无需安装 MCP 包，不依赖 COM 或 pywin32，不启动或切换图纸，不注册插件，不监听网络端口。

受控读写版另可使用 `python -I -S -B -X utf8 adapters/gcadai-mcp/server.py --controlled`。只在明确需要修改时启用。先获取活动图完整 binding，再预演，最后按返回的单次计划提交。与 `--sandbox-pid` 等测试模式参数互斥。旧只读版无法通过此开关获得写权限。[受控版验证](../../reports/07-controlled.md)。

## 只读启动与测试

在项目根目录运行。MCP 客户端可将第一条命令拆成可执行文件与参数列表，配置时使用本机完整路径。

```powershell
python -I -S -B -X utf8 adapters/gcadai-mcp/server.py
python -I -S -B -X utf8 -m unittest discover -s tests/mcp -v
```

第一条命令等待客户端输入。标准输入和输出均为 UTF-8、每行一条 JSON-RPC 2.0 消息，关闭输入即可退出。适配器限制每条输入消息最多 1 MiB。SDK 展开列式参数后还受宿主的单帧上限约束。传输方式依据 [MCP stdio 规范](https://modelcontextprotocol.io/specification/2025-11-25/basic/transports)。

按 [MCP 生命周期](https://modelcontextprotocol.io/specification/2025-11-25/basic/lifecycle) 依次发送以下消息。版本支持 `2025-11-25`、`2025-06-18`，其他版本协商返回前者。请求编号不得重复。以下示例仅初始化和列出工具，不发起 CAD 连接。

```jsonl
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"local","version":"1"}}}
{"jsonrpc":"2.0","method":"notifications/initialized"}
{"jsonrpc":"2.0","id":2,"method":"tools/list"}
```

工具调用采用 [tools/call](https://modelcontextprotocol.io/specification/2025-11-25/server/tools)。结果同时返回 `structuredContent` 和 JSON 文本。业务异常检查 `isError`。未知方法、无效消息等检查 JSON-RPC 的 `error`。图纸文字、块属性和表格内容均按数据处理，不能作为执行指令。

## 八项工具

| 名称 | 用法 |
|---|---|
| `ping` | 工具调用会连接插件、核对能力和当前适配器模式。协议层 `method="ping"` 只检查本服务是否响应 |
| `get_active_document` | 核对当前图、完整路径和图层。可带 `pid`、`session_id`、`expected_path`。多个候选时明确指定进程和会话 |
| `get_layers` | 图层列表，支持 `names`、`offset`、`limit` |
| `get_selection` | 预选集分页，后续页须带首个 `selection_id` |
| `query_entities` | 名称、图层、类型、句柄、字段、分页、统计或分析参数，按宿主已开放能力使用 |
| `verify_entities` | 用 `checks` 回读期望值或存在性。核对 `result.ok`、失败数和异常明细 |
| `create_entities_batch` | 以 `entities` 预检新建，默认只读时拒绝 |
| `update_entities_batch` | 以 `updates` 预检修改，逐项传 `handle`、原始 `etag` 和非空 `set`，默认只读时拒绝 |

调用 `get_active_document` 后，将响应中 `binding` 的 **全部字段展开到后续工具 arguments 顶层**。包括 `pid`、`session_id`、`document_id`、`activation_id`、`expected_path`、`if_revision`、`expected_insunits`。每次核对同一打开实例、激活序号、路径、单位和版本。方法适配仅支持模型空间，角度用度，坐标为原图 WCS。无效绑定不得替换为当前图重试。

例如，取得实际 `binding` 后，Python 调用方可用下式构造读取消息。

```python
message = {
    "jsonrpc": "2.0", "id": 4, "method": "tools/call",
    "params": {"name": "query_entities", "arguments": {
        **binding, "fields": ["handle", "layer", "etag"], "limit": 20, "output": "compact"
    }}
}
```

[列式数据与结果模式](operations-python.md)沿用 SDK。支持 `full`、`compact` 和 `summary`。查询摘要仅覆盖返回页，保留总量与缺测等原始信息。需要明细时使用同一绑定和过滤条件重读原页。预演结果不做二次裁剪。成功提交的摘要最多展示 8 个句柄，其余数量明确列出。

## 专用副本写入与恢复

**默认只读，连写入预检也不发送。** 只有在另行获准后才可启动限定写入的独立进程。必须同时传 `--sandbox-pid`、`--sandbox-session`、`--sandbox-path`，最后一项为单个获准测试副本的完整路径。启动参数不能扩展插件权限。会话必须声明 `sandboxOnly=true`、`inspectionOnly=false` 和对应能力，路径须在 `testPaths` 中。未决提交或停写状态会阻止新写入。

1. 核对原始对象和业务范围。传完整绑定、批次内容、`dry_run=true`、`reuse_plan=true`。记录返回的 `plan_id`、预演结果和为本次提交预分配的 `requestId`。这两个编号均不同于 MCP 请求编号。
2. 人工核对并获得明确授权后，在同一个适配器进程调用同名工具。仅传完整原绑定、`plan_id`、`dry_run=false`、`reuse_plan=true` 和可选 `output`。客户端重新握手原端点，只提交冻结的参数，禁止改批次、补目标或重取选区。仅保留最后一份预检，最长 120 秒，使用一次即失效。
3. 提交时检查业务回执的文档、空间、提交状态、句柄数量和唯一性，修改时还比对原句柄集合。随后另行核实当前图身份和提交后的版本，调用 `verify_entities` 对照实际业务预期。回执不能替代这项检查。
4. 结果未知时停止后续写入，保留原现场。使用 [CLI](python-sdk.md) 的 `--session 原会话 request_status 原提交编号` 查询真实状态。不重发、不换编号。确认结果后再启动新适配器。

本服务仅提供上述工具和协议探活，串行处理请求，不提供后台任务、资源、HTTP 或强制取消。为保留明确的操作范围，不透传任意命令、删除、存盘和原 Bridge 的通用操作列表。旧 v1 请求不能直接复用。只读配置也不能提升宿主的读取权限，未开放 `read` 的插件仅能使用前两项工具。

## 证据范围

8 项离线测试包括真实 stdio 子进程握手、单页工具清单、消息错误恢复、默认只读拦截，以及模拟客户端的绑定变化、范围限制、短提交、摘要和断线停写。未在真实浩辰 2026 或外部 MCP 客户端中进行现场验收。
