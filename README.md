# HelloZip

**轻量、清爽、开箱即用的 Windows 压缩与解压工具。**

[简体中文](README.md) | [English](README.en.md) | [下载最新版](https://github.com/CMOS4000/HelloZip/releases/latest) | [更新日志](CHANGELOG.md) | [第三方许可](THIRD_PARTY_NOTICES.md)

![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-0078D4)
![Formats](https://img.shields.io/badge/formats-65%20%2F%2030%20codecs-2E8B57)
![Theme](https://img.shields.io/badge/theme-Light%20%2F%20Dark%20%2F%20High%20Contrast-444)
![License](https://img.shields.io/badge/license-MIT-green)

HelloZip 支持打开与解压常见的 ZIP、7Z、RAR、TAR、GZ、ZST 等 **65 种格式 / 30 种编解码器**，提供干净的 Windows 11 风格界面（浅色 / 深色 / 系统高对比度）、中英文双语与命令行工具 `hz.exe`，没有广告和多余捆绑。

<p align="center">
  <img src="docs/screenshots/main-window.png" width="49%" alt="HelloZip 浅色主界面">
  <img src="docs/screenshots/main-window-dark.png" width="49%" alt="HelloZip 深色主界面（归档扩展列）">
</p>

> 当前版本号为 `0.3.0`（标签 `v0.3.0`）。安装包默认**未签名**，下载后可用同页面的 `SHA256SUMS.txt` 核对文件完整性。

---

## 下载与安装（普通用户看这里）

前往 [GitHub Releases](https://github.com/CMOS4000/HelloZip/releases/latest) 下载 `v0.3.0` 对应文件：

| 你该选哪个？ | 文件名 | 说明 |
|---|---|---|
| **不确定选哪个 / 免环境** | `HelloZip-0.3.0-x64-selfcontained-setup.exe` | 推荐新手：自带运行环境，双击安装即可（支持自定义安装目录） |
| 已有 .NET 10（体积小） | `HelloZip-0.3.0-x64-setup.exe` | 轻量引导安装器（需 .NET 10 Desktop Runtime x64） |
| 绿色免安装（U 盘） | `HelloZip-0.3.0-x64-portable.zip` | 解压即用，配置保存在旁边的 `data\profile.json`，不写注册表 |
| 企业/静默部署 | `HelloZip-0.3.0-x64.msi`、`HelloZip-0.3.0-x64-selfcontained.msi` | 每用户 MSI（默认 `%LOCALAPPDATA%\Programs\HelloZip`，无需管理员权限） |

随 Release 一并发布的校验文件：`HelloZip-0.3.0-x64-manifest.txt`、`HelloZip-0.3.0-x64-selfcontained-manifest.txt`、`SHA256SUMS.txt`、`SIGNING.txt` 与逐文件 `.sha256`。

**三步上手**：双击安装 → 在「设置 → 常规」里勾选要关联的格式（可一键选择常用格式）→ 右键文件即可压缩或解压。

---

## 主要亮点

- **常用功能一应俱全**：新建/解压/测试/删除与重命名包内文件、分卷压缩与合并、自解压包（SFX）、压缩后自动校验、解压后自动打开目录、排除 `Thumbs.db` 等垃圾文件、复合 `.tar.gz/.tar.zst` 一步解压、8 种常用文件哈希（CRC32/64、MD5、SHA-1/256/512、BLAKE3、xxHash64）。
- **好看也顺手**：浅色 / 深色 / 跟随系统 / 高对比度主题实时切换；可选扩展列（压缩后大小、压缩率、CRC32、加密、属性）；支持 6–32pt 字号调整（含 32pt `SettingsWindow` 自适应）与 29 种彩色格式图标；按 `Esc` 退出、标题栏完整路径开关（兼顾文件浏览与压缩包模式）、单根文件夹直达、最近打开记录（默认关闭）；右键菜单可选开启 `解压到此处`、`解压到文件夹`、`压缩为 .zip`、`压缩为 .7z`。
- **加密与隐私**：7z 支持 AES-256 与加密文件名，内置 Windows DPAPI 加密密码本；便携版不读写系统注册表；压缩后删源默认送回收站。
- **默认安全隔离**：唯一官方 **7-Zip 26.06** 容器内核（固定哈希）加自研轻插件 `HelloZip.Codecs.dll`（Zstd/Brotli/LZ4/LZ5/Lizard），运行在独立隔离进程 `HelloZip.Worker.exe` 中（启用 StrictHandleCheck、ImageLoadPolicy 与 IPC 队列有界化）；默认仅自动探测 29 个安全归档/压缩流格式（36 个非归档/高危 handler 需显式指定），并内置解压炸弹/超大输出保护策略。
- **可靠安装与分发**：按 `version + variant` 确定的 MSI `ProductCode` 与 `ProviderKey`，安装器支持自定义目录（升级锁定旧目录），并提供 `tools\New-PackageManifests.ps1`（生成 Winget/Scoop 清单）与 `tools\New-HelloZipSelfSignedCert.ps1`（个人自签证书辅助）。

---

## 界面预览

<p align="center">
  <img src="docs/screenshots/create-archive.png" width="58%" alt="新建压缩包">
  &nbsp;
  <img src="docs/screenshots/extract-archive.png" width="38%" alt="解压文件">
</p>
<p align="center"><sub>左：新建压缩包（含 7z 固实块大小与每算法推荐默认）· 右：解压文件（覆盖策略、密码与子文件夹）</sub></p>

<p align="center">
  <img src="docs/screenshots/settings.png" width="49%" alt="设置（浅色 · 常规）">
  <img src="docs/screenshots/settings-dark.png" width="49%" alt="设置（深色 · 外观）">
</p>
<p align="center"><sub>设置页面：常规（语言 / 浏览 / 导入导出）与外观（深浅主题 / 文件大小单位 / 字体）</sub></p>

<p align="center">
  <img src="docs/screenshots/advanced-options.png" width="55%" alt="高级选项">
  &nbsp;
  <img src="docs/screenshots/smart-extract.png" width="40%" alt="智能解压策略">
</p>
<p align="center"><sub>左：高级选项（SFX、加密算法、自定义参数、时间戳）· 右：智能解压策略</sub></p>

---

## 开发者与高级用户速查

### 命令行 `hz.exe`（零 WPF 依赖）

```powershell
hz l archive.7z --json                  # 列出内容（JSON）
hz l suspicious.msi -f Compound         # 显式以指定 handler 打开（A2 opt-in）
hz t archive.7z                         # 校验完整性
hz x archive.7z -o out_dir --overwrite  # 解压（默认含炸弹/超量保护；确认可信后加 --allow-large）
hz a out.7z file.txt dir\ -m ZSTD -l 3  # 压缩（.tar.zst/.tar.gz 自动打包 TAR 层）
hz a out.7z extra.txt --append          # 追加
hz d out.7z 3 5  |  hz rn out.7z 1 a.md # 按索引删除 / 重命名
hz combine part.001 -o restored.bin     # 合并分卷
hz h file.bin --algo sha512             # 哈希（CRC32/64、MD5、SHA-1/256/512、BLAKE3、xxHash64）
hz formats --json                       # 查询格式与单内核/插件能力
```

退出码：`0` 成功 / `1` 操作失败 / `2` 参数错误 / `3` 密码错误或取消；支持 `--lang zh|en`、`--quiet`、`--progress`、`--password-stdin` 与 `HZ_PASSWORD`。完整参考见 [docs/CLI_REFERENCE.md](docs/CLI_REFERENCE.md)。

### 安全与架构要点

| 维度 | 实现 |
|---|---|
| 单内核 + 插件 | 官方 7-Zip 26.06 是唯一容器内核；自研 `HelloZip.Codecs.dll` 提供 Zstd/Brotli/LZ4/LZ5/Lizard；加载器固定校验官方内核哈希并验证插件桥接 |
| 进程隔离 | GUI 与 CLI 均通过命名管道 + Job Object（内存上限）调用 `HelloZip.Worker.exe`；Worker 启用 StrictHandleCheck / ImageLoadPolicy，IPC 请求表与出站队列均有界化，强杀可恢复 |
| 路径、探测与策略 | 自动探测白名单（29 安全 / 36 opt-in）、默认解压安全策略（4 GiB / 10 GiB / 100:1 / 20,000 零字节条目）、原生 `/CETCOMPAT` `/guard:ehcont` `/Qspectre`、句柄相对 I/O、重解析点 fail-closed 与原子发布 |
| 自动化质量 | `tools\Verify-HelloZip.ps1 -Clean -SkipWpfSmoke`（无头）：0 警告 0 错误，**439 passed / 0 failed**（Engine 183 / Core 70 / App 138 / CLI 38 / ShellExtension 10），`%TEMP%` 零新增残留；`v0.3.0` 标签由 CI 自动运行含可见 WPF 自检的完整打包 |

详情见 [docs/STATIC_ANALYSIS.md](docs/STATIC_ANALYSIS.md)、[docs/PERFORMANCE.md](docs/PERFORMANCE.md)、[docs/ROADMAP.md](docs/ROADMAP.md) 与 [docs/RELEASE_RECORD_0.3.0.md](docs/RELEASE_RECORD_0.3.0.md)。

### 校验下载文件（SHA-256）

```powershell
Get-FileHash .\HelloZip-0.3.0-x64-setup.exe -Algorithm SHA256
# 批量校验（SHA256SUMS.txt 与安装包放在同一目录）
Get-Content .\SHA256SUMS.txt | ForEach-Object {
    $expected, $name = $_ -split '\s+', 2
    $actual = (Get-FileHash -LiteralPath $name.Trim() -Algorithm SHA256).Hash
    if ($actual -ne $expected) { "MISMATCH $name" } else { "OK       $name" }
}
```

### 从源码构建

环境：Windows 10/11 x64、.NET SDK `11.0.101`（`net10.0-windows`）、VS 18 / Build Tools（`v145`，C++20 x64）。打包 MSI/EXE 前需联网安装固定版 WiX：

```powershell
dotnet tool install --tool-path tools\.tools\wix wix --version 5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.UI.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.Netfx.wixext/5.0.2
& tools\.tools\wix\wix.exe extension add WixToolset.BootstrapperApplications.wixext/5.0.2

powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean
```

---

## 已知限制与开源许可

- **未签名构建**：`SIGNING.txt` 标注 `UNSIGNED`，Windows SmartScreen 可能提示“未知发布者”；`SHA256SUMS.txt` 仅用于完整性校验。
- **其他已知边界**：32pt 超大字号下 `SettingsWindow` 已移除固定高度裁剪（R9-F1）并通过无头 6/10/13/32pt 回归，真人读屏与多屏/高 DPI 实机目检仍待复核；ASan fuzz 需 x64 ASan 运行库（可选 CI 任务）；`hz t` 不模拟目标盘 8.3 短名别名；更新锁未覆盖远端 SMB/DFS/ReFS 实测。
- **许可说明**：HelloZip 自有代码采用 **[MIT License](LICENSE)**；第三方通知见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 与 [PROVENANCE.md](PROVENANCE.md)。7-Zip 原生库按 LGPL 2.1-or-later 分发，固定 SHA-256 与用户替换重编译的法务一致性尚待确认（未核实）。

---

<p align="center"><sub>HelloZip · 让压缩与解压既简单又安心 · 参与贡献见 <a href="CONTRIBUTING.md">CONTRIBUTING.md</a></sub></p>
