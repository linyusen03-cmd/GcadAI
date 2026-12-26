# 工程小样本现场演练

[工程演练](../../tests/host/engineering_cases.py)已在浩辰 2026 的 ext03 合成图上运行。ext10 在隔离客户端下再验工程作业，ext12 复核空行地址及桩位回读。输入数据来自[演示工作簿](../../examples/engineering/demo.xlsx)和受控样本。测试步骤会修改当前试验图的内存数据，执行前核对授权及别名。

## 开始前

- 当前进程和插件会话必须已获得指定测试图的写权限。限定项目目录 `sandbox/m2/<run>/<别名>/同名测试.dwg`，仅接受已激活的 A、C 或 E。现场人员核实 `--run`、`--pid`、`--session`、`--alias`。脚本不会启动、打开、关闭、切换或保存图纸，不提供删除或共享定义修改。
- 使用项目根目录和具备 `openpyxl`、`shapely` 的 Python。按[工程扩展说明](../development/engineering-port.md)准备环境。以下 `-I -S` 模式仅显式允许测试所需的 openpyxl、et_xmlfile、Shapely 和 NumPy，未加入整个 site-packages 路径。命令示例假定 PowerShell 中的 `$run`、`$cadPid`、`$session` 已由现场核实。以下各命令分开运行，确认上一个结果后再继续。
- 每次先核实模型空间、可写毫米制、命令空闲、原生撤销可用、无未决写入和路径白名单。每组只预检和提交一个批次。回读后核对撤销资格，再执行一次原生 U 并比对基线。**只有 seed 会保留创建结果**，供后续各案共享。无自动跨批次撤销。撤销后 DBMOD 可能仍非零。

## 第一组 · 单独创建并回退

优先 C，其初始状态只能有图层 `M2_C` 的标记直线 (3000,0,0) 至 (3000,500,0)。也可将别名改为 A，此时模型空间必须为空。不能在已放置 seed 的图上运行。

```powershell
$runner = 'tests/host/engineering_cases.py'
$scope = @('--run', $run, '--pid', $cadPid, '--session', $session, '--alias', 'C')
python -I -S -B -X utf8 $runner @scope piles
python -I -S -B -X utf8 $runner @scope vertices
python -I -S -B -X utf8 $runner @scope tray
```

| 用例 | 目标与判据 |
|---|---|
| `piles` · T04/P10 | 固定 SHA-256 的合成坐标表。A 为编号、B 为 Y、C 为 X、D 为 Z、E 为有符号坡度角。米转毫米，首点 (12875,−2250,3500)，坡度 −10°。返回第 3 行空行地址，保留第 4 行缺坡度和第 2、5 行重复编号，插入重复坐标的离线反例必须先被拒绝。原表三处坐标均唯一，按来源行创建三个半径 120 mm 的圆，回读导出三维圆心，不把重号当唯一键 |
| `vertices` · T07 | 两条原生轻量多段线，一开一闭，标高 0 和 120 mm。各三点，连续编号 1～6，闭合首点不重复。创建六处文字，旋转 90°，每点偏移 (35,45,0)。独立回读原生顶点，核对文字和编号，并将 CSV 文本记入 `vertices_csv` |
| `tray` · P07/P08 | 两条路径共三通，主线含直段、转角，沿给定里程设支架。共创建 2 条路径、8 个锚点圆和 7 根 600 mm 横担。回读 WCS 三维位置、横担中点、长度和端点。6 个唯一归属、1 个共点冲突、1 个 XY 重合但标高差 500 mm 的断开样本。断开样本不布置横担 |

## 第二组 · 合成基线上的独立变更

A 或 C 仍须满足第一组初始条件。运行一次 `seed`，成功后保留 28 个合成对象。记下打印的日志**文件名**，不带路径。后面四个案例要求同一进程、会话、打开实例、激活序号、原句柄及基线对象快照。不要在各案之间切图。每案仅一次 U，恢复到同一合成基线。若换图、改名、对象有差异或日志未通过，停止执行。

```powershell
python -I -S -B -X utf8 $runner @scope seed
$seed = @('--seed-log', $seedFileName)
python -I -S -B -X utf8 $runner @scope @seed strings
python -I -S -B -X utf8 $runner @scope @seed zones
python -I -S -B -X utf8 $runner @scope @seed colors
python -I -S -B -X utf8 $runner @scope @seed cables
```

- `strings` · P03。比对东、西区台账，用同批变换把东区短串复制到西区，把西区长串移入东区。复核两侧各两处外框、原始颜色和非目标。单独保留的已施工样本不得变化。
- `zones` · P06。将相邻外框的共同边从 X=15000 调到 15100，更新第一处逆变器文字及色号。两侧共有端点必须一致，另一编号及其他对象不变。
- `colors` · P08。只按三维几何确定归属。主线 5 处改为色号 2，支线 1 处改为色号 3。三通冲突和断开样本保持原状。复核修改前后的归属与非目标指纹。
- `cables` · P04 子项。第一处设备标签由 2000 改为 2500 kVA，同时调整对应电缆线中间顶点。第二处设备标签、线路和其他对象不得改变。

## 第三组 · E 属性核查

E 为现成的 1000 个同名属性参照及两条共享嵌套路径，必须处于未改动的合成基线。运行前由现场人员明确激活 E，不传 `--seed-log`。

```powershell
python -I -S -B -X utf8 $runner --run $run --pid $cadPid --session $session --alias E equipment
```

`equipment` 将指定设备的测试属性 `KEEP` 改为 `TX-001-2500kVA` 并恢复。另在同一试验图执行 [equipment.py](../../tests/host/equipment.py)，将设备属性、标签和电缆中间顶点作为一批更新。新事务逐条复查其余 1003 个对象，撤销后全部 1006 个对象恢复。字段及设备均为合成样本。

## 证据与停止条件

每次调用生成 `reports/runs/engineering-<run>-<别名>-<案例>-<随机编号>.jsonl`。记录状态、预检、提交编号、业务回执、回读、撤销和最终结果。仅最后一行为相应案例的 `pass` 才算该案例完成。A/C 借助 Lab 核对对象数、句柄、图层及直线和圆的几何，其余字段由 v2 查询及独立事务核对。E 使用专用原生块审计。

失败或断线应保留现场，核对最后一个请求编号，按[历史查询及显式恢复](../api/operations-python.md)处理。原生单选、多选及按选集输出顶点见[独立试验步骤](integration.md)。测试范围不包括真实工程审批、旧式多段线、桥架间距设计和生产工作簿交付。
