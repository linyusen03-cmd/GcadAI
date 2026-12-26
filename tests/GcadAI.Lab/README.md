# M2.1 独立现场辅助程序

仅适用于本机 2026 专用测试进程。Lab 不在解决方案、发布包、正式协议或自动加载流程内。离线编译及 Python 语法检查无法证明现场通过。任何实际加载、启动和测试操作均须符合当次授权。需要用户手动 NETLOAD 时只加载现场负责人核验过的 DLL。

## 离线构建

在项目根目录使用 PowerShell 7。先对照 config/host-2026.json 检查安装文件，安装目录固定为 C:\浩辰CAD\浩辰CAD 2026，文件版本 26.2.0.1226。GcCoreMgd、GcDbMgd、GcMgd 均不复制，第三个程序集提供逐图关闭扩展。

    . .\scripts\Environment.ps1
    Invoke-ProjectDotnet build tests\GcadAI.Lab -c Release "-p:RestoreLockedMode=true"
    Get-FileHash tests\GcadAI.Lab\bin\Release\net8.0-windows\GcadAI.Lab.dll

编译时绑定项目根目录。更换项目路径必须重新编译。仅在隔离的本机可信目录使用，不允许重解析点、硬链接、共享写权限或其他程序并发改动测试文件。Lab 并非对同一 Windows 用户下恶意代码的安全隔离。

## 一次性现场目录

每进程必须使用全新 sandbox/m2/<run>/，run 为 1～64 位英数字、下划线或短横线。各进程的文件、身份和令牌不得混用。预先创建 lab、A 和清单列出的目标目录。A/同名测试.dwg 为 config/host-2026.json 对应公制模板的字节副本，B、C 的 DWG 和 .sha256 均不得已存在。D～Z 可选，仅允许与 A 同摘要的字节副本。每份清单最多 8 图，别名必须是单个大写字母，路径为别名、正斜杠、1～64 位字母汉字数字下划线短横线及小写 .dwg。

复制已核验的 GcadAI.Lab.dll 到该 run 的 lab 目录。在专用进程打开 A 后，核对 PID 与完整路径，加载前在 DLL 旁创建 UTF-8 lab.json。仅允许以下四个字段，示意值不能直接投入使用。

    {"pid":0,"startTicks":0,"token":"独立随机32字节的64位十六进制字符串","drawings":{"A":"A/同名测试.dwg","B":"B/同名测试.dwg","C":"C/同名测试.dwg"}}

startTicks 为该进程 StartTime.ToUniversalTime().Ticks 的整数，注意保留全部精度。令牌可用 Python secrets.token_hex(32) 在写文件时直接生成，勿在日志、终端或报告中展示。初始化验证安装路径与版本、PID、启动时刻、清单及模板摘要，成功后新建 ready.json。无此文件时停止，不在其他进程重试。

## 操作与证据

使用项目根目录下的 Python 标准库客户端，每次仅运行一条。例如 run 为 case01，状态符合预期后再执行下一条。

    python tests/GcadAI.Lab/lab.py case01 status
    python tests/GcadAI.Lab/lab.py case01 fixture B
    python tests/GcadAI.Lab/lab.py case01 fixture C
    python tests/GcadAI.Lab/lab.py case01 open B
    python tests/GcadAI.Lab/lab.py case01 status
    python tests/GcadAI.Lab/lab.py case01 activate A
    python tests/GcadAI.Lab/lab.py case01 status
    python tests/GcadAI.Lab/lab.py case01 close A
    python tests/GcadAI.Lab/lab.py case01 status

- fixture 只在 A 活动时接受 B 或 C。读取 A 的磁盘模板到独立 Database，在其中新建 M2_B 或 M2_C 层和一条线，X 分别为 2000 或 3000，Y 从 0 到 500，Z 为 0。仅对该独立库在全新 GUID 目录内 SaveAs AC1032，移动至目标时禁止覆盖，用 CreateNew 写入同名 .dwg.sha256（64 位大写十六进制，无换行）。Lab 只信任本次生成时记下的摘要。保留中间目录和异常现场。授权范围不包含保存任何文档。
- status 返回所有已开白名单路径、活动文档及其模型空间前景数据，包括图层、DBMOD、只读状态、最多 128 个图元的类型、句柄、图层以及直线、圆和对齐标注特征。超限则拒绝。无图时 active 和 model 均为 null。其他文档的模型需在明确激活后独立读取。
- open、activate、close 返回 requested 仅表示调用已发起，必须再用 status 核实实际状态。close 只接受当前活动副本，检查双路径、磁盘摘要、命令空闲、模型基准与 DBMOD 全值。仅当 DBMOD 反复读取均为零且模型与预期相符时才调用 CloseAndDiscard。撤销后 DBMOD 非零也不得关闭，留给现场负责人处理。
- 每条请求通过 Application.Idle 在初始化线程和应用上下文核验。任何额外文档、未命名图、目标不明、命令忙碌或模板变化都拒绝。没有通用命令、任意路径、脚本、保存活动图或退出入口。
- 文件按序号成对保留在 lab 下，N.req 为 HMAC-SHA256 签名请求，N.json 为回执。只支持单客户端串行。请求超过 5 秒未开始会拒绝。客户端 15 秒超时只表示结果未知，不会取消已发起的操作。遇到疑似卡顿、失败、回执缺失或状态不符立即停止并保留现场，勿重发。宿主空闲回调和无图状态的实际行为须单独验证。
