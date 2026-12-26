# HelloZip 发布验收清单（Release Checklist）

- 适用版本：`0.1.0`（基线 `0.0.1`）；每次发布复制本清单填写并随发布记录归档。
- 记录人 / 日期 / 提交哈希 / 构建机环境：
- 产物目录：`artifacts\package\`
- 使用说明：每项在“结果”列勾选 `PASS` 或 `FAIL`；“实际结果”记录关键输出、耗时、日志/截图路径。`FAIL` 必须写明现象与处理结论（修复 / 接受 / 阻塞发布）。标注“人工确认”的步骤无法完全自动化，需在真实桌面会话中执行。命令默认在仓库根目录运行；`<ver>` 替换为当前版本号（如 `0.1.0`）。

---

## 1. 构建与测试

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 1.1 | Clean 全量验证 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean` | 退出码 0；原生与托管 0 警告 0 错误；5 个测试套件全部通过（Engine 143 / Core 47 / App 61 / CLI 21 / ShellExtension 9）；WPF 自检 `status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`abi=3`、`screenshot_ok=True` | | ☐ PASS ☐ FAIL |
| 1.2 | 安装脚本静态检查 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1` | 退出码 0，输出 `PASS  Build/packaging/WiX checks...` | | ☐ PASS ☐ FAIL |
| 1.3 | 模糊测试（默认，三种模式） | 先完成 1.1 构建 `hz.exe`，依次运行 `python tools\fuzz_archives.py --mode t`、`--mode l`、`--mode x` | 每种模式均 `seeds=14 expected=14`、`mutants=504`、`anomalies=0`、退出码 0 | | ☐ PASS ☐ FAIL |
| 1.4 | 模糊测试（加量，可选） | `$env:HZ_FUZZ_PER_SEED=144; python tools\fuzz_archives.py --mode t` 与 `--mode l`（夜间任务或按需） | `anomalies=0`；记录样本数、耗时与环境 | | ☐ PASS ☐ FAIL |
| 1.5 | 版本号一致 | 运行 `src\HelloZip.Cli\bin\Release\net10.0-windows\hz.exe --version`；核对 `Directory.Build.props` 的 `<Version>` 与 `artifacts\package\` 产物文件名 | 输出 `hz <ver>`，与 `Directory.Build.props`、产物文件名一致 | | ☐ PASS ☐ FAIL |
| 1.6 | 打包与校验和 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean` | 退出码 0；生成 Portable ZIP / MSI / Setup EXE 及校验和文件；MSI ICE 校验通过；Burn 内嵌 MSI 与产物 SHA-256 一致 | | ☐ PASS ☐ FAIL |
| 1.7 | 可复现构建（可选） | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1` | 退出码 0；12 个关键二进制在连续两次 Clean 构建中全部 `MATCH`；日志见 `artifacts\verify\reproducible-build.log` | | ☐ PASS ☐ FAIL |
| 1.8 | 原生静态分析（可选） | 按 `docs/STATIC_ANALYSIS.md` 第 2 节命令对 Engine 与 ShellExtension 运行 MSVC `/analyze` | 0 告警 0 错误（或记录告警与处理结论） | | ☐ PASS ☐ FAIL |

---

## 2. 真实场景

### 2.1 大目录与慢共享

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.1.1 | ≥5 万文件目录浏览 | 准备含 5 万个文件的目录 → 运行 `HelloZip.exe --open <目录>` → 滚动、排序、切换视图，若提供取消则中途取消 | 窗口保持可响应；列表完整；取消后保持原视图（A4 完成后应无长时间假死） | | ☐ PASS ☐ FAIL |
| 2.1.2 | 5 万文件压缩与解压 | 对上述目录执行“添加到压缩文件…”（7z 与 zip 各一次），再解压到新目录 | 进度正常、可取消；解压后条目数与总大小与源一致 | | ☐ PASS ☐ FAIL |
| 2.1.3 | 慢盘或 UNC 共享（人工确认；需可用的 SMB 共享或限速磁盘） | 将测试归档放到 UNC 共享/慢盘，浏览、打开归档、解压 | 界面不长时间无响应（A4/A5 完成后）；失败时给出明确错误并保持原视图 | | ☐ PASS ☐ FAIL |

### 2.2 取消 / 暂停 / 恢复

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.2.1 | 压缩取消/暂停/恢复 | 用 ≥1 GB 可压缩数据创建 7z 与 zip：中途暂停→恢复→完成；再执行一次中途取消 | 暂停/恢复有效；完成后 `hz t` 通过；取消后不留下最终名半成品（仅可能残留随机临时名） | | ☐ PASS ☐ FAIL |
| 2.2.2 | 解压取消/暂停/恢复 | 对大归档解压：中途暂停→恢复→完成；再执行一次中途取消 | 暂停/恢复有效；完成后文件数与大小一致；取消后无半写最终文件 | | ☐ PASS ☐ FAIL |
| 2.2.3 | 测试取消 | 对大归档执行“测试压缩包”，中途取消 | 立即停止并提示取消，不报成功 | | ☐ PASS ☐ FAIL |

### 2.3 加密归档

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.3.1 | 7z 头部加密（`he`） | GUI 新建 7z 勾选加密文件名；用错误密码打开→重试→正确密码打开并解压；命令行执行 `hz t arc.7z -p <pw>` 与错误密码 | 错误密码提示并可重试；正确密码成功；错误密码退出码 `3` | | ☐ PASS ☐ FAIL |
| 2.3.2 | ZIP AES | GUI 新建 zip（AES-256）→ 错误密码/正确密码流程同上；`hz l`/`hz t`/`hz x` 验证 | 与 2.3.1 行为一致；解压内容一致 | | ☐ PASS ☐ FAIL |
| 2.3.3 | 加密归档追加/删除/重命名 | 对加密 7z/zip 分别用正确密码与错误密码执行追加、删除、重命名 | 正确密码成功；错误密码被拒绝且归档保持不变 | | ☐ PASS ☐ FAIL |

### 2.4 分卷与合并

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.4.1 | 创建分卷 | 新建压缩窗口选择分卷大小（如 10 MB）→ 生成 `.001…N` → 打开首个卷验证或 `hz t` | 生成完整编号卷；可正常打开/校验 | | ☐ PASS ☐ FAIL |
| 2.4.2 | 手工分卷 / 合并（SplitWindow） | 对单文件执行“分卷文件…”→ 生成 `.001…N` 与 `.hz-parts.json`；再执行“合并分卷…” | 合并前校验清单（卷数、逐卷长度、总 SHA-256）；合并结果与原文件 SHA-256 一致 | | ☐ PASS ☐ FAIL |
| 2.4.3 | 分卷缺失 / 截断 | 删除或截断任一中间卷后再合并 | 明确失败并提示缺失/损坏；不留下最终名半成品 | | ☐ PASS ☐ FAIL |

### 2.5 SFX 自解压

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.5.1 | 生成并运行 SFX | 在高级选项提供真实 `7z.sfx` 模块（或放置 `engine\7z.sfx`）→ 新建 SFX `.exe` → 运行生成的 EXE | 能自解压出完整内容 | | ☐ PASS ☐ FAIL |
| 2.5.2 | 无 SFX 模块 | 不提供 `7z.sfx` 时尝试生成 SFX | 明确提示缺少模块，不生成损坏 EXE | | ☐ PASS ☐ FAIL |

### 2.6 长路径与特殊文件名

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.6.1 | 长路径（>260） | 构造总路径超过 260 字符的目录树，执行压缩、解压、浏览 | 成功，或给出明确错误；不得静默截断 | | ☐ PASS ☐ FAIL |
| 2.6.2 | 255 字符叶名 | 创建 255 字符文件名，执行压缩、解压、分卷、SFX、重命名 | 正常成功；252+ 字符叶名分卷给出明确的 251 字符上限提示 | | ☐ PASS ☐ FAIL |
| 2.6.3 | 大小写重命名 | 文件与目录分别执行仅大小写不同的重命名（如 `a.txt` → `A.txt`） | 成功且内容不丢失 | | ☐ PASS ☐ FAIL |
| 2.6.4 | 保留名 / ADS / 尾点 | 在重命名、新建文件夹、新建压缩包中输入 `CON`、`a.txt:ads`、`a.` 等 | 按 `PathNameRules` 明确拒绝并提示 | | ☐ PASS ☐ FAIL |

### 2.7 归档模式与删除

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.7.1 | 覆盖当前归档后自动重开 | 浏览 `a.7z` 时对其执行压缩覆盖（含“分别压缩”覆盖） | 成功后自动重开新归档；失败/取消回退原视图 | | ☐ PASS ☐ FAIL |
| 2.7.2 | 解压完成后删除原包 | 打开归档 → 解压并在完成对话框选择删除原压缩包 | 删除当前打开的归档后退出归档模式并显示其父目录 | | ☐ PASS ☐ FAIL |
| 2.7.3 | 删除源文件策略 | 分别开启/关闭“删除源文件时放入回收站”后压缩 | 默认进回收站；关闭后明确标注永久删除并二次确认；失败逐项提示 | | ☐ PASS ☐ FAIL |

### 2.8 多实例转发

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.8.1 | 转发打开文件夹/归档 | 主实例运行后执行 `HelloZip.exe --open <文件夹>` 与 `HelloZip.exe --open <归档>` | 主实例打开目标，不新开窗口 | | ☐ PASS ☐ FAIL |
| 2.8.2 | 启动期间转发 | 执行 `HelloZip.exe --open A` 后立即执行 `HelloZip.exe --open B` | 最终停在 B，不被首次加载重置 | | ☐ PASS ☐ FAIL |
| 2.8.3 | 无头主实例期间转发 | 主实例运行无头命令期间，二次启动 `--open <目录或归档>` | 无头命令结束后窗口显示正确目标，不重置归档/目录 | | ☐ PASS ☐ FAIL |
| 2.8.4 | 管道身份校验 | 由 `SingleInstance` 相关测试覆盖；记录测试结论 | 仅当前用户 SID 的服务端会收到转发参数 | | ☐ PASS ☐ FAIL |

### 2.9 Zone.Identifier 与虚拟拖出

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.9.1 | Zone 传播 | 对带 `Zone.Identifier`（Mark of the Web）的归档用 GUI 与 `hz x` 解压，检查解出文件的 Zone 流 | 解出文件带相同 Zone 标记 | | ☐ PASS ☐ FAIL |
| 2.9.2 | 超限提示 | 构造超过大小上限的 `Zone.Identifier` 流后解压 | 明确警告/记录传播失败，不静默忽略 | | ☐ PASS ☐ FAIL |
| 2.9.3 | 虚拟拖出 | 从归档中拖出文件到资源管理器 | 解出临时副本并提示不写回；描述符名称符合 Windows 文件名校验 | | ☐ PASS ☐ FAIL |

---

## 3. 安装链路

> 半自动脚本：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallFlow.ps1` 会自动执行 MSI 静默安装、文件/CLI/注册表校验、同版本重装、MSI 卸载清理，以及 Burn Setup EXE 的静默安装/卸载（可用 `-SkipBurn` 跳过），并核对 `SHA256SUMS.txt`；脚本拒绝在已安装 HelloZip 的机器上运行，并在结束时保证卸载（除非 `-KeepInstalled`）。以下 3.1–3.5 为对应的人工/脚本核对项；Explorer 菜单可见性（3.5.2–3.5.4）仍需人工确认。

### 3.1 静默安装 MSI

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.1.1 | 默认目录静默安装 | `msiexec /i artifacts\package\HelloZip-<ver>-x64.msi /qn`（per-user，无需管理员） | 退出码 0；安装到 `%LOCALAPPDATA%\Programs\HelloZip`；`HelloZip.exe`、`hz.exe`、`HelloZip.Worker.exe`、`engine\`、`shell\<ver>\HelloZip.ShellExtension.dll`、`icons\` 齐全；开始菜单快捷方式存在 | | ☐ PASS ☐ FAIL |
| 3.1.2 | 自定义目录安装 | 先卸载，再 `msiexec /i ... /qn INSTALLFOLDER="D:\Apps\HelloZip"` | 文件落到指定目录；`HKCU\Software\HelloZip\InstallerState\InstallDir` 记录该目录 | | ☐ PASS ☐ FAIL |
| 3.1.3 | 安装后 CLI | 运行 `"%LOCALAPPDATA%\Programs\HelloZip\hz.exe" --version` 与 `hz formats --json` | 版本正确；格式列表为合法 JSON | | ☐ PASS ☐ FAIL |
| 3.1.4 | 安装后 GUI | 启动 `HelloZip.exe`，浏览目录、打开归档、查看设置与右键菜单配置 | 主窗口正常；功能可用；退出干净 | | ☐ PASS ☐ FAIL |

### 3.2 静默安装 Burn Setup EXE

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.2.1 | Burn 静默安装 | 先卸载；运行 `artifacts\package\HelloZip-<ver>-x64-setup.exe /quiet /norestart` | 退出码 0；安装结果与 3.1 等价（同一 MSI）；安装版本与产物一致 | | ☐ PASS ☐ FAIL |

### 3.3 升级覆盖安装

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.3.1 | 跨版本升级 | 先安装旧版（如 `0.0.1`），再安装新版（如 `0.1.0`）MSI | 退出码 0；文件版本/大小更新；旧版 `shell\<oldver>\` 下 DLL 按 MajorUpgrade 规则处理、无残留旧文件；`InstallDir` 保留原安装目录；不强制重启 Explorer | | ☐ PASS ☐ FAIL |
| 3.3.2 | 同版本重装 | 对同一版本再次执行 MSI 安装（`AllowSameVersionUpgrades`） | 安装成功且文件一致 | | ☐ PASS ☐ FAIL |

### 3.4 卸载与残留

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.4.1 | 静默卸载 | 使用与已安装版本对应的 MSI 执行 `msiexec /x artifacts\package\HelloZip-<ver>-x64.msi /qn`（或“设置 > 应用”） | 退出码 0；`INSTALLFOLDER` 及产品自有子目录被删除；共享的 `%LOCALAPPDATA%\Programs` 保留 | | ☐ PASS ☐ FAIL |
| 3.4.2 | 注册表清理 | 卸载后检查 `HKCU\Software\Classes\CLSID\{6f2d8c10-3a41-4b9e-9c11-417209551001..007}`、`HKCU\Software\Classes\*\shell\HelloZip*`、`HKCU\Software\Classes\Directory\shell\HelloZip*`、`HKCU\Software\Classes\HelloZip.Archive.*`、`HKCU\Software\HelloZip\InstallerState\Files` | 安装写入项被清理；`HKCU\Software\HelloZip` 下用户设置按设计保留 | | ☐ PASS ☐ FAIL |
| 3.4.3 | 用户配置保留 | 卸载后检查设置与密码本（默认注册表/`--data-dir`/便携 `data\profile.json`） | 用户设置与密码本未被卸载删除 | | ☐ PASS ☐ FAIL |

### 3.5 Shell 扩展注册与 Explorer 可见性（人工确认）

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.5.1 | 注册表检查 | 检查 `HKCU\Software\Classes\CLSID\{6f2d8c10-3a41-4b9e-9c11-417209551001..007}\InprocServer32` 与 `ExplorerCommandHandler` 值 | `InprocServer32` 指向 `[INSTALLFOLDER]shell\<ver>\HelloZip.ShellExtension.dll`；`ExplorerCommandHandler` 与 CLSID 对应 | | ☐ PASS ☐ FAIL |
| 3.5.2 | Explorer 右键菜单 | 新开 Explorer 窗口（必要时重启 Explorer）→ 分别右键普通文件、文件夹、多选文件 | 出现 HelloZip 级联菜单及适用子项（打开/测试/智能解压/压缩/哈希）；Windows 11 在“显示更多选项”中可见 | | ☐ PASS ☐ FAIL |
| 3.5.3 | 菜单设置生效 | 在设置中切换右键菜单显示项后再次右键 | 菜单项可见性随之变化 | | ☐ PASS ☐ FAIL |
| 3.5.4 | 卸载后菜单消失 | 完成 3.4 卸载后右键文件/文件夹 | 不再出现 HelloZip 菜单项 | | ☐ PASS ☐ FAIL |

---

## 4. 产物完整性与披露

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 4.1 | 产物清单 | 列出 `artifacts\package\` | 存在 `HelloZip-<ver>-x64-portable.zip`、`HelloZip-<ver>-x64.msi`、`HelloZip-<ver>-x64-setup.exe`、`HelloZip-<ver>-x64-manifest.txt`、`SHA256SUMS.txt`、`SIGNING.txt` 及对应 `.sha256` 文件 | | ☐ PASS ☐ FAIL |
| 4.2 | SHA-256 校验 | 对每个产物执行 `Get-FileHash <file> -Algorithm SHA256`，与 `SHA256SUMS.txt`（及对应 `.sha256`）逐项比对 | 全部一致；`SHA256SUMS.txt` 覆盖 ZIP、MSI、Setup EXE 与安装清单 | | ☐ PASS ☐ FAIL |
| 4.3 | 签名状态 | 查看 `SIGNING.txt`；`Get-AuthenticodeSignature <exe/msi>` 检查 MSI/Setup 与安装的 EXE/DLL | 已签名：`Status=Valid` 且证书链可信、`SIGNING.txt` 记录证书指纹与时间戳；未签名：`SIGNING.txt` 为 `UNSIGNED`，发布说明明确披露并公布 `SHA256SUMS.txt` | | ☐ PASS ☐ FAIL |
| 4.4 | Portable ZIP 自检 | 解压 Portable ZIP 到空目录 → 运行 `HelloZip.exe` 与 `hz.exe --version`；检查 `portable.mode` 与程序旁 `data\profile.json` | 正常启动；便携模式不读写 `HKCU\Software\HelloZip` | | ☐ PASS ☐ FAIL |
| 4.5 | 文档一致性 | 核对 README / README.en 的版本号、测试数字、已知限制与 CHANGELOG 定版章节 | 一致；发布定版后无“未发布”残留 | | ☐ PASS ☐ FAIL |

---

## 5. 发布结论

- 验收人：
- 未通过项与处理结论（修复 / 接受 / 阻塞）：
- 发布决定：☐ 通过 ☐ 有条件通过 ☐ 不通过
- 备注（环境、构建机、日志与截图路径）：
