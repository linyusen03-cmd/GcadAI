# O04　按图框、窗口和布局输出 PDF

适用受控单 DLL 和协议 v2，实测宿主为浩辰 CAD 2026 专业版 x64 26.2.0.1226。输出操作使用当前浩辰的 `DWG To PDF.pc3`、`PlotSettingsValidator` 和 `PlotEngine`。只生成新的 PDF，不发送到实体打印机，不保存源图。

## 前提

- 指定已打开、完整加载、可写且以毫米为单位的 DWG。核对进程、会话、完整路径、当前空间、单位、布局和空闲状态。先退出浮动视口并清空预选集。仅支持未扭转的正俯视。
- 模型窗口和模型图框须在模型空间打印，使用 `layout="Model"`。布局批次须在纸空间启动，使用准确布局名。可指定本图多张布局，不自动切图，也不能把模型与纸空间混在一个批次中。
- 一次输出一个全新 PDF，1～50 页。按图签核对后的输入顺序编排，不按文件名、布局名或字符串排序。图号忽略大小写后不能重复。图号必须对应指定出图区域中唯一可见、可打印的单行文字、多行文字或参照属性的完整原文。遇重号用 `title_handle` 指定其中一个。字段、隐藏属性、拆成多段的图号需先人工核对。
- 在已存在且本机可写的目录指定未占用的绝对路径。文件名必须以 `.pdf` 结尾。输出的完整路径和逐页设置参加一次性批准，不能覆盖同名文件。

## 核对设备和设置

```python
from gcadai.operations import Operations

# cad 和 dwg 已绑定本次获准的进程、会话和完整图纸路径。
op = Operations(cad, dwg)
catalog = op.read("plot_catalog")["result"]
print(catalog["device"], catalog["layout"], catalog["background"])
print(catalog["media"], catalog["styles"])
```

`media` 使用设备返回的规范纸型名称。样例机提供 `A3`。`style="color"` 保留对象颜色，不应用打印样式。黑白页使用实际安装且匹配当前图纸打印模式的 `monochrome.ctb` 等样式名，不传文件路径。修改设备或样式文件后重新读取并预检。

| 页参数 | 规则 |
|---|---|
| `code`、`layout`、`media` | 本次核实的图号、所属布局和设备纸型 |
| `orientation` | `landscape` 横向或 `portrait` 纵向 |
| `scale` | `"fit"` 适应可打印区域，或数值分母。毫米制 1∶2 填 `2`，1∶1 填 `1` |
| `frame` | 当前页空间的闭合四顶点矩形多段线句柄，边必须平行坐标轴且无弧段 |
| `window` | `[xmin, ymin, xmax, ymax]`，不与 `frame` 同时使用 |
| 均未指定 | 只适用于布局。取布局内可见非视口图元的几何范围，含图框外对象时应改用明确窗口 |
| `title_handle` | 可选。图号文字或属性的句柄。对应输出页记录 `titleHandle`，布局记录 `layoutHandle` |

## 双布局示例

句柄、纸张和图号均来自本项目合成样例。`frame_handle` 要从实际图纸读取。提交前逐项核对 `plan["preview"]["sheets"]` 中的窗口、纸张、方向和图号，以及源、目标路径。

```python
job = {
    "device": catalog["device"],
    "destination": r"D:\项目\交付\支架-复核-01.pdf",
    "sheets": [
        {"code": "M3-01", "layout": "布局1", "frame": frame_handle,
         "media": "A3", "orientation": "landscape", "style": "color", "scale": "fit"},
        {"code": "M3-02", "layout": "布局2", "window": [0, 0, 297, 420],
         "media": "A3", "orientation": "portrait", "style": "monochrome.ctb", "scale": "fit"},
    ]
}
plan = op.validate("plot_pdf", job)
print(plan["preview"])
```

审批格式与[一次性批准](../deployment/approved-operations.md)一致。方法名为 `plot_pdf`，`expectedPath` 指源 DWG，目标 PDF 在预检摘要内。只在用户批准此计划后提交一次。不得将测试驱动当成生产授权器。

## 回读和异常

1. 预检不写文件。提交时重新定位图号和布局，核对原图摘要、设置、批次内容和新路径。纸张、方向、比例仅应用在临时打印设置。宿主可能在打印未激活布局时补初始化默认设备，插件用独立的可丢弃事务恢复这些变动。
2. 出图后核对源文件摘要、布局、设置、视图、图元、图层、修改标记及打印引擎状态。临时 PDF 须有文件头、结束标识、正确页数和每页内容流引用，才会以不覆盖方式发布。`saved=true` 仅指新 PDF 已写出，`source_saved=false` 表示源 DWG 未保存。按回执 SHA-256 再核实文件。
3. 客户端应独立渲染输出文件，检查实际页序、颜色、文字、方向、边界和比例。内容流存在本身不能证明图面正确，特别是用户指定的打印样式和固定比例。测试样例用[独立校核程序](../../tests/host/check_pdf3.py)核对两页 A3 标题、矢量路径、图框尺寸及圆直径。
4. 打印可能推进文档版本。结束后重新绑定并预检后续修改。设备缺失、错空间、图号歧义、目标已存在会拒绝。打印异常或文件结果未知时，保留现场和临时输出，核查原请求编号，不重放、不清除修改标记、不自动转备用通道。
