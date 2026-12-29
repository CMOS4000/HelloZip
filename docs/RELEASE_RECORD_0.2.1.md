# HelloZip 0.2.1 发布验收记录（Release Record）

- **适用版本**：`0.2.1`（上一版本 `0.2.0`，记录见 [RELEASE_RECORD_0.2.0.md](RELEASE_RECORD_0.2.0.md)）
- **记录日期**：2026-12-29（Asia/Shanghai，+08:00）
- **发布版本提交（Tag）**：附注标签 `v0.2.1`（tag 对象 `d7867305d1b036cccfc676f58bfcf6a54a0288ac`）→ 提交 `e1ebd2542a02ecbed065bc84d787d5991ec11534`（`main` 与 `dev/v0.2.1` 在打标签时均为此提交）
- **标签之后的提交**：`a3fdadcb4bf5bdae0f8cfa2a8ea5760c8c926bb8`（2026-12-29T20:36:05+08:00，R9-D5R）仅修改 `tools/Test-InstallFlow.ps1`（将过期旧版 CLSID 断言改为读取旧版实际注册 CLSID），已快进 `dev/v0.2.1` 与 `main` 并 push；**不移动 Tag `v0.2.1`，不改动、不重建、不替换已上传的 0.2.1 发布产物**。R9-D6 回填工作以 `a3fdadc` 为 HEAD，工作树仅有本卡对 `docs/RELEASE_RECORD_0.2.1.md`、`docs/RELEASE_CHECKLIST.md`、`CHANGELOG.md` 的回填改动（R9-D6 写域不含 Git 提交/推送）。
- **最终产物来源**：**本地干净重建**。CI `release.yml` 在标签推送后因附注标签校验缺陷失败、未产出草稿；按回退路径在干净工作树、`HEAD=e1ebd25` 运行 `pwsh -NoProfile -File tools/Package-HelloZip.ps1 -Clean` 重建全部 0.2.1 产物并上传现有 Draft Release（R9-D4），R9-D6 校验后正式发布。`SIGNING.txt` 记录 `source commit e1ebd2542a02ecbed065bc84d787d5991ec11534; working tree clean`。
- **发布形态**：便携 ZIP、框架依赖版 MSI/Setup EXE、自包含 MSI/Setup EXE、两份 payload 清单、逐产物 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`（未签名披露），共 14 个 Release 资产。
- **发布状态**：**已发布**（R9-D6 人工 Publish；Release id `502333645`，`draft=false`，`published_at=2026-12-29T12:48:39Z`，即 Asia/Shanghai `2026-12-29 20:48:39 +08:00`；URL `https://github.com/CMOS4000/HelloZip/releases/tag/v0.2.1`）。
- **签名路线**：未签名路线（`SIGNING.txt` 首行 `Authenticode signing status: UNSIGNED`；四个容器 `Get-AuthenticodeSignature` 均为 `NotSigned`）。发布说明明确披露未签名并给出 `SHA256SUMS.txt` 校验步骤。真实受信任证书签名未执行。
- **许可/法务（REL-02）**：**未核实**（按 0.2.0 先例披露；未取得法务书面结论/未补齐逐组件许可材料，不宣称许可已完全核实）。

## 1. 本次变更范围

0.2.1 汇总 `main@7cf845c` 之后开发线（R6、R7、R8）的全部成果，并包含 R9 发布收口修复；完整条目见 [CHANGELOG.md](../CHANGELOG.md) 的 `0.2.1 (2026-12-29)` 章节。主要内容：

1. **R8-D1–D7**：32pt 主窗启动崩溃、`%TEMP%` 不可写时光标构造回退、32pt `HashWindow`/`CreateArchiveWindow` 布局、密码显隐焦点回归、Engine A3 flaky 隔离、版本升为 `0.2.1` / `0.2.1.0`、README/CHANGELOG/ROADMAP 对齐、三形态打包与校验。
2. **R9-D1**：修完 `%TEMP%` 不可写时的残留崩溃链——WPF 内置 `GridViewColumnHeader` 的 split cursor 仍会向 `%TEMP%` 写临时文件；不可写时改用不含 `PART_HeaderGripper` 的列头模板并禁用列重排/列宽拖拽，正常可写 TEMP 模式不变。新增真实控件回归，App 套件至 121 项；隔离便携只读 + TEMP/TMP 指向文件的实机前台复验正常启动、降级横幅可见、退出码 0。
3. **R9-D2**：自检不再在 `%TEMP%` 遗留空目录 `HelloZip.SelfTest`（仅清理本进程创建的临时项，失败时保留证据并打印路径）；干净机器首次完整 Clean Verify 退出 0、406 passed / 0 failed、`%TEMP%` 审计 `new entries=0`。
4. **R9-D3R**：合并发布工作流（`release.yml`/`verify.yml`）并将 `work/r6-stability` 快进到 `dev/v0.2.1`/`main` 后非强制 push；未改写历史。
5. **R9-D4**：创建并推送附注标签 `v0.2.1`；处理 CI 附注标签校验失败，按回退路径本地干净重建 0.2.1 产物、独立下载校验并人工创建 Draft Release（id `502333645`，14 资产）。
6. **R9-D5R**：修复 `tools/Test-InstallFlow.ps1` 第 393–395 行过期的 legacy `{…1001}` 断言（改为读取 `*\shellex\ContextMenuHandlers\HelloZip` 的实际 CLSID 后校验其 `InprocServer32` 指向 `shell\<oldVersion>\HelloZip.ShellExtension.dll`；不硬编码 1001、不放宽 legacy 1001–1007 不存在等任何既有断言）；修正测试后真实安装/卸载闭环 467/467 PASS，并完成 3.5 Explorer 菜单人工确认。
7. **R9-D6**：按 R9-D1/D2/D4/D5R 与 R8-G1 的实际结果回填本记录、发布清单与 CHANGELOG 已知限制/状态；校验本地与 Draft 资产、校验和、未签名披露与发布说明；全部校验通过后人工 Publish，并复核公 Release 页面。

## 2. 构建环境与验证结果

- **环境**：Windows 11 IoT Enterprise LTSC 10.0.26100 x64；.NET SDK `11.0.101`（`global.json` 固定）；MSVC `14.52.37025`（v145）；WiX `5.0.2+aa65968c`；Python 3.14；约 8 逻辑核。
- **版本一致性**：`Directory.Build.props` 五处字段 `0.2.1` / `0.2.1.0`；`hz --version` = `hz 0.2.1`；`HelloZip.exe`/`hz.exe` ProductVersion `0.2.1`、FileVersion `0.2.1.0`；产物文件名均为 `HelloZip-0.2.1-*`。

### 2.1 完整 Clean Verify（含可见 WPF 自检）

- **R9-D2 独立复跑（`ac3341c`）**：`pwsh -NoProfile -File tools/Verify-HelloZip.ps1 -Clean` → **exit 0，319.3 s**；原生/托管构建 0 warnings / 0 errors；Engine **174**（另 2 条 R8-D3 Flaky 由日常 runner 跳过）/ Core **66** / App **121** / CLI **36** / ShellExtension **9** = **406 passed / 0 failed**；WPF 自检 `status=OK`、`window_visible=True`、`graceful exit 0`、65 formats / 36 codecs；`%TEMP%` 审计 `dirs=46, files=39, new entries=0, removed pre-existing entries=0`，运行后 `HelloZip.SelfTest` 不存在。日志 `night_reports/R9/logs/R9-D2-verify-full.log`。（R8-D7 首次完整 Verify 因自检留下空目录触发残留审计失败的旧问题，已由 R9-D2 关闭。）
- **R9-D4 最终代码基线上的完整验证（`e1ebd25`）**：本地回退 `pwsh -NoProfile -File tools/Package-HelloZip.ps1 -Clean`（2026-12-29 20:01:07 +08:00 开始，426.1 s，exit 0）内部执行完整 Clean Verify：全部原生/托管构建 **0 warnings / 0 errors**；五套件同计数（174 + 66 + 121 + 36 + 9 = **406 passed / 0 failed**，0 failed）；`PASS  WPF window visible, graceful exit 0, 65 formats / 36 codecs`；`%TEMP%` 审计 `top-level dirs=46, files=39, bytes=168035795; new entries=0, removed pre-existing entries=0`；`HelloZip verification: ALL PASS (Release, clean full rebuild)`；`Build source: clean tree at commit e1ebd2542a02ecbed065bc84d787d5991ec11534; app ProductVersion=0.2.1`。日志 `night_reports/R9/logs/R9-D4-local-package.log`。
- **R9-D5R 安装脚本静态检查**：`pwsh -NoProfile -File tools/Test-InstallerScripts.ps1` → **exit 0**；`Generated Payload.wxi matches payload manifest: HelloZip-0.2.1-x64-selfcontained-manifest.txt (460 files)`；`PASS  Build/packaging/WiX checks: PS5.1 parse, WiX XML, retired script removal, path/junction safety, payload whitelist, 71-extension & shell-extension CLSID alignment`。日志 `night_reports/R9/logs/R9-D5R-installer-scripts.log`。

### 2.2 Fuzz 与可复现构建（历史基线记录，最终提交未复跑）

- R8-D7 在 `39e7702`（R8 收口提交，早于 R9-D1/D2 修复）执行默认 fuzz 三模式：t/l/x 各 `seeds=14 expected=14`、`mutants=504`、`anomalies=0`、退出 0（`night_reports/R8/logs/R8-D7-fuzz-t|l|x.log`）；`Test-ReproducibleBuild.ps1` 在移除大小写重复代理环境变量后 12/12 关键二进制 `MATCH`（`night_reports/R8/logs/R8-D7-reproducible-attempt3.log`）。
- **最终提交 `e1ebd25` 未重新执行 fuzz 与可复现构建**；这两项为发布前可选复核，0.2.1 最终发布清单中不作为 PASS 验收项（保持未执行/仅记录历史结果）。加量 fuzz（1.4）与 MSVC `/analyze`（1.8）未执行。

### 2.3 打包、CI 失败原因与回退来源

- **CI**：workflow `Release`（id `472906021`），run id `52515851693`，event `push`，head_branch `v0.2.1`，head_sha `e1ebd25...`，conclusion **failure**（约 13 s）。失败于 job `release` 的 `Validate tag, version, clean tree and changelog`：`Release tag 'v0.2.1' must be an annotated tag (git tag -a); current object type is 'commit'.`
  - **根因**：`actions/checkout` 在 tag 事件中先 fetch tags，随后执行 `git fetch --no-tags ... origin +e1ebd25...:refs/tags/v0.2.1`，把 runner 本地 tag ref 覆盖为指向 commit 的轻量引用；`git cat-file -t refs/tags/v0.2.1` 因而返回 `commit`。**远端标签本身正确为附注 tag `d7867305...` → `e1ebd25`**。后续构建/打包/创建草稿步骤全部 skipped，CI 未产出 Draft Release。
  - 该 workflow 校验缺陷未在 R9-D6 写域内修复（留待后续独立任务卡）；0.2.1 发布采用回退路径。证据：`night_reports/R9/logs/R9-D4-ci-watch.log`、`R9-D4-ci-run1-job.log`、R9-D4 报告。
- **本地干净重建**：2026-12-29 20:01:07–20:08:13 +08:00，`HEAD=e1ebd25`，工作树干净，`pwsh -NoProfile -File tools/Package-HelloZip.ps1 -Clean` → **exit 0，426.1 s**；签名状态 `UNSIGNED`；`SIGNING.txt` 记载 `source commit e1ebd2542a02ecbed065bc84d787d5991ec11534; working tree clean`。生成 5 个产物、2 份清单、5 个 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`（14 资产）。日志 `night_reports/R9/logs/R9-D4-local-package.log`。
- **R9-D4 Draft 独立校验**：人工通过 REST API 创建 Draft Release id `502333645`（`draft=true`、`tag_name=v0.2.1`、`target_commitish=e1ebd25`）并上传 14 资产；通过 REST 下载全部资产回 `artifacts/package` 复算：14/14 `state=uploaded`；`SHA256SUMS.txt` 7/7、5/5 逐产物 `.sha256`、实际 SHA-256 一致，`BAD=0`；`SIGNING.txt` 仍为 `UNSIGNED` + `working tree clean` + `source commit e1ebd25`；`draft=true`、`published_at` 为空。日志 `night_reports/R9/logs/R9-D4-draft-verify.log`、`R9-D4-local-sha256.log`、`R9-D4-release-notes.md`。

### 2.4 最终 0.2.1 产物哈希（R9-D6 发布前本机复算，与 `SHA256SUMS.txt` 及 Draft 资产 `digest` 一致）

| 文件 | 字节数 | SHA-256 |
|---|---:|---|
| `HelloZip-0.2.1-x64-portable.zip` | 5,058,455 | `77e9ebe5a88cecfd970894691d573828cf674431fe8d3af58f58d4bc7079eca6` |
| `HelloZip-0.2.1-x64.msi` | 5,414,503 | `2f8e9b8c07da1ed5095c3b74abecf0187a8b21c61a90f495ed3e0d839f71dbab` |
| `HelloZip-0.2.1-x64-setup.exe` | 6,531,955 | `ffbf855b64f0d08c4c2ae243f48b297fd822a1308af0cb8a7a7f8c50453d600b` |
| `HelloZip-0.2.1-x64-selfcontained.msi` | 55,258,792 | `069e3a1c39e960537fb8edc0b4e022a3ac42b7df4515f2a42911c71bc4b9599a` |
| `HelloZip-0.2.1-x64-selfcontained-setup.exe` | 55,905,741 | `893ab0359e68fb7c4820e20f052cbf91963ddac4e3581d4f2e6a2d61c8cb22cf` |
| `HelloZip-0.2.1-x64-manifest.txt` | 5,712 | `92ce758a5b54b85ab8c1776b39a02b904c955518323994e8fea5f6c5aeaa74f2` |
| `HelloZip-0.2.1-x64-selfcontained-manifest.txt` | 45,167 | `d0f3a841f723bb032cfafac62418ef33d41185a0efb1c1a69514b2982ff56304` |

补充校验文件（同为 14 Release 资产）：`SHA256SUMS.txt`（711 B，`d2a0e25fcc759fd8ed8392e326ab23bf4f8cc6c4aa29e7b3d7fe3eb912b66e2a`）、`SIGNING.txt`（1,258 B，`a39f47657fceb4ee9d9180987632f3bc52b1af4e6ea361362b2dd03de2d0a77e`），以及 5 个逐产物 `.sha256`（portable `1ac53f6a2eaf57ef564907a8b1079f4fdc4f55800aaa42769ec4a2b9e3648190`、msi `20d032c69aa28f249be99835dad04ba203fa7741511b2e5427a09967a7c7ea46`、setup `5a1c56db91572962e3bee24f56aa65837da3e9c8af898e73d269fee48676d3a4`、selfcontained msi `b355109eadb43a7a116f20df5acbab69e0ebabfd4304f8bf167aae7f607204cf`、selfcontained setup `84381e35cedae52598ddc46f504171bd1b5558c63e8a6f703cbe36ddcb97cc4e`）。

> R9-D6 的发布前/发布后复核日志见 `night_reports/R9/logs/R9-D6-*`；未重新打包、未替换或重传任何资产，仅更新了 R9-D6 写域内文档与 Draft 发布说明（如更新），最终 Publish 仅将 Release 从 `draft=true` 改为正式发布。

## 3. 实机复验、真实安装闭环与 3.5 结论

### 3.1 R8-G1 与 R9-D1/R9-D2 实机复验结论

- **R8-G1（2026-12-29 18:50–18:58，`39e7702`，Antigravity Helium）**：**总体 FAIL**。D-1（`%TEMP%` 本身不可写时便携只读降级启动）复现 2/2 次仍崩溃：`MainWindow.Show()` 阶段 WPF 内置 `GridViewColumnHeader.get_SplitCursor()` → `Cursor.LoadFromStream()` 抛未处理 `IOException`，退出码 `-532462766`；**D-2、D-3、D-4、D-5 全部 PASS**（密码显隐三窗焦点、32pt 主窗、32pt `HashWindow`、32pt `CreateArchiveWindow`）。清单 §2 做了定向抽检：2.3.1–2.3.3、2.4.1–2.4.3、2.5.1–2.5.2、2.7.1、2.8.1–2.8.2 通过；2.2.1 仅暂停/取消子路径通过、恢复至完成未测，2.7.3 仅 UI 文案核验、未做真实删除；2.2.2/2.2.3/2.7.2/2.8.3/2.8.4/2.1.x/2.6.x/2.9.x 等未测；3.5.1 当时仍注册 0.2.0，3.5.2–3.5.4 未测。报告 `night_reports/R8/helium_G1_39e7702/report.md`。该轮抽检早于 R9-D1/D2，未作为最终清单 §2 的整项 PASS。
- **R9-D1 修复与实机前台复验**：按上述 D-1 根因修复后，隔离便携只读目录 + `TEMP/TMP` 指向普通文件启动已安装构建：应用正常显示主窗（虚构文件列表）与黄色便携只读降级横幅，无崩溃，`CloseMainWindow()` 退出码 0；截图 `night_reports/R9/evidence/R9-D1-portable-readonly-temp-unwritable.png`；日志 `night_reports/R9/evidence/logs/R9-D1-real-gui.log`。旧代码对照真实 app 2.2 s 退出 `-532462766`（`R9-D1-negative-real-app.log`）。报告 `night_reports/R9/deepseek_R9-D1_39e7702_session-e5331963.md`。
- **R9-D2**：关闭 `%TEMP%\HelloZip.SelfTest` 残留导致干净机器首次完整 Verify 失败的门禁自锁（详见 §2.1）；R9-D1/R9-D2 后未再执行完整 R8-G1 全清单复验（清单 §2/§3 整项仍未复跑）；6–32pt 全窗口无截断/无重叠仍未整体达成（R9-G1 实测结果见下条）；真实读屏（Narrator/NVDA）、高对比度/Tab 焦点渲染、混合 DPI/真实拔屏多屏等仍无完整实机证据；相关清单项保持未执行。
- **R9-G1（2026-12-29 20:53–20:58 +08:00，`a3fdadc`，实机补测）**：**PARTIAL**。1b 32pt `PasswordBookWindow` **PASS**（附 `密码` 表头与 `••••••••` 横向错位、条目名缩略的轻微观察）；2 UIA 读屏元数据 **PASS**、真人语音实听**未测**；3 进度通知 COM 事件流 **PASS**（25/50/75 按序、间隔 >3 s，512 MB 混合文件仅播 25% 验证节流），附 **R9-F2** 观察（完成时 121 ms 内连续发出 `压缩完成` 与 `操作完成` 两条通知）；4a `PasswordPlain` 隐藏后 UIA Control/RawView 清空 **PASS**、托管堆原始字节**未测**；4b `PasswordDropdownButton` 启用态键盘焦点 **PASS**。**1a 32pt `SettingsWindow` FAIL（R9-F1）**：全部 7 页严重裁切/重叠（导航项固定 38 DIP 高度上下裁切、下拉与操作按钮固定高度裁切、菜单页 `软件内右键` 标题与 `恢复菜单默认` 按钮重叠、工具页右缘截断与浏览按钮变形、常规页底部按钮裁切且文案被挤成 1–3 字竖列），根因线索为 `Theme.xaml`/`SettingsWindow.xaml` 中的固定像素高度；**未修复，已随 0.2.1 发布，修复需发 0.2.2**。因此 6–32pt 全窗口无截断/无重叠仍未整体达成。环境：单屏 2880×1800 @ 225% DPI、独立临时 `--data-dir` 与虚构数据、仅应用窗口截图。报告与截图 `night_reports/R9/helium_G1_a3fdadc/report.md`。

### 3.2 R9-D5R 真实安装/卸载闭环（最终 0.2.1 产物）

- 入场机器为 R9-D5 清理后的未安装状态；运行 `pwsh -NoProfile -File tools/Test-InstallFlow.ps1 -OldMsiPath artifacts/package/HelloZip-0.2.0-x64.msi` → **exit 0，37.1 s，`Install flow PASS (467 checks)`**；日志 `night_reports/R9/logs/R9-D5R-test-install-flow.log`。R9-D5 唯一失败项（测试脚本旧版 CLSID 过期断言）已由 R9-D5R 修正，非产品/安装器缺陷。
  - 旧版 0.2.0 安装断言 PASS：实际 CLSID `{6f2d8c10-3a41-4b9e-9c11-417209551008}` → `shell\0.2.0\HelloZip.ShellExtension.dll`。
  - **0.2.0 → 0.2.1 升级全链 PASS**：0.2.1 文件/hz `hz 0.2.1`；`InprocServer32` = `shell\0.2.1\HelloZip.ShellExtension.dll`；`*` 与 `Directory` 的 `ContextMenuHandlers\HelloZip` 均为 `{…1008}`；legacy CLSID `{…1001}`–`{…1007}` 均不存在；旧 `*\shell\HelloZip*` 与 `Directory\shell\HelloZip*` 旧动词均不存在；旧 `shell\0.2.0` 目录已移除；`InstallerState\InstallDir` 保留默认安装目录。
  - 同版本重装、MSI 卸载、Burn Setup EXE 安装/卸载、自包含 MSI 安装/重装/卸载、自包含 Burn 安装/卸载及其文件/注册表/ProgID/`RegisteredApplications`/开始菜单/运行时（`coreclr.dll`、`hostfxr.dll`、`hostpolicy.dll`、三份 `runtimeconfig.json` 的 `includedFrameworks`）与安装后 `HelloZip.exe --self-test status=OK` 断言全部 PASS。
- **手动安装 0.2.1**（供 3.5 人工确认）：`msiexec /i artifacts\package\HelloZip-0.2.1-x64.msi /qn /norestart` → exit 0；`InprocServer32=…\shell\0.2.1\HelloZip.ShellExtension.dll`；两个 Handlers=`{…1008}`；旧 `shell\0.2.0` 不存在；开始菜单快捷方式存在；日志 `night_reports/R9/logs/R9-D5R-install-0.2.1-msi.log`。
- **最终未安装状态**：R9-D5R 手动卸载 `msiexec /x {DB35B4FF-CF14-45E9-8B4A-6B804C5A6598} /qn /norestart` → exit 0；安装目录、`InstallerState`、CLSID `{…1008}`、`*`/`Directory` Handlers、`RegisteredApplications` 入口、`HelloZip.Archive*` ProgID、开始菜单目录/快捷方式、HKLM/HKCU Uninstall 项均不存在；`HKCU\Software\HelloZip` 按设计保留用户配置子键 `FM,FontSettings,Options,PasswordBook`（`Options` 恢复为 `ExplorerContextMenuMask=20`、`CascadedExplorerMenu=0`、`HideExplorerMenuIcons=1`）；`POST_PROCS=`（无 HelloZip/hz 残留进程）。日志 `night_reports/R9/logs/R9-D5R-uninstall-0.2.1.txt`。

### 3.3 Explorer 右键菜单 3.5.1–3.5.4 结论

| 编号 | 结论 | 实际结果与证据 |
|---|---|---|
| 3.5.1 注册表检查 | **PASS** | 真实安装后核对：`InprocServer32` 指向 `shell\0.2.1\HelloZip.ShellExtension.dll`；`*`/`Directory` 的 `ContextMenuHandlers\HelloZip` 均为 `{…1008}`；legacy `{…1001}`–`{…1007}` 与旧 `*\shell\HelloZip*` / `Directory\shell\HelloZip*` 均不存在。由 Test-InstallFlow 断言与 R9-D5R 手动安装态检查双重确认。 |
| 3.5.2 Explorer 右键菜单 | **PASS** | 已安装 0.2.1、默认 `CascadedExplorerMenu=0`（`ExplorerContextMenuMask=20`）下，以系统右键在 Explorer 实机打开四类对象菜单：zip 显示 HelloZip 平铺项 `智能解压`；普通文件 `plain-file.txt`、文件夹 `Sample Folder`、多选 `multi-a.txt`+`multi-b.txt` 均显示 HelloZip 平铺项 `新建压缩包`。仅菜单窗口截图：`R9-D5R-context-menu-zip.png`、`R9-D5R-menu-{plain-file,folder,multi-select}.png`；文本日志 `night_reports/R9/logs/R9-D5R-menu-*.txt`。菜单中另有环境内第三方项（如 `新建压缩包 (Bandizip)(&B)...`、`智能解压到此处(&S)`，卸载后仍在），非 HelloZip。本轮未单独测量首帧闪烁时序，也未启用其它 mask 子项（打开/测试/哈希等）；按默认启用项与四类对象确认。 |
| 3.5.3 菜单设置生效 | **PASS** | 启动已安装 0.2.1 的 `HelloZip.exe` → 设置 → “菜单与集成”，通过 UI 勾选“层叠右键菜单”：`HKCU\Software\HelloZip\Options` 即时持久化 `CascadedExplorerMenu=1`；再次系统右键 zip，菜单由平铺项变为 `HelloZip` 层叠根，子菜单含 `智能解压`（Win32 菜单句柄嵌套结构 + 截图）。随后通过同一 UI 切回未勾选并确认恢复 `ExplorerContextMenuMask=20`、`CascadedExplorerMenu=0`、`HideExplorerMenuIcons=1`；关闭设置窗与主窗。证据：`R9-D5R-settings-cascaded-on.png`、`R9-D5R-menu-cascaded-zip.png`、`night_reports/R9/logs/R9-D5R-menu-cascaded-zip.txt`、`R9-D5R-menu-settings.txt`。 |
| 3.5.4 卸载后菜单消失 | **PASS** | 手动卸载 0.2.1（exit 0）后在 Explorer 对同一四类对象再次系统右键：四份菜单文本日志均无 `HelloZip` 项；zip 无 HelloZip `智能解压`（仍有第三方 `智能解压到此处(&S)`），普通文件/文件夹/多选无未带标识的 `新建压缩包`（仅剩 `新建压缩包 (Bandizip)(&B)...`）。仅菜单窗口截图 `R9-D5R-menu-after-uninstall-{zip,plain-file,folder,multi-select}.png`；日志 `night_reports/R9/logs/R9-D5R-menu-after-uninstall-*.txt`。已关闭本次打开的 Explorer 窗口。 |

- 详细 R9-D5R 报告：`night_reports/R9/deepseek_R9-D5R_e1ebd25_session-e5331963.md`。所有截图均为仅应用/菜单窗口（`PrintWindow`），未截全桌面。

## 4. 未执行 / 未核实 / 已知限制（不得视为已通过）

- **可选/补充门禁**：加量 fuzz（1.4）、MSVC `/analyze`（1.8）未执行；默认 fuzz 与可复现构建仅在 R8-D7 历史基线 `39e7702` 执行过，最终提交 `e1ebd25` 未复跑（清单对应项按未执行/历史记录处理，不标 PASS）。
- **真实场景清单 §2**：除 R9-D5R 覆盖的 3.5 与上述 R8-G1 定向抽检说明外，§2 的完整人工项（大目录/慢共享、取消/暂停/恢复完整周期、长路径/特殊文件名、Zone.Identifier/虚拟拖出、多实例并发转发等）在最终提交上未完整执行；清单各整项保持未执行，不因 R8-G1 的部分子路径/抽检而勾 PASS。
- **安装与 GUI**：自定义目录安装（3.1.2）、安装后 `hz formats --json`（3.1.3 的 CLI 全项）、安装版 GUI 完整走查（3.1.4 的浏览目录/打开归档等；R9-D5R 仅用于菜单验证启动主窗并操作设置，不视为整项 PASS）、Portable ZIP 解压后独立运行（4.4）未执行。
- **实机/设备**：6–32pt 全窗口无截断/无重叠仍未整体达成（R8-G1 的 D-2–D-5 仅覆盖已确认窗口/路径；R9-G1 已实测：32pt `PasswordBookWindow` PASS、**32pt `SettingsWindow` FAIL = R9-F1，未修复并已随 0.2.1 发布，修复需发 0.2.2**）；真实读屏 Narrator/NVDA 播报顺序与语气（R9-G1 仅核实 UIA 元数据，真人实听未测）、Tab 可见焦点/高对比度、混合 DPI/真实拔屏多屏、慢盘/UNC、进度通知真实体验等仍无完整实机证据。
- **签名与许可**：真实受信任证书签名未执行；0.2.1 采用未签名路线（`SIGNING.txt` 为 `UNSIGNED`，四个容器 `NotSigned`），发布说明与校验和已披露。REL-02 许可/法务 gate **未核实**（按 0.2.0 先例披露；LGPL 2.1 §6 用户替换与 `7z*.dll` 固定哈希的书面结论、逐组件许可材料未取得/未补齐），不得宣称许可已完全核实。
- **CI 发布自动化**：`release.yml` 的附注标签校验缺陷已在 `ab8e88f`（R9-D7）修复（改用 `git ls-remote --tags` 判定远端附注标签对象，隔离克隆模拟 7/7 符合预期）；但 0.2.1 发布时该修复尚未合并、CI 未产出草稿，实际通过本地干净重建 + 人工 Draft/Publish 发布；CI 自动产出 Draft 仍未在 GitHub 托管 runner 上实跑验证。
- **历史文档**：README/README.en 等主文档已在 R8-D7 对齐并通过 R9-D4 打包内版本/清单校验；R9-D6 更新了本记录、发布清单与 CHANGELOG 0.2.1 的状态/已知限制；历史 `docs/archive/*`、旧记录与 `PUBLISH_GUIDE.md` 未逐项复核（清单 4.5 保持未执行）。

## 5. 发布说明、校验步骤与结论

- **发布说明披露**：Draft/正式 Release 说明明确声明 `This is an unsigned build (see attached SIGNING.txt)`、提醒 Windows SmartScreen 可能提示未知发布者、运行前校验 `SHA256SUMS.txt`；包含更新后的 CHANGELOG `0.2.1 (2026-12-29)` 章节、`SHA256SUMS.txt` 全文及逐文件完整性校验步骤（`Get-FileHash ... -Algorithm SHA256` 与 `certutil -hashfile ... SHA256`，及按 `SHA256SUMS.txt` 批量核对 `BAD=0` 的 PowerShell 示例；完整批量命令见仓库 README“校验发布产物（SHA-256）”）。说明文件留档 `night_reports/R9/logs/R9-D6-release-notes.md`，与 GitHub API 返回 `body` 逐字比对一致。
- **资产**：正式 Release 含全部 14 个已上传资产：5 个产物（portable ZIP、框架依赖 MSI/Setup EXE、自包含 MSI/Setup EXE）、2 份 payload 清单、5 个逐产物 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`；资产名/大小/`digest` 与本地 SHA-256 全量一致（14/14），发布后从正式 Release 下载复算通过（详见 R9-D6 报告/日志）。
- **发布结论**：**通过并发布（发布范围以本记录与清单的实际 PASS 项为限；未执行项保持未执行，许可/法务为未核实）**。`v0.2.1` 发布提交为 `e1ebd25`；其后的 `a3fdadc` 仅修测试脚本，不影响已上传产物与版本标签；未移动 Tag、未重建/替换 0.2.1 发布资产。
- **发布后复核（R9-D6）**：正式 Release 经公开 GitHub REST API 与公开页面复核（HTTP 200）：`id=502333645`、`tag_name=v0.2.1`、`name=HelloZip 0.2.1`、`draft=false`、`prerelease=false`、`published_at=2026-12-29T12:48:39Z`、`html_url=https://github.com/CMOS4000/HelloZip/releases/tag/v0.2.1`、`target_commitish=e1ebd25`；14/14 资产 `uploaded`，名称/大小/`digest` 与本地一致；从正式 Release 下载全部 14 个资产到 `night_reports/R9/evidence/R9-D6-release-assets/`（128,222,793 字节）后逐个复算 SHA-256 全部一致、`BAD=0`；公开 Release 页面（主 HTML 含未签名披露与 `SHA256SUMS.txt` 校验步骤/7 个哈希）及其加载的 `releases/expanded_assets/v0.2.1` 片段（HTTP 200）包含全部 14 个资产名（14/14 found）。发布说明与 `night_reports/R9/logs/R9-D6-release-notes.md` 逐字一致（规范化换行后长度 27,507，文件 SHA-256 `3e91cc1d3f08adb629226baee49d73206aba70a87fb6be7f2db0e5550732de28`）。证据：`night_reports/R9/logs/R9-D6-preflight.log`、`R9-D6-publish.log`、`R9-D6-postpublish-verify.log`、`R9-D6-postpublish-download-verify.log`、`R9-D6-page-assets-verify.log`、`R9-D6-published-release.json`、`night_reports/R9/evidence/R9-D6-release-page.html`、`R9-D6-release-expanded-assets.html`。远程附注标签在发布前后均为 `d7867305...`→`e1ebd25`，未被移动。
- **证据索引**：`night_reports/R9/deepseek_R9-D1_39e7702_session-e5331963.md`、`deepseek_R9-D2_4c446c9_session-e5331963.md`、`deepseek_R9-D3R_4aa6921_session-e5331963.md`、`deepseek_R9-D4_e1ebd25_session-e5331963.md`、`deepseek_R9-D5R_e1ebd25_session-e5331963.md`、`deepseek_R9-D6_a3fdadc_session-e5331963.md`；日志 `night_reports/R9/logs/R9-D4-*`、`R9-D5R-*`、`R9-D6-*`；截图/脚本 `night_reports/R9/evidence/R9-D5R/`；`night_reports/R8/helium_G1_39e7702/report.md`。
