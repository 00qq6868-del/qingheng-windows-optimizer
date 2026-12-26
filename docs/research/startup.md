# 登录启动与加载计时

2026-12-26 UTC 核对 [richuff/StartupManager 的固定提交](https://github.com/richuff/StartupManager/tree/35a6c66e9202f1b5c78c3d717568d81661ff1e9c)。该版本使用 [MIT 许可证](https://github.com/richuff/StartupManager/blob/35a6c66e9202f1b5c78c3d717568d81661ff1e9c/LICENSE)。本次只查阅源码，没有运行整套工具。

| 问题 | 源码核对 | 轻衡的选择 |
| --- | --- | --- |
| 发现登录项 | [注册表提供器](https://github.com/richuff/StartupManager/blob/35a6c66e9202f1b5c78c3d717568d81661ff1e9c/src/StartupManager.Core/Providers/RegistryStartupProvider.cs#L58-L96)合并了登记值和本工具停用的记录，还参考了任务管理器的批准数据。 | 独立实现分来源只读枚举。登记、启用和真实运行分别看待，状态统一标为未知，不解析内部开关。 |
| 区分检查与迁移 | [启动目录提供器](https://github.com/richuff/StartupManager/blob/35a6c66e9202f1b5c78c3d717568d81661ff1e9c/src/StartupManager.Core/Providers/FolderStartupProvider.cs#L64-L121)在枚举流程中还处理了早期版本遗留的停用文件，包括迁移和删除。 | 启动目录只取名称和必要属性，不试写、移动、解析目标或启动程序。 |
| 评估加载影响 | [注册表开关实现](https://github.com/richuff/StartupManager/blob/35a6c66e9202f1b5c78c3d717568d81661ff1e9c/src/StartupManager.Core/Providers/RegistryStartupProvider.cs#L110-L165)涉及删除一次性登记和更改启用状态。微软说明 [Run 执行可能被延迟，RunOnce 可能用于安装收尾](https://learn.microsoft.com/en-us/windows/win32/setupapi/run-and-runonce-registry-keys)。 | 无法从一条登记推断时间收益。用已有事件和手动重复计时描述耗时。需要核对实际启用状态、CPU 和磁盘影响时，可看[任务管理器的启动应用页](https://support.microsoft.com/zh-cn/windows/experience/startup-boot/configure-startup-applications-in-windows)。 |

本机普通权限能读取登录登记，启动事件 100、101 无权读取。事件字段覆盖由模拟样本验证。不能把这些结果外推成上游工具对这一 Windows 构建的支持承诺。轻衡的读取范围见[启动说明](../启动说明.md)。
