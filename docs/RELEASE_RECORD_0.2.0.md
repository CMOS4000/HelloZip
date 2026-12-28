# HelloZip 0.2.0 发布验收记录（Release Record）

- **适用版本**：`0.2.0`（功能版本，上一版本 `0.1.4`；上一版记录见 [RELEASE_RECORD_0.1.4.md](RELEASE_RECORD_0.1.4.md)）
- **代码基线**：分支 `dev/v0.2.0`（RC 状态；未改动 `main`、未 `git push`、未打 Tag）
- **发布形态**：便携 ZIP、框架依赖版 MSI/Setup EXE、自包含 MSI/Setup EXE、两份 payload 清单、逐产物 `.sha256`、`SHA256SUMS.txt`、`SIGNING.txt`（未签名披露）

## 1. 本次变更范围

`0.2.0` 汇总了原计划 `v0.1.5` 的修复与 `dev/v0.2.0` 的全部加固工作，完整条目见 [CHANGELOG.md](../CHANGELOG.md) 顶部 `0.2.0` 章节，主要包括：

1. **安全与引擎边界**：全部 LZX 格式（CAB、CHM、HXS/LIT、WIM/SWM/ESD/PPKG）锁定官方 7-Zip 26.06，ZS 26.05 不参与任何 LZX handler；解压实际写入字节硬上限与空间查询 fail-closed；压缩扫描 reparse point fail-closed；分别压缩部分失败禁止删源；凭据路径、Worker 协议健壮性与临时资源回收加固。
2. **CLI 契约与可复现构建**：`--password-stdin` 重定向 UTF-8/BOM 修复，Ctrl+C 优雅取消退出 `3` 并清理临时文件；CLI 参考手册与实码对齐；托管项目 `ContinuousIntegrationBuild`/`PathMap`/Release `DebugType=none`，原生 `/PDBALTPATH:%_PDB%`，消除绝对 PDB/源码路径。
3. **体验与信息架构**：7 页设置重组与工具栏清理、全站术语统一、高 DPI 工作区约束、便携只读目录温和降级与双语提示、DPAPI 密码本读取/解密失败区分与只读保护、GridView 列零重建、诊断异步生成、无障碍焦点/Esc/`LabeledBy` 补全。
4. **安装器与发布**：缺失 .NET 10 条件页统一英文（与 en-us Burn 主题一致）；三形态 Clean 打包、payload 清单与校验和、未签名披露。

## 2. 验收门禁与证据

- **编译**：原生 Engine + ShellExtension（MSVC `/analyze`）与 9 个托管项目 Release x64 干净重建 0 Warning / 0 Error。
- **自动化测试**：5 个测试 runner 全绿——Engine 168 / Core 62 / App 101 / CLI 27 / ShellExtension 9，共 **367 passed / 0 failed**；Pressure/Stress 套件 **8/8 通过，0 残留**。
- **打包与可复现核验**：`tools\Package-HelloZip.ps1 -Clean` 生成 `artifacts\package\` 全部 `0.2.0` 资产；DLL 扫描无本机用户目录或仓库绝对 PDB 路径；跨路径/重复干净构建哈希核对通过。工具链版本、哈希与核验结果详见 `night_reports/v0.2.0_packaging_and_repro.md`。
- **人工 VM 验收（未执行）**：本次发布跳过无 .NET 10 干净 VM 实机验收（`night_reports/v0.2.0_vm_checklist.md` 中无 .NET 10 环境普通版 Setup 纯英文条件页、自包含版直接安装、`v0.1.4 → v0.2.0` 升级覆盖与卸载清洁度等实机项均未执行，不得标记为 PASS）；缺失 .NET 10 条件页英文文案已通过 `installer/Bundle.wxs` 静态复核（`bal:Condition Message` 为英文，与 en-us Burn BA 主题一致）。

## 3. 剩余人工项与发布说明

- 本记录对应 `dev/v0.2.0` 上的 RC 验收；正式发布前需按 `docs\RELEASING.md` 在最终干净提交与 `v0.2.0` 标签上重建产物并复核 `SHA256SUMS.txt`。
- 发布采用未签名路线（`SIGNING.txt` 标注 `UNSIGNED`）；受信任证书签名流程仍需维护者在发布前用真实证书复核。
- 本次发版明确跳过干净 VM 人工验收；后续如补做，以 `night_reports/v0.2.0_vm_checklist.md` 的实际勾选与截图记录为准，未执行前保持未验证状态。
