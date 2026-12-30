# 静态分析配置与记录（Q4）

本文档记录 HelloZip 的托管与原生静态分析门禁、规则取舍、误报抑制理由，以及本机实测结果。目标不是追求“规则全开”，而是让高价值问题在 Clean Verify 中直接以 0 警告失败，同时避免无意义的风格告警淹没构建输出。

## 1. 托管代码（.NET 分析器）

### 1.1 配置

- [`Directory.Build.props`](../Directory.Build.props)：统一启用：
  - `EnableNETAnalyzers=true`
  - `AnalysisLevel=latest-recommended`
  - `AnalysisMode=Default`
  - 保留全局 `TreatWarningsAsErrors=true`（分析器警告即错误）与 `Deterministic=true`。
- 5 个测试项目（`tests\HelloZip.*.Tests`）在各自 `.csproj` 中设置 `EnableNETAnalyzers=false`，避免测试夹具中的 `CA2000`/`CA1305` 等噪声影响门禁。
- [`Verify-HelloZip.ps1`](../tools/Verify-HelloZip.ps1) 的日志扫描会把任何 `warning CAxxxx` 视为失败，因此“0 警告”是硬门禁。
- [`.editorconfig`](../.editorconfig) 只做两类事情：显式启用高价值规则；对确属有意为之的规则写明理由后关闭。

### 1.2 显式启用的高价值规则

以下规则不在 `latest-recommended` 中默认出现（或默认不生效），在 `.editorconfig` 中显式设为 `warning`：

| 规则 | 含义 | 本次处理 |
|---|---|---|
| `CA2000` | 对象在离开作用域前未释放 | 修复/确认所有权转移后精确抑制（见 1.4） |
| `CA2213` | 可释放字段从未释放 | 修复真实泄漏：`WorkerConnection` 释放 `_lifetimeCts` 与 `_workerCallbackGate`；`WorkerEngine` 释放 `_startGate`；`JsonFrameStream` 释放 `_writeGate`；`WorkerServer` 实现 `IDisposable` 释放 `_engine`/`_frames`/`_lifetime`；`MainWindow` 实现 `IDisposable` 并在每次视图请求切换/关闭时释放旧 `CancellationTokenSource`；`Program` 实现 `IDisposable` 并在 `OnExit` 调用。`SingleInstance` 的 CTS 只取消不释放是既有设计（后台管道任务仍需观察取消令牌），用 `#pragma warning disable CA2213` 注明理由。 |
| `CA1001` | 拥有可释放字段的类型未实现 `IDisposable` | 为 `Program`、`MainWindow`、`WorkerServer` 补齐 `IDisposable`；`Program` 退出时释放单实例互斥体/管道，`WorkerServer` 在 `Program.Main` 中 `using`。 |
| `CA5392` | P/Invoke 未指定 `DefaultDllImportSearchPaths` | 在 `HelloZip.Core`、`HelloZip.Worker`、`HelloZip` 三个程序集加入程序集级 `[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]`：所有 P/Invoke 仅调用 Windows 系统 DLL（`HelloZip.Engine.dll` 仍由 `NativeMethods` 的显式解析器加载）。 |

### 1.3 其它已修复的推荐规则告警

在 `latest-recommended` 下实际出现的其余告警均按“小步修复”处理：

- `CA1513`（使用 `ObjectDisposedException.ThrowIf`）：`Archive`、`ArchiveControl`、`Engine`、`WorkerArchiveSession`、`WorkerEngine`、`WorkerJob`。
- `CA1512`（使用 `ArgumentOutOfRangeException.ThrowIfNegative`）：`Blake3.Finalize`。
- `CA2020`（显式 `UIntPtr` 转换）：`WorkerJob` 的 Job 内存上限改用 `checked((UIntPtr)limitBytes)`。
- `CA1865`（单字符 `StartsWith(char)`）：`FileTreeCopier` 的流名检查。
- `CA1305`（区域性敏感格式化）：`FileHasher` 的十六进制输出改用 `CultureInfo.InvariantCulture`。

### 1.4 关闭的规则与理由（`.editorconfig`）

| 规则 | 决策 | 理由 |
|---|---|---|
| `CA1031` | 关闭 | 宽泛 `catch` 集中在 UI 边界、最佳努力清理、Worker 协议隔离层，均经过人工审查（错误语义由 `ErrorSemantics`/`HelloZipException.Category` 收口）；在 `latest-all` 下 Core 约 84 处、App 约 305 处，开启只会产生噪声。 |
| `CA1305` | 关闭 | UI 文本与时间/数字显示有意跟随当前用户区域性；Core/CLI 中真正影响协议/哈希的格式化（`FileHasher`）已手动改为固定区域性。 |
| `CA2201` | 关闭 | 自检探针用 `System.Exception` 报告断言失败；COM 拖放辅助代码有意把 `GlobalAlloc` 失败翻译为 `OutOfMemoryException`。 |
| `CA1822` | 关闭 | WPF code-behind 与实例服务保持实例方法，便于测试 seam 与后续状态扩展；改为 `static` 只会增加无意义改动。 |
| `CA1859` | 关闭 | 具体类型返回/参数建议属于微优化；保留接口/`IReadOnlyList` 以稳定 API 与可读性。 |
| `CA1068` | 关闭 | `FileSplitter`、`ArchiveSessionController` 等既有公共/内部签名保持 `CancellationToken` 在前，避免破坏调用方与测试。 |
| `CA1711` | 关闭 | `JsonFrameStream` 包装一个 `Stream`，名称具有描述性。 |

### 1.5 精确 `#pragma` 抑制（CA2000 所有权转移）

以下位置的所有权转移无法被分析器识别，使用单点 `#pragma warning disable CA2000` 并附理由，未全局关闭该规则：

- `src/HelloZip.Core/Worker/WorkerConnection.cs`：`StartAsync` 创建的 Job Object、进程、管道与连接在成功路径移交给 `WorkerConnection`，失败路径逐一释放。
- `src/HelloZip.Core/Utilities/FileTreeCopier.cs`：`SafeFileHandle` 交给 `AdoptDirectory`（登记到 `DirectoryGuard` 或失败时释放）。
- `src/HelloZip/MainWindow.EdgeFeatures.cs`：`_operationGate.TryEnter()` 的租约由 `RunWithLeaseAsync` / `using` 释放。
- `src/HelloZip/Services/OperationGate.cs`：`Lease` 通过 `TaskCompletionSource.TrySetResult` 交给等待中的调用方。
- `src/HelloZip/Services/VirtualFileDataObject.cs`：`ManagedComStream` 的所有权通过 `STGMEDIUM` 接口指针交给 OLE，调用方以 `ReleaseStgMedium` 释放。

### 1.6 统计

- 启用前：无分析器诊断（构建日志 0 警告）。
- `latest-recommended` 首轮统计（唯一告警位置）：Core 23、Worker 1、CLI 0；App 及其依赖合计约 97 条（其中 App 自身：`CA1305` 80、`CA2201` 48、`CA1822` 24、`CA1859` 12、`CA1068` 7、`CA1816` 4、`CA1826` 2 等）。修复后全部为 0。
- `latest-all` 探查（仅用于评估，不启用）：Core 约 113 条、App 约 498 条（重复输出前），主要由 `CA1031`、`CA5392`、`CA2007`、`CA1515`、`CA1062` 构成；选择 `latest-recommended` + 4 条高价值规则作为门禁，避免全量风格噪声。
- 最终状态：`dotnet build` 各交付项目（Core / Worker / CLI / App）在 `TreatWarningsAsErrors=true` 下 **0 警告 0 错误**。

## 2. 原生代码（MSVC `/analyze`）

原生代码不加入默认 Verify 门禁（避免工具集差异导致阻塞），但发布前（P1）与修改原生代码后按下列命令手工复核并记录结果。

### 2.1 先清理重复的代理环境变量（照抄命令前必做）

本机若同时存在大写与小写的代理变量（例如 `HTTP_PROXY` 与 `http_proxy`，以及 `HTTPS_PROXY`/`https_proxy`、`ALL_PROXY`/`all_proxy`、`NO_PROXY`/`no_proxy`），MSBuild 在合并进程环境时会因大小写不敏感的关键字冲突失败：`MSB6001 ... 字典中的关键字“HTTP_PROXY”所添加的关键字:“http_proxy”`。该失败发生在 C++ 编译/代码分析任务启动前，**不是源码告警**，因此文档里的原始 MSBuild 命令不能直接在“双份代理变量”的终端中照抄。`tools\Verify-HelloZip.ps1` 在启动两个原生构建的子 `cmd.exe` 中先清除两套变量（`set "HTTP_PROXY=" ... set "http_proxy=" ...`）以规避该问题。

直接运行 `/analyze` 前，先在同一个 PowerShell 会话中清除这些变量（只影响当前进程及其子进程；若确实需要代理访问网络，分析结束后重开终端或恢复原值）：

```powershell
foreach ($name in @('HTTP_PROXY', 'HTTPS_PROXY', 'ALL_PROXY', 'NO_PROXY')) {
    foreach ($variant in @($name, $name.ToLowerInvariant())) {
        [Environment]::SetEnvironmentVariable($variant, $null, 'Process')
    }
}
```

确认 `[Environment]::GetEnvironmentVariable('HTTP_PROXY')` 与 `http_proxy` 均为空后，再执行 2.2 的两条 MSBuild 命令；这样即与 `Verify-HelloZip.ps1` 的原生构建环境一致，可复现本机清理后 0 warning / 0 error 的结果（证据日志见审计记录 `artifacts/audit-20261227/msvc-analyze-*-cleanenv.log`）。

### 2.2 命令

```powershell
& 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe' `
  src\HelloZip.Engine\HelloZip.Engine.vcxproj /t:Rebuild /p:Configuration=Release /p:Platform=x64 `
  /p:RunCodeAnalysis=true /p:EnableMicrosoftCodeAnalysis=true /p:CodeAnalysisRuleSet=NativeRecommendedRules.ruleset /nologo /v:minimal

& 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\MSBuild.exe' `
  src\HelloZip.ShellExtension\HelloZip.ShellExtension.vcxproj /t:Rebuild /p:Configuration=Release /p:Platform=x64 `
  /p:RunCodeAnalysis=true /p:EnableMicrosoftCodeAnalysis=true /p:CodeAnalysisRuleSet=NativeRecommendedRules.ruleset /nologo /v:minimal
```

### 2.3 首次结果与处理（2026-12-26，MSVC v145 / Windows SDK 10.0.26100.0）

| 位置 | 告警 | 处理 |
|---|---|---|
| `engine_streams.cpp(67)` | `C6387`：`GetModuleHandleW(L"ntdll.dll")` 可能为空即传给 `GetProcAddress` | 已修复：`NtdllProcedure` 先检查模块句柄，为空返回 `nullptr`。 |
| `engine_update_lock.cpp(37,38)` | `C6031`：忽略 `BCryptHashData` / `BCryptFinishHash` 返回值 | 已修复：检查两个返回值，失败时把摘要清零并保持锁文件名确定性；`BCryptDestroyHash` 仍执行。 |
| `engine_hash.cpp(19,34)` | `C28020`：CRC32/CRC64 查表循环的 SAL 边界误报 | 已修复：查表循环改为范围 `for (auto& entry : result)`，告警消失且表内容不变。 |
| `ShellExtension.cpp(690,695)` | `C28251`：`DllCanUnloadNow` / `DllGetClassObject` 与 `combaseapi.h` 的 SAL 批注不一致 | 已修复：补上 `__control_entrypoint(DllExport)`、`_Check_return_`、`_In_`、`_Outptr_` 批注，与系统头文件一致。 |
| `ShellExtension.cpp(178)`（2026-12-27 `IContextMenu` 重写后） | `C26813`：用 `==` 比较 `STGMEDIUM.tymed` 标志位 | 已修复：改为 `(medium.tymed & TYMED_HGLOBAL) != 0`；复核 ShellExtension `/analyze` 0 告警 0 错误。 |

处理后在相同命令下两个原生项目均为 **0 告警 0 错误**。`NativeRecommendedRules.ruleset` 之外的规则（例如 `/analyze:all`）未作为门禁，如需更严格审计可手动追加。

### 2.4 编译期缓解与可选 ASan（2026-12-30，P1-1）

- `HelloZip.Engine.vcxproj` 与 `HelloZip.ShellExtension.vcxproj` 的 Debug/Release 均启用 `/CETCOMPAT`、`/guard:ehcont` 与 `/Qspectre`；`dumpbin /headers` 显示 `CET compatible`，`dumpbin /loadconfig` 显示 CFG 与 EH Continuation table。`HelloZip.Codecs.vcxproj` 保持既有 `/CETCOMPAT`、`/guard:ehcont`。
- `HelloZip.Worker/ProcessMitigations.cs` 在既有 DEP/ASLR/CFG 之上启用 StrictHandleCheck（无效句柄引用抛异常并永久启用）与 ImageLoadPolicy（`NoRemoteImages` / `NoLowMandatoryLabelImages`）。`HelloZip.Engine.Tests` 的 worker 缓解测试通过 `GetProcessMitigationPolicy` 查询实际标志，并完成 7z+ZSTD 创建/读取/校验。
- 可选 ASan 构建入口为 `tools\Invoke-ASanBuild.ps1`：使用 `HelloZipEnableASan=true` 将 Engine 输出到独立 `artifacts\native\x64\<Configuration>-ASan`，在 `artifacts\verify\asan\<run>\worker` 暂存 Worker 副本并运行 `HelloZip.Engine.Tests --mode worker --fuzz archive-bytes`；不覆盖默认 Release。运行前需安装 Visual Studio 组件 `C++ AddressSanitizer`（`Microsoft.VisualStudio.Component.VC.ASAN`）；本机 Visual Studio 18 缺少 x64 ASan 运行库，`-CheckOnly` 已实测返回明确缺组件提示。

## 3. 复核方式

- 托管门禁随 Clean Verify 自动执行：`powershell -NoProfile -ExecutionPolicy Bypass -File tools\Verify-HelloZip.ps1 -Clean`。
- 若新增告警：优先修复；确属误报或有意设计时，在 `.editorconfig` 中按规则/路径精确关闭并更新本文档，或在最小代码范围使用 `#pragma warning disable CAxxxx // 理由`。
- 新增 P/Invoke 必须位于已声明程序集级 `DefaultDllImportSearchPaths(System32)` 的程序集中，或显式标注方法/类型级属性。
