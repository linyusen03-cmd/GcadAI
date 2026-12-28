# 独立高影响现场用例

> **2026-12-28 更新**　本页保留首轮未获准时的记录。2026-12-28 已单独授权项目内新建合成副本测试并完成正向验收。每轮授权独立，不延伸到其他图纸。当前步骤见[整合验证手册第 6 节](integration.md)。 [专项操作](../deployment/approved-operations.md) · [首版报告](../../reports/09-first-release.md)

**2026-12-26 用户决定先交付已验证版本，本轮不执行这三项。** 仅保留离线编译和以后验证所需的步骤。下列命令仅供相应范围另行明确获准后在隔离进程中使用。运行参数、授权标记及握手能力不能替代实际授权。共享影响的读取与单实例隔离已单独验证。

## 前提和调用

使用 [privileged_cases.py](../../tests/host/privileged_cases.py) 连接已手动装载并核实的 v2 Lab。脚本不启动或退出 CAD，不打开、关闭或切换图纸，不生成授权标记，不在失败后自动重试、补救或清理文件。每次只指定一个用例，目标图须已在前台。

| 用例 | 当前图与要求 | 绑定阶段独立开关 | 必须匹配的能力 |
|---|---|---|---|
| shared | E，原始 1000 块及两个共享参照 | -EnableSharedDefinition | sharedPath 精确指向 E，提供 inspect_shared_block 和 update_shared_definition |
| erase | A，空模型，不存在 M2_ERASE_TEST 层 | -EnableMarkerErase | erasePath 精确指向 A，提供 create_entities_batch 和 erase_markers |
| copy | D，只有 rack-01 四个原始构件，G 尚未生成 | -EnableReopen | copyDestination 精确指向同轮 G，提供 export_copy |

必须提供本轮目录名、操作系统进程号与主插件本次会话标识。脚本核对 lab/ready.json 的 PID、对应授权标记中的启动时间和别名、整套 ABCDEF 或 ABCDEFG 路径、已开文档、当前实例及活动序号、毫米制模型空间、忙碌状态、写入与撤销资格。禁止将正式图或其他测试目录用作当前图。专用构建或授权缺失时应停止。

在项目根目录使用已配置的 Python。下面是三个独立调用的语法，不应顺序批量执行。

    & $Python -I -B -S -X utf8 tests/host/privileged_cases.py --run $run --pid $cadPid --session $session shared
    & $Python -I -B -S -X utf8 tests/host/privileged_cases.py --run $run --pid $cadPid --session $session erase
    & $Python -I -B -S -X utf8 tests/host/privileged_cases.py --run $run --pid $cadPid --session $session copy

## 预期范围和核验

**shared** 取得 [共享定义清单](../development/shared-block.md)，要求 M24_INNER 恰有一个直接参照、两个间接顶层参照和两条显示路径。原样冻结清单，将叶定义直线局部终点从 (11,2,0) 改为 (15,2,0)，文字从 LEAF 改为 LEAF-SHARED。预演、提交后检查两处 WCS 终点 (440,1024,0) 与 (992,980,0)，对照 Lab 独立审计的成员、参照、定义、变换与 1000 行无关属性。仅对本次成功请求执行一次 U，再核对原清单和原始全量基线。该用例验证数据库结果，未验证屏幕刷新或出图。

**erase** 在 A 图内先以独立批次创建测试层、两个半径 25 的标记圆以及 0 层上的一条非目标直线。两圆圆心为 (100,100,0)、(300,100,0)，直线从 (0,0,0) 到 (400,0,0)。按本次创建回执锁定第一个圆的句柄与原值。仅当 [删除预演](../development/erase.md) 明确命中这一个圆、另一圆和直线无变化时才允许提交。独立查询与 Lab 状态都应只剩两项，随后仅撤销删除一次，逐一核对原句柄及原值。**测试层、两个圆和非目标线留在 A 的内存中。** 不自动撤销创建、不保存也不清理。

**copy** 核实 D 的 rack-01 记录、四个句柄、5000 柱距、2000/3000 柱高及原始几何。仅允许本轮 G/同名测试.dwg 和同名追加 .sha256 的全新目标。主插件通过 export_copy / frame_copy 执行独立数据库导出。脚本核对返回路径、源图未保存、导出结果、组摘要、四个句柄、文件及侧车 SHA-256，并再次读取 D 的模型与参数，复核 DBMOD。此处不登记 G，不打开文件。G 的登记、重开和后续验收另行进行。

## 证据与中止

每次调用在 reports/runs 新建 privileged-轮次-用例-唯一编号.jsonl，保留前置状态、受理请求编号、预演、回执、独立回读或失败原因。共享和删除用例只在确认回执与一次撤销资格后调用 U。现场有失败、超时、回执丢失或资格不明时保留原状，核查原编号及现场。不得将历史结果作为当前状态，不重新提交，也不以第二次 U 修复。导出异常时临时目录、最终文件或侧车可能部分存在，禁止覆盖或删除。
