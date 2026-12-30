# HelloZip 0.2.3 发布记录

- **版本**：`0.2.3` / `0.2.3.0`
- **日期**：`2026-12-30`
- **基线**：`136aafda31b6a5c704d066f244952afdb2c900c4`（`main` / `v0.2.2`）
- **功能冻结提交**：`b6421002f7d84f88b02f0941adf28ecd897dd79e`（`feat/phase1-enhancements`，含 Phase 1 Batches 1–3、Theme Phases 0–2、结构拆分、体验与启动优化及 P2-1 ~ P2-7 修复）
- **签名路线**：未签名（`UNSIGNED`）+ `SHA256SUMS.txt` / 单产物 `.sha256` 哈希披露

## 变更摘要

详见 [CHANGELOG.md](../CHANGELOG.md) 的 `0.2.3 (2026-12-30)` 节：
1. **Phase 1 增强（Batches 1–3）**：仅必要格式预设、`Esc` 退出、标题栏完整路径、单根直达浏览、解压后打开文件夹、压缩后自动测试、5 个可选扩展列、压缩排除规则（`StagingDirectoryScope`）、复合 TAR 一次性解压、持久化最近历史、安全 JSON 设置导出/导入、默认压缩保存位置与默认压缩等级。
2. **深色模式与系统高对比度（Theme Phases 0–2）**：`Palette.Light` / `Palette.Dark` / `Palette.HighContrast` 三套对称调色板（97 键）、`DynamicResource` 化、`ThemeService` 实时切换与 DWM 深色标题栏适配。
3. **体验、固实块大小与启动优化**：7z 固实块大小下拉框（13 种算法推荐默认，`Copy` 默认关闭并禁用）、`GridViewScrollViewerStyleKey` 边线移除、英文单行复选框、默认单位 `KB`、统一内联说明、延迟 `WorkerEngine.WarmUp()` 与限时 250 ms 启动预加载。
4. **结构拆分与去重**：拆出 `engine_extract_helpers.h`、`WorkerStderrBuffer.cs`、`WorkerConnection.Lifecycle.cs`、`MainWindow.Commands.Tools.cs`、`MainWindow.FileList.cs`、`CliApplication.Commands.cs` / `Help.cs` 与 `CreateSingleArchiveCore`。
5. **发布前严格审计与 P2-1 ~ P2-7 修复**：`raw=solid=` / `raw=s=` 统一经 `ParseSolidSpec` 校验；排除规则重解析点 fail-closed（兼容中文 `"重解析点"`）；`TempFallback` 复制后清除副本只读位；`SettingsExchange` 拒绝混用斜杠 UNC 并单句柄有界读取；`PreloadStartupDirectory` 修复 CTS 生命周期、非 `Success` 单次枚举与图标预热预算；CLI `hz a -m Copy` 对齐 GUI 非固实默认；高对比度切换重置 `DWMWA_USE_IMMUTABLE_DARK_MODE`。
6. **开窗闪黑修复**：`WindowAppearanceHelper.ApplyChrome` 每次同步设置 `HwndSource.CompositionTarget.BackgroundColor` 为当前调色板 `WindowChromeCaptionColor`（高对比度还原 `SystemColors.WindowColor`），消除 WPF `HwndTarget` 默认 `#000000` 清屏导致的开窗/缩放闪烁。

## 验证摘要

- **无头与压力/模糊测试（功能冻结提交 `b642100` / 审计基线 `ef968a6`）**：
  - `tools\Verify-HelloZip.ps1 -SkipWpfSmoke`：**ALL PASS**（0 警告 0 错误，`%TEMP%` 新增残留 0）
    - `HelloZip.Engine.Tests`：**176 passed, 0 failed**
    - `HelloZip.Core.Tests`：**69 passed, 0 failed**
    - `HelloZip.Tests`：**134 passed, 0 failed**
    - `HelloZip.Cli.Tests`：**36 passed, 0 failed**
    - `HelloZip.ShellExtension.Tests`：**9 passed, 0 failed**
    - 合计：**424 passed, 0 failed**
  - `tools\Invoke-StressSuite.ps1 -NoBuild`：**8 passed, 0 failed**（0 Worker/临时目录残留）
  - `tools\fuzz_archives.py --structured-seeds --seconds 15`（seed `20261230`）：`t`/`l`/`x` 全 0 异常
  - 双固定后端 SHA-256（`7z.dll` ZS 26.05 / `7z-official.dll` official 26.06）与官方 SFX 存根校验通过；`HZ_ABI_VERSION = 3` 未变
- **发版门禁**：本提交上执行完整 `Verify-HelloZip.ps1 -Clean`（含可见 WPF 自检）、前台 GUI 验收与 `Package-HelloZip.ps1 -Clean`，并核对 `SHA256SUMS.txt` 与单文件 `.sha256` 后合入 `main`、创建附注标签 `v0.2.3` 并推送远端；最终实测日志与哈希见本地发布报告。

## 已知限制 / 未执行项

- 采用未签名构建路线（`SIGNING.txt` 标注 `UNSIGNED`），无受信任 Authenticode 证书；LGPL 2.1 法务确认状态沿用此前披露（未核实）。
- 发布前审计记录的 P3 建议项（不影响发版阻断）留待后续版本跟踪。
- 真实屏幕阅读器人工实听、混合 DPI 热拔插多屏与本轮真实 MSI/Burn 覆盖安装闭环未在本版重新执行。
