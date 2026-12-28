# HelloZip 0.1.4 发布验收记录（Release Record）

- **适用版本**：`0.1.4`（补丁版本，上一版本 `0.1.3`；上一版记录见 [RELEASE_RECORD_0.1.3.md](RELEASE_RECORD_0.1.3.md)）
- **验收日期**：2026-12-27
- **代码基线**：分支 `fix/v0.1.4-rc`（基于 `main` `a2ff311`），提交范围 `a2ff311..af368d8`（5 个逻辑提交，工作树干净；未改动 `main`，未打标签/推送）
- **构建机**：Windows 11 IoT 企业版 LTSC `10.0.26100`（x64）；Intel Core Ultra 5 228V；31.5 GiB RAM
- **工具链**：.NET SDK `11.0.101`、MSVC `PlatformToolset v145`（VS 18）、Windows SDK `10.0.26100.0`、WiX `5.0.2`
- **产物目录**：`artifacts\package\`（`artifacts/` 不入库）

## 1. 本次变更（fix/v0.1.4-rc 5 项修复）

1. **版本基线与 `.gitignore`**（`fec4a7c`）：`Directory.Build.props` 的 `Version` / `VersionPrefix` / `AssemblyVersion` / `FileVersion` / `InformationalVersion` 统一为 `0.1.4`；`.gitignore` 末尾追加 `night_reports/`、`.screenshots/.tmp/`、`TestResults/`、`*.log` 四条忽略规则。
2. **安装器升级与运行时检查**（`f9e2a3b`）：
   - R-01：新增 `PREVIOUSINSTALLFOLDER` 与 `PinInstallFolderToPrevious` 自定义动作，在 `CostFinalize` 前把 `INSTALLFOLDER` 固定为旧安装目录（包括命令行覆盖 `INSTALLFOLDER=...` 的场景）；升级检测到旧产品时欢迎页跳过 `InstallDirDlg` 直达 `VerifyReadyDlg`，返回路径同步改为回到欢迎页。实测生成 MSI 的序列为 `FindRelatedProducts(25) → AppSearch(50) → PinInstallFolderToPrevious(999) → CostFinalize(1000)`。
   - R-02：`DotNetCompatibilityCheck` 的 `RollForward` 由 `major` 改为 `minor`，与 `net10.0-windows` 默认策略及 `Bundle.wxs` 的 10.x 搜索对齐。
3. **引擎 C20 与 CLI 参数校验**（`554eeda`）：明文守卫仅将 `!isDir && !isEncrypted && size > 0` 判为既有明文，0 字节条目不再阻止加密追加，非空明文文件的写入前拒绝保护保留；CLI 对 `-d`（格式×算法）与 `-l`（格式/算法）不支持组合显式报错并退出码 2，不再静默忽略。既有测试 `HeaderEncryptedMixedArchiveRejected` 更新为 `HeaderEncryptedZeroByteItemAllowsAppend`，与新契约对齐。
4. **英文界面截断与文案本地化**（`2633721`）：新建压缩窗口底部 4 个复选框改为可换行 `WrapPanel`；高级选项的更新方式/加密方式改为纵向标签+下拉布局；设置导航列宽 204→220，删除源文件选项拆为短标签+可换行说明；覆盖窗口头部 `TextBlock` 增加 `TextWrapping="Wrap"`；缩短指定英文 Key 并保持 zh-Hans/en 资源 Key/占位符 1:1 对齐；`MainWindow.Commands.cs` 中硬编码中文 `IOException` 改为本地化资源 `Cmd.OutputInsideInputEach`；`README-PORTABLE.txt` 增加解压到可写目录或使用 `--data-dir` 的显著提醒（使用英文以保证 Windows PowerShell 5.1 无 BOM 解析安全）。
5. **启动减负**（`af368d8`）：`LocalizationService` 改为一次性构造 `ResourceDictionary` 并替换/合入 `MergedDictionaries`，不再逐键写入；`--hash` 使用未预热的惰性引擎，跳过 `WorkerEngine.WarmUp`，不再无谓拉起 Worker。

## 2. 验证结果（fix/v0.1.4-rc 定向验证）

| 检查 | 结果 |
|---|---|
| 原生引擎 Release x64 构建（MSBuild） | 成功，0 警告 0 错误 |
| ShellExtension Release x64 构建（MSBuild） | 成功，0 警告 0 错误 |
| 全部托管项目与 5 个测试项目构建 | 成功，0 警告 0 错误 |
| `tests/HelloZip.Engine.Tests` | **148 passed, 0 failed, 0 skipped**（123765 ms） |
| `tests/HelloZip.Tests` | **78 passed, 0 failed** |
| 额外回归 `tests/HelloZip.Core.Tests` | **61 passed, 0 failed** |
| 额外回归 `tests/HelloZip.Cli.Tests` | **22 passed, 0 failed** |
| 实际 `installer/HelloZip.wxs` WiX 5.0.2 编译 + ICE 校验 | 编译成功；ICE 校验通过（空测试 payload 仅触发预期 ICE71 媒体表告警） |
| `hz.exe 0.1.4` 定向复测（`%TEMP%\HelloZip_FixVerify`） | **27/27 PASS**（C20 正/负向、C40、C41 与 C16/C21 回归对照，临时目录已清理） |

## 3. 打包产物

在干净工作树（纯文档提交之后）执行 `tools\Package-HelloZip.ps1 -Clean` 生成三形态产物：

- `HelloZip-0.1.4-x64-portable.zip`
- `HelloZip-0.1.4-x64.msi`、`HelloZip-0.1.4-x64-setup.exe`
- `HelloZip-0.1.4-x64-selfcontained.msi`、`HelloZip-0.1.4-x64-selfcontained-setup.exe`
- `HelloZip-0.1.4-x64-manifest.txt`、`HelloZip-0.1.4-x64-selfcontained-manifest.txt`
- `SHA256SUMS.txt`、`SIGNING.txt` 与单文件 `*.sha256`

最终产物大小与 SHA-256 以本次 `artifacts\package\SHA256SUMS.txt` 为准（历史过程报告 `night_reports/H_fix_summary.md` 已随工作区整理清理；`night_reports/` 按 `.gitignore` 不入库）。

## 4. 发布结论

- 本次为 `fix/v0.1.4-rc` 分支上的发版前验收记录；尚未执行 `git tag` / `git push` / GitHub Release。
- 发布采用未签名路线（`SIGNING.txt` 标注 `UNSIGNED`）；正式发布前仍需按 `docs\RELEASING.md` 在最终干净提交与 `v0.1.4` 标签上重建产物并复核 `SHA256SUMS.txt`。
- 0.1.3 → 0.1.4 原地升级、`Test-InstallFlow.ps1` 全矩阵与桌面右键菜单实测沿用 0.1.3 验收记录及后续人工验收项。
