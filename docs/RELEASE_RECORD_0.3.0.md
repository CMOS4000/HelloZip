# HelloZip 0.3.0 发布记录

- **版本**：`0.3.0` / `0.3.0.0`（遵循公开版本 `x.x.0` 规则）
- **日期**：`2026-12-31`
- **基线**：`v0.2.3`（`3505584460266a883aceaf048c32d9757f40e9e5`）→ `main@a55b4655f72ba28e0f4483d7aad35817d897590a` → `0.3.0` 发布提交
- **签名路线**：未签名（`UNSIGNED`）+ `SHA256SUMS.txt` / 单产物 `.sha256` 哈希披露
- **分发构建**：推送附注标签 `v0.3.0` 后由 `.github/workflows/release.yml`（`windows-latest`）执行 `Package-HelloZip.ps1 -Clean`，自动生成全部 5 种发布包（含自包含运行库版本）、2 份清单、`SHA256SUMS.txt`、`SIGNING.txt` 与 5 个 `.sha256` 并创建 Draft GitHub Release。

## 变更摘要

详见 [CHANGELOG.md](../CHANGELOG.md) 的 `0.3.0 (2026-12-31)` 节：
1. **单内核与编解码插件（A4）**：移除旧 7-Zip ZS `7z.dll`，统一为官方 `7z-official.dll` 26.06 + 自研 `HelloZip.Codecs.dll`（65 格式 / 30 编解码器）。
2. **安全加固（A2 / A3 / P1-1 / 有界 IPC）**：29 安全 handler 自动探测白名单（36 opt-in）、`HZ_OpenArchiveWithFormat`、默认解压安全策略与 `--allow-large`、`/CETCOMPAT` `/guard:ehcont` `/Qspectre`、Worker StrictHandleCheck/ImageLoadPolicy、IPC 请求表（256）与出站队列（1024/进度 64）有界化、可选 ASan 脚本与 CI 任务。
3. **功能与安装分发（P1-2 / C1 / C2 / C4 / Shell）**：MD5 与 SHA-512 哈希、4 个默认关闭的右键快捷动词、确定性 `ProductCode`/`ProviderKey`、Setup `InstallFolder` 透传、`New-PackageManifests.ps1`、`New-HelloZipSelfSignedCert.ps1`。
4. **修复与体验打磨**：Worker 输出队列饱和死锁、快速压缩保留设备名与 `7z` 固实默认、测试闪窗消除、R9-F1 32pt `SettingsWindow` 自适应、`Test-ReproducibleBuild.ps1` 保护 `Payload.wxi`、文件浏览模式标题栏完整路径开关、关于页独立圆角正方形图标卡片、`Settings.LicenseDesc` 与 `hz formats` 单内核文案清理。

## 本地无头验证摘要（推送前）

- `tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`（`0.3.0` 发布树实跑，`8m28s`）：**ALL PASS**，**0 warnings / 0 errors**，`%TEMP% new entries=0, removed pre-existing entries=0`（Engine **183** / Core **70** / App **138** / CLI **38** / ShellExtension **10** = **439 passed, 0 failed**）。
- 此前基线验证（`a55b465` + 8 个收尾文件）：Clean Verify **439 passed / 0 failed**（0 warnings / 0 errors，`%TEMP% new entries=0`）、Stress **8/8**（`37.38 s`）、三模式加量 fuzz **293 cases / 0 anomalies**、`Test-InstallFlowOffline.ps1` **16/16 PASS**、`Test-ReproducibleBuild.ps1` **13/13 产物逐位一致**。
- 固定引擎与 SFX 哈希（未变）：`7z-official.dll`（`500db9eb…`）、`7z.sfx`（`73af2700…`）、`7zCon.sfx`（`0aee2fc9…`）；`HZ_ABI_VERSION = 3`。

## 已知限制 / 未执行项

- 采用未签名构建路线（`SIGNING.txt` 标注 `UNSIGNED`），无商业 CA 证书；个人自签辅助脚本不会自动导入受信任根存储；LGPL 2.1 法务确认状态沿用此前披露（未核实）。
- 真实屏幕阅读器人工实听、混合 DPI 热拔插多屏、干净环境全矩阵 MSI/Burn 覆盖升级（本机仅由用户手动实测 `0.2.5` 测试包）及 ASan 实跑（本机缺 x64 ASan 运行库）未在本轮执行。
