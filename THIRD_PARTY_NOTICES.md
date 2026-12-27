# 第三方来源、许可证与归属

[返回许可说明](LICENSE.md) · [启动与清理基线](docs/research/baselines.md) · [卡顿诊断](docs/research/diagnostics.md) · [启动管理](docs/research/startup.md) · [文件清理](docs/research/cleaning.md)

本地版本 1.1.0 的参考资料核对日期为 2026-12-26 UTC。本文列出**查阅的上游版本**。轻衡采用独立实现，未复制上游代码、脚本、清理定义、图标、安装包、库或数据文件。没有把这些项目作为运行时依赖。示例 CSV 为本项目合成数据。

## 1.1 新增的十三项参考

[新增来源、版本、版权归属、许可证及具体实现对照](docs/research/iteration-1.1.md)是本说明的一部分。涵盖 PowerToys、PowerShell、.NET Runtime、OxyPlot、Grafana、hyperfine、BenchmarkDotNet、CapFrameX、OCAT、CsvHelper、Sep、LibreHardwareMonitor 和 Open Hardware Monitor。只核对所引用的组件和版本，不将某个根目录的许可套用到所有第三方子组件。

其中 File Locksmith 和两个硬件监控器只用于评估边界。有关 [PowerToys 与 Windows Restart Manager 的取舍](docs/research/file-in-use.md)另有说明。上游源码审查不能证明上游在本机的运行表现。

## 1.0 系列原有的七个项目

每个项目均给出仓库、固定提交中的实现位置，以及该版本的许可依据。归属按对应文件记录，不将许可证文本本身的版权人当作项目作者。

| 项目和归属 | 固定版本、实现依据 | 许可依据 | 采用与排除 |
| --- | --- | --- | --- |
| [hellzerg/optimizer](https://github.com/hellzerg/optimizer) · [程序集标注 deadmoon © ∞](https://github.com/hellzerg/optimizer/blob/f867b0efd3b679e2db1a75654a81beb882a45995/Optimizer/Properties/AssemblyInfo.cs) | [f867b0ef 启动来源](https://github.com/hellzerg/optimizer/blob/f867b0efd3b679e2db1a75654a81beb882a45995/Optimizer/StartupHelper.cs#L173-L194) · [清理逻辑](https://github.com/hellzerg/optimizer/blob/f867b0efd3b679e2db1a75654a81beb882a45995/Optimizer/CleanHelper.cs#L203-L369) | [GNU GPL v3](https://github.com/hellzerg/optimizer/blob/f867b0efd3b679e2db1a75654a81beb882a45995/LICENSE) | 按来源列出登录项，保留预览。排除关闭服务、写入启动批准数据和浏览器资料清理。 |
| [ChrisTitusTech/winutil](https://github.com/ChrisTitusTech/winutil) · Copyright (c) 2022 CT Tech Group LLC | [aae45786 预设](https://github.com/ChrisTitusTech/winutil/blob/aae45786e58737aa1eb8d6694d20100178a07895/config/preset.json#L2-L39) · [服务配置](https://github.com/ChrisTitusTech/winutil/blob/aae45786e58737aa1eb8d6694d20100178a07895/config/tweaks.json#L146-L178) | [MIT](https://github.com/ChrisTitusTech/winutil/blob/aae45786e58737aa1eb8d6694d20100178a07895/LICENSE) | 借鉴操作前核对。避免套用预设、批量移除应用或以预设值代替用户原值。 |
| [richuff/StartupManager](https://github.com/richuff/StartupManager) · Copyright (c) 2026 richuff | [35a6c66e 注册表枚举](https://github.com/richuff/StartupManager/blob/35a6c66e9202f1b5c78c3d717568d81661ff1e9c/src/StartupManager.Core/Providers/RegistryStartupProvider.cs#L58-L96) · [启动目录处理](https://github.com/richuff/StartupManager/blob/35a6c66e9202f1b5c78c3d717568d81661ff1e9c/src/StartupManager.Core/Providers/FolderStartupProvider.cs#L64-L121) | [MIT](https://github.com/richuff/StartupManager/blob/35a6c66e9202f1b5c78c3d717568d81661ff1e9c/LICENSE) | 分开看当前用户、整机和目录登记。枚举期间不迁移文件，不解析或运行目标。 |
| [Intel PresentMon](https://github.com/GameTechDev/PresentMon) · Copyright (C) 2017–2024 Intel Corporation | [2.6.1 · 95d0312a 事件处理](https://github.com/GameTechDev/PresentMon/blob/95d0312ab564d89f4b98278a3501ba347259f6cb/PresentData/PresentMonTraceConsumer.cpp#L1-L110) · [CSV 字段](https://github.com/GameTechDev/PresentMon/blob/95d0312ab564d89f4b98278a3501ba347259f6cb/README-ConsoleApplication.md#L85-L131) | [MIT](https://github.com/GameTechDev/PresentMon/blob/95d0312ab564d89f4b98278a3501ba347259f6cb/LICENSE.txt) | 自行解析已有 CSV，区分提交间隔和显示时长。没有嵌入 PresentMon 或启用 ETW 会话。 |
| [Microsoft PerfView](https://github.com/microsoft/perfview) · Copyright (c) .NET Foundation and Contributors | [4.0.2 · ea4e78e0 线程计时](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/src/PerfView/CommandLineArgs.cs#L493-L497) · [采集参数](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/src/PerfView/CommandLineArgs.cs#L212) | [MIT](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/LICENSE.TXT) | 区分采样、线程等待和真实显示时长。保留时间轴与缺测信息，未采集线程栈。 |
| [BleachBit](https://github.com/bleachbit/bleachbit) · 所查 Command.py 标注 Copyright (C) 2008–2025 Andrew Ziem | [6.0.6 · 5dad0738 预览与执行](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/bleachbit/Command.py#L73-L126) · [Windows 临时目录规则](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/bleachbit/Cleaner.py#L531-L554) | [程序和清理规则 GPL-3.0-or-later](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/README.md#L45-L49) · [COPYING](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/COPYING) | 分离候选预览和处理，限定保留时间。不递归系统目录，不登记重启删除。 |
| [Czkawka](https://github.com/qarmin/czkawka) · Rafał Mikrut 及贡献者 | [12.0.2 · f9be31f5 文件标识筛选](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/czkawka_core/src/tools/duplicate/mod.rs#L137-L150) · [Krokiet 删除入口](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/krokiet/src/file_actions/connect_delete.rs#L14-L42) | [czkawka_core 为 MIT](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/czkawka_core/Cargo.toml#L1-L10) · [Krokiet 为 GPL-3.0-only](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/krokiet/Cargo.toml#L1-L10) | 借鉴文件身份核验及区分删除动作。拒绝多硬链接，不用重复内容自动判定可删。 |

## 系统组件和参考文档

- 程序使用操作系统已有的 .NET Framework、WPF、Win32、PDH、WMI 和事件日志 API。界面使用本机字体和系统符号字形，没有分发字体文件。程序图标由[本项目的绘制脚本](build/MakeIcon.ps1)生成。
- 开发时使用本机已有 .NET SDK 的 Roslyn 编译器。可选有界测试只读调用系统目录中已存在的 NVIDIA 工具检查 GPU 温度。发布程序不调用该工具，未附带 NVIDIA 软件。
- 系统 API 参考见[采样说明](docs/采样说明.md)、[启动说明](docs/启动说明.md)和[帧时间说明](docs/帧时间.md)。外部链接供人工查证，使用本应用不依赖这些网站。
- 上游项目各自保留其权利和许可。这些引用只说明具体设计依据，不代表官方认可或对目标机器的兼容性承诺。
