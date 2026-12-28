# GcadAI M3.0 与 M3.1 交付记录

**2026-12-28　|　版本 0.3.0-m3.1.1　|　浩辰 CAD 2026 专业版 x64 26.2.0.1226**

[交付文件](../artifacts/delivery/M3.1.1/GcadAI.Plugin.dll)为 822272 字节，协议 v2。源代码位于本地分支 `release/m3.1` 的 `44b54453a4fcb503f21a7ab0dc9e32c770bcec91`。两个进程解出的客户端目录均为 `c5b67e0c67c84ffdb89f93eeca9eede3`。交付文件、打包文件及加载文件的 SHA-256 一致。

```text
8A898BE98E003BA144619797AB85576FA1F6DFAA8B892AAABFC318A9AEDB7DD3
```

## 使用方式和边界

1. 在新启动的浩辰 2026 中用 `NETLOAD` 选择上面的 DLL。一个进程加载一次。不要在同一进程叠加旧版和新版。保留 [M2.6.0](../artifacts/delivery/M2.6.0/GcadAI.Plugin.dll) 供回退。
2. 按[连接说明](../docs/deployment/controlled.md)读取当前进程和会话。以 `capabilities`、`current`、DWG 完整路径、图层和工作空间核实现场。跨图见[文档接口](../docs/api/documents.md)，建表和模板复用见[表格接口](../docs/api/tables-3.md)。
3. 图纸默认不保存。保存、另存、删除、修改共享定义及删除空尾列均要求核对本张图、这次预检和批准摘要。测试授权没有写入产品。加载不改变信任目录和自动启动设置。
4. 只允许删除已指明的连续空尾列。文字画出的表、OLE 对象、块内部的表均不能当成当前布局的原生表格修改。程序遇到用户中途主动切图会停止。

## 验收结果

| 对象 | 实测与结果 | 证据 |
|---|---|---|
| M3.0 | [兼容性与风险清单](../docs/development/m3-compatibility.md)记录宿主支持情况、初测结果及尚待复验的功能。当前阶段不包含后续出图和关联修复 | [构建清单](../artifacts/m3-8a898be98e00/manifest.json)、[离线测试](runs/offline-20261228T080854090Z.txt) |
| S09 | 三图同名，B、C 的图元句柄均为 `2A8`。按不同图层和坐标区分。只读打开及关闭临时 B，报错后还原原图，外部切换后不抢回活动图。三个磁盘摘要相同于各自初值 | [跨图完整记录](runs/mdi3-m3stable01-9b5519950ae146099a4f0f12c7ac7767.jsonl) |
| T01 | 模型与布局同位置的表分别定位。纸空间只改指定原生表，核对模型表不变，撤销后核对原文、行列及格式 | [纸空间测试](runs/table-m3stable02-paper-795e6b3c411642a68f78bf098ebd54a6.jsonl) |
| T02 | 4 行 6 列支架材料表，检查标题合并、对齐方式、行高、列宽、样式，逐格复核改前和撤销后结果 | [同版原生输出](../sandbox/m2/m3stable01/clients/c5b67e0c67c84ffdb89f93eeca9eede3/sandbox/previews/5bf606ba554f44c0b2bf6f5b4bb33728.png) |
| T03 | 原表 `2A8` 和副本 `2E2` 有不同的图形记录。修改 Q355C 为 Q355D 并填入批次 A-01，核对未选单元格。两列空尾列删至 4 列，非空列拒绝，实测一次撤销 | [建表、修订、删列和复制](runs/table-m3stable01-all-5c67448514f940d1b0b7eba4593986ce.jsonl) |

测试使用两个独立进程和本项目本轮新建 DWG，客户端取自该 DLL，主通道未调用 COM。各自读回实际图元、确认无待核实请求后，丢弃本轮临时改动并关闭试验图。[进程 2512](../sandbox/m2/m3stable01/closed.json)和[进程 23980](../sandbox/m2/m3stable02/closed.json)均已留档。此次为同机本地验证，尚无另一台电脑或用户业务图上的验收数据。
