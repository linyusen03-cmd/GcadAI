# B04、B05　块定义、参照切换与选集写出

受控版 v2 使用已核实的当前 DWG 模型空间。先调用 `capabilities` 核对 `methods` 和 `approvalMethods`。每次提交后重新读取并创建新的操作实例。以下表格列出业务参数，Python 的 `Operations` 会补充目标、空间、版本和图纸单位。

| 方法 | 参数 | 影响 |
|---|---|---|
| `create_block` | `name`、`base_point`、`targets`，可选 `attributes` | 原图中另建定义并深复制选定对象。保留源图元及原坐标，指定点成为定义原点。不会自动插入参照。 |
| `copy_block` | `source_name`、`source_definition`、`name` | 独立复制静态定义、普通成员和属性定义。保留源定义、原点和参照。 |
| `rename_block` | `source_name`、`source_definition`、`name` | 修改原定义名。须先核对全部受影响参照，再授权该次预检。 |
| `switch_blocks` | `name`、`definition`、`targets` | 仅切换指定模型空间参照。要求两侧原点、单位、缩放规则及属性定义一致。 |
| `export_selection` | `destination`、`base_point`、`targets` | 单次授权，将选集和依赖写入全新 DWG。保留源图的 WCS 坐标，在副本设置图纸插入基点 INSBASE。 |

`targets` 是非空且无重复的对象列表。每一项使用最新 `query_entities` 的 `handle` 与 `etag`。`source_definition` 和 `definition` 指块定义句柄，可从创建回执或 `read_block` 结果中的 `definition` 取得。不要把参照句柄或参照记录中的定义名填作定义句柄。所有坐标都是完整的 WCS 三元数组。

## 从三件图元生成带可见编号的定义

```python
from gcadai.operations import Operations

# drawing 是已核对的当前 DWG 完整路径。picked 是已核对的三条模型空间记录。
op = Operations(cad, drawing)
args = {
    "name": "PV_SINGLE",
    "base_point": [100, 200, 0],
    "targets": [{"handle": r["handle"], "etag": r["etag"]} for r in picked],
    "attributes": [{"tag": "ID", "position": [105, 209, 0],
                    "height": 2.5, "layer": "0", "text_style": "Standard", "default": "PV-00"}]
}
plan = op.validate("create_block", args)
```

此例在三个复制成员外另加一个普通属性定义。仅需三件时省略 `attributes`。核对名称、基点、源句柄和新增属性后，以相同实例提交该预检。回执中的 `definition` 和 `member_handles` 分别为新定义和独立成员的句柄。使用已有 `create_entities_batch` 插入 `BlockReference`，用 `attributes={"ID": "PV-01"}` 指定该参照的编号。

## 权限与核验

- 块名冲突直接拒绝。不会覆盖已有定义、清理旧定义、删除源图元或同步改写未选参照。改名预检中的 `references` 按参照句柄列出直接影响，确认后才可执行。新建、复制、改名和切换参照均走绘图事务和单次撤销核对。
- 选集写出与整图 `save_as` 分别授权。输出须为本机不存在的 DWG 完整路径。预检列出源图摘要、目标路径、选中句柄、基点及依赖。写出后先重开暂存 DWG 核对版本、模型对象、块成员、属性、层、文字样式、线型、图纸单位和插入基点，再以禁止覆盖的方式移动到目标文件。最终检查目标摘要及源图路径、DBMOD、文件摘要与模型指纹。失败时保留现场并按原请求编号核查。
- 支持普通线、轻量多段线、圆、弧、椭圆、二维实填面、普通文字及上述成员组成的本地静态块。选集还支持带普通单行属性的顶层静态块参照。动态块、外参、嵌套依赖、字段、复杂属性、扩展数据、参数组成员和有未支持关联的对象不在此范围。字体文件本身不会嵌入 DWG。
- 隔离验收脚本 `tests/host/blocks3.py` 仅接受已登记的 m3 试验进程及空白 A。`--case blocks` 检查定义及参照，`--case export` 检查两个独立新文件，`--case both` 覆盖两组。仅获准选集写出时加 `--selection-only`。原生图面复核另加 `--preview`。以逐项回执、重开核查与末行 `stage=pass` 判定该轮脚本结果。
