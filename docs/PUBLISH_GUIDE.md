# HelloZip 发布指南（照着做）

> 适用规则：**所有公开到 GitHub 的版本必须为 `x.x.0`**（以下以目标版 `0.3.0` 为例）。在功能冻结前，每次本地测试或重建只递增末位（如 `0.2.4` → `0.2.5`），**不要推送**。完整策略见 [RELEASING.md](RELEASING.md)，验收表见 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md)。

## 1. 环境准备

- Windows 11 x64；仓库根目录执行。
- `.NET SDK 11.0.101`（`global.json`）、VS 18 / Build Tools MSVC `v145`（或 `HZ_PLATFORM_TOOLSET=v143`）、Windows SDK `10.0.26100.0`。
- 打包 MSI/Setup 前安装固定 WiX 5.0.2（需联网）：

  ```powershell
  dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2
  ```

- 可选：Python 3.x 用于 `tools\fuzz_archives.py`。

## 2. 冻结并准备提交（升版 `0.3.0` 须经用户授权）

1. 确认 `Directory.Build.props` 五处版本字段均为 `0.3.0` / `0.3.0.0`。
2. `CHANGELOG.md` 将 `Unreleased` 定版为 `## 0.3.0 (YYYY-MM-DD)`，新增 `docs/RELEASE_RECORD_0.3.0.md`。
3. 同步 `README.md` / `README.en.md` 版本号、产物文件名、测试数字与已知限制。
4. 确认工作树干净，在 `main` 上提交并打附注标签：

   ```powershell
   git status --short
   git diff --check
   git commit -m "Release HelloZip 0.3.0"
   git tag -a v0.3.0 -m "HelloZip 0.3.0"
   git push origin main
   git push origin v0.3.0
   ```

## 3. 验证门禁

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-StressSuite.ps1 -NoBuild
python tools\fuzz_archives.py --structured-seeds --seconds 15
# 可选（需安装 MSVC x64 ASan 组件；缺少组件会退出 2 且不改默认 Release）：
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Invoke-ASanBuild.ps1 -Seconds 15
```

验收要求：0 warnings / 0 errors、5 个测试套件全部通过（`%TEMP% new entries=0`）、Stress 8/8、fuzz `anomalies=0`、前台 WPF `--self-test` 为 `status=OK`。

## 4. 打包与签名（三选一）

- **A. 未签名（默认披露）**：

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean
  ```

- **B. 个人自签证书（发布者显示为 `HelloZip`，无商业 CA 费用）**：

  1. 首次生成证书（**私钥 `.pfx` 与密码保存在仓库外，脚本绝不自动导入受信任根**）：

     ```powershell
     powershell -NoProfile -ExecutionPolicy Bypass -File tools\New-HelloZipSelfSignedCert.ps1 -ExportPublicCerPath "<仓库外>\HelloZip.cer"
     ```

  2. 按脚本提示备份 `.pfx`，记下输出的 `<THUMBPRINT>`，再执行打包：

     ```powershell
     powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <THUMBPRINT> -AllowUntrustedTestCertificate
     ```

  > 诚实说明：自签证书可在文件“属性 → 数字签名”中显示发布者 **`HelloZip`**，并配合公开的证书指纹与 `.cer` 证明发布连续性与防篡改；但其他用户电脑默认仍显示不受信任且 SmartScreen 仍可能提示警告。

- **C. 商业 CA 受信任代码签名证书**：

  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <THUMBPRINT>
  ```

  （不带 `-AllowUntrustedTestCertificate`，严格要求 `Status=Valid`。）

打包会生成 `HelloZip-0.3.0-x64-portable.zip`、框架依赖/自包含两套 `.msi` 与 `-setup.exe`、两份 manifest、各 `.sha256`、`SHA256SUMS.txt` 与 `SIGNING.txt`。

## 5. 生成 Scoop / Winget 清单与安装闭环复验

```powershell
# 从真实 SHA256SUMS.txt、MSI ProductCode 与 SIGNING.txt 生成清单草稿
powershell -NoProfile -ExecutionPolicy Bypass -File tools\New-PackageManifests.ps1 -Version 0.3.0 -IncludeFrameworkVariant

# 在确认本机未安装 HelloZip 时运行真实安装/升级/卸载闭环：
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallFlow.ps1 -OldMsiPath artifacts\package\HelloZip-0.2.3-x64.msi
```

## 6. 创建 Release 与发布后复核

- 推送 `v0.3.0` 会触发 `.github/workflows/release.yml` 创建 Draft Release，人工核对附件与 `SIGNING.txt` 后再点击发布；或通过 `gh release create` 上传 14 个资产并附上 `SHA256SUMS.txt` 校验命令与签名/未签名披露。
- 发布后从 Release 页面重新下载全部产物核对 SHA-256，运行 `hz.exe --version` 与 Portable 自检确认一致。
