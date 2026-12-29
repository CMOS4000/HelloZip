# HelloZip 发布验收清单（Release Checklist）

- 适用版本：`0.2.1`（基线 `0.2.0`，上一发布记录见 [RELEASE_RECORD_0.2.0.md](RELEASE_RECORD_0.2.0.md)）；本文件为 R9-D6 最终发布回填，完整结果/披露/证据见 [RELEASE_RECORD_0.2.1.md](RELEASE_RECORD_0.2.1.md)。
- 记录人 / 日期 / 基准提交 / 构建机环境：R9-D6（DeepSeek V4.1 Flash / `session-e5331963`）/ 2026-12-29 / 发布标签 `v0.2.1` → 提交 `e1ebd25`（产物来源）；当前 HEAD `a3fdadc`（其后仅测试脚本 `tools/Test-InstallFlow.ps1` 修复，不改变 Tag 或已上传产物）；Windows 11 IoT Enterprise LTSC 10.0.26100 x64，.NET SDK 11.0.101，MSVC 14.52.37025（v145），WiX 5.0.2+aa65968c，Python 3.14
- 产物目录：`artifacts\package\`（5 产物 + 2 清单 + 5 个逐产物 `.sha256` + `SHA256SUMS.txt` + `SIGNING.txt` = 14 个 0.2.1 Release 资产；0.2.0 旧资产保留未动）
- 使用说明：结果列仅填 `PASS`、`FAIL`、`未执行`；许可/法务项以 `未核实` 披露（按 0.2.0 先例）。`PASS` 仅用于已有实际证据的检查项；**未执行项保持未执行，不勾 PASS；`未核实` 不等于通过**。R8-G1 在 `39e7702` 的部分抽检及 R8-D7 在 `39e7702` 的 fuzz/可复现结果均早于最终提交 `e1ebd25`，只作为历史参考写入实际结果，不代替最终提交上的整项验收。

---

## 1. 构建与测试

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 1.1 | Clean 全量验证 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean` | 退出码 0；原生/托管 0 警告 0 错误；五套件通过；可见 WPF 自检 `status=OK`、`window_visible=True`、`dialogs_ok`/`workflow_ok`/`screenshot_ok=True`、`abi=3`；`%TEMP%` 审计 new entries=0 | **PASS（最终提交 `e1ebd25`）**：R9-D4 `Package-HelloZip.ps1 -Clean`（exit 0，426.1 s）内部完整 Clean Verify ALL PASS：0 warnings / 0 errors；Engine 174（另 2 条 Flaky SKIP）/ Core 66 / App 121 / CLI 36 / ShellExtension 9 = **406 passed / 0 failed**；WPF `status=OK`、window_visible=True、graceful exit 0、65 formats / 36 codecs；`%TEMP%` dirs=46 files=39 new entries=0 removed=0；`Build source: clean tree at commit e1ebd25`（`night_reports/R9/logs/R9-D4-local-package.log`）。R9-D2 在 `ac3341c` 独立完整 Verify 亦 exit 0（319.3 s、406 passed，`R9-D2-verify-full.log`）。R8-D7 首次失败（SelfTest 空目录）已由 R9-D2 关闭。 | PASS |
| 1.2 | 安装脚本静态检查 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1` | 退出码 0，`PASS  Build/packaging/WiX checks...` | **PASS**：R9-D5R 运行 exit 0；`Generated Payload.wxi matches payload manifest: HelloZip-0.2.1-x64-selfcontained-manifest.txt (460 files)`；PS5.1 parse/WiX XML/retired script/path-junction/payload whitelist/71-extension & shell-extension CLSID alignment PASS（`night_reports/R9/logs/R9-D5R-installer-scripts.log`）。 | PASS |
| 1.3 | 模糊测试（默认三模式） | 完成 1.1 构建 `hz.exe` 后依次 `python tools\fuzz_archives.py --mode t/l/x` | 每模式 `seeds=14 expected=14`、`mutants=504`、`anomalies=0`、退出 0，临时根清理 | **未执行（最终提交 `e1ebd25` 未复跑）**：R8-D7 历史基线 `39e7702` 曾在 t/l/x 各 504 mutants、0 anomalies、t/l/x 180.5/166.3/180.3 s（`night_reports/R8/logs/R8-D7-fuzz-*`）；该历史结果不作为最终提交 PASS。 | 未执行 |
| 1.4 | 模糊测试（加量，可选） | `$env:HZ_FUZZ_PER_SEED=144; python tools\fuzz_archives.py --mode t/l` | `anomalies=0`；记录样本数/耗时/环境 | 未执行（R8-D7 与 R9 均未运行加量 fuzz）。 | 未执行 |
| 1.5 | 版本号一致 | `hz.exe --version`；核对 `Directory.Build.props` 与 `artifacts\package\` 文件名 | `hz 0.2.1`；版本字段与产物名一致 | **PASS**：R9-D4 打包日志 `CLI staged ... hz --version = 0.2.1`、产物名均为 `HelloZip-0.2.1-*`；R9-D5R 安装后 `hz.exe --version` = `hz 0.2.1`（`R9-D5R-test-install-flow.log`）；`Directory.Build.props` 五处版本字段 0.2.1 / 0.2.1.0。 | PASS |
| 1.6 | 打包与校验和 | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean` | 退出码 0；生成 5 产物/2 清单/5 `.sha256`/`SHA256SUMS.txt`/`SIGNING.txt`；自包含 runtime 校验、MSI ICE、Burn 内嵌一致；`SHA256SUMS` 与逐产物一致 | **PASS（本地干净重建）**：CI 因附注标签校验缺陷失败未产出草稿，按回退在干净 `e1ebd25` 运行 `Package-HelloZip.ps1 -Clean` exit 0（426.1 s，`R9-D4-local-package.log`）；`SIGNING.txt` = `UNSIGNED` + `working tree clean` + `source commit e1ebd25`；5 产物 + 2 清单 + 5 `.sha256` + `SHA256SUMS.txt` + `SIGNING.txt` = 14 资产；R9-D4 独立下载后 `SHA256SUMS` 7/7、`.sha256` 5/5、实际哈希全一致 `BAD=0`（`R9-D4-local-sha256.log`、`R9-D4-draft-verify.log`）；R9-D6 发布前/发布后再校验（见 §4.2）。 | PASS |
| 1.7 | 可复现构建（可选） | `powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-ReproducibleBuild.ps1` | 退出码 0；12 个关键二进制连续两次 Clean 构建全部 `MATCH` | **未执行（最终提交 `e1ebd25` 未复跑）**：R8-D7 历史基线 `39e7702` 在子进程移除重复代理环境变量后 12/12 MATCH（77.3 s，`night_reports/R8/logs/R8-D7-reproducible-attempt3.log`）；该历史结果不作为最终提交 PASS。 | 未执行 |
| 1.8 | 原生静态分析（可选） | 按 `docs/STATIC_ANALYSIS.md` 对 Engine 与 ShellExtension 运行 MSVC `/analyze` | 0 告警 0 错误（或记录处理结论） | 未执行（R8-D7 与 R9 均未运行 MSVC `/analyze`）。 | 未执行 |

---

## 2. 真实场景

> 本节全部检查项在最终提交 `e1ebd25` 上**未按整项执行**，因此全部保持 `未执行`，不因 R8-G1 的历史抽检或 R9-D5R 的安装/菜单验证而勾选 PASS。R8-G1（`39e7702`，见发布记录 §3.1）的抽检结论只作参考；R9-D6 未新增本节测试。

### 2.1 大目录与慢共享
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.1.1 | ≥5 万文件目录浏览 | 5 万文件目录打开/滚动/排序/切换视图，响应正常 | 未执行（最终提交未运行）。 | 未执行 |
| 2.1.2 | 5 万文件压缩与解压 | 5 万文件 7z/zip 压缩、解压完整可取消 | 未执行（最终提交未运行）。 | 未执行 |
| 2.1.3 | 慢盘或 UNC 共享（人工） | UI 不长时间无响应，失败明确提示并保持原视图 | 未执行（最终提交未运行）。 | 未执行 |

### 2.2 取消 / 暂停 / 恢复
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.2.1 | 压缩取消/暂停/恢复 | ≥1GB 压缩暂停→恢复→完成；再中途取消；不留最终名半成品 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 仅验证暂停 UI 与取消，恢复至完成未测，不计 PASS）。 | 未执行 |
| 2.2.2 | 解压取消/暂停/恢复 | 大归档解压暂停/恢复/完成及中途取消；无半写最终文件 | 未执行（最终提交未运行；R8-G1 @39e7702 未测）。 | 未执行 |
| 2.2.3 | 测试取消 | 大归档测试中途取消立即停止并提示取消 | 未执行（最终提交未运行；R8-G1 @39e7702 未测）。 | 未执行 |

### 2.3 加密归档
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.3.1 | 7z 头部加密（`he`） | GUI 错误/正确密码流程；`hz t` 错误密码退出 3 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 CLI 抽检通过，不作整项 PASS）。 | 未执行 |
| 2.3.2 | ZIP AES | GUI 错误/正确密码流程；`hz l/t/x` 一致 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 CLI 抽检通过，不作整项 PASS）。 | 未执行 |
| 2.3.3 | 加密归档追加/删除/重命名 | 正确密码成功；错误密码拒绝且归档不变 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 CLI 抽检通过，不作整项 PASS）。 | 未执行 |

### 2.4 分卷与合并
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.4.1 | 创建分卷 | GUI 选择分卷大小生成 `.001…N`，可打开/校验 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 用 CLI 创建并 GUI 打开抽检，不作整项 PASS）。 | 未执行 |
| 2.4.2 | 手工分卷 / 合并（SplitWindow） | GUI 分卷→`.hz-parts.json`→合并，SHA-256 与原一致 | 未执行（最终提交未运行；R8-G1 @39e7702 仅 CLI combine，SplitWindow GUI 未测）。 | 未执行 |
| 2.4.3 | 分卷缺失 / 截断 | 缺失/截断中卷明确失败，不留下最终名半成品 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 CLI 抽检通过，不作整项 PASS）。 | 未执行 |

### 2.5 SFX 自解压
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.5.1 | 生成并运行 SFX | 用随包 `7z.sfx`/`7zCon.sfx` 生成 SFX 并自解压完整 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 用 `7zCon.sfx` 拼装运行抽检通过，不作整项 PASS）。 | 未执行 |
| 2.5.2 | 无 SFX 模块 | 高级选项指定非法模块明确拒绝，不生成损坏 EXE | 未执行（最终提交未按整项执行；R8-G1 @39e7702 抽检通过，不作整项 PASS）。 | 未执行 |

### 2.6 长路径与特殊文件名
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.6.1 | 长路径（>260） | 压缩/解压/浏览成功或明确错误，不静默截断 | 未执行（最终提交未运行）。 | 未执行 |
| 2.6.2 | 255 字符叶名 | 压缩/解压/分卷/SFX/重命名正常；分卷给明确上限提示 | 未执行（最终提交未运行）。 | 未执行 |
| 2.6.3 | 大小写重命名 | 仅大小写不同重命名成功且内容不丢失 | 未执行（最终提交未运行）。 | 未执行 |
| 2.6.4 | 保留名 / ADS / 尾点 | `CON`、`a.txt:ads`、`a.` 等被明确拒绝并提示 | 未执行（最终提交未运行）。 | 未执行 |

### 2.7 归档模式与删除
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.7.1 | 覆盖当前归档后自动重开 | 覆盖成功后自动重开新归档；失败/取消回退原视图 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 抽检通过，不作整项 PASS）。 | 未执行 |
| 2.7.2 | 解压完成后删除原包 | 删除当前打开归档后退出归档模式并显示父目录 | 未执行（最终提交未运行；R8-G1 @39e7702 未测）。 | 未执行 |
| 2.7.3 | 删除源文件策略 | 默认进回收站；关闭后明确标注永久删除并二次确认；失败逐项提示 | 未执行（最终提交未做真实删除；R8-G1 @39e7702 仅核验 UI 文案，未做实删）。 | 未执行 |

### 2.8 多实例转发
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.8.1 | 转发打开文件夹/归档 | 主实例运行后转发，不新开窗口 | 未执行（最终提交未按整项执行；R8-G1 @39e7702 抽检通过，不作整项 PASS）。 | 未执行 |
| 2.8.2 | 启动期间转发 | 连续启动 `--open A` 后 `--open B`，最终停在 B | 未执行（最终提交未按整项执行；R8-G1 @39e7702 抽检通过，不作整项 PASS）。 | 未执行 |
| 2.8.3 | 无头主实例期间转发 | 无头命令结束后窗口显示正确目标，不重置 | 未执行（最终提交未运行；R8-G1 @39e7702 未测）。 | 未执行 |
| 2.8.4 | 管道身份校验 | 仅当前用户 SID 的 SingleInstance 服务端收到转发参数 | 未执行（最终提交未单独复核该结论；R8-G1 @39e7702 未测）。 | 未执行 |

### 2.9 Zone.Identifier 与虚拟拖出
| 编号 | 检查项 | 简要验收内容 | 实际结果 | 结果 |
|---|---|---|---|---|
| 2.9.1 | Zone 传播 | GUI/CLI 解压带 MotW 归档，解出文件带相同 Zone | 未执行（最终提交未运行）。 | 未执行 |
| 2.9.2 | 超限提示 | 超限 Zone.Identifier 明确警告/记录失败，不静默忽略 | 未执行（最终提交未运行）。 | 未执行 |
| 2.9.3 | 虚拟拖出 | 从归档拖出到资源管理器解出临时副本并提示不写回；名称校验合规 | 未执行（最终提交未运行）。 | 未执行 |

---

## 3. 安装链路

> R9-D5R 实际执行：`pwsh -NoProfile -File tools\Test-InstallFlow.ps1 -OldMsiPath artifacts\package\HelloZip-0.2.0-x64.msi` → **exit 0，37.1 s，467 checks PASS**（日志 `night_reports/R9/logs/R9-D5R-test-install-flow.log`）；随后手动安装 0.2.1 做 3.5 人工确认并手动卸载清理（`R9-D5R-install-0.2.1-msi.log`、`R9-D5R-uninstall-0.2.1.txt`）。安装脚本旧版 CLSID 过期断言修复提交为 `a3fdadc`（仅测试脚本，Tag 仍 `e1ebd25`）。

### 3.1 静默安装 MSI
| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.1.1 | 默认目录静默安装 | `msiexec /i artifacts\package\HelloZip-0.2.1-x64.msi /qn`（per-user） | 退出 0；安装到 `%LOCALAPPDATA%\Programs\HelloZip`；文件齐全；开始菜单快捷方式存在 | **PASS**：R9-D5R 手动 `msiexec /i ... /qn /norestart` exit 0（`R9-D5R-install-0.2.1-msi.log`）；`HelloZip.exe`/`hz.exe`（`hz 0.2.1`）/`HelloZip.Worker.exe`/`HelloZip.Core.dll`/native engine DLL/ZS 7z.dll/official 7z.dll/7z.sfx/7zCon.sfx/`shell\0.2.1\HelloZip.ShellExtension.dll`/icons/README/THIRD_PARTY_NOTICES 齐全（Test-InstallFlow 文件断言）；开始菜单 `HelloZip.lnk` 存在。 | PASS |
| 3.1.2 | 自定义目录安装 | 先卸载，再 `msiexec /i ... /qn INSTALLFOLDER="D:\Apps\HelloZip"` | 文件落指定目录；`InstallerState\InstallDir` 记录该目录 | 未执行（R9 未测试自定义目录安装）。 | 未执行 |
| 3.1.3 | 安装后 CLI | 运行已安装 `hz.exe --version` 与 `hz formats --json` | 版本正确；格式列表为合法 JSON | 未执行（整项未完成：R9-D5R 已确认 `hz --version` = `hz 0.2.1`；`hz formats --json` 安装态输出未单独核对）。 | 未执行 |
| 3.1.4 | 安装后 GUI | 启动 `HelloZip.exe`，浏览目录、打开归档、查看设置与右键菜单配置 | 主窗口正常；功能可用；退出干净 | 未执行（整项未完成：R9-D5R 为 3.5.3 启动已安装主窗、打开设置页切换并恢复“层叠右键菜单”、正常关闭；未完成浏览目录与打开归档的完整 GUI 走查）。 | 未执行 |

### 3.2 静默安装 Burn Setup EXE
| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.2.1 | Burn 静默安装 | 先卸载，运行 `HelloZip-0.2.1-x64-setup.exe /quiet /norestart` | 退出 0；安装结果与 3.1 等价；版本一致 | **PASS**：R9-D5R Test-InstallFlow 执行 `Burn Setup EXE silent install` 与卸载全程 PASS（exit 0；文件/hz 0.2.1/Shell 扩展/InstallerState/快捷方式/ProgID/RegisteredApplications 断言；`R9-D5R-test-install-flow.log`）。 | PASS |

### 3.3 升级覆盖安装
| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.3.1 | 跨版本升级 | 先安装旧版 0.2.0（`HelloZip-0.2.0-x64.msi`），再安装 0.2.1 MSI | 退出 0；版本更新；旧 `shell\<oldver>\` 与旧注册清理；`InstallDir` 保留；不强制重启 Explorer | **PASS**：R9-D5R Test-InstallFlow 实测 0.2.0→0.2.1：`hz 0.2.1`；`InprocServer32` 指向 `shell\0.2.1\HelloZip.ShellExtension.dll`；`*`/`Directory` Handlers=`{…1008}`；legacy CLSID 1001–1007 与旧 `*\shell\HelloZip*`/`Directory\shell\HelloZip*` 均不存在；旧 `shell\0.2.0` 目录移除；`InstallerState\InstallDir` 保留（467 checks PASS，37.1 s）。 | PASS |
| 3.3.2 | 同版本重装 | 对同一版本再次执行 MSI 安装（`AllowSameVersionUpgrades`） | 安装成功且文件一致 | **PASS**：R9-D5R Test-InstallFlow `Same-version reinstall` 阶段文件/版本/注册表/InstallDir 断言全部 PASS（同上日志）。 | PASS |

### 3.4 卸载与残留
| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.4.1 | 静默卸载 | 对已安装版本执行 `msiexec /x ... /qn`（或 MSI 登记 ProductCode） | 退出 0；`INSTALLFOLDER` 及产品自有子目录删除；共享 `%LOCALAPPDATA%\Programs` 保留 | **PASS**：R9-D5R Test-InstallFlow 的 MSI/Burn/自包含 MSI/自包含 Burn 卸载阶段全部 exit 0 且安装目录移除、共享父目录保留；R9-D5R 手动 `msiexec /x {DB35B4FF-CF14-45E9-8B4A-6B804C5A6598} /qn /norestart` exit 0，安装目录不存在（`R9-D5R-uninstall-0.2.1.txt`）。 | PASS |
| 3.4.2 | 注册表清理 | 卸载后检查 CLSID `{…1008}`、`*`/`Directory` Handlers、legacy 1001–1007/旧动词、`HelloZip.Archive.*`、`InstallerState\Files` 等 | 安装写入项清理；旧注册已移除；`HKCU\Software\HelloZip` 用户设置保留 | **PASS**：手动卸载后 `InstallerState`、CLSID `{…1008}`、两个 Handlers、`RegisteredApplications` 的 HelloZip 值、`HelloZip.Archive`/`HelloZip.Archive.zip` ProgID、开始菜单目录/快捷方式、HKLM/HKCU Uninstall 项均不存在；Test-InstallFlow 同样断言 legacy 1001–1007/旧动词/ProgID/RegisteredApplications/InstallerState 清理 PASS（`R9-D5R-uninstall-0.2.1.txt`、`R9-D5R-test-install-flow.log`）。 | PASS |
| 3.4.3 | 用户配置保留 | 卸载后检查设置与密码本（默认注册表/`--data-dir`/便携 `data\profile.json`） | 用户设置与密码本未被卸载删除 | **PASS**：手动卸载后 `HKCU\Software\HelloZip` 保留 `FM,FontSettings,Options,PasswordBook` 子键；`Options` 值保持/恢复为 `ExplorerContextMenuMask=20`、`CascadedExplorerMenu=0`、`HideExplorerMenuIcons=1`（`R9-D5R-uninstall-0.2.1.txt`；卸载前设置 UI 切换并恢复记录 `R9-D5R-menu-settings.txt`）。未注入真实用户密码本内容；验证限于现有配置键/值保留。 | PASS |

### 3.5 Shell 扩展注册与 Explorer 可见性（人工确认）
| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.5.1 | 注册表检查 | 检查 `CLSID\{…1008}\InprocServer32` 与 `{*,Directory}\shellex\ContextMenuHandlers\HelloZip`，确认无 `ExplorerCommandHandler` 顶层旧动词与旧 7 CLSID | `InprocServer32` → `shell\0.2.1\HelloZip.ShellExtension.dll`；两 Handlers=`{…1008}`；旧注册清除 | **PASS**：Test-InstallFlow 升级/重装/卸载及 R9-D5R 手动安装后核对：`InprocServer32=…\shell\0.2.1\HelloZip.ShellExtension.dll`、`*`/`Directory` Handlers=`{6f2d8c10-3a41-4b9e-9c11-417209551008}`、旧 1001–1007 与旧 `*\shell\HelloZip*`/`Directory\shell\HelloZip*` 均不存在（`R9-D5R-test-install-flow.log`、`R9-D5R-install-0.2.1-msi.log`）。 | PASS |
| 3.5.2 | Explorer 右键菜单 | 新开 Explorer → 分别右键压缩包、普通文件、文件夹、多选文件，观察菜单（含层叠/关闭层叠平铺项） | 出现 HelloZip 层叠菜单（关闭层叠时为第一层平铺项）及适用子项；菜单同步一次成形，不先闪出多余项再切换 | **PASS（实机经典右键，默认 mask=20、Cascaded=0）**：四类对象系统右键实测——zip `智能解压`；普通文件/文件夹/多选 `新建压缩包`，均平铺可见；设置 UI 打开层叠后 zip 菜单变为 `HelloZip` 根+子项 `智能解压`；截图/文本日志见 `R9-D5R-context-menu-zip.png`、`R9-D5R-menu-{plain-file,folder,multi-select,cascaded-zip}.png` 与 `night_reports/R9/logs/R9-D5R-menu-*.txt`。其它第三方项（`新建压缩包 (Bandizip)...`、`智能解压到此处`）不属于 HelloZip。未单独测量首帧闪烁时序，未启用其它 mask 子项（打开/测试/哈希等）。 | PASS |
| 3.5.3 | 菜单设置生效 | 在设置中切换右键菜单显示项后再次右键 | 菜单项可见性随之变化 | **PASS**：启动已安装 0.2.1，在“设置→菜单与集成”通过 UI 将“层叠右键菜单”从未勾选切为勾选，`Options` 即时持久化为 `CascadedExplorerMenu=1`（mask=20、HideIcons=1）；Explorer zip 菜单由平铺 `智能解压` 变为 `HelloZip > 智能解压`（截图 `R9-D5R-menu-cascaded-zip.png`、菜单转储 `R9-D5R-menu-cascaded-zip.txt`）；随后经同一 UI 切回未勾选并确认恢复 20/0/1（`R9-D5R-settings-cascaded-on.png`、`R9-D5R-menu-settings.txt`）。 | PASS |
| 3.5.4 | 卸载后菜单消失 | 完成 3.4 卸载后右键文件/文件夹 | 不再出现 HelloZip 菜单项 | **PASS**：手动卸载 0.2.1 exit 0 后在同一 Explorer 对 zip/普通文件/文件夹/多选再次系统右键；四份菜单日志均无 `HelloZip` 项，仅剩第三方项；截图 `R9-D5R-menu-after-uninstall-{zip,plain-file,folder,multi-select}.png`、日志 `night_reports/R9/logs/R9-D5R-menu-after-uninstall-*.txt`。Explorer 窗口已关闭。 | PASS |

### 3.6 自包含安装版（内含 .NET 10 运行时）
| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 3.6.1 | 自包含 MSI 安装/重装/卸载 | `Test-InstallFlow.ps1` 自动覆盖或手工 `msiexec /i HelloZip-0.2.1-x64-selfcontained.msi /qn` → 重装 → 卸载 | 退出 0；含 `coreclr.dll`/`hostfxr.dll`/`hostpolicy.dll`；三份 `.runtimeconfig.json` 为 `includedFrameworks`；已安装 `HelloZip.exe --self-test status=OK`；卸载清洁 | **PASS**：R9-D5R Test-InstallFlow `Self-contained MSI silent install` / `same-version reinstall` / `uninstall` 全阶段 PASS：三者 runtime 文件安装；三份 runtimeconfig 为 self-contained（includedFrameworks、无共享 framework）；已安装 `HelloZip.exe --self-test` exit 0 且 `status=OK`；卸载清理断言 PASS（`R9-D5R-test-install-flow.log`）。 | PASS |
| 3.6.2 | 自包含 Burn Setup 静默安装/卸载 | 运行 `HelloZip-0.2.1-x64-selfcontained-setup.exe /quiet /norestart` 再静默卸载 | 退出 0；结果与 3.6.1 等价；卸载后目录/注册项清洁 | **PASS**：R9-D5R Test-InstallFlow `Self-contained Burn Setup EXE silent install` / `uninstall` 全阶段 PASS（runtime 三文件、三份 includedFrameworks、`--self-test status=OK`、目录/InstallerState/CLSID/Handlers/ProgID/RegisteredApplications/开始菜单清理断言；同上日志）。 | PASS |

---

## 4. 产物完整性与披露

| 编号 | 检查项 | 操作步骤 | 预期结果 | 实际结果 | 结果 |
|---|---|---|---|---|---|
| 4.1 | 产物清单 | 列出 `artifacts\package\` 与 Release 资产 | 5 个产物（portable ZIP、两 MSI、两 Setup EXE）+ 2 payload 清单 + 5 `.sha256` + `SHA256SUMS.txt` + `SIGNING.txt`，共 14 个 0.2.1 资产；0.2.0 旧资产保留 | **PASS**：R9-D4 创建/上传 14 资产；R9-D5R 手动安装/卸载使用最终产物；R9-D6 发布前/发布后 API 均核对 14/14 名称、大小、`state=uploaded`/正式发布与 `digest`；本地 `artifacts\package` 同 14 文件（另有 0.2.0 旧资产未动）。清单见发布记录 §2.4。 | PASS |
| 4.2 | SHA-256 校验 | 对每产物 `Get-FileHash -Algorithm SHA256`，与 `SHA256SUMS.txt` 及逐产物 `.sha256` 比对 | 7/7 汇总、5/5 `.sha256`、实际哈希全一致，`BAD=0` | **PASS**：R9-D4 独立下载后 `BAD=0`（7/7 + 5/5）；R9-D6 发布前本机/草稿资产 `digest` 全量核对与发布后从正式 Release 下载 14 资产复算均通过（详见 `night_reports/R9/logs/R9-D6-preflight.log`、`R9-D6-publish.log`、`R9-D6-postpublish-verify.log` 与 R9-D6 报告）。 | PASS |
| 4.3 | 签名状态 | 查看 `SIGNING.txt`；`Get-AuthenticodeSignature` 检查两 MSI、两 Setup 与安装后自有 EXE/DLL，并解出 Setup 内嵌 MSI 与独立 MSI 比对 | 已签名路线须全部 `Status=Valid`；未签名路线 `SIGNING.txt=UNSIGNED`、不宣称已签、发布说明披露并公布 `SHA256SUMS.txt`+校验步骤；内嵌 MSI 与独立 MSI 一致 | **PASS（仅未签名路线披露；真实受信任签名未执行）**：最终 `SIGNING.txt` 首行 `HelloZip 0.2.1 Authenticode signing status: UNSIGNED`，记录 `source commit e1ebd25; working tree clean`；R9-D6 复核四容器 `Get-AuthenticodeSignature` 均 `NotSigned`；R9-D6 Release 说明含未签名披露、SmartScreen 提醒、`Get-FileHash`/`certutil`/批量核对 `SHA256SUMS.txt` 的步骤并附全文，API 返回正文与留档逐字一致。真实受信任证书签名与签名链 `Valid` 未执行。 | PASS |
| 4.4 | Portable ZIP 自检 | 解压 Portable ZIP 到空目录 → 运行 `HelloZip.exe` 与 `hz.exe --version`；检查 `portable.mode` 与 `data\profile.json` | 正常启动；便携模式不读写 `HKCU\Software\HelloZip` | 未执行（最终提交 e1ebd25 未解压运行 Portable ZIP；R9-D1 的隔离便携复验使用 Release 输出副本而非发布 ZIP，不替代本项）。 | 未执行 |
| 4.5 | 文档一致性 | 核对 README/README.en 版本/测试数/产物/限制与 CHANGELOG、ROADMAP、旧发布记录、PUBLISH_GUIDE、docs/archive 等 | 一致；无未发布残留；历史引用无矛盾 | 未执行（整项未完成：R9-D6 已将 0.2.1 发布记录/清单/CHANGELOG 的状态与已知限制对齐；README/README.en 主文档已于 R8-D7 对齐并由 R9-D4 打包校验；历史 `docs/archive/*`、旧记录与 `PUBLISH_GUIDE.md` 未逐项复核）。 | 未执行 |
| 4.6 | 许可/法务 gate（REL-02） | 确认法务对 LGPL 2.1 §6 用户替换与 `7z*.dll` SHA-256 固定的书面结论；确认 `licenses/` 是否补齐 LGPL 2.1 全文及 zstd/Brotli/LZ4 等分组件许可或替代意见 | 未取得书面结论/未补齐材料前不得勾选通过，不得宣称许可已完全核实 | **未核实**：按 0.2.0 先例披露；未取得法务书面结论、未补齐逐组件许可材料，不宣称许可已完全核实；未改加载器 pin、未随包新增许可文件。 | 未核实 |

---

## 5. 发布结论

- 验收/回填人：R9-D6（DeepSeek V4.1 Flash / `session-e5331963`）。
- 发布决定：**☑ 通过并发布（在披露范围内）**；`0.2.1` 最终产物来自 `e1ebd25` 干净本地重建；Tag `v0.2.1` 仍指向 `e1ebd25`，其后 `a3fdadc` 仅修改测试脚本，不改变已上传产物。
- 未执行/未核实项（不阻塞本次经用户授权的发布，但不得宣称已完成）：1.3 默认 fuzz 与 1.7 可复现构建在最终提交未复跑（仅保留 R8-D7 @39e7702 历史结果）；1.4 加量 fuzz、1.8 MSVC `/analyze`；§2 全部真实场景整项；3.1.2 自定义目录安装、3.1.3 `hz formats --json`、3.1.4 安装版 GUI 完整走查；4.4 Portable ZIP 解压自检；4.5 历史文档未逐项复核；4.6 许可/法务 **未核实**；真实受信任证书签名未执行（仅未签名路线披露）；R8-G1 后未整轮复跑清单 §2/§3；6–32pt 全窗口无截断/无重叠未整体达成（R9-G1 已实测：32pt `PasswordBookWindow` PASS、32pt `SettingsWindow` FAIL = R9-F1，未修复并已随 0.2.1 发布，修复需发 0.2.2）；真实读屏/高对比度/混合 DPI/拔屏等仍有未验证项；`release.yml` 附注标签校验缺陷已在 `ab8e88f`（R9-D7）修复，CI 自动产出 Draft 仍未在 GitHub 托管 runner 上实跑验证。
- 发布后复核（R9-D6）：Publish **成功**（`draft=false`，`published_at=2026-12-29T12:48:39Z` / 20:48:39 +08:00）；Release URL `https://github.com/CMOS4000/HelloZip/releases/tag/v0.2.1`，id `502333645`。公开 API 与公开页面（HTTP 200）核对 14/14 资产、`tag_name=v0.2.1`、非 prerelease、目标 `e1ebd25`；从正式 Release 下载全部 14 资产复算 SHA-256/大小/`digest` 全一致；公开 Release 主页面含 `SIGNING.txt`/未签名披露与 `SHA256SUMS.txt` 校验步骤，其加载的 `expanded_assets/v0.2.1` 片段含全部 14 资产名（14/14）；发布说明与留档逐字一致且含校验步骤。日志 `night_reports/R9/logs/R9-D6-{preflight,publish,postpublish-verify,postpublish-download-verify,page-assets-verify}.log`、`R9-D6-published-release.json`，页面快照 `night_reports/R9/evidence/R9-D6-release-page.html`、`R9-D6-release-expanded-assets.html`；详见 R9-D6 报告。远程 Tag `v0.2.1` 未被移动。
- 备注：产物目录 `artifacts\package\`；发布记录 [RELEASE_RECORD_0.2.1.md](RELEASE_RECORD_0.2.1.md)；所有证据日志/截图位于 `night_reports/R9/`（不入库）；未签名路线，SHA-256 见 `artifacts\package\SHA256SUMS.txt` 与发布记录 §2.4。
