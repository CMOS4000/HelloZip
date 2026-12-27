# HelloZip 发布指南（照着做）

适用版本：`0.1.3`。这是一份最短可执行路径；更完整的版本策略、签名细节与工具链说明见 [RELEASING.md](RELEASING.md)，逐项验收表见 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md)。

> **先看清当前状态**：`v0.1.3` 发布采用**未签名 + `SHA256SUMS.txt` 哈希披露**路线（第 5A 节）；旧工作树里的 `artifacts\package\` 只是本地验证包，不是可直接上传的发布包。每次发布包都必须在提交并打标签后的干净工作树上重新生成。

## 1. 准备环境

- Windows 11 x64；仓库根目录执行以下命令。
- `.NET SDK 11.0.101`、Visual Studio 18 的 MSVC v145（或 `HZ_PLATFORM_TOOLSET=v143`）、Windows SDK `10.0.26100.0`。
- 需要联网时安装固定 WiX（首次打包前）：

  ```powershell
  dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2
  ```

- 可选：Python 3.13 用于模糊测试。

## 2. 提交、打标签、推送

先审阅并提交**所有**源码、脚本、测试和文档改动（包括未跟踪的文档；`artifacts/` 不入库）：

```powershell
git status --short
git add -A
git diff --cached --check
git commit -m "Release HelloZip 0.1.3: third-round hardening"
git tag -a v0.1.3 -m "HelloZip 0.1.3"
git push origin main
git push origin v0.1.3
```

确认工作树干净，并记下发布提交：

```powershell
git status --porcelain
git rev-parse HEAD
```

## 3. 在干净提交上重新验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1
python tools\fuzz_archives.py --mode t
python tools\fuzz_archives.py --mode l
python tools\fuzz_archives.py --mode x
```

验收线：Verify 退出码 0、0 warning / 0 error；自动化测试 **317 passed / 0 failed（251 个用例）**（Engine 148 / Core 61 / App 78 / CLI 22 / ShellExtension 8）；WPF 自检 `status=OK`；三个 fuzz 模式各 `mutants=504`、`anomalies=0`。当前第三轮的实测证据见 [ROUND3_FINAL_REVIEW_2026-12-27.md](archive/ROUND3_FINAL_REVIEW_2026-12-27.md)。

## 4. 从干净提交重建发布包

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean
```

该命令会先重新执行 Clean Verify，再生成到 `artifacts\package\`：

- `HelloZip-0.1.3-x64-portable.zip`
- `HelloZip-0.1.3-x64.msi`、`HelloZip-0.1.3-x64-setup.exe`
- `HelloZip-0.1.3-x64-selfcontained.msi`、`HelloZip-0.1.3-x64-selfcontained-setup.exe`
- 两个安装清单、各产物的 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`

核对 `SIGNING.txt` 首行是 `UNSIGNED`（未签名路线）或受信任的 `SIGNED`（签名路线），并确认其中构建提交等于 `git rev-parse HEAD`、工作树为 clean。逐项复核：

```powershell
Get-Content artifacts\package\SIGNING.txt
Get-Content artifacts\package\SHA256SUMS.txt
Get-FileHash artifacts\package\HelloZip-0.1.3-x64-* -Algorithm SHA256
```

`SHA256SUMS.txt` 应覆盖 ZIP、两个 MSI、两个 Setup EXE 与两个清单（7 项）。**不要复用旧工作树或旧提交生成的包。**

打包完成后、上传前，在本机运行安装流程测试核对最终包（真实安装/卸载本机 HelloZip）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallFlow.ps1
```

验收线：输出 `Install flow PASS (460 checks)`，覆盖框架依赖版/自包含版的 MSI、Burn 安装→同版本重装→卸载，脚本结束时产品已卸载。需要跨版本升级演练时，额外传 `-OldMsiPath <旧版 MSI>`。

## 5. 签名（发布前必须二选一）

- **A. 未签名 + 哈希披露（当前选择）**：可以发布，但必须在 Release 说明和下载页明确写“未做 Authenticode 代码签名”，同时公布 `SHA256SUMS.txt`；SmartScreen 可能提示未知发布者。不要声称已签名。在 Release 说明中附上 README“校验发布产物（SHA-256）”里的校验命令（`Get-FileHash` / `certutil` 与 `SHA256SUMS.txt` 批量比对），并说明校验和与产物发布在同一 Release，只能证明文件未被替换、不能替代发布者身份。
- **B. 用受信任证书签名（推荐正式发布）**：把带代码签名用途的证书装入当前用户证书库（或按签名工具要求配置），取得证书 SHA-1 指纹后执行：

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <证书SHA1指纹> -TimestampServer http://timestamp.digicert.com
  ```

  可选加 `-SignTool "C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\signtool.exe"`。默认要求 `Get-AuthenticodeSignature` 为 `Valid`（受信任链）；任何 `NotTrusted`/`Expired`/`HashMismatch` 都会中止打包。

  **绝不可以用 `-AllowUntrustedTestCertificate` 生成发布包。** 该开关只用于自签测试；它会在 `SIGNING.txt` 标记 `UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE`，产物不得上传。

签名后至少核对：`SIGNING.txt` 列出全部已签/未签文件；两个 Setup 内嵌 MSI 与对应独立 MSI 的 SHA-256 相同；安装目录中项目自有 EXE/DLL 在信任证书的机器上为 `Valid`。证书私钥、PFX 密码不要提交到仓库或贴进日志。

## 6. 创建 GitHub Release

用 GitHub 网页或 `gh` 创建 `v0.1.3` Release，附上第 4 步的 5 个二进制、两个清单、`SHA256SUMS.txt`、`SIGNING.txt`（`.sha256` 也可一并附上）。Release 说明至少包含：

- 版本 `0.1.3` 与 `CHANGELOG.md` 要点；
- 本次发布对应的提交/标签；
- 签名状态（未签名必须明确披露；签名则写证书主体）；
- 用户校验方法（未签名路线必附，可直接复制到 Release 说明）：

  ```powershell
  # 计算单个下载文件的 SHA-256，与 SHA256SUMS.txt 中对应行比对
  Get-FileHash .\HelloZip-0.1.3-x64-setup.exe -Algorithm SHA256
  # 或：certutil -hashfile .\HelloZip-0.1.3-x64-setup.exe SHA256
  ```

  并说明 `SHA256SUMS.txt` 是统一汇总源、与产物发布在同一 Release（用于完整性校验，不替代发布者身份证明），完整批量比对命令见 README 的“校验发布产物（SHA-256）”；
- 已知限制与需要人工确认的环境范围（见第 8 节）；
- 校验和以附件 `SHA256SUMS.txt` 为准。

## 7. 发布后复核

1. 从 Release 下载全部附件到空目录，重算 SHA-256 并与 `SHA256SUMS.txt` 比较。
2. 在干净测试账户或虚拟机运行 `tools\Test-InstallFlow.ps1`（会真实安装/卸载；先确保没有已安装的 HelloZip）。
3. 解压 Portable ZIP，运行 `HelloZip.exe --self-test <报告路径>`，确认 `status=OK`；运行 `hz.exe --version` 确认 `0.1.3`。
4. 记录 Release 链接、发布提交、校验和、签名状态和安装结果。

## 8. 不能靠本机自动验证、发布前仍需人工确认的事项

- **真实受信任证书签名与时间戳**：需要维护者自己的受信任证书。第三轮已用临时自签证书 + `-AllowUntrustedTestCertificate` 演练过整条签名/时间戳/内嵌 MSI 一致性管线（测试证书已删除、测试签名包不保留），但本地自签不能代替受信任证书；请按第 5B 步用真实证书实跑并确认 `Get-AuthenticodeSignature` 为 `Valid`。
- **法律/许可 gate**：LGPL 2.1 §6 的用户替换机制与 `7z*.dll` 固定哈希是否兼容、随包第三方许可材料是否完整，需要法务/维护者书面结论；未关闭前不要宣称“许可已完全核实”。
- **真实桌面与 Explorer**：右键菜单在各 Windows 版本/多显示器/高 DPI 下的可见性、安装版 GUI 人工走查、从旧版本跨版本升级，需按 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) 在真实桌面执行。
- **环境矩阵**：慢盘、UNC/SMB 共享、50,000+ 文件目录、非简体中文/英文系统区域设置。
- **GitHub 托管 runner（已验证）**：`.github/workflows/verify.yml` 的 verify 与 package 已于 2026-12-27 在 GitHub 托管 runner 上实跑成功（verify 与 package 均 `success`，run `52078251348`）；首次运行暴露的两处测试时序问题已修复（见 CHANGELOG）。nightly 已有成功运行记录，后续按每日定时任务继续观察。
