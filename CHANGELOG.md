# 更新日志 / Changelog

## 0.0.1 (2026-12-25)

**中文**
- 首个开源版本（MIT License，Copyright © 2026 太极 & CMOS4000），版本号自 `0.0.1` 重新开始。
- 支持官方 7-Zip 26.06 + 7-Zip ZS 26.05 双引擎安全路由（65 种格式 / 36 种编解码器）与 `HelloZip.Worker.exe` 隔离工作进程。
- 提供独立命令行工具 `hz.exe`、每用户 MSI 安装包、Burn 引导安装器与便携 ZIP。
- 界面精简：移除「高级」选项卡（性能基准测试、内部配置存储详情），将「恢复默认设置」移至「常规」页底部并使用红色按钮；精简「关于」页，移除重复的 `AboutWindow` 与内部实现术语；清理未使用的死菜单项与残缺多语言占位文件，将自检代码拆分至 `MainWindow.SelfTest.cs`。

**English**
- Initial open-source release under the MIT License (Copyright © 2026 太极 & CMOS4000), restarting versioning at `0.0.1`.
- Dual-engine routing with official 7-Zip 26.06 and 7-Zip ZS 26.05 (65 formats / 36 codecs) and isolated `HelloZip.Worker.exe` execution.
- Includes standalone `hz.exe` CLI, per-user MSI installer, Burn setup executable, and portable ZIP.
- UI & repository streamlining: removed the "Advanced" tab (benchmark tool and internal storage details), moved "Reset to defaults" to the bottom of "General" with a danger/red button, simplified "About" with a direct license button and GitHub link (removed redundant `AboutWindow`), pruned dead context-menu entries and incomplete locale stubs, and extracted self-test logic into `MainWindow.SelfTest.cs`.
