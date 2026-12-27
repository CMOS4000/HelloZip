# HelloZip 架构与工程能力发展计划

> 制定日期：2026-12-26
> 基线：`0.1.0` 工作树（297 次自动化测试执行 / 231 个用例、WPF 自检通过、三模式 fuzz、可复现构建与静态分析门禁）
> 定位：借鉴 NanaZip、Bandizip、7-Zip、PeaZip、WinRAR、Keka 等成熟项目的**架构与工程实践**，补强 HelloZip 的底层能力。
> 约束：**保持开源、免费、纯净；不新增用户功能**。本计划只做结构、流程、基础设施、质量与发布工程，不新增格式、按钮、对话框、设置项、CLI 子命令或付费分层。
> 关系：发布缺口与发布前整改以 `docs/archive/PRE_RELEASE_REVIEW.md` 为准；本计划承接其后的架构与工程能力建设，不重复其已完成项。

---

## 0. 原则与边界

1. **功能冻结**：用户可见行为保持不变（UI 流程、CLI 命令与参数、JSON 输出、退出码、设置项、文件/密码本格式）。所有重构以"行为不变 + 可执行测试"验收。
2. **开源、免费、纯净**：无广告、无遥测、无捆绑、无账号体系、无付费功能分层；可接受无偿捐赠/赞助（仅作为支持入口，不改变功能）。
3. **不照搬体量**：不改成 NanaZip 式 7-Zip 深度 fork；保持"未修改双 7z.dll + C ABI + Worker 隔离 + 托管壳层"的差异化路线。
4. **架构从简**：优先消除重复接线、统一入口、用测试固化不变量；不新增抽象层，除非收益明确且能删除等价复杂度（吸取 M2-4 放弃 CommandDispatcher 的教训）。
5. **契约稳定**：`HZ_ABI_VERSION` 保持 3；Worker 协议帧与请求方法保持兼容（新增字段须可选）；公开 CLI 契约与 JSON 字段向后兼容。
6. **证据驱动**：先测量/写测试，再改动；每个任务有明确交付物与验收标准。

---

## 1. 同行经验 → 可迁移的底层做法

| 来源 | 同行的工程做法（源码/实测依据） | 对 HelloZip 的可迁移点（非功能） |
|---|---|---|
| **NanaZip** | `Documents/UpstreamSynchronization.md` 逐项记录 7-Zip / 7-Zip ZS / RHash / Zstd 等上游版本；`CONTRIBUTING.md` 规定 `NanaZip Modification Start/End` 标记 | 建立机器可读的上游固定清单与 CVE 跟踪流程；把"升级 7z 后端"变成有清单、有校验、有回归样本的演练流程 |
| **NanaZip** | `M2Team/K7Tests` 外部黑盒测试套件（Pester，含 17 个 CVE 免疫回归与 ASAN 样本），CI 在 x64 与 ARM64 分别运行 | 建立"外部兼容/CVE 回归语料库 + 运行器"，与现有单元/集成测试互补；把已修复 CVE 固化为长期样本 |
| **NanaZip** | `.github/workflows/BuildBinaries.yml` 一次构建产出 MSIX、便携包、符号包、binlog；`BuildAllTargets.proj` 自动从 git 生成版本并打包 | 统一发布构建入口：从当前 `Verify` + `Package` 两段脚本收敛为单一流水线，产出便携包、安装包、符号包、依赖清单与构建日志 |
| **NanaZip** | `Security.md`（支持范围、协调披露、90 天上游策略）、`BuildAllTargetsWithSanitizers.cmd`、编译期缓解开关（CFG/CET/严格句柄等） | 安全政策文档化 + 可执行的安全构建/回归（ASan、缓解开关盘点）；供应链清单与依赖审查 |
| **NanaZip** | `Documents/Versioning.md`（日期构建号、Preview/Stable 双通道）、`Documents/ReleaseNotes.md`（上游同步与贡献者逐条署名） | 发布版本元数据与渠道化产出；Release Notes 从 CHANGELOG 组装；贡献者署名 |
| **NanaZip** | `Documents/People.md`、Issue 模板、PR 准则、社区翻译（73 种语言） | 轻量治理与贡献流程文档；社区翻译工作流与译者署名（本计划只建机制，不新增界面语言） |
| **Bandizip** | 二进制按职责拆分：`Bandizip.exe`（GUI）/`ark.x64.dll`（归档引擎）/`bz.exe`（CLI）/`bdzshl.dll`+`bzshell.x64.msix`（传统与 Win11 右键）/`Arkview.exe`（独立预览辅助进程）/注册与卸载辅助 exe | 维持并显式化"薄壳层"：Shell 扩展只转发参数、重活交给主程序/Worker；为未来 OS 集成预留边界，而不改动核心层 |
| **Bandizip** | `VersionNo.ini` 记录 `BuildNo`、`update_channel=stable/beta`、`force_update`；安装器/卸载器与主程序分离 | 渠道元数据与构建产物命名规范；安装/卸载与主程序解耦；更新检查类功能留待未来单独决策（本计划不实现） |
| **Bandizip** | `langs\*.lang` 47 种语言，文件头记录译者名单与社区翻译入口；资源与代码分离 | 完善资源化架构（包括 Core/Worker 错误文案），提供社区翻译工作流与伪本地化校验 |
| **Bandizip** | 34 个内置资源/许可文件（`ArkLicense.txt` 等）、按架构分发 x64/x86 辅助模块 | 第三方许可、资产哈希与架构清单进入构建与校验流程 |
| **7-Zip / PeaZip** | 稳定 CLI/开关契约成为脚本事实标准；PeaZip 用"GUI 前端 + 7-Zip 后端"的薄壳架构，便携、无遥测 | 把 `hz` CLI 当稳定公共契约维护（契约测试 + 版本化 schema）；坚持"后端可替换、前端薄"的分层 |
| **WinRAR** | 长期兼容性与数据可靠性优先（归档兼容、修复/恢复测试长期积累），新旧版本行为稳定 | 以不可变测试语料固化格式兼容与数据完整性不变量；重大行为变更必须走兼容性评审 |
| **Keka** | 开源产品通过商店便利/自愿支持维持开发，无广告无捆绑 | 可持续性走"捐赠/赞助 + 免费商店上架"，不出售功能差异版本、不做广告或遥测 |

---

## 2. 现状差距（仅架构与工程）

| 领域 | 现状 | 差距 |
|---|---|---|
| UI 结构 | 核心逻辑已抽到 `Services/`；进度窗口已收敛为 `CreateEngineProgressWindow`/`CreateLocalProgressWindow` 工厂并加静态约束测试 | `MainWindow` 四个 partial 仍约 5,500 行，含测试 seam 与无头模式；密码重试循环等仍重复 |
| 测试结构 | 297 次执行（231 个用例）全部通过（含层次/协议边界、ABI/后端固定清单漂移守卫、CoreText 双语扫描、归档前缀索引性能、TAR 链接与真实 SFX 模块测试、单遍多算法哈希/进度/CRC 与 BLAKE3 流式边界测试、同步 IContextMenu 菜单构造测试）；夜间 fuzz 已含 t/l/x；WPF 自检可用 | 测试为自研 console runner，单文件 3,000–5,000 行，无过滤/并行；缺 UI 交互矩阵自动化与长时间 soak；缺 ASan/协议模糊测试 |
| 上游与供应链 | 双 7z 后端 SHA-256 在原生加载器与诊断中固定；无外部 NuGet 依赖或极少 | 缺少机器可读的固定清单、CVE 跟踪流程、CVE 回归语料库与"升级演练"手册；缺 SBOM/符号包与发布日志归档 |
| 契约文档 | ABI 头文件注释详尽；CLI 有 README 说明 | 缺 Worker 协议版本/状态机/超时策略的集中文档与协议契约测试；CLI JSON 未版本化 schema；无 ADR 目录 |
| 本地化架构 | UI 双语 resw 完善、键一致性有测试 | Core/Worker 仍约 174 处中文硬编码文案，英文模式会混排；纯 no-op 功能（如 Zone 传播）已参数化但消息文本未资源化 |
| 发布工程 | `Verify-HelloZip.ps1`、`Package-HelloZip.ps1`、可复现构建、校验和脚本齐全 | 构建与打包分两套脚本；缺符号包/SBOM/渠道元数据/构建 binlog 归档；产物未签名；.NET 运行时前置仅检测拦截 |
| 安全运行 | 路径白名单、句柄相对 I/O、更新锁、Worker 隔离、token/管道校验、fuzz、静态分析齐全 | 缺公开安全政策与威胁模型文档；缺 ASan 构建门禁；缺依赖/资产哈希集中清单 |
| 社区与文档 | README/CHANGELOG/CONTRIBUTING/许可披露齐全 | 缺 CODE_OF_CONDUCT、Issue/PR 模板、文档索引；根目录过程文档过重；代码注释约 75 处审计编号；缺赞助/支持说明 |

---

## 3. 目标与度量

| 维度 | 目标（不涉及新功能） |
|---|---|
| 发布可重复 | 一条命令产出：便携 ZIP / MSI / Burn / 符号包 / SBOM / 校验和 / 构建日志；重复构建哈希一致；产物与提交一一对应 |
| 信任链 | 发布物签名状态明确（可签则签、不可签则披露）；签名/校验步骤脚本化并可复核 |
| 上游可维护 | 存在机器可读的 7z 固定清单、CVE 关注清单、升级演练手册与可运行的 CVE/兼容回归语料 |
| 测试结构 | 交互/契约/CVE/协议/性能各有归口；夜间门禁含 fuzz x、ASan、UI 冒烟、性能趋势；无已知偶发测试 |
| 架构约束 | 依赖方向、P/Invoke 边界、协议封装、窗口工厂等由静态/架构测试保证；UI 与 Core/Worker 无硬编码用户文案 |
| 可持续 | SECURITY/行为准则/Issue/PR 模板/文档索引/ADR 完备；贡献者与翻译流程可执行；赞助入口不改变功能 |

---

## 4. 任务卡

### 阶段 A — 工程地基（先做，不改变任何界面与行为）

#### [A1] 统一发布构建流水线
- **借鉴**：NanaZip `BuildAllTargets.proj` 一次构建产出全部交付物与日志。
- **动作**：新增/整理单一发布入口脚本，串联 Clean Verify、安装包构建、符号收集、SBOM 生成、校验和与发布清单；输出构建 binlog/日志到 `artifacts/verify`；`InformationalVersion` 注入提交号。
- **交付**：统一脚本 + `docs/RELEASING.md` 更新 + `Test-InstallerScripts.ps1` 断言。
- **验收**：一次运行产出完整交付目录；现有 `Verify`/`Package` 行为与校验和格式不回归；重复运行结果可复现。

#### [A2] 符号包、SBOM 与资产/许可清单
- **借鉴**：NanaZip 上传 Debug Symbols 与 binlog；Bandizip 随包携带许可与资产清单。
- **动作**：发布流程归档 PDB/符号包（ZIP 或目录）；生成 CycloneDX/SPDX 风格依赖清单（含 7z 后端、第三方 notice 哈希）；对第三方文件生成/校验哈希清单。
- **交付**：符号/SBOM/资产清单进入 `artifacts/package` 与脚本校验。
- **验收**：产物清单逐项可由脚本复核；真实资源泄漏/许可缺项为 0。

#### [A3] 上游固定清单、CVE 跟踪与回归语料
- **借鉴**：NanaZip `UpstreamSynchronization.md` + K7Tests `cve.tests.ps1`（17 个 CVE 免疫用例、ASAN 标签、资产哈希校验）。
- **动作**：
  - 新增机器可读清单（版本、来源 URL、SHA-256、发布时间、已知 CVE 关注项）；
  - 新增"升级 7z/7z-zs 后端演练"手册（取得哈希 → 更新常量 → 单测/引擎测试 → fuzz → 可复现构建）；
  - 建立 CVE/畸形归档回归语料目录规范与运行器（样本可为脚本生成配方 + 小体积样本，避免仓库臃肿），纳入 `hz t/x` 回归并归入 Engine/CLI 套件；
  - 在 CI 增加上游资产哈希与清单一致性检查。
- **交付**：`docs/UPSTREAM.md` + 清单文件 + 语料运行器 + 至少覆盖项目已披露风险类别的初始样本。
- **验收**：故意替换后端 DLL 会被构建/测试拦截；新增样本可失败可定位；升级演练按手册可完成且全量门禁通过。

#### [A4] 安全工程制度与可执行检查
- **借鉴**：NanaZip `Security.md`、sanitizer 构建、编译期缓解；Bandizip 资产校验。
- **动作**：
  - 新增 `SECURITY.md`（支持范围、报告方式、协调披露、修复发布流程）与一页威胁模型；
  - 盘点 Engine/ShellExtension/Worker 的编译与链接缓解（ASLR/DEP/CFG/CET/`/guard` 等）并补齐可安全启用项；
  - 增加 ASan 构建配置，在夜间 CI 运行原生引擎测试；
  - 依赖与资产纳入定期审查（NuGet 若有 + 原生 DLL 哈希）。
- **交付**：文档 + 构建配置 + CI 任务。
- **验收**：ASan 引擎测试通过；门禁清单在 `docs/STATIC_ANALYSIS.md` 记录；安全政策链接进入 README。

#### [A5] 社区工程基础设施（无新功能）
- **借鉴**：NanaZip Issue 模板/PR 准则/People；Bandizip 社区翻译署名。
- **动作**：新增 `CODE_OF_CONDUCT.md`、`.github/ISSUE_TEMPLATE/`（bug/功能建议）、PR 模板（本地构建+测试+文档检查项）；更新 `CONTRIBUTING.md`（架构概览、提交前检查、翻译流程与译者署名规则）；新增 `docs/INDEX.md` 文档索引；新增 ADR 目录（`docs/adr/`）与模板。
- **交付**：上述文件与模板。
- **验收**：`Test-InstallerScripts.ps1` 或新增文档检查脚本验证链接/模板存在；README 的贡献入口指向新文档。

### 阶段 B — 结构收敛与契约固化（行为不变）

#### [B1] 架构约束（fitness functions）扩展
- **借鉴**：NanaZip 统一工程规则与贡献约束；7-Zip/PeaZip 分层契约。
- **动作**：在 App 测试中增加静态/反射约束测试：
  - 依赖方向（App/CLI → Core；Core 不引用 WPF；Worker 不引用 App）；
  - P/Invoke 仅出现在 `Core.Interop`/指定文件；
  - Worker 协议构造/解析仅经 `WorkerProtocol`；
  - 主窗口不直接 `new ProgressWindow`（已实现，保留）；
  - 归档变更/解压仅经 `IArchiveEngine`；
  - Core/Worker 禁止新增用户可见硬编码中文（B4 完成后收紧为 0）。
- **交付**：约束测试集 + 文档说明。
- **验收**：违规写法能触发失败；现有代码全部通过。
- **进展（2026-12-26）**：已落地 `Architecture: layer and worker-protocol boundaries stay enforced`（依赖方向、`WorkerProtocol`/`JsonFrameStream` 仅限协议层、生产层不使用 InProcess 引擎或 `NativeMethods`）、`Architecture: ABI version and backend SHA-256 pins stay in sync`（`HZ_ABI_VERSION`、`native/x64` 实测哈希与 SFX stub、加载器字节数组、`DiagnosticsReport`、Verify/Package 脚本与 `THIRD_PARTY_NOTICES.md` 一致）、`Architecture: Core and Worker user-visible strings go through CoreText`（源码级中文字符串字面量扫描，仅豁免两处双语显示数据），并保留 `MainWindow` 进度窗工厂约束；待做：Core 内 P/Invoke 白名单。

#### [B2] UI 层收敛与操作编排单一入口
- **借鉴**：Bandizip 组件按职责拆分；PeaZip 薄 GUI。
- **动作**：不改 UI 行为地拆分 `MainWindow.*`：将进度窗创建/取消/错误/密码重试/完成提示的重复流程收敛为少数内部辅助；清理生产代码中的测试 seam（迁到测试可见的内部构造/partial 或测试专用辅助）；目标四个 partial 合计显著下降并设上限测试。
- **交付**：重构提交 + 原有 App 流程测试全绿 + 行数约束。
- **验收**：App 64 项与 WPF 自检通过；行数/重复接线检查生效。

#### [B3] Worker 协议契约化与协议健壮性测试
- **借鉴**：NanaZip 上游修改标记与契约清晰化；7-Zip 稳定接口。
- **动作**：编写 `docs/WORKER_PROTOCOL.md`（帧格式、版本协商、请求/响应/回调/通知、控制消息、超时与关闭状态机、大小上限）；增加协议契约测试（版本不匹配、畸形帧、超大帧、回调超时、关闭竞态）；为 `JsonFrameStream`/消息分发增加轻量协议 fuzz（随机/截断帧）。
- **交付**：协议文档 + 测试 + 协议版本兼容说明。
- **验收**：文档与代码一致；协议 fuzz 无崩溃/无挂起；现有 Worker 测试全过。

#### [B4] 本地化与错误资源架构
- **借鉴**：Bandizip 资源与代码彻底分离、社区翻译流程。
- **动作**：把 Core/Worker 的用户可见错误改为"结构化错误码 + 参数"，由 App/CLI 按语言映射文案；新增伪本地化（pseudo-localization）与硬编码文案扫描测试；提供翻译贡献指南（本计划不新增界面语言）。
- **交付**：错误码/资源映射 + 扫描测试。
- **验收**：`--lang en` 与英文界面在 Worker 故障路径无中英混排；两份 resw 键一致性保持。
- **进展（2026-12-26）**：已以轻量 `CoreText`（中英双语 `L`/`F`）+ Worker 握手/`setLanguage` 同步 + 源码扫描测试落地“无中英混排”验收并覆盖 Core/Worker 用户可见错误；结构化错误码迁移留待后续按需进行。

#### [B5] 测试体系结构升级
- **借鉴**：NanaZip K7Tests 黑盒兼容/CVE 语料 + 多架构 CI；Bandizip 真实环境回归。
- **动作**：
  - 将 `EngineTests.cs`（约 5,100 行）、`HelloZip.Tests/Program.cs`（约 3,400 行）、`Core.Tests/Program.cs`（约 3,200 行）按领域拆分为多文件（不改用例名与断言）；
  - 为自研 runner 增加按名过滤与并行开关（供本地/CI 使用）；
  - 评估迁移到标准测试框架（xUnit/NUnit）的可行性并产出对比记录（不强制在首轮迁移）；
  - 补齐 UI 交互测试矩阵：所有对话框/进度窗的关键按钮与状态转换（延续本轮 `ProgressWindow` 交互测试模式）；
  - 将 `--mode x` fuzz、ASan、UI 冒烟、性能趋势统一归入夜间 CI，并归档结果。
- **交付**：拆分后的套件 + runner 能力 + CI 任务 + 迁移评估记录。
- **验收**：用例总数不减少，全量 Clean Verify 通过；新增交互测试能在回退已修缺陷时失败。

#### [B6] 大归档条目访问与性能基线架构（不改 UI 功能）
- **借鉴**：PeaZip 后端分层；7-Zip 稳定性能表现。
- **动作**：
  - 为 `ArchiveSessionController` 设计并落地按目录前缀的惰性索引/缓存，消除每次进入目录对全部条目的 O(N) 扫描（行为与界面保持不变）；
  - 将 `Measure-Baseline.ps1` 纳入周期性趋势记录（记录而非硬门禁），对 `small-7z-extract` 等关键用例设定回归告警阈值；
  - 保持并回归本轮解压热路径优化（落盘语义、可用空间缓存、批量 `FileCommitted` 已有测试）。
- **交付**：索引实现 + 基准趋势记录 + 回归保护测试。
- **验收**：50,000 条目归档目录切换耗时/内存显著下降且现有 App 测试全绿；基准无退化。
- **进展（2026-12-26）**：已落地不可变 `ArchiveEntryIndex` 按目录前缀惰性分桶与缓存（`MainWindow` 后台刷新复用），消除每次切目录的全量扫描；App 测试覆盖分桶语义、单次索引构建与 40,000 条目 4,000 次前缀查找性能守卫。基准趋势记录仍待补。

### 阶段 C — 发布平台与长期可持续

#### [C1] 发布信任链与渠道元数据
- **借鉴**：NanaZip ReleaseNotes 组装与资产归档；Bandizip stable/beta 渠道；Keka 开源商店模式。
- **动作**：将现有 Authenticode 签名步骤固化为发布必检项（无证书时保持 `UNSIGNED` 披露）；从 CHANGELOG 生成/校对 Release Notes 并署名贡献者；为构建产物写入渠道元数据（stable/preview 命名与清单，不新增应用内更新功能）；发布后自动核对 `SHA256SUMS.txt` 与产物。
- **交付**：发布脚本 + 文档 + 产物清单。
- **验收**：模拟发布流程可一次完成且校验一致；签名状态与文档一致。

#### [C2] 运行时前置与分发工程
- **借鉴**：NanaZip MSIX 自带依赖；Bandizip MSIX/WinGet/Store 多入口；HelloZip 现有 Burn/MSI。
- **动作**：0.1.0 已提供内含 .NET 10 运行时的自包含安装版（见 `docs/archive/PRE_RELEASE_REVIEW.md` R-4）；后续生成 Winget manifest 模板；评估免费 MSIX/Store 上架的技术前置（身份、签名、文件关联/右键的包内声明），结论写入 ADR。
- **交付**：安装器/运行时分发方案 + Winget 清单 + ADR。
- **验收**：干净环境仅运行安装包即可启动并通过基本压缩/解压/卸载；不引入任何付费分层或广告。

#### [C3] 多架构与 OS 集成边界预研（不交付新功能）
- **借鉴**：NanaZip x64/ARM64 双架构 CI；Bandizip 传统壳 + Win11 MSIX 稀疏包双轨；Bandizip 独立辅助进程。
- **动作**：评估 ARM64 上托管项目与 7z 后端的可构建性并形成 ADR（是否支持另行决策）；保持 Shell 扩展"薄转发"边界并记录未来若接入 Win11 新右键（`IExplorerCommand`/稀疏 MSIX）需要的最小改动面（本计划不实施）。
- **交付**：可行性记录/ADR；不改变现有行为。
- **验收**：结论有实测依据；现有 x64 构建与测试无回归。

#### [C4] 文档知产与代码注释治理
- **借鉴**：NanaZip 清晰文档体系与版本化记录；HelloZip 自身文档过量问题。
- **动作**：把事故/审计编号注释（约 75 处）迁入 ADR 或 CHANGELOG 并改写为契约式注释；根目录过程报告归档到 `docs/audit/`，README 收敛为产品与贡献入口；`docs/INDEX.md` 维护文档地图。
- **交付**：注释/文档整理提交 + 索引。
- **验收**：源码中审计编号计数降为 0；文档索引无死链；README 结构与内容一致。

#### [C5] 社区治理与可持续支持
- **借鉴**：NanaZip People/贡献者署名/赞助；Keka 自愿支持模式。
- **动作**：维护 `docs/PEOPLE.md` 贡献者与角色说明；Issue 标签与 triage 约定；`good first issue` 标签；发布说明署名贡献者；增设赞助/支持说明页（仅无偿支持，不改变功能与许可）。
- **交付**：治理文档 + 赞助说明。
- **验收**：文档入口可从 README/CONTRIBUTING 到达；无任何付费功能差异与广告代码。

---

## 5. 明确不做（Non-goals）

- 不新增用户功能：不新增压缩格式/编解码器、预览/扫描/修复/密码恢复、代码页 UI、新右键动词、新对话框、新设置项、新 CLI 子命令或新界面语言；此前分析中 Bandizip/NanaZip 的产品级功能候选一律不进入本计划排期。
- 不改架构路线：不 fork 7-Zip 源码，不移除 Worker 隔离或句柄相对 I/O，不放弃 SHA-256 固定校验。
- 不引入商业化/流量化：无广告、无 WebView 推广、无捆绑、无遥测/埋点、无账号系统、无付费 Pro 分层、不自动静默更新。
- 不以牺牲现有兼容性为代价：ABI 3、profile/密码本格式、CLI 参数/JSON/退出码保持兼容。

---

## 6. 任务执行规则

1. **每个任务卡独立交付**：一个任务一次变更，禁止顺手夹带功能/界面调整。
2. **DoD（完成定义）**：
   - `tools\Verify-HelloZip.ps1 -Clean` ALL PASS（含 WPF 自检）；
   - `tools\Test-InstallerScripts.ps1` PASS；
   - 触及对应领域时：fuzz（t/l/x）、`Measure-Baseline.ps1`、可复现构建按需通过；
   - 新增约束/文档进入对应门禁，测试数变化时同步 `Verify-HelloZip.ps1`、`Test-InstallerScripts.ps1`、README 与 CHANGELOG；
   - 写明"未新增用户可见功能/未改 ABI/未改配置格式"。
3. **记录**：任务完成后在下方状态表更新状态与验证摘要；重大决策写入 `docs/adr/`。
4. **不执行** `git commit`/`push`/`tag`，除非明确授权。

---

## 7. 任务状态表

| 编号 | 任务 | 阶段 | 规模 | 依赖 | 状态 |
|---|---|---|---|---|---|
| A1 | 统一发布构建流水线 | A | M | 无 | 待开始 |
| A2 | 符号包、SBOM 与资产/许可清单 | A | S | A1 | 待开始 |
| A3 | 上游固定清单、CVE 跟踪与回归语料 | A | M | 无 | 待开始 |
| A4 | 安全工程制度与可执行检查 | A | M | 无 | 待开始 |
| A5 | 社区工程基础设施 | A | S | 无 | 待开始 |
| B1 | 架构约束扩展 | B | S | A5 | 待开始 |
| B2 | UI 层收敛与操作编排单一入口 | B | M | B1 | 待开始 |
| B3 | Worker 协议契约化与协议 fuzz | B | M | 无 | 待开始 |
| B4 | 本地化与错误资源架构 | B | M | B1 | 部分完成（CoreText + 同步 + 扫描测试已落地；结构化错误码待续） |
| B5 | 测试体系结构升级 | B | M | 无 | 待开始 |
| B6 | 大归档条目访问与性能基线架构 | B | M | A1 | 部分完成（前缀惰性索引已落地；基准趋势待补） |
| C1 | 发布信任链与渠道元数据 | C | M | A1、A2 | 待开始 |
| C2 | 运行时前置与分发工程 | C | M | C1 | 部分完成（自包含安装版已发布） |
| C3 | 多架构与 OS 集成边界预研 | C | S | A1 | 待开始 |
| C4 | 文档知产与代码注释治理 | C | S | A5 | 部分完成（根目录过程文档与历史审计已清理；注释迁移待续） |
| C5 | 社区治理与可持续支持 | C | S | A5 | 待开始 |

**建议顺序**：A3 → A1/A2 → A4 → A5 → B1 → B2/B3/B4/B5/B6 → C1 → C2 → C3/C4/C5。
**阶段出口**：阶段 A 完成后，发布物与上游维护具备可复核的自动化证据；阶段 B 完成后，架构不变量与测试结构可防止同类问题反复出现；阶段 C 完成后，具备签名/分发/治理的长期可持续基础，且全程未新增任何用户功能。
