# 更新日志 / Changelog

## 未发布 — 审计修复（版本号仍为 0.0.1）

**中文**
- **移除压缩预设**：设置与新建压缩窗口不再提供预设管理/保存；旧预设存储数据与旧设置键（`RememberLastCompressParams`、`LastCompressPreset` 等）不再读取。相关窗口、Core 存储、测试、文档、来源说明与便携版 README 一起清理或标注为已移除。
- **删除源文件默认送回收站**：“压缩后删除源文件”默认使用 Windows 回收站（`DeleteSourceToRecycleBin` 默认开启）；只有关闭该选项才永久删除，界面会明确标注“永久删除”并在确认按钮上如实显示动作。删除/回收失败或按策略跳过时会报告，不再一律显示成功；追加到已有归档时不删除源文件。
- **路径与解压安全**：Smart Extract 由归档名派生的子目录经文件名校验和根目录包含性检查，`...zip`/`...7z` 等产生的 `.`/`..` 名称回退为 `Extracted`；原生提取、重命名与校验统一拒绝 `..`、绝对路径/盘符/UNC、Windows 保留设备名、尾点/尾空格、ADS 与通配符条目，并检查文件/子项树冲突；不安全路径保留具体失败原因。
- **原生引擎与文件边界加固**：提取使用句柄相对 I/O，防止提取期间目录被替换为 junction 后写到目标目录之外；创建归档先写唯一临时文件，成功后才发布最终文件名；提取临时文件名改为密码学随机；`FileTreeCopier` 改为句柄相对 I/O；`Zone.Identifier` 传播改在文件提交回调内、原生提取句柄仍保护目标时立即执行，不再等提取完成后按路径补写。
- **其他修复**：7z 的 PPMd/Deflate/Deflate64 不再显示不可用的字典选项；CLI 拒绝 `-d`/`-v` 中的 `;` 与换行，防止选项注入；新建压缩对话框密码恢复掩码输入；单实例管道按用户 SID/会话隔离并校验转发参数；`.tar.zst`/`.tar.gz` 单文件输入会真正生成 tar 层；修复打开归档失败时的会话泄漏、进度窗口完成/关闭竞态、分卷 `...001` 合并默认路径与输入框右键复制粘贴失效，自定义参数非法时给出本地化提示。
- **工具与文档**：`tools/Verify-HelloZip.ps1` 的 x64 检查改用 PE Machine 头（要求 `0x8664`），不再在 PowerShell 7 / .NET 11 下误报，同时保持 Windows PowerShell 5.1 兼容；MSI/Burn 清理组件只删除 `INSTALLFOLDER` 及其产品自有子目录，不再删除共享的 `%LOCALAPPDATA%\Programs`；README、README.en、PROVENANCE、CONTRIBUTING、UI 设计规范、便携/安装 README 文案与本日志同步到修复后行为。

**English**
- **Compression presets removed**: Settings and the create-archive window no longer offer preset management or saving; legacy preset store data and old settings keys (`RememberLastCompressParams`, `LastCompressPreset`, etc.) are no longer read. The related windows, Core store, tests, docs, provenance notes, and portable README were cleaned up or marked as removed.
- **Source deletion now recycles by default**: "Delete source files after compression" uses the Windows Recycle Bin by default (`DeleteSourceToRecycleBin` defaults to on). Permanent deletion happens only after that option is turned off, with explicit "permanently delete" wording and an accurate confirmation button. Failed or skipped deletions are reported instead of always showing success. Sources are not deleted when appending to an existing archive.
- **Path and extraction safety**: Smart Extract validates the subfolder derived from the archive name and checks it stays inside the output root; `.`/`..` names from `...zip`/`...7z` fall back to `Extracted`. Native extraction, rename, and test/verify share one rule set that rejects `..`, absolute/drive/UNC paths, Windows reserved device names, trailing dots/spaces, ADS, and wildcards, and checks file/subtree conflicts. Detailed failure reasons for unsafe paths are preserved.
- **Native engine and file-boundary hardening**: Extraction uses handle-relative I/O so a directory swapped for a junction during extraction cannot redirect writes outside the destination; archive creation writes a unique temporary file first and publishes the final name only after success; extraction temp names are cryptographically random; `FileTreeCopier` now uses handle-relative I/O; `Zone.Identifier` propagation now runs inside the file-commit callback while native extraction handles still protect the destination, instead of a path-based pass after extraction.
- **Other fixes**: 7z PPMd/Deflate/Deflate64 no longer show unusable dictionary options; the CLI rejects `;` and newlines in `-d`/`-v` to prevent option injection; the create-archive password is masked again; the single-instance pipe is scoped by user SID/session and validates forwarded arguments; single-file `.tar.zst`/`.tar.gz` inputs now really produce a tar layer; fixed an archive-session leak on open failure, the progress-window finish/close race, the default merge path for `...001` split volumes, and broken copy/paste in input context menus; invalid custom parameters now get a localized message.
- **Tools and docs**: `tools/Verify-HelloZip.ps1` now reads the PE Machine header (`0x8664`) for its x64 checks, ending false failures on PowerShell 7 / .NET 11 while remaining Windows PowerShell 5.1 compatible; the MSI/Burn cleanup component removes only `INSTALLFOLDER` and its product-owned subdirectories and no longer removes the shared `%LOCALAPPDATA%\Programs`; README, README.en, PROVENANCE, CONTRIBUTING, the UI design guide, and the portable/install README text were updated to match the fixed behavior.

### 第二轮审计修复（2026-12-26）

**中文**
- **不覆盖检查后出现的文件**：解压提交只有在目标事先存在且明确选择覆盖时才替换；默认、跳过、重命名以及并发提取不再覆盖存在性检查之后出现的同名文件，显式覆盖只读普通文件成功（不跟随符号链接）。SFX、普通归档创建与分卷使用非替换发布；分卷先写临时卷，全部完成后先发布 `.002…N`、最后发布 `.001`。
- **Worker 与大归档**：`getEntries` 按 UTF-8 字节预算分批，长文件名 ZIP 不再因响应超过 16 MiB 导致 Worker 异常退出；超限的单个响应只失败该请求，不断开健康连接。
- **命名与重命名**：流格式的目录/多输入单归档输出正确命名为 `.tar.<ext>`（预览/后缀/实际路径一致）；重命名重复与树冲突校验统一路径分隔符和 Unicode 大小写，不再误拒历史冲突归档中的安全无关改名，显式覆盖的 RENAME 目标叶名同样拒绝保留设备名/尾点/尾空格/ADS/通配符。
- **复制、临时目录与 UI**：FileTreeCopier 恢复 UNC、映射网络驱动器与 subst 盘符根目录的源/目标复制；TAR 包装的临时目录不会位于输入树内而被收进归档；单实例客户端校验管道服务端进程属于当前用户 SID，不再向抢注者转发参数；headless 主实例被二次启动激活时不会重放原启动命令；部分删除失败后列表仍刷新，重试确认显示当前剩余数量。
- **测试与发布**：新增 28 项自动化测试（Engine 114 / Core 39 / App 34 / CLI 16 / ShellExtension 9，共 212 项）；已重新生成并核验 Portable ZIP、MSI、Burn Setup 与 `.sha256`。已知限制见 [ROUND2_REPORT.md](ROUND2_REPORT.md)。

**English**
- **No clobbering files that arrive after the check**: extraction only replaces a destination when it existed at the pre-check and overwrite was explicitly chosen. Default, skip, rename, and concurrent extractors no longer overwrite a same-named file that appeared after the check; explicit overwrite of a read-only regular file succeeds without following symbolic links. SFX, ordinary archive creation, and split volumes publish without unauthorized replacement; split volumes are written under temporary names and published as `.002...N` first and `.001` last.
- **Worker and large archives**: `getEntries` chunks by a UTF-8 byte budget, so long-filename ZIPs no longer crash the worker when a response exceeds 16 MiB; a single oversized response fails only that request without dropping a healthy connection.
- **Naming and rename**: stream-format folder/multi-input single archives are correctly named `.tar.<ext>` (badge, preview, and actual path agree); duplicate and tree-conflict checks normalize separators and Unicode case, no longer blocking safe unrelated renames in historically conflicted archives, and overwrite-rename targets reject reserved names/trailing dots or spaces/ADS/wildcards at the raw leaf.
- **Copy, temp directories, and UI**: FileTreeCopier again copies UNC, mapped network drives, and subst roots as source/destination; TAR-wrap temporary directories can no longer be captured as archive members; single-instance clients verify that the pipe server runs under the current user SID; reactivating a headless primary no longer replays its original launch command; partially failed deletions refresh the list and retry confirmations show the current remaining count.
- **Tests and release**: 28 automated tests were added (Engine 114 / Core 39 / App 34 / CLI 16 / ShellExtension 9, 212 total); Portable ZIP, MSI, Burn Setup, and `.sha256` files were rebuilt and verified. Known limitations are listed in [ROUND2_REPORT.md](ROUND2_REPORT.md).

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
