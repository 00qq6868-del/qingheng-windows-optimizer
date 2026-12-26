# 卡顿诊断能回答什么

游戏画面停顿时，先查画面在屏幕上停留了多久，再查同一时段哪些线程在运行或等待。只有系统资源读数时，报告应明确写出“未测量游戏帧时间”。以下依据两个开源项目的发布版源码和文档，未在目标机运行它们。

## Intel PresentMon 2.6.1 · [MIT 许可证](https://github.com/GameTechDev/PresentMon/blob/95d0312ab564d89f4b98278a3501ba347259f6cb/LICENSE.txt)

[事件处理代码](https://github.com/GameTechDev/PresentMon/blob/95d0312ab564d89f4b98278a3501ba347259f6cb/PresentData/PresentMonTraceConsumer.cpp#L1-L110) 结合 DXGI、DxgKrnl 等 Windows 事件跟踪（ETW）数据。它用 `SetScreenTime` 记录显示时间和帧类型，区分提交与显示。[控制台 CSV 字段](https://github.com/GameTechDev/PresentMon/blob/95d0312ab564d89f4b98278a3501ba347259f6cb/README-ConsoleApplication.md#L85-L131) 有三个容易混淆的量。

| 字段 | 毫秒值的含义 |
| --- | --- |
| `MsBetweenPresents` | 应用相邻两次调用 Present 的间隔 |
| `DisplayedTime` | 当前帧的显示时长。未显示时为 `NA` |
| `MsBetweenDisplayChange` | 本帧显示前，上一帧的显示时长 |

若分析已有逐帧数据，按进程及交换链分组，注明字段、有效帧数和缺失数。只对同一字段的有效值计算中位数和 P95、P99，避免把 `NA` 补零或将前后两帧重复计数。关闭显示跟踪时可能缺列。[上游还指出](https://github.com/GameTechDev/PresentMon/blob/95d0312ab564d89f4b98278a3501ba347259f6cb/README.md#L49-L84)，权限可能限制进程识别，硬件加速 GPU 调度可能使部分 GPU 执行时间偏大。应记录采集条件，保留原有调度设置。

## Microsoft PerfView 4.0.2 · [MIT 许可证](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/LICENSE.TXT)

PerfView 使用 [TraceEvent 收集和解析 ETW](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/README.md#L10-L22)。[默认值](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/src/PerfView/CommandLineArgs.cs#L212) 为 1 毫秒，[传入内核会话](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/src/PerfView/CommandProcessor.cs#L466-L475) 后用于 CPU 采样。采样栈可以估计 CPU 热点。[线程时间选项](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/src/PerfView/CommandLineArgs.cs#L493-L497) 另采集上下文切换和线程就绪事件，帮助区分运行、阻塞和就绪等待。[全机采集需要管理员权限](https://github.com/microsoft/perfview/blob/ea4e78e0e363a0838c963338619221f3e211ddb5/src/PerfView/SupportFiles/UsersGuide.htm#L4063-L4066)，不宜随普通检查自动开启。

## 本地工具的取舍

- 独立实现限时资源采样，记录实际经过时间、有效样本数与缺口。假如计划每秒采样一次，两次读数相隔 1.2 秒，只能说明本次采样晚了约 0.2 秒，无法据此推断游戏卡住 200 毫秒。资源峰值只用于选择复查时段。
- 在同一场景、供电方式、显卡路径、帧率上限和帧生成设置下复测，每次只改一项。双显卡归属不清时标为未知。缺少逐帧数据时不推算 FPS、掉帧数或流畅度提升。
- 两个项目均仅供设计参考，不复制或捆绑实现。上述资料不能证明 Windows 11 家庭中文版 26H2 x64 上具体软硬件组合的实际兼容性或性能收益。
