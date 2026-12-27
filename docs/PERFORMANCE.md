# 性能与资源基线（Q3）

本文档记录 HelloZip 在 Phase 2（A3/A6 等重构）与 Phase 3/4 完成后的性能与资源基线，供后续改动前后对比。测量脚本为 [`tools/Measure-Baseline.ps1`](../tools/Measure-Baseline.ps1)，**不加入** `tools\Verify-HelloZip.ps1` 默认门禁，按需手工运行。

## 1. 测量方法

```powershell
# 默认参数：1 GiB 可压缩大文件、5 万个 4 KiB 小文件、1000 层目录
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Measure-Baseline.ps1

# 自定义规模（示例）
powershell -NoProfile -ExecutionPolicy Bypass -File tools\Measure-Baseline.ps1 -LargeFileMB 512 -SmallFiles 10000 -DeepLevels 200
```

脚本行为：

1. 在 `%TEMP%\hz-perf-<随机>` 下生成测试数据：
   - `large.bin`：`-LargeFileMB`（默认 1024）MiB 可压缩文本模式；
   - `small-files\`：`-SmallFiles`（默认 50000）个 `-SmallFileKB`（默认 4）KiB 小文件；
   - `deep\`：`-DeepLevels`（默认 1000）层嵌套目录（使用 `\\?\` 扩展路径创建，总路径约 2064 字符），最深处放一个 `leaf.txt`。
2. 逐个执行 `hz a` / `hz t` / `hz x --overwrite` / `hz l --json`；每次用 `Stopwatch` 记录墙钟耗时，并以 25 ms 间隔轮询本次运行新启动的 `HelloZip.Worker.exe`，记录其 `PeakWorkingSet64`（峰值工作集）与最大 `HandleCount`。`hz` 自身进程与 Worker 通过真实命名管道/协议交互。
3. 结果打印为 Markdown 表格，同时写入 `artifacts\verify\performance-baseline.md`（`artifacts/` 不入库）；结束时清理临时数据（`-KeepData` 可保留）。
4. 脚本先检查 `%TEMP%` 所在卷剩余空间是否满足估算需求；任一 `hz` 用例退出码非 0 时脚本最终返回 1。

## 2. 基线环境与版本

| 项目 | 值 |
|---|---|
| 日期 | 2026-12-26 |
| 版本 | `0.1.0`（基线采样时工作树版本号为 `0.0.1`，Phase 3/4 代码与 0.1.0 一致） |
| `hz --version` | `hz 0.0.1`（采样时）；定版后为 `hz 0.1.0` |
| .NET SDK | `11.0.101`（`global.json` 固定） |
| 原生工具链 | MSVC `PlatformToolset v145`（VS 18）、Windows SDK `10.0.26100.0` |
| 操作系统 | Windows 11（`Microsoft Windows NT 10.0.26100.0`，x64） |
| 处理器 | Intel64 Family 6 Model 189 Stepping 1, GenuineIntel |
| 内存 | 31.5 GiB |
| 临时盘可用空间 | 约 1380 GiB（测量时） |

> 说明：`large-7z-create` 等用例的耗时受 CPU、NVMe 缓存与数据可压缩性影响较大；本表是单机单次采样，用于同一环境的前后对比，不作为跨机器绝对指标。

## 3. 测量结果

| 用例 | 命令（省略临时目录前缀） | 数据量 | 耗时 (s) | Worker 峰值工作集 (MB) | Worker 峰值句柄 | 退出码 |
|---|---|---|---:|---:|---:|---:|
| large-7z-create | `hz a large.7z large.bin -f 7z -m LZMA2 -l 1` | 1024 MB 可压缩文件 | 0.83 | 58.2 | 305 | 0 |
| large-7z-test | `hz t large.7z` | 1024 MB 归档 | 0.55 | 39.5 | 291 | 0 |
| large-7z-extract | `hz x large.7z -o large-7z-out --overwrite` | 1024 MB 归档 | 1.46 | 40.1 | 315 | 0 |
| large-zip-create | `hz a large.zip large.bin -f zip -l 1` | 1024 MB 可压缩文件 | 1.94 | 37.6 | 268 | 0 |
| large-zip-test | `hz t large.zip` | 1024 MB 归档 | 0.85 | 31.8 | 264 | 0 |
| large-zip-extract | `hz x large.zip -o large-zip-out --overwrite` | 1024 MB 归档 | 2.18 | 33.0 | 268 | 0 |
| list-large | `hz l large.7z --json` | 1024 MB 归档 | 0.31 | 30.9 | 261 | 0 |
| small-7z-create | `hz a small.7z small-files -f 7z -m LZMA2 -l 1` | 50000 × 4 KiB 文件 | 2.62 | 102.3 | 311 | 0 |
| small-7z-test | `hz t small.7z` | 50000 条目归档 | 0.51 | 45.4 | 285 | 0 |
| small-7z-extract | `hz x small.7z -o small-out --overwrite` | 50000 条目归档 | 108.43 | 70.8 | 703 | 0 |
| list-small | `hz l small.7z --json` | 50000 条目归档 | 1.13 | 43.7 | 258 | 0 |
| deep-7z-create | `hz a deep.7z \\?\...\deep -f 7z -m LZMA2 -l 1` | 1000 层目录 | 0.66 | 56.4 | 270 | 0 |
| deep-7z-test | `hz t deep.7z` | 1000 层目录归档 | 0.49 | 37.3 | 259 | 0 |
| deep-7z-extract | `hz x deep.7z -o deep-out --overwrite` | 1000 层目录归档 | 4.48 | 47.9 | 1271 | 0 |

全部 14 个用例退出码为 0，脚本 `Failures: 0`。

## 4. 观察与结论

- **大文件路径**：1 GiB 可压缩数据在 LZMA2 `-l 1` 下创建/校验/解压约 0.8–1.5 s，Zip（官方后端）约 0.9–2.2 s；Worker 峰值工作集 30–58 MB，处于受控范围（Worker Job 内存上限 2–16 GiB，本场景远未触及）。
- **归档打开与列表**：`hz l --json` 打开 1 GiB 归档 0.31 s、50000 条目归档 1.13 s，条目列表读取本身不是瓶颈；WPF 端在 A4/A5 后已把目录枚举/归档打开移出 UI 线程，超时/取消语义由 `FileSystemListService`/`ArchiveSessionController` 覆盖。
- **50000 小文件解压是主要热点**：`small-7z-extract` 约 108 s（平均约 2.2 ms/文件），明显高于压缩（2.62 s）、校验（0.51 s）与列表（1.13 s）。该开销来自逐文件的句柄相对创建/提交、属性/时间戳写回、Zone.Identifier 检查与覆盖策略判定；根因拆解与优化后的复测见第 6 节。
- **深目录**：1000 层（约 2064 字符）目录的创建/校验/解压均成功；解压峰值句柄 1271（包含目录句柄缓存 LRU 1024 与文件句柄），未出现句柄泄漏或失败。
- **内存**：所有用例 Worker 峰值工作集 ≤ 102.3 MB（小文件压缩时最高），大文件与深目录场景 ≤ 58.2 MB；托管侧由 `hz`/Worker 隔离，主进程内存未计入本表（脚本关注 Worker 资源）。

## 5. 后续对比建议

- 改动涉及解压/压缩热路径、Worker 协议或目录枚举时，在同一机器上用相同参数重跑 `tools\Measure-Baseline.ps1`，重点对比 `small-7z-extract`、`large-*-create/extract` 与 `deep-7z-extract` 的耗时和峰值句柄。
- 若需要对比 WPF 目录枚举/打开归档的 UI 延迟，可在 `tools\Verify-HelloZip.ps1` 的 WPF `--self-test` 基础上扩展计时项；当前基线先以 CLI/Core 路径为准（Q3 允许）。

## 6. 解压热路径优化与复测（2026-12-26）

### 6.1 成本拆解（12,000 × 约 4 KiB 小文件 7z，Windows 11 / NTFS）

对 `ExtractCallback` 各阶段用 QPC 计时（临时插桩，测量后已移除），优化前合计 22,679 ms：

| 阶段 | 耗时 (ms) | 说明 |
|---|---:|---|
| 提交改名 `RenameOutFileStreamHandle` | 17,606 | 其中逐文件 `FlushFileBuffers` 约 16 s（约 1.3–1.5 ms/文件） |
| 创建临时文件 | 1,589 | 随机名 + 句柄相对 `NtCreateFile` |
| 已提交路径记录（8.3 别名防护） | 694 | `GetFinalPathNameByHandleW` + 折叠表 |
| 磁盘空间检查 | 486 | 逐文件 `GetDiskFreeSpaceExW` |
| 元数据写回 | 432 | 属性/时间戳 |
| 存在性检查 | 332 | |
| 关闭流 | 288 | |
| 父目录链校验（缓存命中） | 188 | |
| 读取归档属性 | 68 | |
| `FileCommitted` 回调 | 0（CLI 跳过）/ 约 1.3 s（逐文件同步往返） | 见 6.2 |

### 6.2 已实施优化

1. **解压提交不再逐文件 `FlushFileBuffers`**：`RenameOutFileStreamHandle` 增加 `flushData` 参数，解压传 `false`；归档创建/更新与分卷发布仍保持落盘刷新（`flushData = true`），句柄相对改名、防覆盖与清理语义不变。
2. **可用空间查询缓存 250 ms**：保留启动时初始预算与逐文件累计投影预算的精确计费，仅合并实时的 `GetDiskFreeSpaceExW` 查询。
3. **CLI 跳过 no-op 的逐文件回调**：`ZoneIdPropagator.IsActive` 为假（模式 0、归档无 Zone.Identifier）时不再设置 `FileCommitted`，省去每个文件的 Worker→宿主同步往返。
4. **GUI 批量上报已提交路径**：`ExtractOptions.FileCommittedSynchronous` 在 Zone 传播为 no-op 时置 `false`，Worker 将提交路径按批（≤256 条或 512K 字符）通过 `fileCommitted` 通知发送，并在对应响应前经同一请求通知链全部送达；Zone 传播有效时仍保持逐文件同步回调（句柄固定的安全语义）。

### 6.3 复测结果

- 12,000 文件本地基准：**23.18 s → 5.30 s（约 4.4×）**。
- `tools\Measure-Baseline.ps1` 复测（同一台机器、同一版本号）：

| 用例 | 优化前 (s) | 优化后 (s) | 变化 |
|---|---:|---:|---|
| small-7z-extract | 108.43 | 19.40 | -82.1%（约 5.6×） |
| large-7z-extract | 1.46 | 0.90 | -38% |
| large-zip-extract | 2.18 | 1.34 | -39% |
| deep-7z-extract | 4.48 | 4.46 | 持平（1000 层目录、峰值句柄 1264） |
| small-7z-create | 2.62 | 2.69 | 持平（归档发布仍保留落盘刷新） |
| 其余用例 | 0.27–1.94 | 0.27–2.10 | 正常波动 |

结论：小文件解压不再是数量级热点；剩余成本主要是句柄相对临时文件创建/改名、别名防护与元数据写回（约 0.4–0.5 ms/文件）。后续若继续优化，优先评估 `GuardDirectory` 的路径规范化/分配开销与 `RememberCommittedFile` 的句柄路径查询，并始终用同一基准与全量 Verify 验证。
