---
name: Bug report / 问题反馈
about: Report a reproducible problem with HelloZip / 报告可复现的问题
title: '[Bug] '
labels: ['bug']
assignees: ''
---

<!-- 请使用中文或英文填写；模板中的双语标题可保留。 / Please write in Chinese or English. -->

## 提交前确认 / Before submitting

- [ ] 我已确认使用的是 [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest) 上的最新版本（或注明我使用的提交/构建方式）。
- [ ] 我已搜索过现有 Issue，没有找到相同问题。
- [ ] 这不属于安全问题；安全问题请按 [SECURITY.md](../../SECURITY.md) 私密反馈，不要在这里公开漏洞细节。
- [ ] 我已删除日志、截图和附件中的密码、个人路径、私有文件名及敏感数据。

## 环境信息 / Environment

- **Windows 版本与内部版本号**（运行 `winver` 查看，例如 Windows 11 23H2 22631.xxxx）：
- **系统架构**（HelloZip 仅支持 x64）：
- **HelloZip 版本**（`hz.exe --version` 输出，或设置/关于页面显示的版本）：
- **安装包形态**（勾选一项）：
  - [ ] 普通安装版：`HelloZip-<版本>-x64-setup.exe` / `-x64.msi`（需要 .NET 10 Desktop Runtime）
  - [ ] 自包含安装版：`HelloZip-<版本>-x64-selfcontained-setup.exe` / `-x64-selfcontained.msi`（内置 .NET 10 运行时）
  - [ ] 便携版：`HelloZip-<版本>-x64-portable.zip`
  - [ ] 从源码构建（请注明提交/分支与构建命令）
- **.NET 运行时**（仅普通安装版或便携版需要；可运行 `dotnet --list-runtimes`）：
- **安装路径 / 数据目录**（如为自定义目录或使用了 `--data-dir`，请注明；注意不要暴露敏感路径）：
- **问题出现的入口**：GUI / `hz.exe` CLI / 资源管理器右键菜单 / 安装或卸载

## 问题描述 / Summary

<!-- 用一两句话说明发生了什么。 -->

## 复现步骤 / Steps to reproduce

1.
2.
3.

- **是否稳定复现**：每次都出现 / 偶尔出现 / 仅出现一次
- **涉及的归档**：格式（7z / zip / tar / zst 等）、是否加密、大概大小、是否分卷、是否 SFX；**不要上传包含隐私内容的真实归档**。如可能，请新建一个最小测试归档（例如用几个空文件/文本文件）并附上，或描述其结构（是否加密文件名、是否含符号链接、是否含特殊文件名/长路径等）。
- **若问题只出现在特定操作**：请注明是打开、浏览、创建、解压、追加、删除、重命名、合并分卷、哈希、SFX、分卷创建、设置保存还是其他。

## 实际结果 / Actual behavior

<!-- 实际看到了什么？包括错误提示原文、是否卡死/崩溃/退出等。 -->

## 期望结果 / Expected behavior

<!-- 你认为正确的结果应该是什么？ -->

## 日志与诊断 / Logs and diagnostics

- **GUI 诊断**：设置中的“复制诊断信息”（已脱敏；粘贴前请再次检查是否含个人路径）。
- **CLI 诊断**：`hz.exe diag` 或 `hz.exe --version --verbose` 的输出。
- **CLI 复现命令**：请给出完整命令、退出码以及 `stdout` / `stderr`（**请把真实密码替换为 `<REDACTED>`**，不要粘贴密码或 `HZ_PASSWORD` 的值）。
- **错误截图或弹窗原文**：

```powershell
# 示例：
hz.exe l "D:\test\sample.7z" --lang en
# 退出码：
# stdout：
# stderr：
```

- **崩溃/卡死补充信息**（如适用）：
  - 是否出现 `HelloZip.Worker.exe` 相关错误、Windows 错误报告或事件查看器记录：
  - 问题发生前是否有其他安全软件/加密盘/网络盘/虚拟磁盘环境：
  - 是否可复现于新启动的 HelloZip 进程：

## 附加信息 / Additional context

<!-- 最近是否改动过设置、升级过版本、使用过特殊参数；临时绕过方法；其他可能有帮助的信息。 -->
