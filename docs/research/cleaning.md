# Windows 清理工具调研

**建议优先做可撤销的用户临时文件清理。** 借鉴 BleachBit 的逐项预览和 Czkawka 的候选筛选。隔离只改变文件位置，界面应分别显示候选大小和已隔离大小，不能据此报告已释放空间。

2026-12-26 核对 GitHub 标为 Latest 的稳定版及对应提交，仅查阅公开源码和文档。两款工具均涵盖 Windows，未在 Windows 11 家庭中文版 26H2 x64上实测，无法据此推断兼容性或性能收益。

## 上游实现与限制

| 项目 | 可借鉴的实现 | 使用边界 |
| --- | --- | --- |
| [BleachBit v6.0.6](https://github.com/bleachbit/bleachbit/releases/tag/v6.0.6) · 2026-10-22 · [程序与清理规则为 GPL-3.0-or-later](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/README.md#L45-L49) | [删除命令](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/bleachbit/Command.py#L73-L126)先检查保留列表、读取大小，再按预览或执行分支处理。[执行器](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/bleachbit/Worker.py#L173-L213)会检查关联进程，并按选项汇总。 | [Windows 临时文件规则](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/bleachbit/Cleaner.py#L531-L554)同时遍历用户和系统临时目录。七天保护仅针对匹配的 GDBus 文件。共享冲突时可能[申请重启删除](https://github.com/bleachbit/bleachbit/blob/5dad07382af9d1ad0f713ae5734c24f4d8b82efc/bleachbit/Windows.py#L462-L476)，[登记成功也无法证明删除完成](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-movefileexw)。 |
| [Czkawka 12.0.2](https://github.com/qarmin/czkawka/releases/tag/12.0.2) · 2026-09-09 · [核心 MIT](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/czkawka_core/Cargo.toml#L1-L10) · [Krokiet 界面 GPL-3.0-only](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/krokiet/Cargo.toml#L1-L10) | 哈希查重模式先[按大小分组](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/czkawka_core/src/tools/duplicate/traits.rs#L99-L114)，再做[预哈希、完整哈希及参考目录筛选](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/czkawka_core/src/tools/duplicate/core.rs#L627-L695)。Krokiet 分开提供[删除和移入回收站](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/krokiet/src/file_actions/connect_delete.rs#L14-L42)。 | [Windows 硬链接过滤](https://github.com/qarmin/czkawka/blob/f9be31f586f9473a91b9fe3785b7ba76ddaecf44/czkawka_core/src/tools/duplicate/mod.rs#L137-L150)读不到文件标识时仍保留候选。即使内容相同，两个路径也可能各有用途。查重结果不能直接作为清理授权。 |

## 本项目的独立设计建议

以下是建议与验收条件，未引入上游程序、代码或清理规则。

1. **预览与选择**　仅扫描经核验的当前用户本地临时目录。对普通文件按最后写入时间筛选，显示路径、大小、时间和入选原因。默认不勾选，操作范围限定到用户确认的条目。系统目录、下载、浏览器会话和显卡缓存不纳入这项规则。
2. **执行前复核**　检查源、目标及其父目录，跳过[重解析点](https://learn.microsoft.com/en-us/windows/win32/fileio/reparse-points)和[多硬链接文件](https://learn.microsoft.com/en-us/windows/win32/fileio/hard-links-and-junctions)。用句柄核对[卷序列号和文件 ID](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_id_info)、大小、修改时间。遇到变更、占用或无法核验时跳过并说明原因，不提权或登记延迟删除。
3. **隔离与恢复**　先记录原位置、隔离位置与文件标识，再同卷移动到扫描范围外的用户私有目录，逐项记录结果。恢复时复核两端范围及文件标识，[禁止替换同名文件](https://learn.microsoft.com/en-us/windows/win32/api/winbase/ns-winbase-file_rename_info)。冲突时保留隔离副本。永久清空需单独确认。

**验收建议**　在合成目录中覆盖中文路径、同名文件、扫描后替换、目录联接、硬链接、文件占用和移动后中断。检查预览零改动、未选文件原样保留、恢复后内容一致、冲突不覆盖、中断后能按清单核对状态。
