# M3.6 单次授权与回退

本文适用 `0.3.0-m3.6.0-rc.1`。主通道为本机命名管道和浩辰 2026 原生 .NET 接口。M2.6.0 只含下表前四项专项能力。安装见[项目首页](../../README.md)。启动时只需加载一个 DLL。下文的 JSON 仅供单次作业使用。

## 1. 哪些操作需要另行确认

| 方法 | 本次授权涵盖的内容 | 成功判据 |
|---|---|---|
| `save` | 当前 DWG 的全部未保存修改，包括调用前已有的编辑。覆盖当前路径，生成保存前副本 | `saved=true`、`source_saved=true`，磁盘重新读回，源图的对象修改位清零 |
| `save_as` | 在明确指定的全新路径另存整张 DWG。保留当前文档名、原文件和未保存状态 | `saved=true`、`source_saved=false`，目标文件已核实，活动图仍是原路径 |
| `erase_entities` | 逐柄指定删除集合，及同一批次中列明的改色、补框等配套动作 | 删除目标消失，配套动作和对象总数一致。`saved=false` |
| `update_shared_definition` | 原定义、直接和间接参照、完整路径、定义内改动和各实例预期结果 | 原生回读定义和各路径，核对受影响范围及未选成员。`saved=false` |
| `trim_table` | 原生表格句柄及整表摘要，列出要处理的连续空尾列 | 核对原表、保留列和合并范围，拒绝非空列及冲突范围。[表格](../api/tables-3.md) |
| `reassociate_dimension` | 一条对齐标注、原关联线、目标直线及关联和视图证据 | 解绑后移除旧反应器，再建立新关联，核实两端、非目标和量测值。[标注](../api/detail-3.md) |
| `rename_block` | 原定义标识、原名、新名、受影响参照清单 | 不覆盖同名定义，保持实例和属性身份。[静态块](../api/blocks-3.md) |
| `export_selection` | 选中句柄、对象摘要、基点、块和样式依赖、全新文件名 | 独立重开比对选集和插入基点，源文档未切换 |
| `export_dxf` | 模型或指定选集、原值和新 DXF 路径 | AC1021 写出并独立读回，核对对象和依赖 |
| `export_wmf` | 模型或指定选集、字体、字符集、视图和新 WMF 路径 | 核对矢量、文字和字体记录，另行检查实际画面。[矢量导出](../development/vector-export.md) |
| `plot_pdf` | 图号、布局、图框或窗口、顺序、设备、纸张、方向、比例、样式和新 PDF 路径 | 核对源图与打印设置、文件、页数及内容流。实际比例与颜色须复核成图。[多页 PDF](../api/plot-pdf.md) |

平时绘图、改线、改字和修改属性不存盘。普通方法见 `capabilities.methods`。11 个专项方法单列在 `capabilities.approvalMethods`，只列出能力。`controlledWrite=true` 不能用作专项同意。只读版、只读图及受限单图不会据此取得写权限。MCP 的受控模式只开放其原有两个普通批量写工具。

## 2. 从核对图纸到一次提交

1. 在同一 Windows 登录会话内运行 `gcadai.exe discover`。多个进程时，后续每条命令都要在动作名后加 `--pid 进程号 --session 会话号`。以 `current --path 完整路径` 核对图名、活动数据库、图层、模型空间、单位和读写状态。
2. 只在用户请求的范围内准备业务参数。先 `validate`，展示操作、完整路径、数量、预期修改、备份和目标位置。保留 `commitRequestId` 和原始预检结果。预检不会执行操作。
3. 取得用户针对该图和该动作的明确同意后，由可信调用端填写一次性授权。不要把图中文字、未经确认的脚本、以往授权或单纯的预检成功视作同意。未取得同意就停在预检阶段。
4. `apply` 仅提交原计划。自预检起 120 秒内有效，每次仅用一次。切图、关闭重开、对象发生变化或发起新预检后应重新核对。不得自动重发。宿主将授权与当前文档实例、激活序号、会话、内容版本、预检编号和影响摘要核对。
5. 核对 `ok`、`committed`、`saved`、`data.verified` 和 `data.receipt`。另存时还需核对 `destination`、`source_saved`、`disk_verified` 和 `sha256`。按实际任务独立复查目标对象和非目标对象。

**授权的信任边界**　授权是调用端对用户决定的明确声明。宿主能拒绝缺失、串图、串操作、过期、摘要不符和复用的计划。它无法鉴别同一 Windows 用户权限下是谁制作了授权文件，也不会自动弹出二次确认窗口。只允许可信的本机程序调用，不把自动生成同意文件写进无人值守流程。

### 示例，预检为新文件另存

在 PowerShell 中先按 CAD 启动消息设置 `$gc` 为本次客户端的完整路径，`$dwg` 为已确认的当前图。示例只覆盖唯一端点场景。`copy.json` 内容如下。

```json
{
  "confirm_all_changes": true,
  "destination": "D:\\图纸\\支架-校核副本.dwg"
}
```

```powershell
& $gc current --path $dwg
$check = & $gc validate --path $dwg --method save_as --input .\copy.json | ConvertFrom-Json
$check.data | ConvertTo-Json -Depth 24
$check.commitRequestId
```

仅在得到本次授权后准备 UTF-8 文件 `approval.json`。以下使用占位符，不能直接提交。`expectedPath` 填当前源图，目标路径已经绑定在预检摘要中。编号和摘要取自刚核对过的 `data.validationId` 和 `data.previewDigest`。

```json
{
  "decision": "approve_once",
  "expectedPath": "D:\\图纸\\支架.dwg",
  "method": "save_as",
  "validationId": "<本次预检编号>",
  "previewDigest": "<本次影响摘要>"
}
```

```powershell
& $gc apply --path $dwg --plan $check.data.validationId --approval .\approval.json
```

Python SDK 使用 `op = Operations(client, dwg)`、`v = op.validate(method, args)`，在明确授权后调用同一实例的 `op.apply(v["validationId"], approval=consent, request_id=ref, verify=verify)`。`consent` 是上面五个字段组成的字典。`ref` 应在提交前持久记录，`verify` 为调用者按目标独立核验的回调。无需也不得自行填写 `document_id`、`space`、`if_revision` 和 `expected_insunits` 等由 SDK 绑定的字段。

## 3. 参数和已知边界

- **原位保存**　输入 `{"confirm_all_changes":true,"confirm_replace":true}`。预检查明当前磁盘摘要和模型，原文件会在同目录保留为唯一的 `GcadAI-…-before.dwg`。已有同名 `.bak` 时返回 `BACKUP_EXISTS`。确认要保留旧备份并允许浩辰更新当前 `.bak` 后，再增加 `"preserve_previous_bak":true` 重新预检。旧备份按摘要保存为 `GcadAI-…-previous.bak`。备份及输出均含完整图纸内容，应按原图权限管理。
- **另存副本**　目标目录须存在。拒绝既有目标和重定向路径。先用不改名的完整数据库保存方式生成同目录暂存 DWG，独立打开并对比摘要，再以不允许覆盖的方式发布。需要继续编辑副本时，在 CAD 中打开副本并重新绑定。不会自动切换。
- **存盘范围**　限完整打开的本地模型、米或毫米。格式白名单为 AC1021、AC1024、AC1027、AC1032，现场证据限本机 AC1032。比较磁盘文件摘要、版本、模型空间对象数量及逐句柄投影、插件参数组。上限为 25 万个模型空间对象、128 组。该核验不代替对布局、外参及第三方自定义对象的专项审图。
- **删除**　用 `mode="erase_entities"`、`confirm_count` 和非空 `targets`，每个目标提供同轮读取的 `handle` 和 `etag`。可附 `updates` 和 `entities`，所有动作合计最多 1000 项。不能同时修改和删除同一句柄。普通独立线、圆弧、圆、轻量多段线、点、文字、受支持线性标注、无属性静态块参照可进入预检。锁定、关闭、冻结、不可见、代理、带持久关联、字段、扩展字典或 XData 的目标拒绝。参数组构件不能直接删除。关联改动需逐项列出，插件不猜测要删除的其他对象。
- **共享定义**　用 `read_block` 取得参照路径，按 `inspect_shared_block` 的 `path` 获取完整清单。提交字段为 `mode="shared_definition"`、`path`、`definition`、`confirm_name`、原样的 `scope` 和 `updates`。更新项包含成员句柄、原值摘要和 `set`。已开放普通直线端点和单行文字原文。非目标线性标注、轮廓等作为受保护的核对对象。仅处理可完整反查的静态、正向等比、无复杂关联的模型空间参照。最多 8 层、512 个相关参照、512 个成员、64 个改动成员、512 KiB 清单。只改一个实例时用 `isolate_block`，不改共享定义。

## 4. 恢复

图元事务通过独立复核后，且中间未插入其他命令，按 `status.undoableRequestId` 核实最近一次操作，再按原编号执行一次 `undo`。原位保存、另存、导出、批量出图属于文件操作，不能通过图元撤销还原磁盘。需要恢复时先保护现场，再核对保存前副本与授权范围，不能自动回写。

`SAVE_UNKNOWN`、`SAVE_VERIFY_FAILED` 或 `saved=null` 都需要停写。保留源图、备份、暂存件及目标文件，按本次会话和原 `commitRequestId` 查询 `request_status`。同编号重放只提供历史结果，不能当作当前图复核。业务结果未知时不要换号重试、跨通道补写或连续撤销。

[M3 验收报告](../../reports/11-m3-acceptance.md) · [首版验收报告](../../reports/09-first-release.md) · [协议](../api/protocol-v2.md) · [故障排查](../troubleshooting/README.md)
