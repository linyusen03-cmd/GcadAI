# GcadAI 受控读写版 M2.4.0 历史说明

当前单 DLL 版本见[项目首页](../../README.md)和[专项权限说明](approved-operations.md)。下文中的 ZIP 及禁用范围仅适用于 M2.4.0。

**浩辰 CAD 2026 专业版 26.2.0.1226 x64 · GcadAI 0.2.0-m2.4.0 · 协议 v2**

本版为已打开的普通 DWG 提供内存绘图和修改。只读取图纸时不触发写入。**插件不执行保存、另存、删除图元或修改共享块定义。** 人工使用 CAD 自身的保存命令仍由操作者决定。CAD 自身的自动保存设置未改变。

## 1. 使用方法

1. 保留原目录结构，解压到本地可写目录。选取 `artifacts/m2-b27f1453aa79/GcadAI.Plugin.dll`。文件 SHA-256 为 `B27F1453AA79E35098425FE49756258DAE59817FFC538A9921DC0F826FB9E151`。
2. 在未加载其他 GcadAI 版本的浩辰进程中，打开要处理的 DWG。命令行执行 `NETLOAD` 并选择该 DLL，看到“GcadAI M2 受控读写已就绪”后即可接入。旧版停服不会卸载程序集，升级请正常处理自己未保存的工作后使用新进程。
3. 同一进程只加载一次。切到另一张图后发起新的接入任务。旧图的预检、分页和撤销资格不会跟到新图，切回也要重新核实。
4. 需要暂停时在浩辰命令行执行 `GCADAISTOP`。本包没有设置自动加载，不修改注册表或 CAD 信任配置。

确认已命名且磁盘文件存在，命令处于空闲，模型空间可写，数据单位为毫米或米，数据库单位与 INSUNITS 一致，原生撤销处于可用状态。布局及未命名图不开放修改。只读模式和既有 `inspect.local` 单图限制不会自动升级。

## 2. 核对本次连接

在解压根目录使用 PowerShell 7。要求同一 Windows 用户及登录会话、Python 3.11 或更新版本。标准客户端不依赖 COM、pywin32、AutoLISP 或第三方 Python 库。

```powershell
$cli = @('-I','-S','-B','-X','utf8','scripts/gcad.py')
python @cli discover
python @cli capabilities
python @cli current
```

- `controlledWrite=true`、`sandboxOnly=false`、`inspectionOnly=false`、`autoSave=false` 表示已连接本版。`testPaths=[]`，无需逐张登记。
- `current` 要求 `ok=true` 和 `verified=true`。核对 `data.activeDatabasePath`、`data.active.target.expectedPath` 和 `data.summary`。只有 `data.active.writeEnabled=true` 才能进入本次写入。
- 若有多个进程，在子命令前使用 `--pid` 和 `--session` 指定已核对的候选。禁止按窗口先后、同名文件或 PID 单独猜测。
- 调用方须取得具体任务授权。作用范围由当前 DWG、会话、文档实例、激活序号、坐标系、数据版本、目标对象与预检内容共同约束。插件不会判断自然语言指令是否已获用户同意。仅在可信的本机用户会话中使用。

## 3. SDK 绘图与修改

以下示例只预检。实际使用前在环境变量 `GCADAI_DWG` 设置已核对的绝对路径，且必须确认测试坐标适用。示例拒绝单位不符的图纸。

```python
import os
from pathlib import Path
import sys
from uuid import uuid4
sys.path.insert(0, str(Path("src/gcadai-python").resolve()))
from gcadai import Client
from gcadai.operations import Operations

dwg = Path(os.environ["GCADAI_DWG"])
if not dwg.is_absolute():
    raise ValueError("需要完整 DWG 路径")
with Client.connect() as cad:
    status = cad.current(dwg)
    active = status["active"]
    if not status.get("controlledWrite") or not active["writeEnabled"] or active["unit"] != "mm":
        raise ValueError("核对版本、活动图、可写状态与毫米单位")
    ops = Operations(cad, dwg)
    line = {"type": "Line", "layer": status["summary"]["currentLayer"],
            "start": [100, 100, 0], "end": [1100, 100, 0]}
    plan = ops.validate("create_entities_batch", {"entities": [line]})
    print(plan["preview"])
    # 只有审批范围与整批预演相符时，才在本连接内执行下列步骤。
    # ref = uuid4().hex
    # print(ref, flush=True)
    # reply = ops.apply(plan["validationId"], request_id=ref)
    # print(reply["ok"], reply["committed"], reply["saved"])
```

每次实际提交前先存下唯一请求编号。调用端需要在确认回执前独立核验时，传入 `verify=核验函数`，使用新的 `Operations(cad, dwg)` 查询。编辑按 `handle + etag + set` 提交，保留未指定对象。已有图元更新示例的业务参数如下。

```json
{"updates":[{"handle":"原始句柄","etag":"读取所得的原始指纹","set":{"color_index":3}}]}
```

使用 `update_entities_batch` 对应上述对象。禁止提交未经复核的示例参数。预检有效期 120 秒且只能消费一次。撤销前核对 `undoableRequestId` 与原编号一致，再以 `cad.call("undo", target=active["target"], referenceId=ref)` 执行一次原生 U。切图、出图或其他 CAD 命令可能使撤销资格失效。

## 4. 范围和失败处理

- 支持基础线、圆、弧、多段线、文字、多行文字、对齐及旋转标注、引线、已有块和属性。支持已验证的图层批次、移动、复制、旋转、缩放、组参数和按路径隔离单实例。偏移、阵列和镜像限已验证的圆。修剪、延伸、复杂表格和填充写入没有在本包开放。
- 块操作每批最多 1000 个参照和 2000 个属性，计入实际默认属性。不得通过重发、自动拆批或旧版提升上限。原因是旧版的万块撤销曾导致试验进程退出，底层根因仍未确定。
- 出图使用原生 PNG，仅允许已有数据库修改标记的获准文档。对干净图直接拒绝，以免首次原生打印改变 DBMOD。不要为了预览人为改图。
- 批量写入使用 v2 `Operations`。旧的兼容 `query`、`verify` 及简化支架接口只适用于最多 128 个模型对象的图。常规读取请用 `read query_entities` 分页。
- 若收到 `RECEIPT_PENDING` 或连接中断，按原编号查询，回到原图独立核验后用 `reconcile` 明确确认。若读回失败、撤销结果不明或出图状态异常，停止写入，保留现场。不要自动重发、连续 U 或强关 CAD。
- 可选 MCP 通过 `python -I -S -B -X utf8 adapters/gcadai-mcp/server.py --controlled` 显式启用，未带该参数的适配器仍只读。先用 `get_active_document` 获取完整绑定，再预演和引用原计划提交。适配器写工具只提供新建和修改实体两个批次，其他功能使用 SDK。
- 插件日志写入解压目录下的 `logs`。图面预览写入 `sandbox/previews`。它们和 DWG 保存相互独立。
