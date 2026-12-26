# M2.3 原生交互输入

本模块适配浩辰 CAD 2026 专业版 26.2.0.1226，目标框架 net8.0-windows x64。输入由主插件注册命令并在宿主主线程调用。模块本身不注册独立管道或会话。

## 主工程接入

主插件按源文件链接，不加载独立兼容性检查 DLL。

```xml
<Compile Include="..\GcadAI.Input\*.cs" Link="Input\%(Filename)%(Extension)" />
```

```csharp
JsonElement result = GcadAI.Input.InputEngine.Prompt(doc, kind, options, check);
```

doc 为宿主已校验的活动 Document，kind 为下表的大小写敏感字符串，options 为可空 JsonElement 对象。check 为宿主提供的 Action，核对取消、请求截止、进程、文档实例、路径、激活序号、空间、单位及允许的原生命令。宿主在进入命令前完成绑定检查，不可持有写事务等待输入。命令结束后宿主仍需核对请求是否有效。旧 point、twoPoints 结果的兼容映射由外层负责。

## 参数与返回

输出为 JSON 对象，统一包含 kind、value 和 used_default。两点任一位置使用默认值即返回 used_default=true。坐标另有 frame=WCS，坐标和距离的 unit 为 drawing_units，角度 unit 为 degrees，多选另有 count。未提供默认值而只按回车时拒绝空输入。Esc 不使用默认值。

| kind | 原生接口 | value | options 专用项 |
|---|---|---|---|
| point | Editor.GetPoint | WCS 三维数组 | default 为 [x,y,z] |
| two_points | Editor.GetPoint 两次 | 两个三维数组，第二次以实际第一点为基点 | second_message，default 为两个三维数组 |
| angle | Editor.GetAngle | 原生弧度转换成度，逆时针为正 | min、max、default，取值 0～360 |
| distance | Editor.GetDistance | 图纸单位距离，允许三维拾取 | min、max、default，取值 0～1e12 |
| integer | Editor.GetInteger | 32 位有符号整数 | min、max、default，须为整数 |
| real | Editor.GetDouble | 有限实数 | min、max、default，绝对值不超过 1e12 |
| string | Editor.GetString | 非空字符串，支持中文 | allow_spaces 默认 true，max_length 默认 1024、上限 4096 个 UTF-16 代码单元，default |
| keyword | Editor.GetKeywords | 匹配的原始关键字拼写 | keywords 必填，1～32 项，default 须为其中之一 |
| entity | Editor.GetEntity | 一个十六进制句柄 | 不接受默认句柄 |
| selection | Editor.GetSelection | 十六进制句柄数组 | min、max 限定数量，默认 1～10000，不接受默认选择集 |

通用选项为 message 和 timeout_ms。提示文字最多 160 个 UTF-16 代码单元，拒绝控制字符。关键字长度不超过 32，首字符为字母或汉字，仅允许文字和数字，忽略大小写时不可重复。数字上下限均包含本身。WCS 三维坐标的每个分量须为有限数且绝对值不超过 1e12。默认值在调用编辑器前校验；实际结果在返回时重新校验。拒绝未知、不适用和重复的选项。

**示例**　下列 JSON 为 two_points 的 options，未提供默认坐标。

```json
{"message":"指定第一柱脚","second_message":"指定第二柱脚","timeout_ms":60000}
```

## 坐标、单位和取消

- 每次原生调用前后及最终返回前检查 UCS 与 Matrix3d.Identity 是否重合。非零 UCS 报 UNSUPPORTED_UCS，避免重复变换或遗漏变换。不自动切换坐标系。
- angle 额外要求 ANGDIR=0、ANGBASE 绝对值不超过 1e-12、AUNITS=0。否则报 UNSUPPORTED_ANGLE_MODE。客户端默认值及范围已经是度，只有原生结果做一次换算。距离不隐式换算单位。
- 原生提示期间不启动事务。单选和多选返回后再次检查请求有效性，再以短只读事务核验句柄仍有效且属于数据库当前空间。多选不允许子对象、重复项、非当前空间对象或图纸空间视口。没有任何写事务、主动改动选择集、文档切换或后续绘制。
- timeout_ms 可省略，此时只按宿主 check 的期限。显式范围 1～3600000 毫秒，使用单调时钟从整个输入会话开始计时，两点共用同一期限。到期时不发送 Esc、不打断 CAD。原生阻塞期间可能仍显示提示，必须等待用户结束输入。返回后若已超时，不再发出下一次提示、不读取迟到的选择对象、不返回成功坐标。外层应在命令真正退出前维持互斥保护。
- InputFault.Code 可能为 INVALID_PARAMS、TIMEOUT、CANCELLED、INPUT_REQUIRED、OUT_OF_RANGE、UNSUPPORTED_UCS、UNSUPPORTED_ANGLE_MODE、WRONG_SPACE 或 INPUT_FAILED。宿主 check 的异常原样透传。CAD 原生异常由宿主统一捕获。取消、超时或第二点失败时不返回第一点，也不创建任何图元。

## 验证记录

```powershell
. .\scripts\Environment.ps1
& $Dotnet build .\src\GcadAI.Input -c Release
& $Dotnet run --project .\tests\GcadAI.Input.Offline -c Release
```

项目 SDK 8.0.424 引用本机 GcCoreMgd 和 GcDbMgd，Release 编译 0 警告、0 错误。离线程序直接链接 InputSpec、InputSession，42 项断言通过。含十种输入数据形态、中文、关键字、端点默认值、角度单位、非法范围、主线程回调中止、第二点模拟 Esc、共用截止时间及迟到的选择结果。测试使用模拟输入与可控时钟，未调用原生编辑器。

2026 现场回归见[验收报告](../../reports/04-integration.md)。实测 8 类默认输入、第二点 Esc、超时、越界、显式输入两点和柱高、单选与多选。选取后核对句柄，绘图由单独的预检及提交完成。数字键输入时注意中文输入法全角逗号，双屏需先核对提示所属窗口。尚未覆盖全部关键字、角度模式、整数极限与多种输入法。
