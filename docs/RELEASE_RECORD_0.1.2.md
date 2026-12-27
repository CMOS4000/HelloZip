# HelloZip 0.1.2 发布验收记录（Release Record）

- **适用版本**：`0.1.2`（补丁版本，上一版本 `0.1.1`；完整基线记录见 [RELEASE_RECORD_0.1.1.md](RELEASE_RECORD_0.1.1.md) 与 [RELEASE_RECORD_0.1.0.md](RELEASE_RECORD_0.1.0.md)）
- **验收日期**：2026-12-27
- **代码基线**：`HEAD fae574f` + 未提交工作树（0.1.2 修复：彻底移除压缩参数界面“再次输入密码”字段/校验/资源、增加回归断言、版本号与文档同步；未执行 `git commit` / `tag` / `push`）
- **构建机**：Windows 11 IoT 企业版 LTSC `10.0.26100`（x64）；Intel Core Ultra 5 228V；31.5 GiB RAM
- **工具链**：.NET SDK `11.0.101`、MSVC `PlatformToolset v145`（VS 18）、Windows SDK `10.0.26100.0`、WiX `5.0.2`
- **产物目录**：`artifacts\package\`（`artifacts/` 不入库）

## 1. 本次变更

- **移除确认密码 UI**：`CreateArchiveWindow.xaml` 删除 `ConfirmPasswordRow` / `ConfirmPasswordInput`；`CreateArchiveWindow.xaml.cs` 删除密码同步、`Create.PasswordMismatch` 校验与焦点逻辑，不再在输入密码时动态改变布局；zh-Hans/en `HelloZip.resw` 删除 `Create.ConfirmPassword` 与 `Create.PasswordMismatch`。
- **保持的交互**：密码输入默认掩码不可见；“显示密码”复选框可按需明文核对；密码本下拉/密码本窗口直接填充密码。用户明确要求永久不重新加入确认密码。
- **回归守卫**：`tests\HelloZip.Tests` 的 `Theme and XAML accessibility contracts` 增加静态断言：`CreateArchiveWindow` XAML/代码与双语资源不得再出现确认密码字段、校验或资源键。
- **版本**：`0.1.2`（文件版本 `0.1.2.0`，扩展目录 `shell\0.1.2\`），确保在已安装的 0.1.0/0.1.1 上原地升级生效。

## 2. 验证结果

| 检查 | 结果 |
|---|---|
| `tools\Verify-HelloZip.ps1 -Clean` | ALL PASS；0 警告 0 错误；Engine 148 / Core 51 / App 68 / CLI 22 / ShellExtension 8 = **297 passed / 0 failed（231 个用例）**；WPF 自检 `status=OK`（65 格式 / 36 编解码器） |
| `tools\Test-InstallerScripts.ps1` | PASS（PS5.1 解析、WiX XML、路径/junction 安全、payload 白名单、扩展名/CLSID 对齐） |
| `tools\Package-HelloZip.ps1 -Clean` | 退出码 0；生成 0.1.2 Portable ZIP、框架依赖版/自包含版 MSI 与 Setup EXE、两个安装清单、`.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`；`SHA256SUMS.txt` 7/7 复核一致；`SIGNING.txt` 为 `UNSIGNED` |
| `tools\Test-InstallFlow.ps1` | **460 项检查 PASS**（框架依赖版/自包含版 MSI 与 Burn 安装→校验→同版本重装→卸载、安装后 `--self-test`、新 `ContextMenuHandlers` 注册与旧注册项清除） |
| 0.1.1 → 0.1.2 原地升级 | 先安装 0.1.1 MSI，再安装 `HelloZip-0.1.2-x64.msi`：退出码 0；`hz --version` 输出 `0.1.2`；`shell\` 仅剩 `0.1.2`；`InprocServer32` 指向 `...\shell\0.1.2\HelloZip.ShellExtension.dll`；用户 `Options` 保留；卸载后安装目录移除 |
| 未重复的可选项 | 模糊测试/可复现构建沿用基线（本次仅 WPF 对话框与资源改动，未触及 Engine/Core 解析路径）；ShellExtension 未改动（沿用 0.1.1 `/analyze` 0 告警） |

## 3. 产物明细（2026-12-27 最终打包）

| 文件 | 大小（字节） | SHA-256 |
|---|---:|---|
| `HelloZip-0.1.2-x64-portable.zip` | 4,869,890 | `1b2201fae3526545db08356524ba663555cd9dce38b79bdcc7b61a26f835ff8f` |
| `HelloZip-0.1.2-x64.msi` | 5,352,849 | `be9673ff1e5741b6774873030e8899b1a6b2af2ff308d73f61eabef82591d48b` |
| `HelloZip-0.1.2-x64-setup.exe` | 6,466,983 | `ee8d3678b3324312e982b3a0051854f79168617f9dee93ea3ff7a9dab36c6e3b` |
| `HelloZip-0.1.2-x64-selfcontained.msi` | 55,184,850 | `c816a47fdd686b49ed41f5d2a9fe6358e8e3a214e4b8551f8b4a0f36f8044dbc` |
| `HelloZip-0.1.2-x64-selfcontained-setup.exe` | 55,835,565 | `6050fb0c1e991b5100e9ff28afa82bd14d7a92da15b8211dd4dd2da8e75c2b65` |
| `HelloZip-0.1.2-x64-manifest.txt` | 5,712 | `ac6ec3ad6dafad53c40c2512133de548d3e2daf2335b907dcc538f3ee704b3e0` |
| `HelloZip-0.1.2-x64-selfcontained-manifest.txt` | 45,167 | `b7f9a3c1315d03a98396d8e5d888847362813801be4b4b114a1a35b48b506af5` |

## 4. 发布结论

- ☑ 有条件通过：自动化门禁、打包与校验和、双变体安装/卸载闭环、0.1.1→0.1.2 原地升级全部 PASS。
- 当前产物基于未提交工作树（`HEAD fae574f` + 未提交改动），`ProductVersion` 为 `0.1.2+fae574f...`；最终提交后需按 `docs\RELEASING.md` 重建产物并重新计算校验和。签名、慢盘/UNC 共享等人工项沿用 0.1.1 记录的待确认说明。
