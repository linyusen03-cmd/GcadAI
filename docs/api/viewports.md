# O03　纸空间浮动视口

通过受控版 v2 操作已打开图纸的当前布局。请先退出浮动视口，确认处于图纸空间，系统变量 CVPORT 为 1。读取和修改都绑定当前布局名称，调整不会自动切换布局或文档。

## 定位与换算

调用 `read_viewports` 取得当前布局的 `layout_handle`、`topology_etag` 和 `viewports`。拓扑摘要包含布局、纸空间记录及各视口的句柄和编号。单个视口的 `etag` 用于确认原值和显示状态。视口编号可能随激活状态改变，不能用编号跨图或跨布局寻址。

| 字段 | 含义 |
|---|---|
| `handle`、`number`、`primary` | 图元句柄、当前视口编号及是否为主视口。编号 1 的主视口禁止修改。 |
| `center`、`width`、`height` | 图纸中视口外框的中心、宽度和高度。默认保持不动。只有显式传入 `set.center` 才同时平移纸面外框，Z 值须保持不变。 |
| `view_center` | 视图显示坐标系 DCS 中的二维中心。只有未扭转的正俯视且视图目标位于原点时，才可直接使用模型 WCS 的 XY 值。 |
| `custom_scale`、`view_height` | 每模型单位对应的图纸单位数，以及视图在模型中的显示高度。两者乘积应等于外框高度。图纸单位与模型单位同为毫米时，1∶50 的自定义比例为 0.02。 |
| `view_target`、`direction`、`twist_angle` | 视图目标、方向和以度表示的扭转角。 |
| `on`、`locked`、`clipped`、`perspective` | 是否开启、显示锁、非矩形裁剪和透视状态。 |

## 调整中心和比例

以下示例中 `cad` 已选定进程和会话，`drawing` 为已核对的 DWG 完整路径，`layout_name` 和 `viewport_handle` 来自本次任务明确选择的布局与视口。先从此布局读取原生单行文字，确认图号 `sheet_code` 和文字句柄 `title_handle`。图号只用于定位，插件不会添加绑定记录。

```python
from gcadai.operations import Operations

op = Operations(cad, drawing)
page = op.read("read_viewports")["result"]
if page["space"] != layout_name:
    raise ValueError("当前布局与目标不符")
vp, = (row for row in page["viewports"] if row["handle"] == viewport_handle)
args = {
    "layout_handle": page["layout_handle"],
    "topology_etag": page["topology_etag"],
    "handle": vp["handle"],
    "sheet": {"code": sheet_code, "title_handle": title_handle},
    "etag": vp["etag"],
    "before": {k: vp[k] for k in ("view_center", "custom_scale", "locked")},
    "set": {"view_center": [320, 210], "custom_scale": 0.02}
}
plan = op.validate("update_viewport", args)
```

核对 `preview.before` 和 `preview.expected` 后，使用同一个操作实例提交该预检。必须同时指定二维显示中心和正比例值。修改前清空预选集。已关闭、透视、非矩形裁剪、非正俯视或扭转视口，以及受保护图层上的视口均不执行本项调整。视口原本锁定时才临时解锁。通过 `MVIEW` 的 `Lock` 选项及指定的单对象选集恢复锁状态，事务中再核对图号、视口和显示锁。

核对提交回执的 `layout_handle`、`handle`、`after_etag`、`lock_restored`，再新建操作实例读取布局。插件对照目标参数、外框、显示锁及同一布局中的其他视口。原生一次撤销会再次检查原摘要。若锁恢复或回滚未能核实，停止继续写入并保留现场。

### 修改标记

浩辰 26.2.0.1226 实测，直接给视口 `ViewCenter`、`CustomScale` 赋值可读回新值，但 `DBMOD` 仍可能为 0。单独刷新亦不能解决。原生锁定命令在测试图中使数据库变量修改位置位。视口操作要求保留原有各位，且对象位 1 或数据库变量位 4 已设置。其他绘图和改图操作仍要求对象位 1。只有核实原生锁定命令完成、目标数值和其他视口不变、独立回读成功，才能确认修改。此操作不保存。原生 U 后即使内容恢复，修改标记也可能仍在。应按回读结果确认内容，再由用户决定是否需要保存。

## 隔离试验

专用空白 A 模板通过 Lab 的 `fixtureviewports C` 生成独立 C 图，再用 `open C` 打开。两个模型图框和两张纸空间均含真实文字图号、中文、外框和两种颜色的线。图框以毫米为单位，纸张设备、可打印范围和方向以独立读取结果为准。

| 图号 | 目标幅面 | 模型窗口 | 布局窗口 |
|---|---|---|---|
| M3-01 | A3 横向 | [0, 0, 420, 297] | [0, 0, 420, 297] |
| M3-02 | A3 纵向 | [600, 0, 897, 420] | [0, 0, 297, 420] |

[验收脚本](../../tests/host/viewports3.py)只连接已登记的试验进程，使用该轮发布包解出的客户端。独立审查通过 `auditviewports C` 读取两张布局与模型空间。脚本核对拒绝路径、成功提交、锁和比例、另一张图纸不变、撤销及磁盘摘要。脚本通过不代表已经完成打印设备及横竖向成图验收。
