# DshLabelCare · DSH 工作区标签检查与修复

在 Windows 上检查 DeepSeek Harness（DSH）工作区的完整性标签。可以从一个打不开的 `.exe` 开始，沿上级目录查找 Low 标签的来源，也可以扫描整个工作区。

这是一个独立的中文桌面工具，与 DeepSeek 官方无隶属关系。它不会更改 DSH 配置，也无法凭标签确定是哪个程序设置了 Low。

> **先检查，再决定是否修复。** Low 可能是正常的沙箱隔离设置。移除标签可能使程序下次以更高的完整性级别运行，也可能使沙箱失去写入权限。请先关闭相关任务，确认文件可信且确有误标。

**[下载 Windows x64 单文件程序](https://github.com/DMWyang/DshLabelCare/releases/latest/download/DshLabelCare.exe)** · [发行说明与 SHA-256 校验值](https://github.com/DMWyang/DshLabelCare/releases/latest) · [MIT 许可证](LICENSE)

## 快速开始

1. 在 Windows x64 上使用 .NET Framework 4.8 或更高版本。下载 `DshLabelCare.exe`，将它放在待检查目录之外，双击运行。无需安装，建议先用普通权限启动。
2. 启动后会只读检查当前账户的 DSH 工作区和上级路径。点击 **深度检查** 遍历目录内部，或拖入实际的程序文件。拖入 `.lnk` 只检查快捷方式本身。
3. 双击结果查看完整路径与策略。按 **F5** 重查，按 **Esc** 取消扫描。

工作区清单来自 `%USERPROFILE%\.dsh\storages\workspace.json` 中的 `tables.workspaces`。如果找不到清单或格式发生变化，可用「选择目录」手动检查。程序也支持将本地绝对路径作为启动参数，参数只触发检查。

## 界面示例

以下两张截图采用同一组模拟工作区数据。**快速检查** 显示工作区和上级目录均未发现 Low，目录里的文件还没有检查。

![快速检查两个模拟工作区和三个上级目录](docs/images/demo-quick.png)

**深度检查** 在「开发项目」的「工具」文件夹找到了显式 Low。下面的 `DemoApp.exe` 和 `settings.json` 都继承了它。遇到这种情况，应先核实文件夹的用途以及文件是否可信。

![深度检查显示一个显式 Low 来源和两个继承 Low 的文件](docs/images/demo-deep.png)

## 如何看结果

| 检查结果 | 下一步 |
| --- | --- |
| 无标签 | Windows 通常按 Medium 处理，无需补写标签。 |
| 显式 Medium 或 High | 工具会保留原值。部分上级目录的标签只供继承。 |
| 继承 Low | 查找上级目录中的显式 Low。若来源超出选定范围，需单独选择该目录才能处理。 |
| 显式 Low | 核实是否为有意的隔离设置。仅当对象符合条件时才会显示修复按钮。 |
| 读取失败、跳过或取消 | 结果不覆盖未读到的项目。查看详情后再判断。 |

快速检查不遍历子项。深度检查统计包括去重后的目标、上级、文件和子目录。表格只列目标、上级、可处理来源与异常样本。导出的报告可能包含计算机名和本地路径，反馈问题前请先脱敏。

## 修复与回退

- 选中确认误标的 **显式 Low**，点击 **修复所选项**，核对路径和影响范围。一次只处理一个来源。工具先备份并回读校验，再核对文件身份和标签，写入后复查。程序不会静默修复。
- **恢复备份** 读取 `%LOCALAPPDATA%\DshLabelCare\Backups` 下的 `.dlb` 文件。备份由当前 Windows 账户加密。只有原路径、卷号、文件编号、创建时间和类型匹配且当前没有标签时才能恢复。
- **备份只记录所选对象的显式标签**，不含文件内容或子项快照。Windows 可能将目录标签变化传播到子项，包括存在其他硬链接的文件。恢复也可能影响之后新增的文件。写入未完成时仍可能留下备份。
- 若目标程序已在运行，请在检查完成后重新启动它。工具不会阻止其他程序再次设置标签。

## 适用范围

仅支持本地固定 NTFS 磁盘。写操作只针对单一显式 Low（`S-1-16-4096`，禁止向上写入），使用 `LABEL_SECURITY_INFORMATION` 更新完整性标签，保留普通访问权限。跳过重解析点，不直接修改多硬链接文件。磁盘根目录、系统目录、工具所在目录及部分保留路径只供查看。

## 开发与测试

下载并解压源码，在仓库根目录双击 `build.cmd`，即可生成 `output\DshLabelCare.exe`。构建使用系统自带的 C# 编译器，无需 NuGet 包。也可在允许本地脚本的 PowerShell 中运行 `& .\build.ps1` 构建。若要运行集成测试，在本地固定 NTFS 磁盘上的独立源码目录执行 `test.cmd`。测试仅在 `checks\` 下新建样本并更改样本标签，备份也在此目录。测试结束后可移除该测试目录。

测试涵盖单文件和目录的修复与回退、普通权限保持、显式 Medium 子项、同名文件替换、损坏备份、硬链接、重解析点、取消和路径去重。权限不足时部分测试会跳过。

参考微软文档中的[强制完整性控制](https://learn.microsoft.com/zh-cn/windows/win32/secauthz/mandatory-integrity-control)、[标签访问权限](https://learn.microsoft.com/en-us/windows/win32/secauthz/security-information)及[继承传播行为](https://learn.microsoft.com/en-us/windows/win32/api/aclapi/nf-aclapi-setsecurityinfo)。

## 许可证

本项目采用 [MIT 许可证](LICENSE)。Copyright (c) 2026 DMWyang.
