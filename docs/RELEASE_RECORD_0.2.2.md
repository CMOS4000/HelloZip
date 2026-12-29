# HelloZip 0.2.2 发布记录

- **版本**：`0.2.2` / `0.2.2.0`
- **日期**：`2026-12-30`
- **状态**：本地已完成验证、提交、附注标签 `v0.2.2` 与全部 5 种产物打包（**未执行 `git push` 或远端 Release 上传**）
- **基线**：`da76c33`（`main` / `v0.2.1` 文档收口）
- **签名路线**：未签名（`UNSIGNED`）+ `SHA256SUMS.txt` / 单产物 `.sha256` 哈希披露

## 变更摘要

详见 [CHANGELOG.md](../CHANGELOG.md) 的 `0.2.2 (2026-12-30)` 节：
1. **默认文件关联扩展**：新增 `FileAssociationCatalog`（71 种支持格式单一真源，与 `ArchiveTypes` / `installer/Registry.wxi` 1:1 校验）与 `FileAssociationService`（每用户 `HKCU` 直连注册、无需管理员权限、无需额外确认按钮，只读检测 `UserChoice` 并诚实提示，`SHChangeNotify` 刷新）；设置页新增「一键关联」「取消全部」与 71 个实时复选框；便携模式继续隐藏。
2. **窗口贴靠、拖动与最大化修复**：`WindowAppearanceHelper` 不再在 `LocationChanged`/`DpiChanged` 时钳制位置；5 个可调整大小窗口（`MainWindow`、`SettingsWindow`、`CreateArchiveWindow`、`HashWindow`、`PasswordBookWindow`）不再设 `MaxWidth`/`MaxHeight` 工作区上限，修复 Windows Snap 与左侧/顶部任务栏最大化错位；小屏高 DPI 首次打开采用一次性 `DWMWA_EXTENDED_FRAME_BOUNDS` + `SetWindowPos` 适配。
3. **下拉框、菜单与阴影边距修复**：`ContextMenu` `MinWidth` 移至 Style Setter；阴影留白统一为 `14,10,14,18`；按 225% DPI 实测修正 `ComboBox`（`0 / 3`）、`MenuItem` 子菜单（`2 / -5`）、`ContextMenu` 默认偏移（`-14 / -10`）；`ExtractWindow` 密码下拉改锚定 `PasswordInputContainer`。
4. **全局 `:focus-visible`**：新增 `InputAssist.IsKeyboardFocusVisible`，15 处交互控件仅在键盘导航时显示焦点框，鼠标/触控点击无粗框。
5. **密码本列表**：恢复 `ListBoxItem` 主题样式，移除无实际信息量的硬编码 `••••••••` 密码列，表头与行内文字精确对齐。
6. **新建压缩包与密码显隐**：底部 4 个复选框中英文均水平/垂直居中；修复 `PasswordPlain` `+2 DIP` 行高跳变；重构 `PasswordRevealFocusTracker` 仅在密码框自身聚焦时无缝切换，不再对 `NameBox` 等无关控件强制还焦或粘滞。
7. **语言选项文案**：移除 `(zh-Hans)` / `(en)` 括号后缀，改为 `简体中文` / `English`。

## 验证结果

- `tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`：**ALL PASS**（全部原生与托管构建 0 警告 0 错误）
  - `HelloZip.Engine.Tests`：**174 passed, 0 failed**
  - `HelloZip.Core.Tests`：**66 passed, 0 failed**
  - `HelloZip.Tests`：**122 passed, 0 failed**
  - `HelloZip.Cli.Tests`：**36 passed, 0 failed**
  - `HelloZip.ShellExtension.Tests`：**9 passed, 0 failed**
  - `%TEMP%` 残留审计：`new entries=0, removed pre-existing entries=0`
- 打包脚本：`tools\Package-HelloZip.ps1 -Clean`（完成后校验 `SHA256SUMS.txt` 与单文件 `.sha256`）

## 已知限制 / 未执行项

- 本次未执行 `git push`、未上传 GitHub Release、未执行真实证书签名。
- 按用户要求未运行可见 GUI 自检（`-SkipWpfSmoke`）。
- 未重新执行真实 MSI/Burn 安装卸载闭环（`Test-InstallFlow.ps1`）与 32pt `SettingsWindow`（R9-F1）全量复验；Windows `UserChoice` 锁定的格式（如 `.zip`、`.cab`）仍需用户在「打开系统设置」中手动确认一次。
