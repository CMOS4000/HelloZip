# 外部产品借鉴资料区

本目录集中存放 HelloZip 对外部压缩软件（Bandizip、NanaZip）的功能盘点、评估与借鉴台账，避免这些资料散落在根目录和本地 `night_reports/` 中。这里只做资料归档与索引，不替代 [产品路线图](../ROADMAP.md)、[CHANGELOG](../../CHANGELOG.md) 或 [安全政策](../../SECURITY.md)。

## 1. 文档索引

| 文档 | 来源快照 | 用途 |
|---|---|---|
| [Bandizip 设置功能完整清单](bandizip-feature-inventory.md) | 根目录本地参考文件 `Bandizip功能（重要，勿删除）.md`，对照 HelloZip v0.2.2 | 13 张设置窗口截图的逐项清单、现状对账、优先级与明确不做项 |
| [Bandizip 第一阶段借鉴评估](bandizip-phase1-evaluation.md) | 根目录本地参考文件 `第一阶段借鉴功能.md`，对照 v0.2.2 | 第一批高 ROI 功能、排除项与落地节奏 |
| [NanaZip 7.0 借鉴总表](nanazip-7.0-borrowing.md) | `night_reports/helium_nanazip_comparison_20261230.md` | NanaZip `4dde0560` 对比、A4/A2/P1-1/P1-2/P1-3 借鉴清单与不照搬项 |

> 根目录两份 Bandizip 参考文件、`night_reports/` 原始报告均保持未改动，属于本机协作资料，不纳入产品提交。本目录是它们的可提交产品文档副本；更新原始资料后请同步对应副本。

## 2. 当前落地状态（以 `docs/ROADMAP.md` 与 `CHANGELOG.md` 为准）

### Bandizip 借鉴项

- **已落地（v0.2.2 / v0.2.3）**：文件关联“仅必要格式”、深色模式与系统高对比度、单根文件夹直达、一次性解压 `.tgz`/`.tbz` 等复合 TAR、压缩排除规则、压缩后自动测试、文件列表扩展列、持久化最近文件、设置 JSON 导出/导入、主窗 `Esc` 退出、标题栏完整路径、解压后打开文件夹等。详细验收见 `docs/ROADMAP.md` 与 `CHANGELOG.md`。
- **待产品决策 / 后续**：双击归档默认动作、右键“压缩为自定义文件名”模板、右键压缩快捷格式、更多右键细化项。它们跨 App/Core/Shell 扩展与安装器，需单独评估升级/卸载和误操作风险。
- **明确不做**：Shell 进程内预览归档、按内容强行嗅探扩展名、管理员权限解压/压缩、自动运行包内可执行文件、邮件发送、内部图像查看器、资源管理器空白处新建/命令提示符菜单、历史 UI 兼容开关。原因见两份 Bandizip 评估文档；其中“内容嗅探”与 `ROADMAP A2` 的安全方向直接冲突。

### NanaZip 借鉴项

| 条目 | 状态 | 说明 |
|---|---|---|
| A4 单官方 7-Zip 26.06 内核 + `HelloZip.Codecs.dll` | **Done** | 已移除旧 ZS `7z.dll`；65 格式 / 30 编解码器；`HZ_ABI_VERSION=3` |
| A2 Handler 自动探测白名单与显式 opt-in | **Done** | 29 个安全归档/压缩流自动探测；36 个 opt-in；新增 `HZ_OpenArchiveWithFormat`、CLI `--format` 与 GUI 高级打开 |
| P1-1 原生编译缓解、Worker 缓解、可选 ASan 脚本 | **Done（ASan 实跑受本机组件限制）** | Engine/ShellExtension 启用 CET/EHCONT/Qspectre；Worker 启用 StrictHandleCheck + ImageLoadPolicy；`tools/Invoke-ASanBuild.ps1` 已交付，本机缺 x64 ASan 组件未实跑 |
| P1-2 文件哈希补齐（MD5 / SHA-512 / 可选 BLAKE2b、XXH3） | **Done（MD5 / SHA-512；BLAKE2b、XXH3 暂缓）** | 已接入 Core FileHasher、CLI `hz h` 与 HashWindow；BLAKE2b/XXH3 需自研实现，留待有明确需求时评估 |
| P1-3 / C1 确定性 `ProductCode` / `ProviderKey` | **未实施，待决策** | 需确认“任何重建必须升版本”语义与同版本重建/变体切换矩阵 |
| ROADMAP A3 解压压缩比/零字节洪水上限 | **Done** | 单文件 4 GiB、总量 10 GiB、100:1（≥64 MiB）、20,000 零字节/未知条目；`--allow-large` 与 GUI 二次确认 |

## 3. 文档冗余处理约定

- `night_reports/` 是本地审计与过程证据区，已被 `.gitignore` 忽略；历史报告、派工单、截图与证据包按“归档不删除”处理。未经用户明确授权，不移动、不删除、不覆盖。
- 同一主题的多轮报告是审计链的一部分，不因日期较旧而删除；只在需要时新增索引或归档目录。
- 正式产品文档（`docs/`、根 `README*`、`SECURITY.md`、`PROVENANCE.md`、`THIRD_PARTY_NOTICES.md`、`CHANGELOG.md`）保持单一真源；本目录只承载外部产品借鉴资料，不重复路线图状态表。
- 若后续清理确认存在真正重复且可再生成的构建产物，只按 `AGENTS.md` 的白名单执行；本目录与历史报告不在清理白名单内。

## 4. 后续计划

`ROADMAP A3`（解压压缩比与零字节洪水上限、`--allow-large`、GUI 二次确认）与 **P1-2 文件哈希补齐**（MD5 / SHA-512）已随本轮落地，详见 `docs/ROADMAP.md` 与 `CHANGELOG.md`。BLAKE2b / XXH3 作为可选扩展暂缓（无内置实现，需评估自研算法维护成本）。后续节奏以新版 [长期路线图](../ROADMAP.md) 为准：先完成当前分支的真实环境收口，再进入可信分发与少量高频体验补强。
