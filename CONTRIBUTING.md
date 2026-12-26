# 开发与提交规范

## 工作区

- 在本项目根目录构建。不要把 SDK、厂商程序集、试验图、运行日志或个人路径配置纳入版本控制。生产 CAD 和旧自动化脚本只作隔离参考。
- 源文件使用 UTF-8。C# 与 Python 缩进 4 空格，JSON 与 MSBuild XML 缩进 2 空格。PowerShell 脚本使用完整命令名和 CRLF。代码注释说明时序、单位和限制。
- 分支按 `feat/<scope>`、`fix/<scope>` 或 `docs/<scope>` 命名。提交信息使用 `type: summary`，内容集中、便于审查。不得将密钥、图纸内容、客户数据或调用日志推送到外部服务。

## 模块约束

1. 跨进程请求进入 `GcadAI.Protocol`。新操作先确定数据结构、目标、默认值、单位、失败与重放语义，再加入受支持动作列表及 JSON Schema。
2. 图纸操作进入 `GcadAI.GstarCAD`。禁止在管道线程使用 CAD 对象，禁止回退到 COM、拼接脚本、调用内部撤销接口或打开新图。主程序只引用所需的公开接口。
3. 写入须经过预检、目标检查、提交前核验、提交、事务释放及新事务回读。对外部副作用明确取消边界。任何结果未知都不能自动重试。
4. 光伏尺寸与关联计算留在示例或独立业务层。不要在插件内写死项目坐标、图层或业务参数。M1 专用测试图的校验只用于隔离。
5. 测试用内存模型不得参与真实插件构建。新增故障模拟只放在测试项目。M2 真实宿主验证按[整合试验手册](docs/testing/integration.md)执行，M1 旧版另见[历史手册](docs/deployment/manual-load.md)。

## 本地检查

在项目目录打开新的 PowerShell 7 会话。构建工具版本和本机 SDK 选择见[开发指南](docs/development/build.md)。

```powershell
.\scripts\Test.ps1
. .\scripts\Environment.ps1
Invoke-ProjectDotnet format whitespace GcadAI.sln --no-restore --verify-no-changes
git diff --check
```

变更协议时还需使用开发环境的 `jsonschema` 执行 `python -B scripts/Check-Schemas.py`。按影响范围补充故障案例、接口文档及变更记录。测试计数以上一次实际运行报告为准，文档变动无需重复现场试验。

## 版本与发布

M2 采用协议 v2，当前基础 SDK 为 `0.2.0a1`。正式验收以程序集完整 SHA-256 和清单标识为准。只有 `labOnly=false` 且通过现场核对的普通包可生成只读便携交付，生成命令见[构建指南](docs/development/build.md)。测试标记、运行日志及原始图纸不得随包分发。

宿主版本采用文件版本和摘要双重核对。插件版本见 `Directory.Build.props`，客户端版本按 PEP 440 写在 `pyproject.toml`，通信协议单独维护整数版本号。`0.1.0-m1.6` 对应 Python `0.1.0a6`。发布包从已提交源码构建并保留对应 Git 标识。每个候选使用独立目录，禁止覆盖已加载 DLL。M4 前不配置自动加载或全局切换。
