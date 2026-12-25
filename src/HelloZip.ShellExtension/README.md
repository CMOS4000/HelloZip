# HelloZip.ShellExtension

独立 x64 `IExplorerCommand` 右键菜单 COM 扩展 DLL（C++20），不依赖其他压缩管理器的运行库或头文件。

- 导出 `DllGetClassObject` 与 `DllCanUnloadNow`，DLL 本身不自动写注册表。
- 提供 1 个层叠根菜单（`HelloZip`）+ 6 个子命令 CLSID：
  - `Open`（`--open`）
  - `Test`（`--test`）
  - `SmartExtract`（`--smart-extract`）
  - `SmartExtractToFolder`（`--smart-extract-to-folder`）
  - `Compress`（`--compress`）
  - `Hash`（`--hash`）
- 以只读方式读取 `HKCU\Software\HelloZip\Options` 下的 `ExplorerContextMenuMask`、`CompressSingleArchive`、`CascadedExplorerMenu`（默认 `1`，层叠菜单；设为 `0` 时隐藏根菜单并在第一层展开启用的子项）、`HideExplorerMenuIcons`（默认 `0`，设为 `1` 时 `GetIcon` 返回 `E_NOTIMPL` 隐藏图标）与 `Language`（为空时按系统 UI 语言回退；`en` 等非中文值返回英文菜单标题，`zh*` 返回简体中文菜单标题）。
- 启动安装根目录下的 `HelloZip.exe`（MSI 版本化部署时 DLL 位于 `shell\<version>\HelloZip.ShellExtension.dll`，自动回溯 `..\..\HelloZip.exe`；兼容同目录布局）。

## 注册方式

HelloZip MSI 安装包（`installer\HelloZip.wxs` 与 `installer\Registry.wxi`）默认在 `HKCU\Software\Classes` 下为 `*`（文件）和 `Directory`（文件夹）注册经典 `ExplorerCommandHandler` 根动词 `HelloZip` 以及 6 个平铺动词 `HelloZip.01.Open`..`HelloZip.06.Hash`（指向本 DLL 对应的 7 个 CLSID，且不写静态 `Icon` 值以保证隐藏图标实时生效）。`GetState` 会按 `CascadedExplorerMenu` 在层叠与平铺模式之间实时互斥切换。Windows 11 中经典命令位于“显示更多选项”。本工程不使用 MSIX 或稀疏包，也不再随包提供 PowerShell 安装/卸载脚本。

开发构建只编译并运行进程内 COM 冒烟测试，不在开发机注册扩展。打包由 `tools\Package-HelloZip.ps1` 调用 `tools\Build-HelloZipInstallers.ps1`（WiX Toolset v5）完成。
