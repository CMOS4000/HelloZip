# HelloZip 0.1.3 发布验收记录（Release Record）

> **状态：历史记录 — 上架前审计整改之前，不是当前最终验收。** 本文第 2、3、4 节的 **297/231、Core 51 / App 68、`0.1.3+fae574f` 与旧产物哈希**均为整改前的历史快照，仅作追溯，不代表当前工作树或最终发布包。当前第三轮复审、最终 317/251 验证与最新验证包见 [ROUND3_FINAL_REVIEW_2026-12-27.md](archive/ROUND3_FINAL_REVIEW_2026-12-27.md)；更早的整改与复核见 [PRE_RELEASE_AUDIT_2026-12-27.md](archive/PRE_RELEASE_AUDIT_2026-12-27.md)、[POST_FIX_REVIEW_2026-12-27.md](archive/POST_FIX_REVIEW_2026-12-27.md)。

- **适用版本**：`0.1.3`（补丁版本，上一版本 `0.1.2`；完整基线记录见 [RELEASE_RECORD_0.1.2.md](RELEASE_RECORD_0.1.2.md)、[RELEASE_RECORD_0.1.1.md](RELEASE_RECORD_0.1.1.md) 与 [RELEASE_RECORD_0.1.0.md](RELEASE_RECORD_0.1.0.md)）
- **验收日期**：2026-12-27
- **代码基线**：`HEAD fae574f` + 未提交工作树（0.1.3 修复：右键菜单图标透明通道、首项菜单命令偏移 0 空 `lpVerb` 处理、ShellExtension 回归断言与文档同步；未执行 `git commit` / `tag` / `push`）
- **构建机**：Windows 11 IoT 企业版 LTSC `10.0.26100`（x64）；Intel Core Ultra 5 228V；31.5 GiB RAM
- **工具链**：.NET SDK `11.0.101`、MSVC `PlatformToolset v145`（VS 18）、Windows SDK `10.0.26100.0`、WiX `5.0.2`
- **产物目录**：`artifacts\package\`（`artifacts/` 不入库）

## 1. 本次变更

- **菜单图标透明背景**：`CreateMenuIconBitmap` 改用 `BITMAPINFOHEADER` + `BI_RGB` 32bpp 顶朝下 DIB（替代 `BITMAPV5HEADER` + `BI_BITFIELDS`），`DrawIconEx` 正确写入 alpha 通道；实测 36×36 图标中 1075 个非零 alpha、437 个完全不透明像素、透明角 `0x00000000`，根项与子菜单图标不再出现黑框。
- **“新建压缩包”无响应**：`HelloZipContextMenu::InvokeCommand` 不再把空 `lpVerb` 判为非法——偏移 0 的菜单命令以 `MAKEINTRESOURCEA(0)`（空指针）传递；现在仅拒绝空 `lpCMINVOKECOMMANDINFO`，空 `lpVerb` 按偏移 0 映射到首个可见命令，修复单文件/文件夹层叠菜单首项“新建压缩包”静默失败的问题。
- **测试**：ShellExtension `InvokeValidation` 增加断言：偏移 0 必须被接受并尝试启动同级 `HelloZip.exe`（返回 `HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND)`），避免误拒回归；其余 8 项测试继续通过。
- **版本**：`0.1.3`（文件版本 `0.1.3.0`，扩展目录 `shell\0.1.3\`），确保在已安装的 0.1.0–0.1.2 上原地升级生效。

## 2. 验证结果（历史：整改前，非当前最终验收）

> 以下 297/231、Core 51 / App 68、460 项安装检查等均为**整改前**的历史验证数据，不得当作当前测试计数或最终验收结论；当前验证以主审最新报告为准。

| 检查 | 结果 |
|---|---|
| `tools\Verify-HelloZip.ps1 -Clean` | ALL PASS；0 警告 0 错误；Engine 148 / Core 51 / App 68 / CLI 22 / ShellExtension 8 = **297 passed / 0 failed（231 个用例）**；WPF 自检 `status=OK`（65 格式 / 36 编解码器） |
| `tools\Test-InstallerScripts.ps1` | PASS |
| `tools\Package-HelloZip.ps1 -Clean` | 退出码 0；生成 0.1.3 Portable ZIP、框架依赖版/自包含版 MSI 与 Setup EXE、两个安装清单、`.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`；`SHA256SUMS.txt` 7/7 复核一致；`SIGNING.txt` 为 `UNSIGNED` |
| `tools\Test-InstallFlow.ps1` | **460 项检查 PASS**（两变体 MSI/Burn 安装→校验→同版本重装→卸载、安装后 `--self-test`、新注册与旧注册项清除） |
| 0.1.2 → 0.1.3 原地升级 | 先安装 0.1.2 MSI，再安装 `HelloZip-0.1.3-x64.msi`：退出码 0；`hz --version` 输出 `0.1.3`；`shell\` 仅剩 `0.1.3`；`InprocServer32` 指向 `...\shell\0.1.3\HelloZip.ShellExtension.dll`；用户 `Options` 保留；卸载后安装目录移除 |
| 桌面实测（右键 `plain.txt`） | 主菜单与子菜单中 HelloZip 图标透明无黑框；点击“新建压缩包”成功启动已安装 `HelloZip.exe` 并弹出“新建压缩文件”对话框（截图：`artifacts\verify\manual-fix-2026-12-27\menu-icon-transparent-013.png`、`compress-dialog-from-menu-013.png`） |
| 未重复的可选项 | 模糊测试/可复现构建沿用基线（本次仅 ShellExtension 图标位图与 `InvokeCommand` 参数处理改动，未触及 Engine/Core 解析路径） |

## 3. 产物明细（历史：整改前旧工作树产物，不是最终发布包）

> 以下是整改前旧工作树（`HEAD fae574f` + 未提交改动）的旧产物哈希与大小，仅作历史证据；与当前 `artifacts\package` 或最终发布包无关，严禁复用或当作最终校验值。

| 文件 | 大小（字节） | SHA-256 |
|---|---:|---|
| `HelloZip-0.1.3-x64-portable.zip` | 4,869,911 | `cfcefa5aff8f73da0cb9d0c8ebc066be0057bd112b71e1530dbec66b3b52f155` |
| `HelloZip-0.1.3-x64.msi` | 5,352,849 | `77e74c714fbace3247d13d7c90c6574ac04db8be659b2135589190e1dcc5a4d3` |
| `HelloZip-0.1.3-x64-setup.exe` | 6,467,505 | `26ea3876adf4ccb7af01f6b2ea08c842ee3455f5dd8bff919fa5e19c7f6594de` |
| `HelloZip-0.1.3-x64-selfcontained.msi` | 55,201,234 | `b9f10f7f78097c1ac376e63741203c43e4069dbf9462263f712bcee39c9c4b45` |
| `HelloZip-0.1.3-x64-selfcontained-setup.exe` | 55,843,287 | `9e48c6f0884c36f34f15d30025658e6c22992737b7854cedeb30192775384b9d` |
| `HelloZip-0.1.3-x64-manifest.txt` | 5,712 | `32011f59345fadd8269128dcf9acd1d846595a3e96b209dfca79108831d32eff` |
| `HelloZip-0.1.3-x64-selfcontained-manifest.txt` | 45,167 | `8636f01fc3f51875da9bb689e15dee2a5074f4273cef782c49f34986e4d13c46` |

## 4. 发布结论（历史：仅针对整改前快照）

- ☑ 有条件通过：自动化门禁、打包与校验和、双变体安装/卸载闭环、0.1.2→0.1.3 原地升级与桌面右键菜单图标/新建压缩包实测全部 PASS。
- 当前产物基于未提交工作树（`HEAD fae574f` + 未提交改动），`ProductVersion` 为 `0.1.3+fae574f...`；最终提交后需按 `docs\RELEASING.md` 重建产物并重新计算校验和。签名、慢盘/UNC 共享等人工项沿用 0.1.1/0.1.2 记录的待确认说明。

> **上架前审计整改补记（发布工程/文档/CLI 范围，非重新验收）**：本记录第 3 节的清单与哈希对应审计整改**之前**的旧工作树产物，仅作历史证据，不得作为最终发布包复用。整改后 `Directory.Build.props` 设置 `IncludeSourceRevisionInInformationalVersion=false`，应用/CLI 的 `ProductVersion` 固定为 `0.1.3`（不再附加旧提交或脏工作树的 `+<sha>`）；`Package-HelloZip.ps1` 对脏工作树只警告并在 `SIGNING.txt` 记录 `working tree dirty`，发布仍必须在最终干净提交与 `v0.1.3` 标签上重建。当前整改与复验结果见 [PRE_RELEASE_AUDIT_2026-12-27.md](archive/PRE_RELEASE_AUDIT_2026-12-27.md)、[POST_FIX_REVIEW_2026-12-27.md](archive/POST_FIX_REVIEW_2026-12-27.md) 及后续主审报告；本文件不预判。
