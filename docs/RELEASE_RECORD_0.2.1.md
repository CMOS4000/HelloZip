# HelloZip 0.2.1 发布验收记录（Release Record）

- **适用版本**：`0.2.1`（上一版本 `0.2.0`，记录见 [RELEASE_RECORD_0.2.0.md](RELEASE_RECORD_0.2.0.md)）
- **记录日期**：2026-12-29（Asia/Shanghai，+08:00；发布日如不同请由维护者调整 CHANGELOG 标题日期）
- **代码基线**：分支 `work/r6-stability`，起点 `4315e815bacd43b86eba87f5fffa38e98cd0e483`（R8-D6）
- **版本与文档提交**：
  - `8ae678c60a137e588032599c51239aec84564e21` — 升版 `Directory.Build.props` 五处字段到 `0.2.1` / `0.2.1.0`
  - `3f956e2` — CHANGELOG 定版与 ROADMAP §1.1 更新
  - `b62be76` — README/README.en 对齐
  - `3ab10ea0299852db862b1fdde001f30fdc4cbeee` — 发布记录与清单草稿（`SIGNING.txt` 记录的打包源提交）
  - 本记录回填/R8-D7 报告为后续文档提交（仅文档，不改变产品源码）
- **发布形态**：便携 ZIP、框架依赖版 MSI/Setup EXE、自包含 MSI/Setup EXE、两份 payload 清单、逐产物 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`（未签名披露）
- **当前状态**：**发布准备完成；未合并 `main`、未打 Tag、未 push、未发布；本记录为发布准备草稿，不是最终发布验收。** 打包时 `SIGNING.txt` 记录 `source commit 3ab10ea...; working tree dirty`，原因是工作区按本地约定保留两份未跟踪根规约 `AGENTS.md`/`HELLOZIP_PLANNER.KEEP.md`（不入产品提交）；该产物**不得直接作为正式发布包**，正式发布须在无本地规约文件的干净检出/最终标签提交上重建并复核哈希。

## 1. 本次变更范围

0.2.1 汇总 `main@7cf845c` 之后的开发线成果（R6、R7、R8），完整条目见 [CHANGELOG.md](../CHANGELOG.md) 顶部 `0.2.1 (2026-12-29)` 章节。R8 收口修复包括：

1. **R8-D1**：32pt 主窗启动崩溃（`MainWindow.FitColumnsToViewport` 全部 3 处 `Math.Clamp` 保证 `min ≤ max`；6/10/13/32pt × 760/1800 DIP 真控件回归）。
2. **R8-D2**：`%TEMP%` 不可写时光标构造失败导致便携只读降级启动崩溃（`DpiResizeCursor.Create` 兜底系统光标 `Cursors.SizeWE`；保留 `AppColumnResizeCursor` 资源与只读横幅）。
3. **R8-D3**：Engine `[worker] A3 handle-relative: concurrent target appearance is never overwritten` 定性为测试时序 flaky（基线 370 次复跑 2 次 `helper must have observed the staging temp file`，无产品错误）；加严 watcher 握手并标记 Flaky 从日常 runner 跳过，保留 `--include-flaky` 独立回归（连续 30 次通过）；未改产品源码。
4. **R8-D4**：32pt `HashWindow` 结果区塌陷与 `CreateArchiveWindow` 表头/行/下拉框裁切重叠（新增 6/10/13/32pt 布局回归；实机仅窗口截图自验 17 张）。
5. **R8-D5**：三窗 `PasswordEntryDialog`/`CreateArchiveWindow`/`ExtractWindow` 密码显隐切换焦点（实机三窗 × 鼠标/UIA/键盘 33/33）。
6. **R8-D6**：三处窗口构造签名 `Window?`；确认 F6 tar `ustar` 魔数已在偏移 257（`b4395ab` 已修，无代码改动）；F7 `Test-InstallFlow.ps1` 退出码契约注释；F8 `docs/CLI_REFERENCE.md` 补 `--paths-file` 截断边界；CHANGELOG/ROADMAP 修正 R7-G1 结论与 32pt 状态。
7. **R8-D7**：版本升至 `0.2.1` / `0.2.1.0`；CHANGELOG 定版为 `## 0.2.1 (2026-12-29)` 并移除全部“未发布/Unreleased”残留；README/README.en 版本、测试数字、已知限制对齐；ROADMAP §1.1 标注 R8 已修项；本记录与清单草稿；完整 Clean Verify、fuzz 三模式、Clean 打包、SHA-256 与可复现构建核验。

## 2. 构建环境与验证结果

- **环境**：Windows 11 IoT Enterprise LTSC 10.0.26100 x64；.NET SDK `11.0.101`（`global.json` 固定）；MSVC `14.52.37025`（v145）；WiX `5.0.2+aa65968c`；Python 3.14；约 8 逻辑核。
- **升版一致性**：`Directory.Build.props` 五处字段 `0.2.1` / `0.2.1.0`；`installer/Bundle.wxs` 与 `HelloZip.wxs` 继续使用 `$(var.Version)`，无需改版本字面量；`hz --version` 输出 `hz 0.2.1`；`HelloZip.exe` / `hz.exe` 的 `ProductVersion=0.2.1`、`FileVersion=0.2.1.0`；产物文件名均为 `HelloZip-0.2.1-*`。

### 2.1 完整 Clean Verify（不含 `-SkipWpfSmoke`，含可见 WPF 自检）

- **尝试 1（2026-12-29，日志 `night_reports/R8/logs/R8-D7-verify-full.log`）**：全部原生/托管构建 0 警告 0 错误；5 套件全绿；WPF 自检窗口可见、`status=OK`、65 格式/36 编解码器；但在最后的 `%TEMP%` 残留审计中，WPF 自检新建的空目录 `C:\Users\Flashlightning\AppData\Local\Temp\HelloZip.SelfTest` 被计为新增顶层条目（`new entries=1`），脚本以退出码 1 结束。遵守不改工具/产品源码、不清理 `%TEMP%` 的边界，保留该空目录并向任务卡报告；它**是既有 WPF 自检父目录残留行为**，R8-D7 写域不允许修复该工具脚本。
- **尝试 2（日志 `night_reports/R8/logs/R8-D7-verify-full-attempt2.log`）**：以上述空目录预存在为基线，完整 Clean Verify **退出 0**（315 s）：
  - 原生 Engine、ShellExtension 与 Core/HelloZip、CLI、Worker 及全部测试项目构建 **0 warnings / 0 errors**；
  - `HelloZip.Engine.Tests` **174 passed / 0 failed**（另 2 条为 R8-D3 标记的 Flaky SKIP：`[in-process]`/`[worker] A3 handle-relative: concurrent target appearance is never overwritten`；`--include-flaky` 独立回归保留）
  - `HelloZip.Core.Tests` **66 passed / 0 failed**
  - `HelloZip.Tests`（App）**120 passed / 0 failed**
  - `HelloZip.Cli.Tests` **36 passed / 0 failed**
  - `HelloZip.ShellExtension.Tests` **9 passed / 0 failed**
  - 合计 **405 passed / 0 failed**；
  - WPF 自检：`status=OK`、`window_visible=True`、`window_width=900`、`window_height=570`、`abi=3`、`format_count=65`、`method_count=36`、`dialogs_ok=True`、`workflow_ok=True`、`virtual_drag_ok=True`、`screenshot_ok=True`（报告 `artifacts/verify/wpf-self-test-Release.txt`）；
  - `%TEMP%` 审计：`HelloZip*/hz-*` 顶层 dirs=46、files=36、bytes=168035677；**new entries=0, removed pre-existing entries=0**；
  - 结果：`HelloZip verification: ALL PASS (Release, clean full rebuild)`。

> 说明：首次失败与重跑结果均如实保留。`%TEMP%\HelloZip.SelfTest` 是自检留下的空目录（未清理）；该残留审计行为应在后续工具卡中修复或在正式发布前明确接受，R8-D7 未越权修改工具脚本。

### 2.2 默认 fuzz 三模式（`hz.exe` = 0.2.1）

| 模式 | 退出码 | seeds | mutants | anomalies | 耗时 | 日志 |
|---|---:|---|---:|---:|---:|---|
| `--mode t` | 0 | 14/14 | 504 | 0 | 180.5 s | `night_reports/R8/logs/R8-D7-fuzz-t.log` |
| `--mode l` | 0 | 14/14 | 504 | 0 | 166.3 s | `night_reports/R8/logs/R8-D7-fuzz-l.log` |
| `--mode x` | 0 | 14/14 | 504 | 0 | 180.3 s | `night_reports/R8/logs/R8-D7-fuzz-x.log` |

三模式 `FUZZ_RESULT phase=cli-e2e seed=20261226 cases=504 anomalies=0`，默认临时根均已清理（脚本正常退出，无 `KEEP_BASE=`）。

### 2.3 打包（`Package-HelloZip.ps1 -Clean`）

- **尝试 1**：退出 0（389.1 s，日志 `night_reports/R8/logs/R8-D7-package.log`），内部完整 Clean Verify 全绿，生成全部 0.2.1 产物；`SIGNING.txt` 为 `UNSIGNED` 并记录 `source commit 3ab10ea...; working tree dirty`（仅两份本地未跟踪规约文件）。
- **尝试 2（最终产物，日志 `night_reports/R8/logs/R8-D7-package-attempt2.log`）**：因可复现构建脚本会清理 `artifacts/obj`（含生成的 `Payload.wxi`），随后再次运行 `Package-HelloZip.ps1 -Clean` 恢复一致的 `Payload.wxi` 与最终产物；退出 0（416.5 s），内部完整 Clean Verify（含 WPF 自检）全绿；打包后 `Test-InstallerScripts.ps1` 退出 0，`Generated Payload.wxi matches payload manifest`（`R8-D7-installer-scripts-postpackage.log`）。
- 产物生成位置：`artifacts\package\`（不入库）；0.2.0 旧产物保留未动。最终 `SIGNING.txt` 与尝试 1 相同来源状态：`UNSIGNED`；`source commit 3ab10ea...; working tree dirty`；`app ProductVersion 0.2.1`。
- `Get-AuthenticodeSignature` 对两个 MSI 与两个 Setup EXE 均为 `NotSigned`，与 `SIGNING.txt` 的 `UNSIGNED` 披露一致；真实受信任证书签名未执行。

### 2.4 SHA-256 核对（最终产物，`BAD=0`）

`SHA256SUMS.txt` 7 项与 `Get-FileHash` 全部一致；5 个逐产物 `.sha256` 也与对应文件一致（日志 `night_reports/R8/logs/R8-D7-sha256-verify-final.log`）：

| 文件 | 字节数 | SHA-256（`SHA256SUMS.txt`/实际一致） |
|---|---:|---|
| `HelloZip-0.2.1-x64-portable.zip` | 5,057,486 | `aa7a2a76b216ef1e5a1567bfc79dc6bf670fc7180ca586b61d8a86c25bac04e6` |
| `HelloZip-0.2.1-x64.msi` | 5,414,503 | `5063e44c42ad98a0bb81c02fcb326e7d410dbf66d7741e9652f9f197907f5ef6` |
| `HelloZip-0.2.1-x64-setup.exe` | 6,531,915 | `6c7a3f98701f0effcdf5c5e65a19b686818d51c8103a141abab1980fba67946d` |
| `HelloZip-0.2.1-x64-selfcontained.msi` | 55,254,696 | `958415728cf92992856830da870a30ae494addd8cdb22d46df96e7881574467c` |
| `HelloZip-0.2.1-x64-selfcontained-setup.exe` | 55,899,167 | `a3143b10617aede5645ae8ccd8b1dfef77e0844114969e9afae63f0530415529` |
| `HelloZip-0.2.1-x64-manifest.txt` | 5,712 | `efa741001135f2db712b0e8c878da15db38a8ac3637c1d61ea4a5f8266fd8ca6` |
| `HelloZip-0.2.1-x64-selfcontained-manifest.txt` | 45,167 | `ef983d8ebaccb18286c85afdf800691da58530388789caba17ca1b296451fc84` |

> 注：两个 Setup EXE 与框架依赖 MSI 在两次打包之间哈希不同（打包时间戳/容器元数据），以上为**最终一次（attempt 2）**产物；`SHA256SUMS.txt` 与逐产物 `.sha256` 已按最终字节重新核对一致。MSI/Burn 不声明逐字节可复现。

### 2.5 可复现构建（`Test-ReproducibleBuild.ps1`）

- 尝试 1/2：Run 1 在 `HelloZip.Engine` 原生构建的 CL 任务失败（`MSB6001`，`HTTP_PROXY` 与 `http_proxy` 大小写重复环境变量导致 `ProcessStartInfo.EnvironmentVariables` 字典键冲突）；属执行环境问题，未改脚本/源码。
- 尝试 3：仅在子进程移除重复代理环境变量后运行，退出 0（77.3 s），**12/12 关键二进制全部 `MATCH`**（`PASS 12 key artifacts are bit-identical across two consecutive clean builds`）；日志 `night_reports/R8/logs/R8-D7-reproducible-attempt3.log`、`artifacts/verify/reproducible-build.log`。

## 3. 产物与校验（最终，0.2.1）

产物清单同 §2.4；目录 `artifacts\package\` 还包含 `SHA256SUMS.txt`、`SIGNING.txt` 与 5 个 `.sha256` 文件（`HelloZip-0.2.1-*`）。校验命令（README/CLI 文档同款）：在 `artifacts\package` 执行 `Get-FileHash -Algorithm SHA256` 或 `certutil -hashfile` 对比 `SHA256SUMS.txt`。本记录不嵌入二进制产物；产物不入库。

## 4. 未执行 / 未关闭项（不得标记 PASS）

- **R8-G1 整轮实机复验未执行**；**6–32pt 全窗口（含 `SettingsWindow`/`PasswordBookWindow`）无截断/无重叠仍未达成**（R8-D1/D4/D5 仅修复已验证的主窗、HashWindow、CreateArchiveWindow 与密码显隐焦点项）。
- **真实安装/卸载**（`tools\Test-InstallFlow.ps1` 两变体 MSI/Burn 闭环、自包含安装版）**未执行**；0.2.0 的 460 checks PASS 仅为历史记录，不适用于 0.2.1 验收。
- **真实读屏（Narrator/NVDA）播报顺序与语气、Tab 可见焦点渲染/高对比度、混合 DPI/真实拔屏/多屏、Explorer 右键菜单实机可见性、Portable ZIP 解压运行自检、原生 MSVC `/analyze`、进度通知真实体验等**未在 R8-D7 执行；`docs/RELEASE_CHECKLIST.md` 的 1.4、1.8、2.x、3.x、4.4、4.5（历史文档部分）与 4.6 均标未执行/未关闭。
- **受信任证书签名**未执行；当前 `SIGNING.txt` 为 `UNSIGNED`，Release 说明须明确披露未签名并公布 `SHA256SUMS.txt`（README 已有校验步骤）；真实发布前需用受信任证书不带测试开关实跑并核对 `Status=Valid`。
- **REL-02 许可/法务 gate 未关闭**：未取得书面结论或补齐逐组件许可材料，不得宣称许可已完全核实。
- **正式发布操作未做**：未合并 `main`、未打 Tag、未 push、未发布；`SIGNING.txt` 记录源提交 `3ab10ea` 且工作树 dirty（本地未跟踪根规约文件）；正式发布必须在无本地规约文件的干净检出/最终标签提交上重建全部产物并复核哈希、重新记录本记录。
- **已知工具观察**：完整 WPF 自检会在 `%TEMP%` 新建空目录 `HelloZip.SelfTest`，首次完整 Verify 的 `%TEMP%` 残留审计会将其判为新增残留并 exit 1；本次保留该空目录未清理，重跑后审计通过。该工具/自检行为建议后续任务卡修复或由维护者明确接受。

## 5. 发布说明与结论

- 本轮 R8-D7 完成升版、文档定版/对齐、完整 Clean Verify（含可见 WPF 自检，第二次通过）、默认 fuzz 三模式（各 504、0 anomalies）、Clean 打包（最终两次，最终产物已校验）、SHA-256 核对与可复现构建 MATCH。
- **发布决定：暂不发布 / 发布准备草稿**。正式发布前须补齐 §4 的 R8-G1 实机/32pt 全窗口、真实安装卸载、真实读屏/多屏、受信任签名、REL-02、干净最终提交重建与 `docs/RELEASE_CHECKLIST.md` 未执行项，并取得 Tag/push/发布授权。
- 证据日志均位于 `night_reports/R8/logs/R8-D7-*`；WPF 自检报告 `artifacts/verify/wpf-self-test-Release.txt`；可复现日志 `artifacts/verify/reproducible-build.log`；总报告 `night_reports/R8/deepseek_R8-D7_4315e81_session-e5331963.md`。
