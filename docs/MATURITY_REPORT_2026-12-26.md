# HelloZip 成熟度最终评估报告（2026-12-26）

> 基线：`0.1.0` 工作树（《走向成熟计划》M0–M3 执行后）
> 关联文档：[走向成熟计划.md](../走向成熟计划.md)、[CHANGELOG.md](../CHANGELOG.md)、[README.md](../README.md)、[RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md)

## 1. 结论摘要

| 维度 | 上一轮评估 | 本轮评估 | 说明 |
|---|---|---|---|
| 架构清晰度 | 良 | 良+ | 分层与安全边界不变；新增 `CommandDispatcher` 统一命令门与错误边界；`MainWindow` 仍偏大但职责已部分服务化 |
| 健壮稳定性 | 良（有缺口） | 良+ | 上轮 3 项 P1 代码缺陷（Worker 静默请求挂起、文件夹虚拟拖出、进度单位）与原生/协议 P2 已修复并有回归；无未关闭 P0/P1 代码缺陷 |
| 易用性 | 中上 | 中上+ | 新建对话框布局整理、粘贴/拖入进度计数、首装运行时检测与指引、快捷键/读屏补全；真实桌面交互仍需人工验收 |
| 成熟度 | 0.1.0 早期可用 | **0.1.x 发布候选** | Clean Verify、fuzz、安装/卸载、跨版本升级、WPF 自检全部通过；CI 远端实跑、真实 Explorer/干净 VM 人工项与正式签名仍待发布者完成 |

**总体判断**：软件已从“工程化程度很高的早期版本”推进到“**发布候选**”状态。核心功能、安全边界、错误处理与安装链路均通过自动化验证；距离“正式对外稳定版”只剩发布流程与真实桌面人工验收两类事项，不再是代码层面的阻塞缺陷。

## 2. 本轮完成的计划任务

| 任务 | 状态 | 关键实现 |
|---|---|---|
| UI-1 新建对话框布局 | 已完成 | “显示密码”移到底部复选行并默认不勾选；“创建自解压文件”移入高级选项（仅 7z 显示） |
| M1-1 Worker 活性与有界关闭 | 已完成 | 全请求存活期限、Worker 回调超时、`Dispose`/关闭句柄有界等待；新增 2 项 Engine 回归测试 |
| M1-2 文件夹虚拟拖出 | 已完成（代码/自检） | 生成目录描述符与嵌套目录条目；真实 Explorer 验证归入人工验收 |
| M1-3 进度显示 | 已完成 | 粘贴/拖入使用条目计数模式；压缩/解压/测试按设置单位显示字节 |
| M1-4 首装运行时前置 | 已完成 | MSI `DotNetCompatibilityCheck` + Burn `DotNetCoreSearch`/`bal:Condition`，缺失 .NET 10 Desktop Runtime 时给出下载指引 |
| M1-5 原生健壮性 | 已完成 | COM 回调异常边界、哈希/打开归档 RAII、重命名保留 ctime/atime、`DllGetClassObject` 计数窗口、移除重复常量 |
| M2-1 本地化一致性 | 已完成 | 补齐缺失键与硬编码异常；新增代码/XAML 键与中英 resw 一致性静态测试 |
| M2-2 无障碍收尾 | 已完成（代码/测试） | 剩余图标按钮读屏名称、`TileListItemStyle` 焦点边框、`Alt+Right` 前进与快捷键帮助 |
| M2-3 交互细节 | 已完成 | 覆盖确认框 Owner、F5 编辑保护、密码本删除确认、列宽保存统一入口 |
| M2-4 代码收敛 | 已完成（部分延后） | 抽出 `Services/CommandDispatcher.cs` 并新增测试；密码重试循环合并明确延后 |
| M2-5 协议与错误语义 | 已完成 | 传输失败退出码 1、旧会话失效保护、错误消息不重复包裹并保留 `NativeDetail` |
| M3-1 跨版本升级验证 | 已完成 | 构造 0.0.1 旧版 MSI，实测 0.0.1 → 0.1.0 升级、旧 Shell 目录清理、CLI 可用、卸载清理 |
| M3-3 管道身份校验 | 已完成 | 宿主校验管道服务端 PID == Worker 子进程；Worker 管道 `FirstPipeInstance` |
| M0-2 文档/口径 | 部分完成 | 测试口径、阈值、RELEASE_CHECKLIST、PROVENANCE 已校准；演示截图重拍待做 |
| M3-2 真实桌面验收 | 待人工 | 需真实 Explorer 右键/拖放、GUI 点击、慢 UNC、真实 `7z.sfx` 模块、干净 VM 首装 |
| M0-1/M0-3/M3-4 发布闭环 | 进行中/待发布者 | 本地提交与产物重建；GitHub CI 实跑、签名证书、tag/Release 需发布者确认 |

## 3. 验证证据

| 检查 | 结果 |
|---|---|
| `tools\Verify-HelloZip.ps1 -Clean`（含 WPF 自检） | **ALL PASS**；原生与托管 0 警告 0 错误 |
| 自动化测试 | **281 passed / 0 failed**：Engine 143（64 in-process + 79 worker）/ Core 47 / App 61 / CLI 21 / ShellExtension 9（217 个用例） |
| WPF `--self-test` | `status=OK`；`dialogs_ok / workflow_ok / virtual_drag_ok / ui_fixes_ok / cancel_workflow_ok / startup_command_ok / language_switch_ok / screenshot_ok` 全 True |
| 模糊测试 | `python tools\fuzz_archives.py --mode t|l|x`：各 504 例，`anomalies=0` |
| 静态脚本检查 | `tools\Test-InstallerScripts.ps1` PASS（含 .NET 运行时检测、71 扩展名与 7 CLSID 对齐等） |
| 打包 | `tools\Package-HelloZip.ps1 -Clean` 成功生成 Portable ZIP / MSI / Burn Setup EXE、清单、`SHA256SUMS.txt`、`SIGNING.txt`（`UNSIGNED` 披露） |
| 安装/卸载闭环 | `tools\Test-InstallFlow.ps1`：**131 checks PASS**（MSI 安装→校验→同版本重装→卸载清理→Burn 安装→卸载清理） |
| 跨版本升级 | 0.0.1 MSI → 0.1.0 MSI：升级成功；`shell\0.0.1` 移除、`shell\0.1.0` 生效；`hz --version` = `hz 0.1.0`；卸载后目录与 CLSID 清理干净 |
| 原生构建 | HelloZip.Engine / HelloZip.ShellExtension x64 Release MSBuild 成功；WiX MSI 与 Bundle 探针编译通过 |

## 4. 分维度评估

### 4.1 架构清晰度

- 分层保持稳定：WPF/CLI → `HelloZip.Core`（`IArchiveEngine`）→ Worker JSON 帧协议 → C ABI 引擎 → 双 7z 后端；Shell 扩展独立。
- 新增 `CommandDispatcher` 将命令门、忙状态与错误边界从 `MainWindow` 抽出并单测；MainWindow 四个 partial 仍约 5500 行，但命令入口已统一，后续可按 partial 继续拆分。
- 原生模块拆分与句柄相对 I/O、更新锁、路径规则单一来源保持不变；移除重复 `kPid*` 常量。

### 4.2 健壮稳定性

- Worker 所有请求（含无进度请求）均有存活期限；卡死 Worker 会被终止并报 `0x800705B4`，不再永久挂起 CLI/GUI；宿主回调等待有超时；`Dispose` 与关闭归档句柄有界。
- 旧归档会话在 Worker 重启后明确报“会话已失效”，不再静默重绑或误关新 Worker 的句柄。
- 宿主校验 Worker 命名管道服务端 PID；Worker 管道使用 `FirstPipeInstance`；单实例转发增加 ACK。
- 原生导出与分配密集的 COM 回调均有异常边界；哈希/打开归档 OOM 不泄漏句柄；重命名保留 7z 创建/访问时间。
- 仍存在已披露的接受项（README L1–L28）：解压无压缩比/单文件硬上限、强杀残留临时/分卷文件、别名不共享更新锁、Worker 出站队列与未完成请求表无界等。

### 4.3 易用性

- 新建对话框布局整理，SFX 选项收进高级选项；粘贴/拖入进度显示“总项目/已处理/项每秒”；压缩/解压/测试按设置单位显示。
- 首装检测 .NET 10 Desktop Runtime 并给出下载地址，避免“装完打不开”。
- 剩余图标按钮补读屏名称、列表视图键盘焦点边框、`Alt+Right` 前进；快捷键帮助同步。
- 仍待人工确认：真实 Explorer 文件夹拖出、右键菜单视觉可见性、安装版 GUI 首次启动、慢 UNC 与真实 SFX 模块运行。

### 4.4 成熟度与发布就绪度

满足项：全量 Clean Verify、WPF 自检、fuzz 三模式、安装/卸载闭环、跨版本升级、MSI/Burn 构建、校验和与未签名披露。

未满足/待发布者项：
1. GitHub Actions 尚未在远端实跑（本地提交与推送后确认）。
2. 构建产物未做 Authenticode 签名（已披露 `UNSIGNED`；可用 `-CertificateThumbprint` 签名）。
3. 真实桌面人工验收（Explorer 右键/拖放、GUI 取消/暂停、慢 UNC、真实 `7z.sfx`、干净无 .NET 10 的 VM 首装）尚未执行。
4. README 演示截图仍为旧界面（待重拍）。
5. 密码重试循环合并延后（P3 可维护性项）。

## 5. 建议的发布动作

1. 运行一次 `tools\Verify-HelloZip.ps1 -Clean` 与 `python tools\fuzz_archives.py --mode t|l|x`（本报告已执行）。
2. 推送当前提交并确认 GitHub Actions PR/夜间任务通过。
3. 在真实桌面完成 `docs\RELEASE_CHECKLIST.md` 中标注“人工确认”的条目，并填写发布记录。
4. 使用正式证书执行 `Package-HelloZip.ps1 -CertificateThumbprint <sha1>`，或在 Release 明确披露 `UNSIGNED` 并公布 `SHA256SUMS.txt`。
5. 打 `v0.1.1`（或维护者决定的版本）标签并发布。

## 6. 复现命令

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallerScripts.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Package-HelloZip.ps1 -Clean
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Test-InstallFlow.ps1
python tools\fuzz_archives.py --mode t
python tools\fuzz_archives.py --mode l
python tools\fuzz_archives.py --mode x
```
