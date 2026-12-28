---
name: Feature request / 功能建议
about: Suggest an idea or improvement for HelloZip / 提出功能或改进建议
title: '[Feature] '
labels: ['enhancement']
assignees: ''
---

<!-- 请使用中文或英文填写；模板中的双语标题可保留。 / Please write in Chinese or English. -->

## 提交前确认 / Before submitting

- [ ] 我已搜索过现有 Issue，没有找到相同或相近的建议。
- [ ] 这是一个功能建议，而不是安全漏洞报告；安全问题请按 [SECURITY.md](../../SECURITY.md) 私密反馈。
- [ ] 我理解 HelloZip 的定位是**开源、免费、离线、轻量**的 Windows 压缩工具，不引入账号体系、付费功能、云服务或“密码恢复”等削弱安全边界/增加维护负担的高级功能。

## 想解决的问题 / Problem or use case

<!-- 现在做什么事情不方便？请描述具体使用场景，而不只是“希望加一个功能”。 -->

## 期望的方案 / Proposed solution

<!-- 你希望 HelloZip 如何解决这个问题？可以从 GUI、hz.exe CLI、右键菜单等使用角度描述。 -->

## 考虑过的替代方案 / Alternatives considered

<!-- 现有功能/参数或第三方工具能否绕过？为什么不够好？ -->

## 使用场景与频率 / Usage and frequency

- **主要使用入口**：GUI / `hz.exe` CLI / 资源管理器右键菜单 / 安装与打包
- **使用频率**：每天 / 每周 / 偶尔
- **典型操作对象**：普通压缩包 / 大型归档 / 加密归档 / 分卷 / SFX / 其他（请说明）
- **涉及格式或编解码器**（如适用）：例如 7z、zip、zstd、tar、rar、iso……

## 对现有行为的影响 / Scope and impact

- [ ] 仅影响 GUI 或仅影响 CLI（请说明）
- [ ] 可能影响已有的命令行参数、退出码或 JSON 输出
- [ ] 可能影响归档格式兼容性、性能或资源占用
- [ ] 可能影响安全边界（路径校验、覆盖策略、Worker 隔离、密码存储等）；如有影响请说明
- [ ] 需要考虑便携版/安装版/自包含版差异
- [ ] 我了解新增功能需要保持架构简洁、易维护，并补充自动化测试

## 额外信息 / Additional context

<!-- 可附上草图、示例命令、期望输出、参考实现或类似工具的交互方式；不要附上包含隐私的真实归档或密码。 -->

```powershell
# 可选的期望命令行示例：
hz ...
```
