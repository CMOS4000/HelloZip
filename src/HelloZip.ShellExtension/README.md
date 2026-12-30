# HelloZip.ShellExtension

独立 x64 经典右键菜单 COM 扩展 DLL（C++20），实现 `IShellExtInit` 与 `IContextMenu`，不依赖其他压缩管理器的运行库或头文件。

- 导出 `DllGetClassObject` 与 `DllCanUnloadNow`，DLL 本身不自动写注册表。
- 单一 CLSID `{6f2d8c10-3a41-4b9e-9c11-417209551008}` 同时实现 `IShellExtInit` 与 `IContextMenu`。菜单在 `QueryContextMenu` 中同步一次构造完成，不再依赖 `IExplorerCommand::GetState` 在菜单弹出后异步隐藏静态项，因此不会在 Windows 11 上出现“先显示平铺菜单/多余一项，再闪成层叠菜单”的闪烁。
- 10 个命令条目（位掩码默认 `kDefaultMask=0x3Fu`，全部 `kFlagAll=0x3FFu`）：
  - 默认启用（6 项）：
    - 打开压缩包（`--open`，bit 0）
    - 测试压缩包（`--test`，bit 1）
    - 智能解压（`--smart-extract`，bit 2）
    - 智能解压到文件夹（`--smart-extract-to-folder`，bit 3）
    - 新建压缩包（`--compress`，bit 4）
    - 哈希校验（`--hash`，bit 5）
  - 可选开启（4 项，默认关闭，在“设置 → 菜单与集成”中勾选启用）：
    - 解压到此处（`--extract-here`，bit 6）
    - 解压到文件夹（`--extract-to-folder`，bit 7）
    - 压缩为 .zip（`--compress-zip`，bit 8）
    - 压缩为 .7z（`--compress-7z`，bit 9）
- 以只读方式读取 `HKCU\Software\HelloZip\Options` 下的 `ExplorerContextMenuMask`、`CompressSingleArchive`、`CascadedExplorerMenu`（默认 `1`，显示 `HelloZip` 层叠根菜单并仅把适用子项放进子菜单；设为 `0` 时隐藏根菜单，直接在第一层插入启用的适用子项）、`HideExplorerMenuIcons`（默认 `0`；设为 `1` 时不设置菜单项位图图标）与 `Language`（为空时按系统 UI 语言回退；`en` 等非中文值返回英文菜单标题，`zh*` 返回简体中文菜单标题）。
- 打开一个空的或不适用当前选择的菜单时，不插入根项/任何条目，避免出现空子菜单。
- 启动安装根目录下的 `HelloZip.exe`（MSI 版本化部署时 DLL 位于 `shell\<version>\HelloZip.ShellExtension.dll`，自动回溯 `..\..\HelloZip.exe`；兼容同目录布局）。

## 注册方式

HelloZip MSI 安装包（`installer\HelloZip.wxs` 与 `installer\Registry.wxi`）在 `HKCU\Software\Classes` 下注册单一 `ContextMenuHandlers` 处理器：`*\shellex\ContextMenuHandlers\HelloZip` 与 `Directory\shellex\ContextMenuHandlers\HelloZip` 的默认值均指向上述 CLSID，`InprocServer32` 指向 `[INSTALLFOLDER]shell\<version>\HelloZip.ShellExtension.dll`（`ThreadingModel=Apartment`）。不再注册 `ExplorerCommandHandler` 顶层动词或 `HelloZip.01.Open`..`HelloZip.06.Hash` 平铺动词；从旧版本升级时旧产品的组件卸载会移除旧的 CLSID 与顶层动词。Windows 11 中经典菜单处理器位于“显示更多选项”。本工程不使用 MSIX 或稀疏包，也不再随包提供 PowerShell 安装/卸载脚本。

开发构建只编译并运行进程内 COM 测试，不在开发机注册扩展。打包由 `tools\Package-HelloZip.ps1` 调用 `tools\Build-HelloZipInstallers.ps1`（WiX Toolset v5）完成。
