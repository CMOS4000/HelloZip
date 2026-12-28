# HelloZip 发布流程与版本策略（Releasing）

本文档说明从提交到发布的步骤、版本号规则与发布包重建要求。想直接照做可先看最短路径 [PUBLISH_GUIDE.md](PUBLISH_GUIDE.md)；发布前的人工/半自动验收按 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) 执行；工具链版本见 [CONTRIBUTING.md](../CONTRIBUTING.md)。

## 1. 版本策略

- 正式版采用语义化版本 `MAJOR.MINOR.PATCH`（如 `0.1.0`、`0.2.0`、`1.0.0`）。
- 版本号的唯一权威源是 `Directory.Build.props` 中的 `<Version>`（同时设置 `VersionPrefix`/`AssemblyVersion`/`FileVersion`/`InformationalVersion`）；`tools\Test-InstallerScripts.ps1` 以该值为单一事实扫描 README/README.en、CHANGELOG、当前版本发布记录是否存在与安装器源码/文档约定，防止版本漂移。`tools\Package-HelloZip.ps1` 会拒绝与 `Directory.Build.props` 不一致的 `-Version`，并要求 `HelloZip.exe`/`hz.exe` 的 ProductVersion **严格等于** `<Version>`。`Directory.Build.props` 设置 `IncludeSourceRevisionInInformationalVersion=false`：ProductVersion 不再自动附加 `+<git sha>`，因此未提交/旧提交的构建不会显示误导的提交标识；来源追溯依靠干净提交/标签、`SIGNING.txt` 记录的构建提交与工作树状态以及校验和。
- 安装器版本来自同一版本号：`Build-HelloZipInstallers.ps1` 以 `-d Version=<ver>` 传给 WiX MSI 与 Burn Bundle；`hz --version` 输出与程序集版本一致。
- 预发布约定使用 `-preview.N` 后缀。**当前限制**：`tools\Package-HelloZip.ps1` 与 `tools\Build-HelloZipInstallers.ps1` 仅接受三段数字版本（`^\d+\.\d+\.\d+$`），使用 `-preview.N` 前需先扩展两处版本校验、WiX `Version` 字段与 README 说明；在此之前预发布候选使用三段版本号并通过 git tag（如 `v0.1.0-rc.1` 仅作标签，不改包内版本）标识。
- 发布标签使用附注标签：`git tag -a v<version> -m "HelloZip <version>"`；打标签与推送属于显式操作，需用户明确授权。

## 2. 发布前检查（按顺序执行）

1. **提交状态**：确认工作树干净（`git status`），全部源码、脚本与文档（包括此前未跟踪的文件）已提交；记录本次发布的提交哈希。`Package-HelloZip.ps1` 在工作树脏时只发警告并在 `SIGNING.txt` 标记 `working tree dirty`、不阻断审计/实验打包；**这类产物不是发布包**，发布必须在最终干净提交上重建并复核。`artifacts\obj\installer\Payload.wxi` 是每次构建重新生成的被忽略文件，不随提交。
2. **CHANGELOG 定版**：将 `CHANGELOG.md` 顶部“未发布”章节改为 `## <version>（YYYY-MM-DD）` 并去掉“未发布”字样；确认 README / README.en 的版本号、测试数字、已知限制与 CHANGELOG 一致。
3. **Clean 全量验证**：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
   ```

   要求：原生与托管 0 警告 0 错误；5 个测试套件全部通过。0.2.0 RC 工作树已实测 **367 passed / 0 failed**：Engine 168（in-process + worker）/ Core 62 / App 101 / CLI 27 / ShellExtension 9；`Verify-HelloZip.ps1` 的 `MinimumPassed` 下限守卫保持 148/61/78/22/8（实际通过数不得低于该下限）。WPF `--self-test` 为 `status=OK`（`window_visible`/`dialogs_ok`/`workflow_ok`/`abi=3`/`screenshot_ok` 均通过）。最终数字以收口后的 Clean Verify 记录为准。也可由 CI 的 `.github/workflows/verify.yml` 执行（PR 任务跳过 WPF 自检，夜间任务包含完整自检）。
4. **模糊测试**：

   ```powershell
   python tools\fuzz_archives.py --mode t
   python tools\fuzz_archives.py --mode l
   python tools\fuzz_archives.py --mode x
   # 可选加量：$env:HZ_FUZZ_PER_SEED = '144'; python tools\fuzz_archives.py --mode t
   ```

   要求：每种模式均为 `seeds=14 expected=14`、`mutants>0`、`anomalies=0`、退出码 0；`--mode l` 校验 rc=0 时 stdout 为合法 JSON；`--mode x` 在独立临时目录解压并强制限制目录大小、文件数与超时（可用 `HZ_FUZZ_TIMEOUT`/`HZ_FUZZ_MAX_EXTRACT_BYTES`/`HZ_FUZZ_MAX_EXTRACT_FILES` 调整）。CI 夜间任务运行 `--mode t`、`--mode l` 与 `--mode x`（`HZ_FUZZ_PER_SEED=72`）。
5. **发布验收清单**：按 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) 逐项执行并记录实际结果与 PASS/FAIL；所有 FAIL 必须有明确处理结论（修复、接受或阻塞发布），并确认没有未关闭的 P0/P1/P2。安装链路可运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallFlow.ps1`（本地真实安装→校验→同版本重装→卸载闭环，覆盖框架依赖版与自包含版的 MSI 与 Burn，按需运行、不在 Verify 默认门禁）。
6. **重建发布包**（见第 3 节）：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean
   ```

   该脚本先运行 `Verify-HelloZip.ps1 -Clean`，再生成 Portable ZIP 并调用 `Build-HelloZipInstallers.ps1` 依次生成框架依赖版与自包含版（`--self-contained` 发布 App/CLI/Worker 并合并 payload）的 MSI 与 Burn Setup EXE；脚本内部把 `Payload.wxi` 生成到 `artifacts\obj\installer\` 并以 `-i` 传给 WiX（不写 `installer\`、不改任何被跟踪文件），执行 MSI ICE 校验、“Burn 内嵌 MSI 与产物一致”自检、自包含运行时文件/`includedFrameworks` 校验与固定哈希复核，并为每个产物写入 `*.sha256`。
7. **校验和与签名**：

   - 核对 `artifacts\package\` 下 `HelloZip-<ver>-x64-portable.zip`、`HelloZip-<ver>-x64.msi`、`HelloZip-<ver>-x64-setup.exe`、`HelloZip-<ver>-x64-selfcontained.msi`、`HelloZip-<ver>-x64-selfcontained-setup.exe`、`HelloZip-<ver>-x64-manifest.txt`、`HelloZip-<ver>-x64-selfcontained-manifest.txt`、`SHA256SUMS.txt`、`SIGNING.txt` 及对应 `.sha256` 文件；`SHA256SUMS.txt` 为统一汇总源（覆盖 ZIP、两个 MSI、两个 Setup EXE 与两个安装清单），逐个用 `Get-FileHash -Algorithm SHA256` 复核。
   - 默认不签名（当前发布路线）：`SIGNING.txt` 标注 `UNSIGNED`，用 `Get-AuthenticodeSignature` 确认状态并在发布说明中明确披露“未签名”，同时公布 `SHA256SUMS.txt`，并附上用户校验步骤（`Get-FileHash` / `certutil` 对比 `SHA256SUMS.txt`，批量命令见 README“校验发布产物（SHA-256）”）。
   - 需要签名时执行 `tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <SHA-1> [-SignTool <signtool.exe>] [-TimestampServer <url>]`。脚本对便携 staging 以及框架依赖/自包含两个安装器 staging（在写 manifest 前）统一签名同一批项目自有二进制：`HelloZip.exe`/`HelloZip.dll`/`HelloZip.Core.dll`/`hz.exe`/`hz.dll`/`HelloZip.Worker.exe`/`HelloZip.Worker.dll`/`engine\HelloZip.Engine.dll`，安装器 payload 另有 `shell\<version>\HelloZip.ShellExtension.dll`。`Build-HelloZipInstallers.ps1` 先签临时 MSI，再把该已签 MSI 嵌入 Burn 并签 Setup EXE（engine detach → 签名 → reattach → 签 bundle），因此 Setup 内嵌 MSI 与独立 MSI 字节相同；Package 只校验四个容器的签名，**不会二次签 MSI**。`SIGNING.txt` 逐形态列出已签/未签文件：第三方 `engine\7z.dll`/`7z-official.dll`/`7z.sfx`/`7zCon.sfx`、自包含运行时文件、便携 ZIP 容器、清单/校验文本不在本证书签名范围；同时记录证书指纹、SHA-256 摘要、RFC 3161 时间戳服务器、构建提交与工作树状态。随后从最终字节重算 `.sha256` 与 `SHA256SUMS.txt`。**第三轮已用临时自签测试证书 + `-AllowUntrustedTestCertificate` 实跑**：4 个容器与便携 ZIP 内 8 个项目二进制均显示预期 `UnknownError`、指纹一致且带时间戳，`SIGNING.txt` 标记 `UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE`，签名前后 Burn 提取均确认内嵌签名 MSI 与独立 MSI SHA-256 相同；测试后已恢复未签名验证包并删除测试证书。**真实受信任证书与受信任链 `Valid` 仍未实跑**；发布前必须用自己的受信任发布证书不带测试开关实跑一次，核对 `Get-AuthenticodeSignature` 为 `Valid`、内嵌 MSI 哈希一致、`SIGNING.txt` 与实际签名状态逐项一致。绝不把证书/密码写入仓库或日志。
   - 签名信任为严格模式：默认每个签名必须是 `Status=Valid`（受信任证书链 + 文件哈希匹配 + 证书在有效期内），`HashMismatch`/`NotTrusted`/`Expired` 等一律失败并终止打包。仅自签测试证书可显式传 `-AllowUntrustedTestCertificate`（同时贯穿 Package/Build/Common），该模式只接受 `NotTrusted`/`UnknownError`，`SIGNING.txt` 首行会标记 `SIGNED WITH UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE` 并写明未受信；**正常发布不得使用该开关**，真实发布必须不带该开关通过 `Status=Valid` 校验。测试证书开关已实跑；默认的受信任 `Valid` 路径仍需用真实发布证书验证。

8. **打标签与发布**：在最终提交上创建附注标签并推送（需用户明确授权）；在托管平台创建 Release，附产物与校验和，并链接 CHANGELOG 与已知限制。`artifacts/` 不入库。
9. **发布后复核**：从 Release 下载产物重新计算 SHA-256 与发布值比对；记录发布验收清单到发布记录/附件。

## 3. 发布包重建要求

- **`artifacts/` 不入库**（`.gitignore` 已忽略 `artifacts/`、`.wix/`、`tools/.tools/`、`tools/cache/`）。任何源码、资源、安装定义或打包脚本改动后，必须重新执行 Clean Verify 并重建全部产物；不得复用旧构建的 ZIP/MSI/Setup。
- **最终提交后重建**：发布产物必须来自发布标签对应的干净工作树；若打标签后有任何改动，删除旧产物并重新执行第 2 节全部步骤。
- **工具链固定**：构建机需满足 `global.json`（.NET SDK `11.0.101`，`rollForward=latestFeature`）、MSVC `PlatformToolset v145`（或 `HZ_PLATFORM_TOOLSET=v143`）、Windows SDK `10.0.26100.0`、WiX `5.0.2` 及 UI/Netfx/BootstrapperApplications 三个扩展 `5.0.2`（`Build-HelloZipInstallers.ps1` 校验版本、包哈希与扩展 DLL 哈希）。干净检出首次打包前先安装（**需要联网访问 NuGet**；仅生成 MSI/Burn 时需要 WiX，只跑 Verify 不需要）：

  ```powershell
  dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
  & tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2
  & tools\.tools\wix\wix.exe extension list
  ```

  `tools\.tools\wix` 与 `.wix\extensions` 均被 `.gitignore` 忽略。离线/CI 可在联网机器执行上述命令后原样携带这两个目录，或使用相同版本/哈希的 NuGet 缓存；缓存缺失时脚本会尝试自动 `wix extension add`（仍需联网），哈希不匹配则失败。
- **可验证性**：记录构建机环境（OS、SDK、MSVC、WiX 版本）、提交哈希、测试/自检报告与校验和；`artifacts\verify\` 下的日志与 WPF 自检报告作为发布证据归档。
- **单流程打包，不支持并发**：生成 include 固定写到 `artifacts\obj\installer\Payload.wxi`，两个变体与临时输出也在同一 `artifacts\package` / `artifacts\obj` 下约定命名；**不要并发运行多个 `Package-HelloZip.ps1` / `Build-HelloZipInstallers.ps1` 实例**，也不要在打包进行中手动改写该生成 include。`Verify-HelloZip.ps1 -Clean` 清 `artifacts\obj` 时会保留 `artifacts\obj\installer\Payload.wxi`，使已存在的当前版本 payload 清单仍能通过 `Test-InstallerScripts.ps1` 的打包后一致性检查；`Package-HelloZip.ps1 -Clean` 会先移除当前版本的两个旧 payload 清单，再进入 Verify 并整体重新生成清单与 include，因此即使 `artifacts\obj` 已被删除也可直接从 `Package-HelloZip.ps1 -Clean` 恢复。若清单存在而生成 include 缺失（例如手动删除 include 后单独运行 Verify），`Test-InstallerScripts.ps1` 直接失败且提示上述恢复命令；只有尚无当前版本清单的首次独立 Verify 才跳过该检查。
- **可复现构建与静态分析（发布前可选复核）**：运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1` 比较连续两次 Clean 构建的关键二进制 SHA-256；按 [STATIC_ANALYSIS.md](STATIC_ANALYSIS.md) 对原生项目运行 MSVC `/analyze`。两者不加入 Verify 默认门禁，但发布记录应记录结果；不声称 MSI/Burn、PDB 或签名后的产物逐字节一致。
- **当前已知未自动化/未实测项**：真实受信任证书签名打包（自签测试证书的时间戳与 Setup 内嵌 MSI 一致性流程已在第三轮实跑；受信任链 `Valid` 与真实发布证书未实跑）、Explorer 右键菜单在更多系统上的可见性、安装版 GUI 人工走查、慢盘/UNC 共享与更早版本跨版本升级需按 `RELEASE_CHECKLIST.md` 人工确认；MSI/Burn 安装卸载闭环已由 `tools\Test-InstallFlow.ps1` 自动化覆盖（含自包含变体）。`fuzz_archives.py` 默认清理临时根，`HZ_FUZZ_KEEP=1` 才保留。CI 的 `package` 任务已经在工作流中定义并会在 push/PR 执行固定 WiX 安装、真实打包与打包后 `Test-InstallerScripts.ps1` 校验，但**尚未在 GitHub 托管 runner 上实际运行验证**（需提交推送后观察并记录）。REL-02 的 LGPL 用户替换/兼容性结论与随包逐组件许可材料仍需法务与维护者处理，本文件不构成法律意见。

## 4. 相关文档与脚本

- 验证门禁：`tools\Verify-HelloZip.ps1`、`tools\Test-InstallerScripts.ps1`、`.github/workflows/verify.yml`
- 打包与安装器：`tools\Package-HelloZip.ps1`（参数 `-Version`、`-Clean`、可选 `-CertificateThumbprint`/`-SignTool`/`-TimestampServer`）、`tools\Build-HelloZipInstallers.ps1`（参数 `-Version`、`-PayloadDir`、`-OutputDirectory`、可选 `-WixPath`/`-IconFile`/`-SelfContained` 及签名参数 `-CertificateThumbprint`/`-SignTool`/`-TimestampServer`）、`installer\HelloZip.wxs`、`installer\Bundle.wxs`、`installer\Registry.wxi`（`Payload.wxi` 由构建生成到 `artifacts\obj\installer\`，不在 `installer\` 中）
- 验收与限制：`docs\PUBLISH_GUIDE.md`（照着做的发布步骤）、`docs\archive\ROUND3_FINAL_REVIEW_2026-12-27.md`（第三轮复审与最终验证记录）、`docs\RELEASE_CHECKLIST.md`、`docs\RELEASE_RECORD_0.1.3.md` / `0.1.2.md` / `0.1.1.md` / `0.1.0.md`（历史验收记录）、`docs\archive\PRE_RELEASE_REVIEW.md`（早期发布前审阅与整改记录）、`README.md` 的“已知限制”、`CHANGELOG.md`
