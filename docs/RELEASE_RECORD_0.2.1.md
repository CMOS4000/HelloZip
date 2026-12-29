# HelloZip 0.2.1 发布验收记录（Release Record）

> 本文件为 R8-D7 发布准备草稿；完整门禁、打包产物哈希与未执行项在 R8-D7 执行后回填。尚未合并 `main`、未打 Tag、未 push、未发布。

- **适用版本**：`0.2.1`（上一版本 `0.2.0`，记录见 [RELEASE_RECORD_0.2.0.md](RELEASE_RECORD_0.2.0.md)）
- **代码基线**：分支 `work/r6-stability`，起点 `4315e815bacd43b86eba87f5fffa38e98cd0e483`（R8-D6），版本提交 `8ae678c`
- **发布形态**：便携 ZIP、框架依赖版 MSI/Setup EXE、自包含 MSI/Setup EXE、两份 payload 清单、逐产物 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`（计划为未签名披露）
- **记录日期**：2026-12-29（Asia/Shanghai，+08:00）

## 1. 本次变更范围

0.2.1 汇总 `main@7cf845c` 之后的未发布开发线成果（R6、R7、R8），完整条目见 [CHANGELOG.md](../CHANGELOG.md) 顶部 `0.2.1 (2026-12-29)` 章节。R8 收口修复包括：

1. R8-D1：32pt 主窗启动崩溃（`FitColumnsToViewport` 全部 `Math.Clamp` 保证 `min ≤ max`）。
2. R8-D2：`%TEMP%` 不可写时光标构造失败导致便携只读降级启动崩溃（系统光标兜底）。
3. R8-D3：Engine A3 并发用例定性为测试时序 flaky 并隔离出日常门禁（`--include-flaky` 保留独立回归）。
4. R8-D4：32pt `HashWindow` 结果区塌陷与 `CreateArchiveWindow` 表头/行/下拉框裁切重叠。
5. R8-D5：三窗密码显隐切换焦点滞留复选框。
6. R8-D6：三处窗口构造签名改 `Window?`、F6 核实已修、F7 退出码契约注释、F8 `--paths-file` 截断边界文档、CHANGELOG/ROADMAP 修正。
7. R8-D7：版本升至 `0.2.1` / `0.2.1.0`；本发布记录与清单草稿；完整 Clean Verify、fuzz 三模式、打包与可复现核验（结果待回填）。

## 2. 验收门禁与证据（待回填）

- 完整 Clean Verify（含可见 WPF 自检）：待执行
- 默认 fuzz 三模式：待执行
- `Package-HelloZip.ps1 -Clean` 与 SHA-256 核对：待执行
- `Test-ReproducibleBuild.ps1`：待执行

## 3. 产物与 SHA-256（待回填）

## 4. 未执行 / 未关闭项（不得标记 PASS）

- R8-G1 整轮实机复验未执行；6–32pt 全窗口（含 `SettingsWindow`/`PasswordBookWindow`）无截断/无重叠尚未整体达成。
- 真实读屏（Narrator/NVDA）、混合 DPI/真实拔屏、真实安装/卸载（`Test-InstallFlow.ps1`）、受信任证书签名、Explorer 菜单实机确认等发布清单项目未执行。
- REL-02 许可/法务 gate 未关闭。
- 未合并 `main`、未打 Tag、未 push、未发布。

## 5. 发布说明

本记录对应 `work/r6-stability` 上的 0.2.1 发布准备；正式发布须在最终干净提交与 `v0.2.1` 标签上复核并完成上述未执行项（见 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md)）。
