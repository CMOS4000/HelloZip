# HelloZip 发布验收清单（Release Checklist）

- 适用版本：`0.2.1`（基线 `0.2.0`，上一发布记录见 [RELEASE_RECORD_0.2.0.md](RELEASE_RECORD_0.2.0.md)）；本文件为 R8-D7 发布准备填写草稿，完整结果与未执行项见 [RELEASE_RECORD_0.2.1.md](RELEASE_RECORD_0.2.1.md)。
- 记录人 / 日期 / 提交哈希 / 构建机环境：R8-D7（DeepSeek V4.1 Flash / `session-e5331963`）/ 2026-12-29 / 基线 `4315e81`；版本提交 `8ae678c`；文档提交 `3f956e2`、`b62be76`、`3ab10ea`；打包源提交 `3ab10ea`（`SIGNING.txt` 记录 working tree dirty，仅因按本地约定未跟踪的 `AGENTS.md`/`HELLOZIP_PLANNER.KEEP.md`）/ Windows 11 IoT Enterprise LTSC 10.0.26100 x64，.NET SDK 11.0.101，MSVC 14.52.37025（v145），WiX 5.0.2+aa65968c，Python 3.14
- 产物目录：`artifacts\package\`
- 使用说明：每项在“结果”列填写 `PASS`、`FAIL` 或 `未执行`；“实际结果”记录关键输出、耗时、日志/截图路径。`FAIL` 必须写明现象与处理结论（修复 / 接受 / 阻塞发布）；**未执行项不得勾选 PASS**。标注“人工确认”的步骤无法完全自动化，需在真实桌面会话中执行。命令默认在仓库根目录运行；`<ver>` 替换为当前版本号 `0.2.1`。

---

## 1. 构建与测试

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 1.1 | Clean 全量验证 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean` | 退出码 0；原生与托管 0 警告 0 错误；5 个测试套件全部通过（当前实测 Engine 148 / Core 61 / App 78 / CLI 22 / ShellExtension 8 = 317 次执行 / 251 个用例；阈值同步为 148/61/78/22/8）；WPF 自检 `status=OK`、`window_visible=True`、`dialogs_ok=True`、`workflow_ok=True`、`abi=3`、`screenshot_ok=True`；最终数字以主审收口后的 Clean Verify 记录为准 | PASS（最终重跑）。首次完整 Clean Verify 的构建/5 套件/WPF 自检均通过，但 WPF 自检新建空目录 %TEMP%\HelloZip.SelfTest 触发 %TEMP% 残留审计导致 exit 1；保留该目录（按规约未清理 %TEMP%）后重跑 exit 0（315 s），0 警告 0 错误；Engine 174（另 2 条 Flaky SKIP）/ Core 66 / App 120 / CLI 36 / Shell 9 = 405 passed / 0 failed；WPF 自检 status=OK、window_visible=True、dialogs_ok/workflow_ok/screenshot_ok=True、65 格式/36 编解码器；审计 dirs=46 files=36 new=0 removed=0；日志 night_reports/R8/logs/R8-D7-verify-full-attempt2.log（首次失败见 R8-D7-verify-full.log） | PASS（最终重跑；首次残留审计失败已记录） |
| 1.2 | 安装脚本静态检查 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1` | 退出码 0，输出 `PASS  Build/packaging/WiX checks...` | 退出 0，PASS Build/packaging/WiX checks...（验证内与打包后各一次；含 Generated Payload.wxi matches payload manifest）；日志 night_reports/R8/logs/R8-D7-installer-scripts-postpackage.log | PASS |
| 1.3 | 模糊测试（默认，三种模式） | 先完成 1.1 构建 `hz.exe`，依次运行 `python tools\fuzz_archives.py --mode t`、`--mode l`、`--mode x` | 每种模式均 `seeds=14 expected=14`、`mutants=504`、`anomalies=0`、退出码 0；退出后默认临时根已删除（若清理失败脚本打印 `ERROR: could not fully remove fuzz temp root` 并退出码 1；`HZ_FUZZ_KEEP=1` 排障时仅打印 `KEEP_BASE=` 并保留） | t/l/x 均退出 0：seeds=14 expected=14、mutants=504、anomalies=0；耗时 180.5 / 166.3 / 180.3 s；日志 night_reports/R8/logs/R8-D7-fuzz-t|l|x.log | PASS |
| 1.4 | 模糊测试（加量，可选） | `$env:HZ_FUZZ_PER_SEED=144; python tools\fuzz_archives.py --mode t` 与 `--mode l`（夜间任务或按需） | `anomalies=0`；记录样本数、耗时与环境 | 未执行（R8-D7 未运行加量 fuzz） | 未执行 |
| 1.5 | 版本号一致 | 运行 `src\HelloZip.Cli\bin\Release\net10.0-windows\hz.exe --version`；核对 `Directory.Build.props` 的 `<Version>` 与 `artifacts\package\` 产物文件名 | 输出 `hz <ver>`，与 `Directory.Build.props`、产物文件名一致 | hz --version = hz 0.2.1；HelloZip.exe / hz.exe ProductVersion=0.2.1、FileVersion=0.2.1.0；产物均为 HelloZip-0.2.1-* | PASS |
| 1.6 | 打包与校验和 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean` | 退出码 0；生成 Portable ZIP、框架依赖版 MSI / Setup EXE、自包含版 MSI / Setup EXE、两个 payload 清单及 `.sha256` / `SHA256SUMS.txt` / `SIGNING.txt`；自包含 payload 校验 `coreclr.dll` 等运行时文件与三份 `includedFrameworks` runtimeconfig；MSI ICE 校验通过；Burn 内嵌 MSI 与产物 SHA-256 一致 | Package-HelloZip.ps1 -Clean 两次退出 0（389.1 s / 最终 416.5 s；第二次用于在可复现构建清理 artifacts\obj 后恢复 Payload.wxi 与产物）；全部 0.2.1 产物、SHA256SUMS、SIGNING（UNSIGNED）生成；SIGNING 记录 source commit 3ab10ea、working tree dirty（仅未跟踪本地 AGENTS.md/HELLOZIP_PLANNER.KEEP.md），非干净发布包；日志 night_reports/R8/logs/R8-D7-package*.log | PASS（dirty 状态需最终干净重建） |
| 1.7 | 可复现构建（可选） | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1` | 退出码 0；12 个关键二进制在连续两次 Clean 构建中全部 `MATCH`；日志见 `artifacts\verify\reproducible-build.log` | 退出 0，12/12 key artifacts MATCH（77.3 s）。前两次因环境同时存在 HTTP_PROXY/http_proxy 等大小写重复代理变量导致 MSBuild CL 任务 MSB6001；仅在该子进程移除代理变量后重试通过（未改脚本/代码）；日志 night_reports/R8/logs/R8-D7-reproducible-attempt3.log、artifacts\verify\reproducible-build.log | PASS |
| 1.8 | 原生静态分析（可选） | 按 `docs/STATIC_ANALYSIS.md` 第 2 节命令对 Engine 与 ShellExtension 运行 MSVC `/analyze` | 0 告警 0 错误（或记录告警与处理结论） | 未执行（R8-D7 未运行 MSVC /analyze） | 未执行 |

---

## 2. 真实场景

### 2.1 大目录与慢共享

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.1.1 | ≥5 万文件目录浏览 | 准备含 5 万个文件的目录 → 运行 `HelloZip.exe --open <目录>` → 滚动、排序、切换视图，若提供取消则中途取消 | 窗口保持可响应；列表完整；取消后保持原视图（A4 完成后应无长时间假死） | 未执行（R8-D7 未运行） | 未执行 |
| 2.1.2 | 5 万文件压缩与解压 | 对上述目录执行“添加到压缩文件…”（7z 与 zip 各一次），再解压到新目录 | 进度正常、可取消；解压后条目数与总大小与源一致 | 未执行（R8-D7 未运行） | 未执行 |
| 2.1.3 | 慢盘或 UNC 共享（人工确认；需可用的 SMB 共享或限速磁盘） | 将测试归档放到 UNC 共享/慢盘，浏览、打开归档、解压 | 界面不长时间无响应（A4/A5 完成后）；失败时给出明确错误并保持原视图 | 未执行（R8-D7 未运行） | 未执行 |

### 2.2 取消 / 暂停 / 恢复

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.2.1 | 压缩取消/暂停/恢复 | 用 ≥1 GB 可压缩数据创建 7z 与 zip：中途暂停→恢复→完成；再执行一次中途取消 | 暂停/恢复有效；完成后 `hz t` 通过；取消后不留下最终名半成品（仅可能残留随机临时名） | 未执行（R8-D7 未运行） | 未执行 |
| 2.2.2 | 解压取消/暂停/恢复 | 对大归档解压：中途暂停→恢复→完成；再执行一次中途取消 | 暂停/恢复有效；完成后文件数与大小一致；取消后无半写最终文件 | 未执行（R8-D7 未运行） | 未执行 |
| 2.2.3 | 测试取消 | 对大归档执行“测试压缩包”，中途取消 | 立即停止并提示取消，不报成功 | 未执行（R8-D7 未运行） | 未执行 |

### 2.3 加密归档

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.3.1 | 7z 头部加密（`he`） | GUI 新建 7z 勾选加密文件名；用错误密码打开→重试→正确密码打开并解压；命令行执行 `hz t arc.7z -p <pw>` 与错误密码 | 错误密码提示并可重试；正确密码成功；错误密码退出码 `3` | 未执行（R8-D7 未运行） | 未执行 |
| 2.3.2 | ZIP AES | GUI 新建 zip（AES-256）→ 错误密码/正确密码流程同上；`hz l`/`hz t`/`hz x` 验证 | 与 2.3.1 行为一致；解压内容一致 | 未执行（R8-D7 未运行） | 未执行 |
| 2.3.3 | 加密归档追加/删除/重命名 | 对加密 7z/zip 分别用正确密码与错误密码执行追加、删除、重命名 | 正确密码成功；错误密码被拒绝且归档保持不变 | 未执行（R8-D7 未运行） | 未执行 |

### 2.4 分卷与合并

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.4.1 | 创建分卷 | 新建压缩窗口选择分卷大小（如 10 MB）→ 生成 `.001…N` → 打开首个卷验证或 `hz t` | 生成完整编号卷；可正常打开/校验 | 未执行（R8-D7 未运行） | 未执行 |
| 2.4.2 | 手工分卷 / 合并（SplitWindow） | 对单文件执行“分卷文件…”→ 生成 `.001…N` 与 `.hz-parts.json`；再执行“合并分卷…” | 合并前校验清单（卷数、逐卷长度、总 SHA-256）；合并结果与原文件 SHA-256 一致 | 未执行（R8-D7 未运行） | 未执行 |
| 2.4.3 | 分卷缺失 / 截断 | 删除或截断任一中间卷后再合并 | 明确失败并提示缺失/损坏；不留下最终名半成品 | 未执行（R8-D7 未运行） | 未执行 |

### 2.5 SFX 自解压

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.5.1 | 生成并运行 SFX | 使用随包 `engine\7z.sfx`（或 `7zCon.sfx`）→ 新建 SFX `.exe` → 运行生成的 EXE（Engine 测试已用 `7zCon.sfx` 自动生成并自解压验证） | 能自解压出完整内容；默认模块查找与固定哈希校验通过 | 未执行（R8-D7 未运行） | 未执行 |
| 2.5.2 | 无 SFX 模块 | 在高级选项指定不存在/非法的模块时尝试生成 SFX | 明确提示模块无效/缺失，不生成损坏 EXE | 未执行（R8-D7 未运行） | 未执行 |

### 2.6 长路径与特殊文件名

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.6.1 | 长路径（>260） | 构造总路径超过 260 字符的目录树，执行压缩、解压、浏览 | 成功，或给出明确错误；不得静默截断 | 未执行（R8-D7 未运行） | 未执行 |
| 2.6.2 | 255 字符叶名 | 创建 255 字符文件名，执行压缩、解压、分卷、SFX、重命名 | 正常成功；252+ 字符叶名分卷给出明确的 251 字符上限提示 | 未执行（R8-D7 未运行） | 未执行 |
| 2.6.3 | 大小写重命名 | 文件与目录分别执行仅大小写不同的重命名（如 `a.txt` → `A.txt`） | 成功且内容不丢失 | 未执行（R8-D7 未运行） | 未执行 |
| 2.6.4 | 保留名 / ADS / 尾点 | 在重命名、新建文件夹、新建压缩包中输入 `CON`、`a.txt:ads`、`a.` 等 | 按 `PathNameRules` 明确拒绝并提示 | 未执行（R8-D7 未运行） | 未执行 |

### 2.7 归档模式与删除

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.7.1 | 覆盖当前归档后自动重开 | 浏览 `a.7z` 时对其执行压缩覆盖（含“分别压缩”覆盖） | 成功后自动重开新归档；失败/取消回退原视图 | 未执行（R8-D7 未运行） | 未执行 |
| 2.7.2 | 解压完成后删除原包 | 打开归档 → 解压并在完成对话框选择删除原压缩包 | 删除当前打开的归档后退出归档模式并显示其父目录 | 未执行（R8-D7 未运行） | 未执行 |
| 2.7.3 | 删除源文件策略 | 分别开启/关闭“删除源文件时放入回收站”后压缩 | 默认进回收站；关闭后明确标注永久删除并二次确认；失败逐项提示 | 未执行（R8-D7 未运行） | 未执行 |

### 2.8 多实例转发

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.8.1 | 转发打开文件夹/归档 | 主实例运行后执行 `HelloZip.exe --open <文件夹>` 与 `HelloZip.exe --open <归档>` | 主实例打开目标，不新开窗口 | 未执行（R8-D7 未运行） | 未执行 |
| 2.8.2 | 启动期间转发 | 执行 `HelloZip.exe --open A` 后立即执行 `HelloZip.exe --open B` | 最终停在 B，不被首次加载重置 | 未执行（R8-D7 未运行） | 未执行 |
| 2.8.3 | 无头主实例期间转发 | 主实例运行无头命令期间，二次启动 `--open <目录或归档>` | 无头命令结束后窗口显示正确目标，不重置归档/目录 | 未执行（R8-D7 未运行） | 未执行 |
| 2.8.4 | 管道身份校验 | 由 `SingleInstance` 相关测试覆盖；记录测试结论 | 仅当前用户 SID 的服务端会收到转发参数 | 未执行（R8-D7 未运行） | 未执行 |

### 2.9 Zone.Identifier 与虚拟拖出

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 2.9.1 | Zone 传播 | 对带 `Zone.Identifier`（Mark of the Web）的归档用 GUI 与 `hz x` 解压，检查解出文件的 Zone 流 | 解出文件带相同 Zone 标记 | 未执行（R8-D7 未运行） | 未执行 |
| 2.9.2 | 超限提示 | 构造超过大小上限的 `Zone.Identifier` 流后解压 | 明确警告/记录传播失败，不静默忽略 | 未执行（R8-D7 未运行） | 未执行 |
| 2.9.3 | 虚拟拖出 | 从归档中拖出文件到资源管理器 | 解出临时副本并提示不写回；描述符名称符合 Windows 文件名校验 | 未执行（R8-D7 未运行） | 未执行 |

---

## 3. 安装链路

> 半自动脚本：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallFlow.ps1` 会自动执行框架依赖版与自包含版的 MSI 静默安装、文件/CLI/注册表校验、同版本重装、MSI 卸载清理，以及两套 Burn Setup EXE 的静默安装/卸载（可用 `-SkipBurn` / `-SkipSelfContained` 跳过单项），并核对 `SHA256SUMS.txt`；自包含版还会断言 `coreclr.dll` 等运行时文件与 `includedFrameworks` 配置，并对已安装 `HelloZip.exe` 运行 `--self-test`。脚本拒绝在已安装 HelloZip 的机器上运行，并在结束时保证卸载（除非 `-KeepInstalled`）。以下 3.1–3.6 为对应的人工/脚本核对项；Explorer 菜单可见性（3.5.2–3.5.4）仍需人工确认。

### 3.1 静默安装 MSI

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.1.1 | 默认目录静默安装 | `msiexec /i artifacts\package\HelloZip-<ver>-x64.msi /qn`（per-user，无需管理员） | 退出码 0；安装到 `%LOCALAPPDATA%\Programs\HelloZip`；`HelloZip.exe`、`hz.exe`、`HelloZip.Worker.exe`、`engine\`、`shell\<ver>\HelloZip.ShellExtension.dll`、`icons\` 齐全；开始菜单快捷方式存在 | 未执行（R8-D7 未运行） | 未执行 |
| 3.1.2 | 自定义目录安装 | 先卸载，再 `msiexec /i ... /qn INSTALLFOLDER="D:\Apps\HelloZip"` | 文件落到指定目录；`HKCU\Software\HelloZip\InstallerState\InstallDir` 记录该目录 | 未执行（R8-D7 未运行） | 未执行 |
| 3.1.3 | 安装后 CLI | 运行 `"%LOCALAPPDATA%\Programs\HelloZip\hz.exe" --version` 与 `hz formats --json` | 版本正确；格式列表为合法 JSON | 未执行（R8-D7 未运行） | 未执行 |
| 3.1.4 | 安装后 GUI | 启动 `HelloZip.exe`，浏览目录、打开归档、查看设置与右键菜单配置 | 主窗口正常；功能可用；退出干净 | 未执行（R8-D7 未运行） | 未执行 |

### 3.2 静默安装 Burn Setup EXE

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.2.1 | Burn 静默安装 | 先卸载；运行 `artifacts\package\HelloZip-<ver>-x64-setup.exe /quiet /norestart` | 退出码 0；安装结果与 3.1 等价（同一 MSI）；安装版本与产物一致 | 未执行（R8-D7 未运行） | 未执行 |

### 3.3 升级覆盖安装

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.3.1 | 跨版本升级 | 先安装旧版（如 `0.1.2`），再安装新版（如 `0.1.3`）MSI | 退出码 0；文件版本/大小更新；旧版 `shell\<oldver>\` 下 DLL 按 MajorUpgrade 规则处理、无残留旧文件；`InstallDir` 保留原安装目录；不强制重启 Explorer | 未执行（R8-D7 未运行） | 未执行 |
| 3.3.2 | 同版本重装 | 对同一版本再次执行 MSI 安装（`AllowSameVersionUpgrades`） | 安装成功且文件一致 | 未执行（R8-D7 未运行） | 未执行 |

### 3.4 卸载与残留

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.4.1 | 静默卸载 | 使用与已安装版本对应的 MSI 执行 `msiexec /x artifacts\package\HelloZip-<ver>-x64.msi /qn`（或“设置 > 应用”） | 退出码 0；`INSTALLFOLDER` 及产品自有子目录被删除；共享的 `%LOCALAPPDATA%\Programs` 保留 | 未执行（R8-D7 未运行） | 未执行 |
| 3.4.2 | 注册表清理 | 卸载后检查 `HKCU\Software\Classes\CLSID\{6f2d8c10-3a41-4b9e-9c11-417209551008}`、`HKCU\Software\Classes\*\shellex\ContextMenuHandlers\HelloZip`、`HKCU\Software\Classes\Directory\shellex\ContextMenuHandlers\HelloZip`、旧版 `{...1001..007}` 与 `\*\shell\HelloZip*`/`Directory\shell\HelloZip*` 旧动词、`HKCU\Software\Classes\HelloZip.Archive.*`、`HKCU\Software\HelloZip\InstallerState\Files` | 安装写入项被清理；旧版注册项在升级时已移除；`HKCU\Software\HelloZip` 下用户设置按设计保留 | 未执行（R8-D7 未运行） | 未执行 |
| 3.4.3 | 用户配置保留 | 卸载后检查设置与密码本（默认注册表/`--data-dir`/便携 `data\profile.json`） | 用户设置与密码本未被卸载删除 | 未执行（R8-D7 未运行） | 未执行 |

### 3.5 Shell 扩展注册与 Explorer 可见性（人工确认）

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.5.1 | 注册表检查 | 检查 `HKCU\Software\Classes\CLSID\{6f2d8c10-3a41-4b9e-9c11-417209551008}\InprocServer32` 与 `HKCU\Software\Classes\{*,Directory}\shellex\ContextMenuHandlers\HelloZip` 默认值；确认不再存在 `ExplorerCommandHandler` 顶层动词与旧 7 个 CLSID | `InprocServer32` 指向 `[INSTALLFOLDER]shell\<ver>\HelloZip.ShellExtension.dll`；两个 `ContextMenuHandlers\HelloZip` 默认值指向该 CLSID；旧注册项已清除 | 未执行（R8-D7 未运行） | 未执行 |
| 3.5.2 | Explorer 右键菜单 | 新开 Explorer 窗口（必要时重启 Explorer）→ 在“显示更多选项”中分别右键压缩包、普通文件、文件夹、多选文件，观察菜单展开过程 | 出现 HelloZip 层叠菜单（关闭层叠时为第一层平铺项）及适用子项（打开/测试/智能解压/压缩/哈希）；菜单同步一次成形，不先闪出平铺/多余项再切换 | 未执行（R8-D7 未运行） | 未执行 |
| 3.5.3 | 菜单设置生效 | 在设置中切换右键菜单显示项后再次右键 | 菜单项可见性随之变化 | 未执行（R8-D7 未运行） | 未执行 |
| 3.5.4 | 卸载后菜单消失 | 完成 3.4 卸载后右键文件/文件夹 | 不再出现 HelloZip 菜单项 | 未执行（R8-D7 未运行） | 未执行 |

### 3.6 自包含安装版（内含 .NET 10 运行时，自动/人工）

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.6.1 | 自包含 MSI 安装/重装/卸载 | `tools\Test-InstallFlow.ps1`（自动覆盖）或手工 `msiexec /i HelloZip-<ver>-x64-selfcontained.msi /qn` → 重装 → 卸载 | 退出码 0；安装目录含 `coreclr.dll`/`hostfxr.dll`/`hostpolicy.dll`/`PresentationFramework.dll`；三份 `.runtimeconfig.json` 含 `includedFrameworks` 且无共享 `framework` 依赖；已安装 `HelloZip.exe --self-test` 为 `status=OK`；卸载清理干净 | 未执行（R8-D7 未运行） | 未执行 |
| 3.6.2 | 自包含 Burn Setup 静默安装/卸载 | 运行 `HelloZip-<ver>-x64-selfcontained-setup.exe /quiet /norestart`，再静默卸载 | 退出码 0；结果与 3.6.1 等价；卸载后目录与注册项清理干净 | 未执行（R8-D7 未运行） | 未执行 |

---

## 4. 产物完整性与披露

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 4.1 | 产物清单 | 列出 `artifacts\package\` | 存在 `HelloZip-<ver>-x64-portable.zip`、`HelloZip-<ver>-x64.msi`、`HelloZip-<ver>-x64-setup.exe`、`HelloZip-<ver>-x64-selfcontained.msi`、`HelloZip-<ver>-x64-selfcontained-setup.exe`、`HelloZip-<ver>-x64-manifest.txt`、`HelloZip-<ver>-x64-selfcontained-manifest.txt`、`SHA256SUMS.txt`、`SIGNING.txt` 及对应 `.sha256` 文件 | 0.2.1 产物齐全：Portable ZIP、两个 MSI、两个 Setup EXE、两个 payload manifest、SHA256SUMS.txt、SIGNING.txt 及 5 个逐产物 .sha256；0.2.0 旧产物保留未动 | PASS |
| 4.2 | SHA-256 校验 | 对每个产物执行 `Get-FileHash <file> -Algorithm SHA256`，与 `SHA256SUMS.txt`（及对应 `.sha256`）逐项比对 | 全部一致；`SHA256SUMS.txt` 覆盖 ZIP、两个 MSI、两个 Setup EXE 与两个安装清单 | SHA256SUMS.txt 7/7 项与 Get-FileHash 一致，5/5 逐产物 .sha256 一致，BAD=0；最终哈希见 docs/RELEASE_RECORD_0.2.1.md §3 与 night_reports/R8/logs/R8-D7-sha256-verify-final.log | PASS |
| 4.3 | 签名状态 | 查看 `SIGNING.txt`；`Get-AuthenticodeSignature <exe/msi>` 检查两个 MSI、两个 Setup 与安装后的自有 EXE/DLL（`HelloZip.exe`/`HelloZip.dll`/`HelloZip.Core.dll`/`hz.exe`/`hz.dll`/`HelloZip.Worker.exe`/`HelloZip.Worker.dll`/`engine\HelloZip.Engine.dll`/`shell\<ver>\HelloZip.ShellExtension.dll`），并解出两个 Setup 内嵌的 MSI 与独立 MSI 比对 SHA-256 | 已签名：上述自有 PE 全部 `Status=Valid` 且证书链可信、证书指纹与 `SIGNING.txt` 一致；`SIGNING.txt` 逐项披露已签与未签（第三方 `7z*.dll`/`*.sfx`、自包含运行时、便携 ZIP/清单不在签名范围）；两个 Setup 内嵌 MSI 与对应独立 MSI 字节相同（SHA-256 相等）。**正常发布必须全部 `Valid`，不得使用 `-AllowUntrustedTestCertificate`**；该开关只用于自签测试（仅接受 `NotTrusted`/`UnknownError`），`SIGNING.txt` 会标记 `UNTRUSTED TEST CERTIFICATE - NOT FOR RELEASE`，这类测试产物不得发布。未签名：`SIGNING.txt` 为 `UNSIGNED` 且不宣称任何自有文件已签，发布说明明确披露并公布 `SHA256SUMS.txt`，同时给出用户校验步骤（`Get-FileHash` / `certutil` 对比 `SHA256SUMS.txt`，见 README“校验发布产物（SHA-256）”）。真实证书签名构建必须实际执行后再勾选 | 未签名路线：SIGNING.txt 首行 UNSIGNED，四个容器 Get-AuthenticodeSignature 均为 NotSigned，披露与 SHA256SUMS.txt 一致；真实受信任证书签名未执行；SIGNING 记 source commit 3ab10ea、working tree dirty（本地未跟踪规约文件） | PASS（仅未签名路线披露；真实签名未执行） |
| 4.4 | Portable ZIP 自检 | 解压 Portable ZIP 到空目录 → 运行 `HelloZip.exe` 与 `hz.exe --version`；检查 `portable.mode` 与程序旁 `data\profile.json` | 正常启动；便携模式不读写 `HKCU\Software\HelloZip` | 未执行（R8-D7 未解压运行 Portable ZIP；仅完成打包校验） | 未执行 |
| 4.5 | 文档一致性 | 核对 README / README.en 的版本号、测试数字、产物清单、已知限制与 CHANGELOG 定版章节、docs\archive\ROUND3_FINAL_REVIEW_2026-12-27.md、docs\PUBLISH_GUIDE.md（及历史 docs\RELEASE_RECORD_0.1.3.md / 0.1.2.md / 0.1.1.md / 0.1.0.md、docs\archive\PRE_RELEASE_REVIEW.md） | 一致；发布定版后无“未发布”残留；历史过程文档无残留引用 | 主文档已对齐：README/README.en 0.2.1、测试数字、产物名与已知限制；CHANGELOG 0.2.1 (2026-12-29) 无“未发布/Unreleased”残留；ROADMAP §1.1 与 docs/RELEASE_RECORD_0.2.1.md 已更新；历史 docs\archive、PUBLISH_GUIDE 与旧记录未逐项复核 | 未执行（历史文档未逐项核对；主文档已对齐） |
| 4.6 | 许可/法务 gate（REL-02，未关闭） | 确认法务对 LGPL 2.1 §6 用户替换与 `7z*.dll` SHA-256 固定的书面结论；确认 `licenses/` 是否已补齐 GNU LGPL 2.1 全文及 zstd/Brotli/LZ4 等分组件独立许可，或取得可替代的正式意见 | 未取得书面结论/未补齐材料前 **不得勾选通过**，不得宣称许可已完全核实；说明开发者/用户替换机制仍待定。本轮仅补充披露，未改加载器 pin，未随包新增许可文件 | 未关闭：REL-02 法务结论与逐组件许可材料未取得；不得勾选 PASS | 未执行（未关闭） |

---

## 5. 发布结论

- 验收人：R8-D7 发布准备（DeepSeek V4.1 Flash / `session-e5331963`）；本清单为发布准备填写稿，不是最终发布验收。
- 未通过项与处理结论（修复 / 接受 / 阻塞）：
  - 完整 Clean Verify 首次尝试：全部构建、5 套件与 WPF 自检通过，但 WPF 自检新建空目录 `%TEMP%\HelloZip.SelfTest` 触发 `%TEMP%` 残留审计 exit 1；**保留该目录（未清理 `%TEMP%`）**，完整重跑 exit 0。该自检父目录残留为既有工具/自检行为，本卡写域禁止改工具/产品源码，**阻塞正式发布前修复或明确接受**。
  - 可复现构建前两次尝试因执行环境同时存在 `HTTP_PROXY`/`http_proxy` 等大小写重复代理变量导致 MSBuild CL 任务 `MSB6001`；仅在子进程移除代理变量后重试通过（未改脚本/代码），**环境问题已绕过，记录备查**。
  - `SIGNING.txt` 记录源提交 `3ab10ea` 且工作树 dirty（两份本地未跟踪规约文件）；本卡产物为发布准备验证包，**不得作为正式发布包**；正式发布须在无本地规约文件的干净检出/最终标签提交上重建并复核哈希。
  - 真实安装/卸载（`Test-InstallFlow.ps1`）、Portable ZIP 自检、MSVC `/analyze`、真实受信任证书签名、R8-G1 整轮实机复验、6–32pt 全窗口布局、真实读屏/混合 DPI/Explorer 菜单人工项均未执行（见 1.8、2.x、3.x、4.4–4.6），**阻塞正式发布**。
  - REL-02 许可/法务 gate 未关闭；6–32pt 全窗口无截断/无重叠仍未达成（R8-D1/D4/D5 仅修复已确认的若干窗口/焦点项）。
- 发布决定：☐ 通过 ☐ 有条件通过 ☑ 不通过（本轮仅完成发布准备与工程门禁；不合并 `main`、不打 Tag、不 push、不发布，正式发布前须补齐未执行项并在干净最终提交上重建产物）
- 备注（环境、构建机、日志与截图路径）：产物目录 `artifacts\package\`（0.2.0 旧产物保留未动）；覆盖日志 `night_reports/R8/logs/R8-D7-*`；WPF 自检报告 `artifacts\verify\wpf-self-test-Release.txt`；可复现日志 `artifacts\verify\reproducible-build.log`；发布记录 [RELEASE_RECORD_0.2.1.md](RELEASE_RECORD_0.2.1.md)；未签名路线，SHA-256 见 `artifacts\package\SHA256SUMS.txt`。
