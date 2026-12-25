# M0 环境核验报告

核验日期为 2026-12-25。范围限于本机安装文件、SDK、历史工作流源代码和项目内离线程序。未连接或启动 CAD，未在宿主执行插件。未修改安装目录、全局接入规则、信任设置、注册表或自启动项。

## 结论

M0 离线交付项齐备。本机具备构建 x64、`net8.0-windows` 插件的条件，已按实际程序集编译。M1 可进入经授权的隔离加载阶段。运行时行为及稳定性未验收。

| 编号 | 内容 | 已取得的依据和交付 |
|---|---|---|
| M0-01 | 宿主 | `C:\浩辰CAD\浩辰CAD 2026\gcad.exe`，PE AMD64，文件版本 `26.2.0.1226`。版本、位数不推断授权状态 |
| M0-02 | SDK 与运行库 | 系统默认 `dotnet` 的 SDK 清单为空。复用本机已有 Microsoft 签名有效的 x64 SDK `8.0.424`，含 Windows Desktop 引用包 `8.0.30`。系统安装有 .NET Core 和 Windows Desktop `8.0.15` |
| M0-03 | 接口 | 已通过 PEReader 读取厂商程序集元数据，核对本机 CHM 中 NETLOAD、U 及命令状态等条目。详见[接口证据](../docs/architecture/host-api.md) |
| M0-04 | 迁移 | [52 项归并清单与 988 个文件的索引](../docs/migration/README.md)，含 30 项 P0、22 项 P1。未运行旧脚本，尚无完整替代验收结论 |
| M0-05 | 设计 | [架构与边界](../docs/architecture/design.md)、[协议](../docs/api/protocol-v1.md)、[请求 Schema](../schemas/request-v1.schema.json)、[响应 Schema](../schemas/response-v1.schema.json) |
| M0-06 | 工程 | `GcadAI.sln`、版本化构建属性、离线 NuGet 配置、编辑器格式、Git、测试工程和 Python 包 |
| M0-07 | 隔离与恢复 | [加载、停用与回退](../docs/deployment/manual-load.md)、[逐级试验](../docs/testing/m1.md)、[故障排查](../docs/troubleshooting/README.md) |
| M0-08 | 编译 | 单 DLL 测试包、文件指纹及[离线报告](01-offline.md)。产物未携带任何厂商 DLL |

## 构建环境

- PowerShell 7.7.0、Git 2.54.0、Windows CPython 3.13.9 x64。调用脚本优先使用 `D:\Python\python.exe`。
- SDK 入口保存在忽略提交的 `config/dotnet.local`。本机实际路径为 `%USERPROFILE%\Documents\Codex\2026-05-06\cad-excel-x-y-cad-xy\.dotnet-sdk\dotnet.exe`。只复用工具，工程及构建输出全部在当前项目目录。
- 两个 `runtimeconfig.json` 均声明 .NET 8 和 Windows Desktop 8。工程通过 `FrameworkReference` 对齐桌面框架，解决试编译时 MSB3277 引用版本冲突。
- 插件直接引用 `GcCoreMgd.dll`、`GcDbMgd.dll`，两者均设置 `Private=false`。`GcMgd.dll` 已核验，本次未直接引用。环境指纹见[主机清单](../config/host-2026.json)。
- 核验发现本机无可用项目级 xUnit、pytest 离线包。按离线要求，C# 测试采用无第三方包的可执行测试工程，Python 使用标准库 `unittest`。`jsonschema` 只供开发时单独检查文档。
- 公制模板文件长 41161 字节，文件头为 AC1032。专用副本和模板 SHA-256 一致。只完成磁盘层复制核对，尚未由 CAD 打开。
- 发现安装缓存含 `PublishToWeb PNG.pc3`，仅作为候选设备。打印机搜索路径、介质、导出范围、字体与图形效果须现场确认。

## 残余事项

数据库撤销方法为非公开成员，M1 使用普通宿主命令形成操作边界，现场执行一次 U 后核验图元。宿主空闲回调时机、命令锁与事务行为、同一文档包装对象的稳定性、原生点选和 PNG 输出均需以真实测试为准。当前没有速度提升、M1 通过或 COM 完全替代的结论。
