# HelloZip 发布流程与版本策略（Releasing）

本文档说明从提交到发布的步骤、版本号规则与发布包重建要求。发布前的人工/半自动验收按 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) 执行；工具链版本见 [CONTRIBUTING.md](../CONTRIBUTING.md)。

## 1. 版本策略

- 正式版采用语义化版本 `MAJOR.MINOR.PATCH`（如 `0.1.0`、`0.2.0`、`1.0.0`）。
- 版本号的唯一权威源是 `Directory.Build.props` 中的 `<Version>`（同时设置 `VersionPrefix`/`AssemblyVersion`/`FileVersion`/`InformationalVersion`）；`tools\Package-HelloZip.ps1` 会拒绝与 `Directory.Build.props` 不一致的 `-Version`，并校验 `HelloZip.exe`/`hz.exe` 的 ProductVersion。
- 安装器版本来自同一版本号：`Build-HelloZipInstallers.ps1` 以 `-d Version=<ver>` 传给 WiX MSI 与 Burn Bundle；`hz --version` 输出与程序集版本一致。
- 预发布约定使用 `-preview.N` 后缀。**当前限制**：`tools\Package-HelloZip.ps1` 与 `tools\Build-HelloZipInstallers.ps1` 仅接受三段数字版本（`^\d+\.\d+\.\d+$`），使用 `-preview.N` 前需先扩展两处版本校验、WiX `Version` 字段与 README 说明；在此之前预发布候选使用三段版本号并通过 git tag（如 `v0.1.0-rc.1` 仅作标签，不改包内版本）标识。
- 发布标签使用附注标签：`git tag -a v<version> -m "HelloZip <version>"`；打标签与推送属于显式操作，需用户明确授权。

## 2. 发布前检查（按顺序执行）

1. **提交状态**：确认工作树干净（`git status`），全部源码、脚本与文档（包括此前未跟踪的文件）已提交；记录本次发布的提交哈希。
2. **CHANGELOG 定版**：将 `CHANGELOG.md` 顶部“未发布”章节改为 `## <version>（YYYY-MM-DD）` 并去掉“未发布”字样；确认 README / README.en 的版本号、测试数字、已知限制与 CHANGELOG 一致。
3. **Clean 全量验证**：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
   ```

   要求：原生与托管 0 警告 0 错误；5 个测试套件全部通过（阈值见 `Verify-HelloZip.ps1`）；WPF `--self-test` 为 `status=OK`（`window_visible`/`dialogs_ok`/`workflow_ok`/`abi=3`/`screenshot_ok` 均通过）。也可由 CI 的 `.github/workflows/verify.yml` 执行（PR 任务跳过 WPF 自检，夜间任务包含完整自检）。
4. **模糊测试**：

   ```powershell
   python tools\fuzz_archives.py --mode t
   python tools\fuzz_archives.py --mode l
   python tools\fuzz_archives.py --mode x
   # 可选加量：$env:HZ_FUZZ_PER_SEED = '144'; python tools\fuzz_archives.py --mode t
   ```

   要求：每种模式均为 `seeds=14 expected=14`、`mutants>0`、`anomalies=0`、退出码 0；`--mode l` 校验 rc=0 时 stdout 为合法 JSON；`--mode x` 在独立临时目录解压并强制限制目录大小、文件数与超时（可用 `HZ_FUZZ_TIMEOUT`/`HZ_FUZZ_MAX_EXTRACT_BYTES`/`HZ_FUZZ_MAX_EXTRACT_FILES` 调整）。CI 夜间任务运行 `--mode t` 与 `--mode l`（`HZ_FUZZ_PER_SEED=72`）。
5. **发布验收清单**：按 [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) 逐项执行并记录实际结果与 PASS/FAIL；所有 FAIL 必须有明确处理结论（修复、接受或阻塞发布），并确认没有未关闭的 P0/P1/P2。安装链路可运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallFlow.ps1`（本地真实安装→校验→同版本重装→卸载闭环，按需运行、不在 Verify 默认门禁）。
6. **重建发布包**（见第 3 节）：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean
   ```

   该脚本先运行 `Verify-HelloZip.ps1 -Clean`，再生成 Portable ZIP 并调用 `Build-HelloZipInstallers.ps1` 生成 MSI 与 Burn Setup EXE；脚本内部执行 MSI ICE 校验与“Burn 内嵌 MSI 与产物一致”自检，并为每个产物写入 `*.sha256`。
7. **校验和与签名**：

   - 核对 `artifacts\package\` 下 `HelloZip-<ver>-x64-portable.zip`、`HelloZip-<ver>-x64.msi`、`HelloZip-<ver>-x64-setup.exe`、`HelloZip-<ver>-x64-manifest.txt`、`SHA256SUMS.txt`、`SIGNING.txt` 及对应 `.sha256` 文件；`SHA256SUMS.txt` 为统一汇总源（覆盖 ZIP/MSI/Setup EXE/安装清单），逐个用 `Get-FileHash -Algorithm SHA256` 复核。
   - 默认不签名：`SIGNING.txt` 标注 `UNSIGNED`，用 `Get-AuthenticodeSignature` 确认状态并在发布说明中明确披露“未签名”，同时公布 `SHA256SUMS.txt`。
   - 需要签名时执行 `tools\Package-HelloZip.ps1 -Clean -CertificateThumbprint <SHA-1> [-SignTool <signtool.exe>] [-TimestampServer <url>]`：脚本会签名暂存的 `HelloZip.exe`/`HelloZip.dll`/`HelloZip.Core.dll`/`hz.exe`/`HelloZip.Worker.exe`/`engine\HelloZip.Engine.dll`/`HelloZip.ShellExtension.dll` 以及 MSI、Setup EXE，校验签名后从最终字节重算 `.sha256` 与 `SHA256SUMS.txt`，并在 `SIGNING.txt` 记录证书指纹与时间戳服务器。绝不把证书/密码写入仓库或日志。
8. **打标签与发布**：在最终提交上创建附注标签并推送（需用户明确授权）；在托管平台创建 Release，附产物与校验和，并链接 CHANGELOG 与已知限制。`artifacts/` 不入库。
9. **发布后复核**：从 Release 下载产物重新计算 SHA-256 与发布值比对；记录发布验收清单到发布记录/附件。

## 3. 发布包重建要求

- **`artifacts/` 不入库**（`.gitignore` 已忽略 `artifacts/`、`.wix/`、`tools/.tools/`、`tools/cache/`）。任何源码、资源、安装定义或打包脚本改动后，必须重新执行 Clean Verify 并重建全部产物；不得复用旧构建的 ZIP/MSI/Setup。
- **最终提交后重建**：发布产物必须来自发布标签对应的干净工作树；若打标签后有任何改动，删除旧产物并重新执行第 2 节全部步骤。
- **工具链固定**：构建机需满足 `global.json`（.NET SDK `11.0.101`，`rollForward=latestFeature`）、MSVC `PlatformToolset v145`（或 `HZ_PLATFORM_TOOLSET=v143`）、Windows SDK `10.0.26100.0`、WiX `5.0.2`（`Build-HelloZipInstallers.ps1` 校验版本与包哈希）。
- **可验证性**：记录构建机环境（OS、SDK、MSVC、WiX 版本）、提交哈希、测试/自检报告与校验和；`artifacts\verify\` 下的日志与 WPF 自检报告作为发布证据归档。
- **可复现构建与静态分析（发布前可选复核）**：运行 `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1` 比较连续两次 Clean 构建的关键二进制 SHA-256；按 [STATIC_ANALYSIS.md](STATIC_ANALYSIS.md) 对原生项目运行 MSVC `/analyze`。两者不加入 Verify 默认门禁，但发布记录应记录结果；不声称 MSI/Burn、PDB 或签名后的产物逐字节一致。
- **当前已知未自动化项**：产物签名、真实 MSI/Burn 安装与 Explorer 注册验收需按 `RELEASE_CHECKLIST.md` 人工执行（后续由 R3、R4 脚本化）。

## 4. 相关文档与脚本

- 验证门禁：`tools\Verify-HelloZip.ps1`、`tools\Test-InstallerScripts.ps1`、`.github/workflows/verify.yml`
- 打包与安装器：`tools\Package-HelloZip.ps1`（参数 `-Version`、`-Clean`）、`tools\Build-HelloZipInstallers.ps1`（参数 `-Version`、`-PayloadDir`、`-OutputDirectory`、可选 `-WixPath`/`-IconFile`）、`installer\HelloZip.wxs`、`installer\Bundle.wxs`、`installer\Registry.wxi`
- 验收与限制：`docs\RELEASE_CHECKLIST.md`、`docs\RELEASE_RECORD_0.1.0.md`（0.1.0 验收记录）、`README.md` 的“已知限制”、`CHANGELOG.md`
