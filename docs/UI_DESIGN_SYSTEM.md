# HelloZip UI 设计规范与统一风格指南

本文档定义 HelloZip（C# + WPF）全部窗口、尤其是 **选项（Settings）** 与各类对话框的统一视觉与交互规范。后续新增、重构或调整任何 UI 功能时，请直接复用 `src/HelloZip/Themes/Theme.xaml` 中的既有令牌与样式，不要临时硬编码尺寸或随意混用布局。

---

## 一、核心原则

1. **所有设置项必须落在卡片内**：禁止把孤立的 `TextBlock`、`CheckBox`、`ComboBox` 或 `Button` 直接放在窗口背景色上。
2. **禁止固定像素标签列宽**：用户可能使用较宽字体（如 `Maple Mono NF CN 11pt`）或更大字号，固定宽度必然导致重叠/遮挡。
3. **同语义控件等宽对齐**：所有设置页下拉框固定宽度 `240px` 右对齐，所有操作按钮统一高度与最小宽度。
4. **文案简洁准确**：
   - 选项按钮不加无意义的末尾 `...`（仅保留纯省略号浏览按钮 `...`）。
   - 不在中文标签后冗余附加 `(Y)` / `(N)`、`HASH` 等旧式快捷键标记。
   - 默认只保留真正帮助理解的一行灰色说明。
5. **字体全局一致**：所有内容控件（含结果框等只读区域）一律使用 `{DynamicResource AppFontFamily}`、`{DynamicResource AppFontWeight}`、`{DynamicResource AppFontSize}`，数字列启用 `Typography.NumeralAlignment="Tabular"`。

---

## 二、视觉令牌（定义于 `Theme.xaml`）

| 用途 | 资源键 / 值 | 说明 |
| --- | --- | --- |
| 窗口背景 | `WindowBackgroundBrush`（由 `Palette.Light` / `Palette.Dark` / `Palette.HighContrast` 提供） | Win11 风格浅色 / 深色 / 高对比度底色，运行时 `DynamicResource` 切换 |
| 卡片背景 | `SurfaceBaseBrush` | 三套对称调色板（97 键），配 `1px` 边框 |
| 强调色 | `AccentBrush` | 主按钮、选中指示条、高亮分隔线 |
| 分隔线 | `DividerBrush` | 卡片内部分组细线（`1px`） |
| 字体族 / 字重 / 字号 | `AppFontFamily` / `AppFontWeight` / `AppFontSize` | 动态资源，由 `FontHelper.ApplyToResources` 注入 |
| 标题字号 | `AppHeadingFontSize` | 约 `1.65 × AppFontSize` |
| 说明字号 | `AppCaptionFontSize` | 约 `0.90 × AppFontSize`（下限 `11 DIP`） |
| 设置下拉框统一宽度 | `SettingsDropdownWidth` (`240`) | 所有设置页 `ComboBox` 与滑块区统一宽度 |

---

## 三、设置页专属样式（`Settings*`）

| 样式名 | 适用场景 | 关键属性 |
| --- | --- | --- |
| `SettingsCardStyle` | 每个功能分组的白色卡片容器 | 圆角 `6`、`Padding="18,14"`、`Margin="0,0,0,12"` |
| `SettingsCardTitleStyle` | 卡片标题 | SemiBold、`Margin="0,0,0,10"` |
| `SettingsCardDividerStyle` | 同一卡片内的子分组横线 | `Height="1"`、`#EAEAEA`、`Margin="0,10"` |
| `SettingsCheckBoxStyle` | 卡片内复选框 | `MinHeight="28"`、`Margin="0,2"` |
| `SettingsRadioButtonStyle` | 卡片内单选框 | `MinHeight="28"`、`Margin="0,2,18,2"` |
| `SettingsDropdownStyle` | 设置页所有下拉框 | 固定 `Width="240"`、`Height="32"`、右对齐 |
| `SettingsActionButtonStyle` | 卡片右侧主动作按钮 | `MinWidth="108"`、`Height="30"`、`Padding="14,0"` |
| `SettingsCompactButtonStyle` | 卡片标题旁或开关行内次级按钮 | `MinWidth="84"`、`Height="26"`、`Padding="10,0"` |
| `SettingsBrowseButtonStyle` | 路径输入框右侧 `...` 浏览按钮 | `Width="38"`、`Height="32"`、`Padding="0"` |

---

## 四、标准布局模板

### 1. 左侧标签 + 右侧固定控件（单值设置行）

```xml
<Grid>
    <Grid.ColumnDefinitions>
        <ColumnDefinition Width="*" />
        <ColumnDefinition Width="Auto" />
    </Grid.ColumnDefinitions>
    <StackPanel Grid.Column="0" Margin="0,0,16,0" VerticalAlignment="Center">
        <TextBlock Text="选项标题" Style="{StaticResource FieldLabelStyle}" TextWrapping="Wrap" />
        <TextBlock Text="可选的一行简短说明" Style="{StaticResource CaptionTextStyle}" Margin="0,2,0,0" TextWrapping="Wrap" />
    </StackPanel>
    <ComboBox Grid.Column="1" Style="{StaticResource SettingsDropdownStyle}" />
</Grid>
```

### 2. 多行路径选择（自适应标签列宽，永不重叠）

```xml
<StackPanel Grid.IsSharedSizeScope="True">
    <Grid Margin="0,0,0,10">
        <Grid.ColumnDefinitions>
            <ColumnDefinition Width="Auto" SharedSizeGroup="SettingsPathLabel" />
            <ColumnDefinition Width="*" />
            <ColumnDefinition Width="8" />
            <ColumnDefinition Width="Auto" />
        </Grid.ColumnDefinitions>
        <TextBlock Grid.Column="0" Text="查看器：" Style="{StaticResource FieldLabelStyle}" Margin="0,0,12,0" />
        <TextBox Grid.Column="1" Style="{StaticResource FlatTextBoxStyle}" />
        <Button Grid.Column="3" Content="..." Style="{StaticResource SettingsBrowseButtonStyle}" />
    </Grid>
</StackPanel>
```

### 3. 设置页导航结构（左侧 `NavList`，7 大分类）

1. **常规**：界面语言、浏览与窗口行为、默认文件关联、设置导入/导出、恢复全部默认设置（页底，红色危险动作按钮）
2. **外观**：主题模式（跟随系统 / 浅色 / 深色，系统高对比度优先）、文件列表显示（文件大小单位）、字体 / 字重 / 字号与实时预览
3. **压缩与解压**：默认行为（抑制提示、解压后打开目录、压缩后自动测试、复合 TAR 一步解压、默认保存位置与等级、排除规则）、智能解压策略、解压与安全（打开压缩包时直接解压、Zone.Identifier 传播）
4. **菜单与集成**：便携模式限制提示（仅便携模式显示）、资源管理器右键菜单（6 项默认 + 4 项可选：`解压到此处`、`解压到文件夹`、`压缩为 .zip`、`压缩为 .7z`）、软件内右键菜单与“恢复菜单默认”
5. **密码本**：已保存密码数量摘要（不可解密时显示只读状态）、管理密码本
6. **工具与高级**：工作文件夹、外部工具（查看器 / 编辑器 / 文件比较）
7. **关于**：版本与项目链接、诊断信息、开源许可

> 旧版的“高级”分类（性能基准测试、配置存储）与“压缩预设”管理入口已移除，不要再加回导航或文案。

---

## 五、图标规范

- **主应用图标**：`src/HelloZip/Assets/HelloZip.ico`，9 帧无损 PNG 压缩（`16/20/24/32/40/48/64/128/256px`），遵循与 `MoreModern7Zip` 一致的 Win11 扁平堆叠卡片 + 徽标设计语言。
- **分格式压缩包图标**：`src/HelloZip/Assets/FormatIcons/*.ico`（来源于 MIT 许可项目 `RainCandyTech/MoreModern7Zip`，无损 PNG-in-ICO 重打包，共 29 个格式图标），由 `ShellIconService` 按目标像素自动选取最匹配帧。
- **界面线性图标**：优先使用 `Segoe Fluent Icons`，回退 `Segoe MDL2 Assets`（通过 `AppIconFont` 动态资源）。

---

## 六、提交新 UI 改动前检查清单

- [ ] 新增设置项是否放在 `SettingsCardStyle` 内？
- [ ] 是否避免了固定像素标签列宽（如 `Width="108"`）？
- [ ] 所有下拉框是否使用了 `SettingsDropdownStyle`（`240px`）？
- [ ] 文本与只读框是否使用 `AppFontFamily` / `AppFontWeight` / `AppFontSize`？
- [ ] 按钮文案是否去除了多余的 `...` 或 `(Y)/(N)`？
- [ ] 是否已在宽字体（如 `Maple Mono NF CN 11pt`）和常用字体（`Segoe UI` / `鸿蒙黑体 SemiBold`）下截图复核无遮挡、无截断？

## 七、主题模板实现注意（1.1.0 踩坑记录）

- **列宽拖拽手柄的光标不能写在 `PART_HeaderGripper`（Thumb）上**：WPF `GridViewColumnHeader` 会在模板应用及鼠标进出/拖拽完成后把 `Thumb.Cursor` 强制改回内嵌低分辨率 `split.cur`。`Cursor` 动态资源必须放在 Thumb 的内层模板元素（当前为带 `DpiResizeCursor` 资源的透明 `Grid`）上。
- **列拖拽事件需 `handledEventsToo`**：`GridViewColumnHeader` 类处理器会标记 `Thumb.DragDelta/DragCompleted` 为已处理，ListView 上的普通 XAML 事件不会触发；应在代码中用 `AddHandler(..., handledEventsToo: true)` 注册。
- **自定义 `ComboBoxItem` 模板的 `ContentPresenter` 必须同时绑定** `Content`、`ContentTemplate`、`ContentTemplateSelector`（和 `ContentStringFormat`）；否则 `DisplayMemberPath` 的内部模板选择器只作用于收起框，下拉项会回退为 `ToString()` 调试串。枚举型数据项仍建议重写简洁的 `ToString()` 作为防御。
- **字体/字重下拉**：向用户只暴露简洁字重名（Regular/SemiBold 等），同档多个 OpenType 数值只保留最接近标准权重（100/200/…/900）的一项；不要暴露 record 调试字段。
- 列分隔命中区为 14 DIP、按当前 DPI 自绘 24 DIP 光标；DPI 变化时通过窗口 `DpiChanged` 更新资源，不能只创建一次。

## 八、字体与单位文案（1.1.1）

- **文件大小单位下拉只写 `B` / `KB` / `MB` / `GB`**，不再附加“字节/千字节/兆字节/吉字节”中文前缀；设置项数值 0..3 与 `FileSizeFormatter` 输出保持一致。
- **不能只返回单一 `FontFamily` 让 WPF 自行做系统兜底**：Segoe UI 等西文字体没有汉字，系统默认回退可能随 locale/已装字体变化并出现异常字形。`FontHelper.Resolve` 返回“主字体 + 显式 CJK 回退列表”的复合 `FontFamily`；主字体先渲染它拥有的字形，缺失字形逐项下退。
- 固定候选顺序（未安装的自动跳过）：`Microsoft YaHei UI → Microsoft YaHei → Noto Sans SC → Noto Sans CJK SC → Source Han Sans SC → DengXian → SimSun → NSimSun → Microsoft JhengHei UI → Microsoft JhengHei → Noto Sans TC → Noto Sans CJK TC → Yu Gothic UI → Segoe UI Emoji → Segoe UI`。
- 主字体名单独保存在 `ResolvedFont.FamilyName`（用于下拉选择、字重枚举、配置保存），不要把复合 `FontFamily.Source` 当字体名；`PreviewText`/`AppFontFamily` 动态资源才使用复合 `Family`。
- 回归：`HelloZip.Tests` 的 `FontFallbackChain` 用 WPF `GlyphRun` 检查拉丁来自 Segoe UI、汉字来自 Microsoft YaHei UI；自检报告输出 `font_fallback_chain=...`。

## 九、对话框表单排版（1.1.2 解压策略）

- 同一表单里的多个下拉框不要因为右侧临时塞了复选框而一长一短；要么统一占满同一内容宽度，要么明确设成同一固定宽度。
- 选项文案较长、会明显挤占控件空间时，应把复选框/单选项单独放一行，使用完整且可读的句子，并允许 `TextWrapping="Wrap"`。
- `SmartExtractStrategyWindow`：窗口宽 460；`SingleCombo`、`MultiCombo` 等宽全栏；`GroupCheck` 位于第二下拉框下方独立一行，文案为“多个压缩包的解压结果收拢到同一文件夹”，不改变原有保存语义。
- 帮助 `?` 图标不要单独顶到整行最右侧；行容器 `HorizontalAlignment="Left"`、两列均 `Auto`，图标紧跟 CheckBox 文本之后并做上标（`Margin="4,-4,0,0"`）。文本设 `MaxWidth="360"` + `TextWrapping="Wrap"`，大字体时可换行。

## 十、状态栏大小汇总策略（1.1.4）

- **选中项含任意文件夹时不做大小统计**：不递归枚举磁盘目录、不遍历归档条目、不创建后台任务；状态栏显示 `总计：—`（`SelectionSizeSummary.NotCalculatedText`）。混合选择（文件夹+文件）同样显示 `—`。
- **仅选中具体文件时**才汇总列表中已知的文件 `Size`；无选区时只对当前列表的直接文件求和。二者都不做额外 I/O。
- 不要在选区变化时重新引入 `Task.Run` + `DirectoryInfo.EnumerateFileSystemInfos` 的“快速统计文件夹大小”路径；策略统一由 `Services/SelectionSizeSummary.cs` 表达，App.Tests 与 WPF 自检均有断言。

## 十一、设置窗口即时生效与按钮取舍（1.2.2+）

- **选项窗口（`SettingsWindow`）与纯参数子窗口（`SmartExtractStrategyWindow`）不放“确定 / 取消”按钮栏**：改动即时生效并自动保存，按 `Esc` 或点击窗口关闭按钮即可退出。
- **离散控件**（`CheckBox` / `RadioButton` / `ComboBox` / 局部恢复默认按钮）改动后立即持久化；**连续输入控件**（`FontSizeSlider`、路径 `TextBox`）即时刷新预览，落盘采用约 200ms 防抖并在 `LostFocus` / 浏览选中 / `Window.Closing` 立即刷新写入。
- **主窗口实时同步**：通过 `AppSession.SettingsChanged` 广播变更，仅在 `ShowRealFileIcons` 或 `FileSizeUnit` 实际变化时重刷目录列表，其余选项（字体、语言、菜单、列显隐等）零闪烁即时应用。
- **恢复默认设置**：位于 `常规` 页底部（`SettingsDangerActionButtonStyle` 红色按钮），经一次确认后将全部 `HelloZipSettings` 恢复为出厂默认值（仅保留已保存的密码本）。
- 仅在会触发实际操作、修改集合或具有破坏性的窗口（新建压缩、解压、重命名、编辑密码本条目/密码、分卷、覆盖确认、恢复默认确认等）保留确认/取消按钮。完整工程规范见 [CONTRIBUTING.md](../CONTRIBUTING.md)。
