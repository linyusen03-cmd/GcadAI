# 开发环境与构建

## 工具链

Windows x64、PowerShell 7、.NET SDK 8.0.4xx、带 `Microsoft.WindowsDesktop.App.Ref` 的引用包、Windows CPython 3.11 以上。本机使用 3.13.9。浩辰 2026 安装文件与 `config/host-2026.json` 匹配。需要 Git 记录源码版本。未安装任何全局包。

`global.json` 选择 8.0.400 功能带的最新补丁。`NuGet.Config` 清空外部包源。主工程和测试工程均无第三方 NuGet 包，运行 SDK 不需要 pip 或 pywin32。`scripts/Environment.ps1` 在当前 PowerShell 进程内设置 CLI 工作目录、临时目录及缓存，集中存放到项目内的 `artifacts`。建议独立终端运行。

| 选择项 | 默认值与覆盖方法 |
|---|---|
| SDK 入口 | `GCADAI_DOTNET` 环境变量优先，其次为单行文本 `config/dotnet.local` 指向 `dotnet.exe`，最后使用 PATH |
| 测试运行库 | 默认使用同一 SDK 的 dotnet，可将 `GCADAI_RUNTIME` 指向已安装的 .NET 8 x64 运行库入口 |
| Python | 默认 `D:\Python\python.exe`，其次为 PATH。可设置 `GCADAI_PYTHON` |
| CAD | 默认 `C:\浩辰CAD\浩辰CAD 2026`。若路径不同，可用进程环境变量 `GCADHOME` 指定同版本安装目录 |

## 重现步骤

在项目根目录运行。无需启动 CAD。

```powershell
. .\scripts\Environment.ps1
& $Dotnet --version
& $Python --version
.\scripts\Build.ps1
.\scripts\New-Sandbox.ps1
```

`Build.ps1` 使用 `-warnaserror`，输出 `src/GcadAI.Plugin/bin/Release/net8.0-windows/GcadAI.Plugin.dll`。该目录只用于构建，不用于加载。若模板副本不存在，`New-Sandbox.ps1` 用本机公制模板建立副本。已有同内容时复核，已有不同内容时停止。

完整打包包含构建、C# 测试、隔离 Python 回环、测试图核验和最终产物复核。只需检查已有候选文件时执行 `Check-Package.ps1`，无需重编译。以下环境变量仅影响当前 PowerShell 进程。

```powershell
$env:GCADAI_RUNTIME = 'C:\Program Files\dotnet\dotnet.exe'
.\scripts\Package.ps1
```

包名取自本次二进制 SHA-256 前 12 位。Git 提交标识嵌入程序集信息版本，因此不同提交构建的哈希可能变化。以本次 `manifest.json`、完整摘要和测试报告为依据。若只做回归，直接运行 `.\scripts\Test.ps1`。

## 构建受控读写版

```powershell
. .\scripts\Environment.ps1
$env:GCADAI_RUNTIME = 'C:\Program Files\dotnet\dotnet.exe'
.\scripts\Package.ps1 -Controlled
# 使用本次实际生成的摘要目录名，以下是已验收的构建
.\scripts\Check-Package.ps1 -Package .\artifacts\m2-39e2cfe0c30f
```

`-Controlled` 在编译时启用普通图读写，与 `-LabIO` 互斥。默认不指定构建开关仍为只读。M2.6.0 用 SDK 编译器和 Windows .NET Framework 64 位程序集编译客户端并内嵌，单独分发核实过的 DLL。旧 ZIP 脚本不适用。见[部署说明](../../README.md)。

本次交付的产品源码提交为 `2694acb5f9ffe3525d7c010cbcea9791e355e9b0`。使用相同提交、SDK 和宿主依赖重建，再核对程序集信息与资源。文档和测试驱动另有后续提交，重新构建不同提交会产生新的版本标识、缓存目录和摘要。

## 打包只读客户端

从 `artifacts` 的普通发行目录名选择确切版本。脚本会核对清单、DLL 摘要和对应 Git 提交的客户端源码，按允许清单生成 ZIP。只读包仅装入已核验的普通 DLL。已经存在不同内容的同名文件时停止。使用工程目录时另行检查已安装浩辰程序的摘要，见 `Check-Package.ps1`。

```powershell
& $Python -I -S -B -X utf8 .\tests\engineering\run_isolated.py
& $Python -I -S -B -X utf8 .\scripts\Bundle-Readonly.py m2-fa02541c0059
```

工程依赖的隔离用例通过 `run_isolated.py` 启动。该入口只按名字加载所需第三方包，不执行 site 启动文件。离线构建和现场验证分别记录。普通发布目录中不要放入 Lab DLL 或试验标记。开发机有多个候选时按[项目首页](../../README.md)的完整摘要选择。

## 工程与调试

- `GcadAI.sln` 有两个项目。插件在编译时使用公开的 `GcCoreMgd` 和 `GcDbMgd`，关闭本地复制。测试程序共享生产协议与事务编排源码，使用独立的内存数据存储。
- 离线集成测试由 Python 临时启动本地 `GcadAI.Offline.dll --serve`，使用测试专用管道。程序通过标准输入正常退出。不要把离线测试程序当作可加载的 CAD 插件。
- `Check-Schemas.py` 需要开发环境已有的 `jsonschema`。该检查不随 SDK 装入宿主。离线测试额外核对协议枚举、正反例与 JSON 样例，核对实际反序列化规则。
- 调试时使用 `logs` 中的 JSONL 及 `reports/runs` 的证据。不要在生产进程附加调试器或尝试未经验证的 DLL。
