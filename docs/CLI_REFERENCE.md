# HelloZip 命令行工具 `hz.exe` 用户手册

适用范围：HelloZip `0.2.3`（源码与预构建包中的 `hz.exe`）。`hz.exe` 不依赖 WPF：归档解析、校验、解压、创建与改写通过隔离的 `HelloZip.Worker.exe` 调用单官方 7-Zip 26.06 内核与 `HelloZip.Codecs.dll` 编解码插件；`h` 与 `combine` 由 Core 托管代码在 CLI 进程内完成；`diag`、`help`、`version` 不启动 Worker（`diag` 只直接读取 `engine\` 下 DLL 计算 SHA-256，DLL 缺失时对应字段显示 `(missing)` 但仍退出 `0`）。

> **部署提示**：`hz.exe` 必须与 `HelloZip.Worker.exe`、`hz.dll`、`hz.deps.json`、`hz.runtimeconfig.json` 及 `engine\`（含 `HelloZip.Engine.dll`、`HelloZip.Codecs.dll`、`7z-official.dll`、`7z.sfx`、`7zCon.sfx`）保持在同一目录结构中，不能单独复制 `hz.exe` 使用。安装版位于 `%LOCALAPPDATA%\Programs\HelloZip\hz.exe`（未自动加入 `PATH`）；便携版位于解压目录根部。只有归档命令（`l`/`t`/`x`/`a`/`d`/`rn`）与 `formats` 会启动 `HelloZip.Worker.exe`；`h`、`combine`、`diag`、`help`、`version` 不依赖 Worker（`h`/`combine` 仍依赖 `hz.exe` 自身的运行库文件）。

---

## 1. 调用约定

```text
hz [--lang zh|en] <子命令> [选项与位置参数...]
```

- **子命令大小写不敏感**：`l`、`t`、`x`、`a`、`d`、`rn`、`combine`、`h`、`formats`、`diag`，以及顶层的 `help`、`version`。
- **选项解析**：选项一直解析到第一个独立的 `--` 为止；`--` 之后的所有令牌（包括以 `-` 开头的）都按位置参数/路径处理。单独的 `-` 被视为位置参数。
- **选项值原样消费**：带值的选项会把下一个令牌原样作为值（即使它以 `-` 开头），无需额外转义。
- **每个选项最多出现一次**：短/长别名视为同一选项（如 `-o` 与 `--output`、`-p` 与 `--password`、`-a` 与 `--algo`）。重复给出任意一种拼写都按用法错误退出 `2`，不会静默覆盖先前的值。
- **未知子命令或未知选项**：退出 `2`，错误信息写入 `stderr`，以 `hz: ` 开头。
- 不带任何参数运行 `hz` 会打印帮助并退出 `2`（用法错误）。
- 子命令的 `-h` / `--help` 会打印顶层帮助并退出 `0`；选项语法仍会先被解析校验（未知选项或重复选项仍退出 `2`）。
- `--help` 输出是摘要，未逐一列出全部别名与取值（例如 `--password`、`--output`、`-a`、顶层 `version` 别名、`--lang` 的 `zh-cn`/`zh-hans`、单文件 `.tar.*` 的 TAR 包装规则等）；完整契约以本手册为准。

### 顶层入口

| 命令 | 说明 |
|---|---|
| `hz -h`、`hz --help`、`hz help` | 打印帮助并退出 `0`。不接受任何额外参数；`--help --help`、`help extra` 均退出 `2`。 |
| `hz -v`、`hz --version`、`hz version` | 输出 `hz <版本号>` 并退出 `0`。最多可跟一次 `--verbose`：`hz --version --verbose` 会额外输出诊断信息；重复 `--verbose`、与 help 混用或跟其他参数均退出 `2`。 |
| `hz <子命令> ...` | 执行下表中的一个子命令。 |

> 注意：顶层 `-v` / `--version` 表示“显示版本”；在 `a` 子命令中 `-v` / `--volume` 表示“分卷大小”，但 `--version` 不是 `a` 的合法选项。

### 全局语言选项 `--lang`

```text
hz --lang en l archive.7z
hz l archive.7z --lang=zh
```

- 语法：`--lang <值>` 或 `--lang=<值>`；默认中文（`zh`）。
- 允许值（忽略大小写、忽略首尾空白）：`zh`、`zh-cn`、`zh-hans`、`en`。
- 可放在子命令之前或之后的任意位置（只要在 `--` 之前）；会先于子命令解析被提取。重复指定、缺少值、未知语言均退出 `2`。
- 紧跟在带值选项之后的 `--lang` 会被当作该选项的值（例如 `-p --lang` 中的 `--lang` 是密码），不会被识别为语言选项。
- **顶层短选项 `-v` 与 `--lang`**：`-v` 仅在已识别到 `a` 子命令语境中作为 `--volume` 的带值缩写；在顶层它是版本别名，不会消费下一令牌。因此 `hz -v --lang en`、`hz -v --lang=zh`、`hz --lang en -v` 与 `hz --version --lang en` 均可正常输出（并应用语言）后退出 `0`。在 `a` 子命令中 `-v --lang` 仍按“带值选项原样消费下一令牌”处理（`--lang` 会成为非法分卷值并退出 `2`）。
- `--lang` 影响 CLI 与 Worker/Core 产生的提示与错误信息；**本地化范围不含原生引擎详情、.NET 框架异常消息与部分 Core 硬编码消息**（例如部分引擎错误、`FileSplitter` 的合并错误仍可能为英文）。脚本不应解析 `stderr` 文本，只应依赖退出码。

---

## 2. 密码输入

所有需要打开加密归档或对加密归档做修改的子命令（`l`、`t`、`x`、`a`、`d`、`rn`）共享同一套密码解析规则：

| 方式 | 说明 |
|---|---|
| `-p <pwd>`、`--password <pwd>` | 直接在命令行指定密码。为同一选项的两种拼写。密码值原样消费，可包含空格或以 `-` 开头。 |
| `--password-stdin` | 从标准输入读取**一行**作为密码（`ReadLine`，去掉行尾 `\r\n`/`\n`/`\r`，并剥离行首的 UTF-8 BOM `U+FEFF`）。标准输入被重定向时按 **UTF-8（无 BOM）** 解码；交互控制台保留系统代码页。除行尾换行与行首 BOM 外，其余字符（含首尾空格、中文与 Emoji）原样保留。推荐在脚本中使用，避免密码出现在命令历史中。 |
| 环境变量 `HZ_PASSWORD` | 仅在既未指定 `-p/--password` 也未指定 `--password-stdin` 时使用；两者都未给出且环境变量为空/未设置时视为无密码。注意：该变量对所有需要密码的命令全局生效，包括 `a` 的新建与追加（见下方警告）。 |

- **优先级**：`-p/--password` > `--password-stdin` > `HZ_PASSWORD`。同时给出 `-p` 与 `--password-stdin` 时使用 `-p`，且不会读取 `stdin`（不会阻塞）。
- **空值语义**：`-p ""` 退出 `2`；`--password-stdin` 读到空行、仅含 BOM 的行或 EOF 退出 `2`；`HZ_PASSWORD` 为空字符串或未设置视为“无密码”（对加密归档随后按需密码失败退出 `3`，对未加密操作正常继续）。`--password-stdin` 在终端运行没有提示符，会等待一行输入，脚本中应确保 `stdin` 已重定向或关闭；等待输入期间首次 Ctrl+C 会优雅取消并以退出码 `3` 结束。
- **校验顺序**：`x`/`a` 等命令的纯参数校验（`-o` 空值、覆盖策略互斥、`--quiet`+`--progress`、`--append`+`--overwrite`、`-v` 冲突、`--he` 用于非 7z、流式格式 `--append`、空/空白位置参数、`--files-from` 清单错误等）先于读取密码执行；即使同时给出 `--password-stdin` 且 stdin 管道未关闭，错误用法也会立即退出 `2`，不会阻塞等待密码。
- **`HZ_PASSWORD` 全局作用域警告**：`a` 新建归档时也会读取 `HZ_PASSWORD`。若环境变量全局注入，`a` 新建非 `7z`/`zip` 格式（如 `tar`、`zstd`）会因格式不支持加密退出 `2`；对未加密归档执行 `--append` 并带密码会被引擎拒绝（退出 `1`）。脚本应在不需要密码的命令前清除该变量（例如显式移除环境变量）。
- 密码最大长度为 **4096 个字符**，超长退出 `2`。
- 密码不得包含嵌入的空字符 `NUL`（`\0`，例如 `--password-stdin` 读到含 NUL 的一行）：所有密码来源统一显式拒绝并本地化报用法错误，退出 `2`，不会截断到 NUL 前的前缀。
- 密码从不回显到 `stdout`/`stderr`；Worker 子进程的环境变量中会移除 `HZ_PASSWORD`。
- 需要密码但未提供，或提供的密码错误时，退出码为 `3`；归档在失败时保持不变。
- 提示：`-p` 可能留在 shell 历史或进程列表中；自动化场景优先使用 `--password-stdin`（或由可信环境注入 `HZ_PASSWORD`）。通过 PowerShell 管道传递非 ASCII 密码时请确保发送端为 UTF-8（PowerShell 7 默认 UTF-8 无 BOM；Windows PowerShell 5.1 的 `Set-Content -Encoding UTF8` 会带 BOM，CLI 会剥离行首 BOM）。

---

## 3. 输出、进度与文本安全

- **`stdout`**：命令结果（列表、JSON、哈希、格式清单、成功状态）。`--json` 输出机器可读 JSON。
- **`stderr`**：错误信息（`hz: ...`）、警告与 `--progress` 进度行。
- **`--quiet`**：静默模式，不输出成功状态消息与进度；退出码仍表示操作结果。支持 `t`、`x`、`a`、`d`、`rn`、`combine`（`l`、`h`、`formats`、`diag` 不接受该选项）。
- **`--progress`**：向 `stderr` 输出紧凑的单行进度（`\r` 刷新，限流约 100ms），`stdout` 保持干净。与 `--quiet` 互斥，同时指定退出 `2`。支持同 `--quiet` 的六个命令。
- **文本转义**：人类可读的 `stdout`/`stderr`（成功、错误、警告、诊断、列表中的文件名、哈希输出中的路径等）会把不可信文本中的 C0/C1 控制字符、Unicode 格式/双向控制字符以及 U+2028/U+2029 转义为 `\xNN` / `\uNNNN`。`--json` **有意保留原始字符串**，JSON 消费方必须把其中的路径/名称视为不可信数据。
- **JSON 失败行为**：`l --json` 与 `formats --json` 仅在成功时向 `stdout` 输出完整 JSON；失败时只向 `stderr` 输出错误并返回非零退出码，不会输出半截 JSON。
- **`--json` 与 `--help` 组合**：帮助检查先于 JSON 输出；`l --json --help` 与 `formats --json --help` 向 `stdout` 输出人类可读帮助并退出 `0`，不是 JSON。脚本应避免组合。
- **`--json` 版本与数值精度**：`l --json` 顶层包含 `"schemaVersion": 1`；每个条目同时提供 `mtimeUtcFileTime`（Windows FILETIME 数值，现代时间约 `1.33e17`，超过 IEEE-754 安全整数上限 `2^53-1`，JavaScript/jq 等按 double 解析会静默舍入）与 `mtimeUtc`（ISO-8601 UTC 字符串，例如 `2026-12-28T03:15:45.1234567Z`；0 或无法表示的时间为 `null`）。需要精确跨语言比较时请使用 `mtimeUtc`。`formats[].extensions` 保持既有的**空格分隔字符串**（不是数组）不变；新增的 `formats[].extensionList` 是按该字符串以空格分词得到的字符串数组（保持顺序、丢弃空项，原串为空/空白时为 `[]`）。
- **无参数运行**：不带任何参数运行 `hz` 会把帮助写到 `stdout` 并退出 `2`（用法错误）。
- **取消（Ctrl+C）**：首次按 Ctrl+C（或 Ctrl+Break）会触发优雅取消：长耗时操作（`t`/`x`/`a`/`d`/`rn`/`combine`/`h`）通过共享控制标志通知 Worker/引擎中止并清理临时文件；`l`/`formats`/`diag` 等只读命令以及 `--password-stdin` 等待输入阶段同样响应首次 Ctrl+C（打断阻塞读取）；`stderr` 输出 `hz: 操作已取消。`（英文为 `hz: Operation cancelled.`），随后以退出码 `3` 结束。取消期间再次按 Ctrl+C 会放弃优雅取消，由系统立即强制终止进程。`help`/`version` 通常瞬时完成，不单独注册取消处理。

---

## 4. 子命令总览

| 子命令 | 作用 | 密码选项 | `--quiet` / `--progress` | `--json` |
|---|---|---|---|---|
| `l <archive>` | 列出归档条目 | 支持 | 不支持 | 支持 |
| `t <archive>` | 校验归档完整性 | 支持 | 支持 | 不支持 |
| `x <archive>` | 解压归档 | 支持 | 支持 | 不支持 |
| `a <output> <inputs...>` | 创建、追加或覆盖归档 | 支持 | 支持 | 不支持 |
| `d <archive> <index>...` | 按索引删除 7z/zip 条目 | 支持 | 支持 | 不支持 |
| `rn <archive> <index> <newPath>` | 按索引重命名 7z/zip 条目 | 支持 | 支持 | 不支持 |
| `combine <first.001>` | 合并分卷 | 不支持 | 支持 | 不支持 |
| `h <file>` | 计算文件哈希 | 不支持 | 不支持 | 不支持 |
| `formats` | 查询格式与编解码器能力 | 不支持 | 不支持 | 支持 |
| `diag` | 输出版本与诊断信息 | 不支持 | 不支持 | 不支持 |

---

## 5. 子命令详解

### 5.1 `hz l` — 列出归档条目

```text
hz l <archive> [-p <pwd> | --password-stdin] [--encoding <cp|name>] [-f <fmt>] [--json] [-h|--help]
```

- **位置参数**：恰好 1 个，归档路径。
- **选项**：`-p` / `--password`、`--password-stdin`、`--encoding <cp|name>`、`-f <fmt>` / `--format <fmt>`、`--json`、`-h` / `--help`。
- **显式格式 `-f` / `--format`**：`l`/`t`/`x` 专用，按 `hz formats` 中的处理器名（忽略大小写）显式打开，绕过自动探测白名单且只尝试该处理器、不回退到其他格式；用于 PE/ELF/NSIS/CHM/Compound 等默认不参与自动探测的格式。省略时自动探测仅限安全归档/压缩流白名单（7z、zip、tar、Rar、Rar5、Cab、Iso、Udf、wim、gzip、bzip2、xz、zstd、brotli、lz4、lz5、lizard、lzip、lzma、lzma86、Base64、Split、Rpm、Cpio、Ar、Arj、Lzh、Xar、Z）。未知或空格式名为用法错误退出 `2`。
- **文件名编码 `--encoding`**：仅用于 `l`/`t`/`x` 三个只读/解压入口，覆盖传统 ZIP 中不带 UTF-8 flag（`0x0800`）且无有效 Info-ZIP Unicode Path（`0x7075`）的条目名编码；可用 `auto`、`utf-8`、`gbk`、`shift-jis`、`big5`、`euc-kr`、`cp437`、`windows-1252`，或代码页 `0`/`437`/`932`/`936`/`949`/`950`/`1252`/`65001`（忽略大小写/首尾空白）。`auto`/`0` 保持 7-Zip 默认启发式；带 UTF-8 flag 或有效 `0x7075` 的条目始终优先按自身编码解码；非法/表外值为用法错误退出 `2`；非 ZIP 归档使用非 0 编码退出 `1`。
- **人类可读输出**：首行显示 `格式 | 后端 | 条目数`，随后是类型、大小、修改时间与路径。类型列首位 `d` 表示目录、`-` 表示文件；加密条目会再追加一个 `e`（例如 `-e` 表示加密文件、`de` 表示加密目录）。
- **`--json` 输出字段**：

```json
{
  "schemaVersion": 1,
  "path": "C:\\full\\path\\archive.7z",
  "format": "<归档格式名>",
  "backend": "<后端名>",
  "headersEncrypted": false,
  "count": 2,
  "entries": [
    {
      "index": 0,
      "path": "docs/readme.md",
      "isDirectory": false,
      "isEncrypted": false,
      "size": 1234,
      "packedSize": 456,
      "attributes": 32,
      "crc32": 305419896,
      "crcDefined": true,
      "mtimeUtcFileTime": 133000000000000000,
      "mtimeUtc": "2026-12-28T03:15:45.1234567Z"
    }
  ]
}
```

| JSON 字段 | 类型 | 说明 |
|---|---|---|
| `schemaVersion` | number | JSON 模式版本，当前恒为 `1` |
| `path` | string | 归档文件的绝对路径 |
| `format` | string | 引擎识别出的归档格式名 |
| `backend` | string | 处理后端的名称 |
| `headersEncrypted` | bool | 头/文件名是否加密 |
| `count` | number | 条目总数 |
| `entries[].index` | number | 条目索引（从 0 开始），`d` / `rn` 使用该索引 |
| `entries[].path` | string | 归档内相对路径（原始字符串） |
| `entries[].isDirectory` | bool | 是否为目录 |
| `entries[].isEncrypted` | bool | 条目数据是否加密 |
| `entries[].size` / `packedSize` | number | 原始大小 / 压缩后大小（字节） |
| `entries[].attributes` | number | 文件属性标志 |
| `entries[].crc32` / `crcDefined` | number / bool | CRC32 值以及是否已定义 |
| `entries[].mtimeUtcFileTime` | number | 修改时间的 Windows FILETIME（UTC）；超过 IEEE-754 安全整数范围，JS/jq 请改用 `mtimeUtc` |
| `entries[].mtimeUtc` | string \| null | 修改时间的 ISO-8601 UTC 字符串（`O` 格式，以 `Z` 结尾）；0 或越界时间为 `null` |

- **退出码**：`0` 成功；`1` 归档不存在、无法打开、格式无效或对非 ZIP 指定非 0 `--encoding`；`2` 用法错误（含空/空白归档路径、未知/重复选项、非法/不支持的 `--encoding`）；`3` 仅当归档头/文件名被加密（`headersEncrypted=true`）且需要密码但缺失/错误或密码回调取消时，或操作被 Ctrl+C 取消。
- **仅数据加密的归档**：对仅加密条目数据、未加密头/文件名的 7z/zip，无密码或密码错误时 `l` 通常仍退出 `0` 并列出条目（`isEncrypted` 为 `true`）；只有 `t`、`x`、`a`（追加到加密归档）、`d`、`rn` 才需要数据密码并以 `3` 报告密码错误。

### 5.2 `hz t` — 校验归档完整性

```text
hz t <archive> [-p <pwd> | --password-stdin] [--encoding <cp|name>] [-f <fmt>] [--quiet | --progress] [-h|--help]
```

- **位置参数**：恰好 1 个，归档路径。
- **选项**：`--encoding <cp|name>` 语义与取值同 5.1（仅影响 ZIP 传统条目名解码）；`-f <fmt>` / `--format <fmt>` 为显式处理器选择，语义同 5.1。
- **行为**：在 Worker 中读取并测试全部条目，不写入目标目录，也不修改归档。
- **输出**：成功时输出 `校验通过: <archive>`（`--lang en` 时为 `Test passed: <archive>`）；`--quiet` 时不输出成功行。
- **退出码**：`0` 校验通过；`1` 校验失败、归档损坏或不存在；`2` 用法错误；`3` 需要密码/密码错误/取消。
- **已知限制**：`hz t` 与目标目录无关，不会模拟依赖解压目标目录的 NTFS 8.3 短名别名冲突。

### 5.3 `hz x` — 解压归档

```text
hz x <archive> [-o <dir>] [-p <pwd> | --password-stdin] [--encoding <cp|name>] [-f <fmt>] [--allow-large] [--strip]
     [--overwrite | --skip | --rename] [--quiet | --progress] [-h|--help]
```

| 选项 | 说明 |
|---|---|
| `-o <dir>`、`--output <dir>` | 输出目录；未指定时为当前目录 `.`。目录值不能为空/空白（退出 2）。目标目录不存在时会创建。 |
| `-p` / `--password`、`--password-stdin` | 归档密码（见第 2 节）。 |
| `--encoding <cp|name>` | 仅对传统 ZIP 条目生效，解码后的文件名用于输出路径；重名/非法名仍走既有覆盖策略与路径安全规则。取值与语义同 5.1。 |
| `-f <fmt>`、`--format <fmt>` | 显式处理器选择，语义同 5.1；不匹配时不回退到其他格式。 |
| `--allow-large` | 仅 `x` 支持。放行 A3 默认解压安全策略上限（单文件 4 GiB、单次总量 10 GiB、输出 ≥64 MiB 时 100:1 压缩比、20,000 个零字节/未知大小条目）；磁盘空间、实际写入硬上限、条目上限与 Worker 内存上限仍然生效。 |
| `--strip` | 若归档所有条目位于同一个顶层文件夹下，解压时去掉该顶层文件夹。 |
| `--overwrite` | 目标文件已存在时覆盖。 |
| `--skip` | 目标文件已存在时跳过。 |
| `--rename` | 目标文件已存在时自动改名，生成 `名称 (1).扩展名`、`名称 (2).扩展名`…（最多尝试 9999 个编号）；仍无法生成则失败。 |
| `--quiet` / `--progress` | 静默 / 在 `stderr` 显示进度；二者互斥。 |

- **覆盖策略**：`--overwrite`、`--skip`、`--rename` 最多指定一个（同时指定退出 2）。**目标文件已存在且三者都未指定时，解压失败并退出 `1`**，不会静默覆盖。
- **默认解压安全策略（A3）**：真实解压（非 `l`/`t`/测试）默认拒绝超过 4 GiB 的单文件、超过 10 GiB 的单次总输出、输出 ≥64 MiB 且压缩比超过 100:1 的条目/累计流，以及超过 20,000 个零字节或未知大小条目；判定使用声明的条目大小/打包大小与归档输入总字节数，并在实际写入时再次检查（含 `SetSize`/`Seek` 空洞扩张）。策略拒绝返回 `HZ_E_EXTRACT_POLICY_LIMIT (0x8004F001)`，预检失败时不创建目标文件；`--allow-large` 只跳过上述策略，不跳过磁盘预算、实际写入硬上限、500,000 条目上限与 Worker 内存上限。
- **安全行为**：归档内非法路径（`..`、绝对路径、盘符/UNC、尾点/尾空格、Windows 保留设备名、ADS、通配符、控制字符等）按路径规则拒绝；解压使用句柄相对 I/O、拒绝 junction/符号链接并校验目录祖先链；仅在预先检查时目标已存在且明确选择 `--overwrite` 才替换，检查之后才出现的同名文件不会被静默覆盖。
- **来源标记传播**：若归档带有 `Zone.Identifier`（Mark of the Web），解压出的普通文件会同步传播相同区域标记；传播失败会在 `stderr` 输出警告，但不改变退出码。该警告**不受 `--quiet` 抑制**。
- **输出**：成功时输出 `解压完成: <dir>`（`--quiet` 时静默）。
- **退出码**：`0` 成功；`1` 目标冲突未给策略、改名失败、归档损坏/不存在、默认解压安全策略拒绝（未给 `--allow-large`）或其他操作失败；`2` 用法错误（含 `--allow-large` 重复或用于非 `x` 命令）；`3` 需要密码/密码错误，或操作被 Ctrl+C 取消。

### 5.4 `hz a` — 创建、追加或覆盖归档

```text
hz a <output> <inputs...> [-f <fmt>] [-m <method>] [-l <level>]
     [-d <dict>] [-t <threads>] [-v <volume>]
     [-p <pwd> | --password-stdin] [--he] [--append] [--overwrite]
     [--files-from <file>] [--quiet | --progress] [-h|--help]
```

- **位置参数**：第 1 个是输出归档路径，其后至少需要 1 个输入文件或目录——来自位置参数或 `--files-from` 清单（可同时使用，清单条目追加在位置参数之后）。
- **输出路径限制**：
  - 输出路径不能与任一输入路径相同（包括 junction/8.3 别名等同一路径判定），否则退出 `2`。
  - 若输出文件已存在且位于某个输入目录树内部，会拒绝操作（退出 `2`），避免把旧归档嵌入新归档。
  - 已存在的输出在未指定 `--overwrite` / `--append` 时默认失败（退出 `1`）；流式格式（TAR 包装场景）会提前检查并提示使用 `--overwrite`。
  - **格式推断的扩展名例外**：只有无法识别的扩展名才回退 `7z`。`.zipx` 会被推断为 `zip` 并允许创建；映射到只读/不支持格式的扩展名（`.lz`→`lzip`、`.lzma`→`lzma`、`.z`/`.tz`/`.taz`→`compress`、`.tar.lz`/`.tar.lzma`/`.tlz` 等）不会回退 `7z`，而是以“不支持的输出格式”退出 `2`。

| 选项 | 取值与说明 |
|---|---|
| `-f <fmt>`、`--format <fmt>` | 指定输出格式。省略时按输出扩展名推断（见上方例外）；无法识别的扩展名默认使用 `7z`。显式 `-f` 与输出文件名所承诺的格式不一致时退出 `2`（例如 `out.tar.gz -f zstd`）。 |
| `-m <method>`、`--method <method>` | 压缩方法，不区分大小写；必须是该格式支持的方法（见 5.4.1），否则退出 `2`。省略时用格式默认方法。 |
| `-l <level>`、`--level <level>` | 压缩等级，语法上接受 `0..22` 的整数，否则退出 `2`。实际有效档位由格式/方法决定（见 5.4.1）；`tar`、`wim`、`Copy` 不使用压缩等级，对这些格式/方法显式指定 `-l` 会以用法错误退出 `2`。 |
| `-d <dict>`、`--dict <dict>` | 字典大小：正整数，可带 `k`/`m`/`g`/`t` 后缀（如 `16m`、`1g`）；不能包含分号或换行，否则退出 `2`。仅对支持的格式/方法生效（见下文），其他组合使用 `-d` 会以用法错误退出 `2`。 |
| `-t <threads>`、`--threads <threads>` | 线程数，`1..256` 的整数，否则退出 `2`。 |
| `-v <volume>`、`--volume <volume>` | 分卷大小：正整数可带 `k`/`m`/`g`/`t` 后缀（如 `16m`），或 `off`/`none`/`0` 表示不分卷；不能包含分号或换行，否则退出 `2`。生成的卷命名为 `<output>.001`、`<output>.002`…；**显式给出 `-v`（即使值为 `off`/`none`/`0`）**与 `--append` 或 `--overwrite` 同时使用均退出 `2`。 |
| `-p` / `--password`、`--password-stdin` | 归档密码。仅 `7z` 与 `zip` 支持创建加密归档，其他格式指定密码（含来自 `HZ_PASSWORD`）退出 `2`。 |
| `--he` | 加密 7z 文件头/文件名。仅 `7z` 支持，且必须同时提供密码（`-p`、`--password-stdin` 或 `HZ_PASSWORD`）；在 `zip` 等非 7z 格式上使用、或缺少密码时退出 `2`。（`d`/`rn` 的 `--he` 语义不同，见 5.5/5.6。） |
| `--append` | 向已有归档追加输入；不能与 `--overwrite` 或 `-v` 同时使用（退出 `2`）。流式格式（`zstd`/`gzip`/`bzip2`/`xz`/`brotli`/`lz4`/`lz5`/`lizard`）不支持追加，给出 `--append` 即按用法错误退出 `2`；`7z`/`zip`/`tar`/`wim` 通过 CLI 检查后由引擎决定：目标不存在、格式不符、SFX 容器、引擎不支持或加密约束等由引擎拒绝时退出 `1`（缺少/错误密码退出 `3`）。对未加密归档 `--append` 同时提供密码（含 `HZ_PASSWORD`）会被引擎拒绝退出 `1`：不支持把完全未加密的归档通过追加变成加密归档（请新建加密归档）。追加到已加密归档时必须提供正确密码，失败时归档字节保持不变。并发更新同一归档会因更新锁冲突失败（HRESULT `0x80070020`，退出 `1`），稍后重试即可。追加不会删除源文件。 |
| `--overwrite` | 覆盖已存在的输出归档；与 `--append` 不能同时使用。 |
| `--files-from <file>` | 仅 `a` 支持。从严格 UTF-8 解码的文本文件读取额外输入路径（每行一个，见下方规则）；可与位置输入同时使用，清单条目追加在位置参数之后。读取在单一文件句柄上完成大小检查与有界解码（不自动探测 BOM，仅接受可剥离的 UTF-8 BOM；UTF-16/32 文件视为非法 UTF-8）。选项值为空/缺失、文件指向目录或不可读、非法 UTF-8、大小超过 32 MiB、条目超过 100000 条、单行超过 32767 字符或含 NUL 均本地化报用法错误并退出 `2`。 |
| `--quiet` / `--progress` | 静默 / 在 `stderr` 显示进度；二者互斥。 |

- **流式格式与 TAR 包装**：`zstd`、`gzip`、`bzip2`、`xz`、`brotli`、`lz4`、`lz5`、`lizard` 是单流格式。当输入多于一个、输入中包含目录，或输出文件名要求 TAR 层（`.tar.<ext>`、`.tzst`、`.tgz`、`.tbz2`、`.txz`、`.tlz4` 等）时，会先在临时目录生成真实 TAR 归档，再压缩输出（例如 `bundle.tar.zst`）。仅单个普通文件写入 `data.zst` 时不会额外加 TAR 层。临时 TAR 目录会避开输入目录树并在结束后清理。
- **`--files-from` 路径清单规则**：按严格 UTF-8 解码（仅接受文件开头可选的 UTF-8 BOM 并剥离；UTF-16/32 BOM 不会被自动识别为 Unicode，而是按非法 UTF-8 退出 `2`），大小检查与解码在同一文件句柄上完成且读取量以 32 MiB 为界，按 `\n` 分行并去掉行尾 `\r`；完全空行忽略；首字符为 `#` 的行视为注释忽略（因此以 `#` 开头的路径不能通过清单提供，请改用位置参数）；其余行逐字作为输入路径，不修剪空白、不做 shell 展开、不自动去重；相对路径按当前工作目录解析。清单条目与位置输入合并后同样执行“输出不能与输入相同”和“输出已存在且位于输入目录树内”检查；重复输入按引擎既有规则处理。清单条目与位置输入合计最多 100000 个，该选项用于绕开 Windows 约 32K 字符的命令行长度限制。任何清单解析/安全校验错误均写入 `stderr` 并退出 `2`。
- **追加/覆盖与 SFX**：PE/SFX 容器（PE 头 + 内嵌 7z）在追加/删除/重命名时按只读处理，失败且不修改原文件。
- **输出**：成功时输出 `已创建: <output>` 或 `追加完成: <output>`（`--quiet` 时静默）。
- **退出码**：`0` 成功；`1` 操作失败（包括已存在输出未给覆盖选项、`--append` 目标不存在/格式不符/引擎拒绝/非法加密组合、引擎错误、并发锁冲突等）；`2` 用法错误（包括流式格式使用 `--append`、不支持加密的格式带密码、输出扩展名指向只读/不支持格式、`--files-from` 清单错误等）；`3` 需要密码/密码错误，或操作被 Ctrl+C 取消。

#### 5.4.1 可写格式、方法与等级

| `-f` 规范名（可识别别名） | 扩展名 | 默认方法 | 支持的方法（`-m`） | 默认等级（`-l`） | 常用有效等级 | `--append` | 密码 | 流式 |
|---|---|---|---|---|---|---|---|---|
| `7z` | `.7z` | `LZMA2` | `LZMA2`、`FLZMA2`、`LZMA`、`ZSTD`、`BROTLI`、`LZ4`、`LZ5`、`LIZARD`、`PPMd`、`BZip2`、`Deflate`、`Deflate64`、`Copy` | 5（ZSTD/LZ4 为 3，LZ5 为 6，Copy 为 0） | 0–9（Brotli 0–11、LZ4 0–12、LZ5 0–15、ZSTD/Lizard 0–22） | 是 | 是（`--he` 可加密头） | 否 |
| `zip` | `.zip` | `Deflate` | `Deflate`、`Deflate64`、`ZSTD`、`BZip2`、`LZMA`、`PPMd`、`XZ`、`Copy` | 5（ZSTD 为 3，Copy 为 0） | 0–9（ZSTD 可到 22） | 是 | 是 | 否 |
| `tar` | `.tar` | `pax` | `pax`、`posix`、`gnu` | 0 | 不使用 | 是（以引擎为准） | 否 | 否 |
| `wim` | `.wim` | `Copy` | `Copy` | 0 | 不使用 | 是（以引擎为准） | 否 | 否 |
| `zstd`（别名 `zst`） | `.zst`、`.zstd` | `ZSTD` | `ZSTD` | 3 | 1–22 | 否 | 否 | 是 |
| `gzip`（别名 `gz`） | `.gz`、`.gzip` | `Deflate` | `Deflate` | 5 | 1–9 | 否 | 否 | 是 |
| `bzip2`（别名 `bz2`） | `.bz2`、`.bzip2` | `BZip2` | `BZip2` | 5 | 1–9 | 否 | 否 | 是 |
| `xz` | `.xz` | `LZMA2` | `LZMA2` | 5 | 0–9 | 否 | 否 | 是 |
| `brotli`（别名 `br`） | `.br`、`.brotli` | `BROTLI` | `BROTLI` | 5 | 0–11 | 否 | 否 | 是 |
| `lz4` | `.lz4` | `LZ4` | `LZ4` | 3 | 1–12 | 否 | 否 | 是 |
| `lz5` | `.lz5` | `LZ5` | `LZ5` | 6 | 1–15 | 否 | 否 | 是 |
| `lizard`（别名 `liz`） | `.liz`、`.lizard` | `LIZARD` | `LIZARD` | 5 | 1–22 | 否 | 否 | 是 |

补充说明：

- 上述 12 种是可创建/更新的格式；当前合计暴露 65 种格式（其中这 12 种可写，其余为只读/解压格式，包括 RAR、CAB、ISO、DMG、VHD、APFS 等；WIM 在可写表中）。
- 补充：上表“常用等级”列出各格式/方法实际支持的档位；CLI 语法层面统一接受 `0..22`，实际压缩档位以引擎为准。
- `-d` 字典大小仅支持以下组合：`7z` 的 `LZMA2`/`FLZMA2`/`LZMA`/`ZSTD`/`BROTLI`/`LZ4`/`LZ5`/`LIZARD`/`BZip2`；`zip` 的 `ZSTD`/`BZip2`/`LZMA`/`XZ`；以及流式格式 `bzip2`、`xz`、`zstd`、`brotli`、`lz4`、`lz5`、`lizard`。其他组合使用 `-d` 会退出 `2`。
- 显式 `-f` 的规范名接受上表名称及括号内别名（不区分大小写）；输出文件扩展名的复合后缀（如 `.tar.zst`、`.tgz`、`.tar.bz2`、`.txz`、`.tbr`）也参与格式推断与 TAR 层判定。

### 5.5 `hz d` — 按索引删除归档条目

```text
hz d <archive> <index>... [-p <pwd> | --password-stdin] [--he] [--quiet | --progress] [-h|--help]
```

- **位置参数**：归档路径 + 至少一个非负整数索引（`uint`；非法数字退出 `2`）。索引从 0 开始，对应 `hz l` / `hz l --json` 输出中的 `index`。
- **支持范围**：仅 `7z` / `zip` 归档；多分卷 `.001` 集合与 PE/SFX 容器（经 SFX 回退打开）会被拒绝（退出 `1`）。
- **行为**：通过临时文件原子重写并发布；任何失败都保留原归档不变。只读归档的显式替换只清除只读位（不跟随符号链接）。
- **并发**：整个读-改-写过程持有更新锁；并发更新同一归档会失败（HRESULT `0x80070020`），可稍后重试。
- **`--he`**：未给出时保持原有头加密状态（三态中的 `-1`）；给出时语义矩阵如下：
  - 未加密归档（7z 或 zip）使用 `--he`：拒绝把未加密归档转为加密归档（`E_NOTIMPL`），退出 `1`（即使同时提供了密码）。
  - 已加密归档（7z 或 zip）使用 `--he` 但未提供密码：退出 `3`。
  - 已加密 7z 使用 `--he` + 正确密码：成功并保持/启用头加密。
  - 已加密 zip 使用 `--he` + 正确密码：被接受并忽略头加密请求（zip 无头加密，仍按 AES-256 数据加密重写）。
- **输出**：成功时输出 `已删除条目: <archive>`（`--quiet` 时静默）。
- **退出码**：`0` 成功；`1` 操作失败（索引越界、格式不支持、未加密归档使用 `--he`、引擎拒绝、锁冲突等）；`2` 用法错误；`3` 需要密码/密码错误，或操作被 Ctrl+C 取消。

### 5.6 `hz rn` — 按索引重命名归档条目

```text
hz rn <archive> <index> <newRelativePath> [-p <pwd> | --password-stdin] [--he]
     [--quiet | --progress] [-h|--help]
```

- **位置参数**：恰好 3 个——归档路径、非负整数索引、新的归档内相对路径（非空）。
- **支持范围与行为**：与 `hz d` 相同（仅 `7z` / `zip`；原子重写；原归档在失败时保持不变；多分卷 `.001` 与 PE/SFX 容器被拒绝；并发更新返回锁冲突）。
- **路径规则**：重命名目标与解压共用同一套路径规则——拒绝 `..`、绝对路径、驱动/ADS 冒号、通配符、尾点/尾空格、Windows 保留设备名，以及重命名后产生的重复路径、文件/目录树冲突和目录移动到自身子孙等。仅大小写不同的重命名受支持（内部采用临时名两步重命名）。CLI 复用共享 Core `PathNameRules` 对目标路径做纯语法预校验：空/空白、`..`、绝对路径（以 `/`/`\` 开头）、冒号/ADS、通配符、非法字符、尾点/尾空格、保留设备名、空段（如 `a//b`）均按用法错误本地化退出 `2`；需要结合归档内容的引擎冲突（重复路径、文件/目录树冲突、目录移入自身子孙、索引越界、格式拒绝等）退出 `1`。
- **重命名目录**：`<index>` 指向目录条目时，会重命名该目录前缀及其下所有条目。
- **`--he`**：语义矩阵同 `hz d`（未加密归档上使用退出 `1`；加密归档缺密码退出 `3`；加密 7z 保持/启用头加密；加密 zip 忽略头加密请求）。
- **输出**：成功时输出 `已重命名条目: <archive>`（`--quiet` 时静默）。
- **退出码**：`0` 成功；`1` 操作失败（索引越界、不支持的格式、未加密归档使用 `--he`、引擎重复路径/目录树冲突、目录移入自身子孙、锁冲突等）；`2` 用法错误（含参数数量/索引非法、归档路径空/空白、新路径空/空白或纯语法不合法）；`3` 需要密码/密码错误，或操作被 Ctrl+C 取消。

### 5.7 `hz combine` — 合并分卷

```text
hz combine <first.001> [-o <output>] [--quiet | --progress] [-h|--help]
```

- **位置参数**：恰好 1 个，且必须以 `.001` 结尾（不区分大小写），否则退出 `2`。
- **选项**：`-o <output>` / `--output <output>`（合并结果路径；省略时去掉 `.001` 后缀作为输出路径，例如 `backup.bin.001` → `backup.bin`）；`--quiet`、`--progress`、`-h/--help`。输出路径为空、以 `\` 或 `/` 结尾或缺少 `.001` 均退出 `2`。
- **分卷清单校验**：若存在 `<base>.hz-parts.json`（超长文件名场景可能使用 `.hzm`），会校验声明卷数、逐卷长度、总长度，并在合并完成后校验整卷数据的 SHA-256；任一不符则失败且不留下最终名输出文件。
- **无清单的旧版分卷**：当分卷数大于 1 且各卷长度一致、最后一个分卷短于标准卷长时可合并；若分卷数大于 1 且最后一个卷恰好等于标准卷长（无法排除缺失后续卷），为防截断会拒绝合并（退出 `1`）。**单卷集合**（只有一个卷，包括单个 0 字节空卷）没有可观察的标准卷长，仍按旧版规则接受。
- **输出保护**：目标文件已存在时失败（退出 `1`）；合并先写入同目录临时文件并在成功后以非替换方式发布，失败不会留下半成品。
- **输出**：成功时输出 `合并完成: <output>`（`--quiet` 时静默）。
- **退出码**：`0` 成功；`1` 分卷缺失/不完整/长度不符/内容校验失败/输出已存在等；`2` 用法错误；`3` 操作被 Ctrl+C 取消。

### 5.8 `hz h` — 计算文件哈希

```text
hz h <file> [--algo <algo> | -a <algo>] [-h|--help]
```

- **位置参数**：恰好 1 个，文件路径（若以 `-` 开头，使用 `--` 分隔，例如 `hz h -- -data.bin`）。
- **`--algo` / `-a`**：哈希算法，忽略大小写并去除首尾空白；允许值：
  - `crc32`
  - `crc64`
  - `sha1`
  - `sha256`（默认）
  - `md5`
  - `sha512`（别名 `sha-512`）
  - `blake3`
  - `xxhash64`（别名 `xxh64`）
  - 未知算法退出 `2`。
- **输出**：单行 `<小写十六进制>  <路径>`（哈希与路径之间是两个空格），便于与 `sha256sum` 等工具的输出格式对齐。
- **一致性检查**：底层在读取前后比较文件大小与创建/修改时间；若文件在计算期间发生变化会报错并以 `1` 退出。该检查为尽力而为（不强制独占打开），无法检测保持大小并恢复时间戳的并发改写。`h` 在 CLI 进程内由 Core 托管代码单遍读取计算，不启动 Worker。
- **退出码**：`0` 成功；`1` 文件不存在、读取失败或一致性检查失败；`2` 用法错误或未知算法；`3` 操作被 Ctrl+C 取消。

### 5.9 `hz formats` — 查询格式与编解码器能力

```text
hz formats [--json] [-h|--help]
```

- **位置参数**：不接受位置参数（给出额外参数退出 `2`）。
- **人类可读输出**：显示当前内核与插件合并后的格式数、编解码器数；逐项列出格式（带 `[可写]` 标记）和编解码器（带 `[可编码]` 标记）。
- **`--json` 输出字段**：

| 字段 | 类型 | 说明 |
|---|---|---|
| `schemaVersion` | number | JSON 模式版本，当前恒为 `1` |
| `abi` | number | 引擎 ABI 版本 |
| `formatCount` / `methodCount` | number | 格式数 / 编解码器数 |
| `formats[]` | array | 每项含 `index`、`name`、`extensions`、`extensionList`、`canUpdate`、`flags`；`flags` 最高位 `0x80000000` 表示该 handler 参与自动探测（`HZ_FORMAT_FLAG_AUTO_OPEN`），其余位保留 7-Zip handler flags |
| `formats[].extensions` | string | 既有空格分隔扩展名原串，保持不变 |
| `formats[].extensionList` | string[] | 按 `extensions` 以空格分词得到的扩展名数组；保持原顺序，空串/空白为 `[]` |
| `methods[]` | array | 每项含 `index`、`name`、`hasEncoder` |

`formats --json` 输出节选示例（仅列出部分格式与编解码器）：

```json
{
  "schemaVersion": 1,
  "abi": 3,
  "formatCount": 65,
  "methodCount": 30,
  "formats": [
    {
      "index": 52,
      "name": "zstd",
      "extensions": "zst zstd tzst tzstd",
      "extensionList": ["zst", "zstd", "tzst", "tzstd"],
      "canUpdate": true,
      "flags": 17
    },
    {
      "index": 64,
      "name": "zip",
      "extensions": "zip z01 zipx jar xpi odt ods docx xlsx epub ipa apk appx",
      "extensionList": ["zip", "z01", "zipx", "jar", "xpi", "odt", "ods", "docx", "xlsx", "epub", "ipa", "apk", "appx"],
      "canUpdate": true,
      "flags": 868408
    }
  ],
  "methods": [
    {
      "index": 0,
      "name": "BCJ2",
      "hasEncoder": true
    }
  ]
}
```

- **退出码**：`0` 成功；`1` 无法启动引擎/worker 等运行失败；`2` 用法错误；`3` 操作被 Ctrl+C 取消。

### 5.10 `hz diag` — 输出版本与诊断信息

```text
hz diag [-h|--help]
hz --version --verbose
```

- **位置参数**：不接受位置参数（额外参数退出 `2`）。
- **输出内容**（`HelloZip diagnostics` 文本报告）：
  - `version`、`abi`、`runtime`、`os`
  - `backend_zs_path` / `backend_zs_sha256` / `backend_zs_sha256_pinned` / `backend_zs_pin_match`
  - `backend_official_path` / `backend_official_sha256` / `backend_official_sha256_pinned` / `backend_official_pin_match`
  - `config`、`log_dir`（CLI 固定报告不读取设置配置文件、不写日志文件）
  - `worker_pid`、`worker_restarts`、`last_error_hresult`、`last_error_message`、`worker_stderr_tail`（CLI 的 `diag`/`--version --verbose` 不启动 Worker，因此这些字段恒为占位值：`worker_pid=0`、`worker_restarts=0`、`last_error_hresult=none`、`last_error_message=(none)`、`worker_stderr_tail=(empty)`）
- **脱敏**：诊断报告会把 `password` / `passwd` / `pwd` / `token` / `secret` 赋值、`-p` / `--password` 参数等掩码为 `***`，并把当前用户主目录替换为 `%USERPROFILE%`；仍可能包含安装路径与系统信息，分享前请自行检查。
- **等价关系**：`hz diag` 与 `hz --version --verbose` 输出相同诊断；后者先输出一行 `hz <版本号>`。
- **退出码**：`0` 成功（即使 `engine\` 下后端 DLL 缺失，对应字段显示 `(missing)` 仍退出 `0`）；`1` 运行失败；`2` 用法错误；`3` 操作被 Ctrl+C 取消。

---

## 6. 统一退出码

| 退出码 | 含义 | 典型情形 |
|---|---|---|
| `0` | 成功 | 命令完成；`l`/`formats` 正常输出；`--help`、`--version`、`help`、`version` 正常输出；`l --json --help`/`formats --json --help` 输出帮助并退出 `0` |
| `1` | 操作或校验失败 | 归档/文件不存在；归档损坏或格式无效；对非 ZIP 归档指定非 0 `--encoding`；`t` 校验失败；`x` 目标冲突但未给 `--overwrite`/`--skip`/`--rename` 或重命名失败；`x` 被默认解压安全策略拒绝且未给 `--allow-large`；`a` 输出已存在但未给覆盖选项、`--append` 目标不存在/格式不符/不支持加密组合/引擎拒绝、并发锁冲突 `0x80070020`；`d`/`rn` 索引越界、格式不支持、未加密归档使用 `--he`、SFX/多分卷被拒绝；`rn` 引擎重复路径、目录树冲突、目录移入自身子孙；`combine` 分卷缺失/不完整/长度不符/内容校验失败/输出已存在；`h` 一致性检查失败；Worker 或引擎运行失败 |
| `2` | 用法/参数错误 | 不带参数运行（帮助写 stdout 并退出 `2`）；未知子命令或选项；位置参数数量不对；选项重复（含短/长别名重复）；互斥选项同时出现；选项缺少值；非法索引/等级/线程数/字典/分卷值；对不支持压缩等级或字典的格式/方法使用 `-l`/`-d`；未知或冲突语言；`-f` 与输出扩展名不一致或格式不支持（含输出扩展名指向只读/不支持格式）；对不支持加密的格式指定密码；`a` 的 `--he` 缺少密码或用于非 7z；显式 `-v`（含 off/none/0）与 `--append`/`--overwrite` 同时使用；流式格式使用 `--append`；所有命令的空/空白位置参数（含 `l`/`t`/`x`/`h` 路径、`a` 输出与全部输入、`d`/`rn` 归档路径）；`rn` 新路径为空/空白或纯语法不合法（`..`、绝对路径、冒号/ADS、通配符、非法字符、尾点/尾空格、保留设备名、空段）；`combine` 路径空/空白或缺少 `.001`；`--files-from` 值为空、文件缺失/目录/不可读、非法 UTF-8、空清单、条目过多、单行过长或含 NUL、清单条目为空/空白；非法或不支持的 `--encoding` 值、重复/缺值，或对 `a`/`d`/`rn`/`combine`/`h`/`formats`/`diag` 使用 `--encoding`；`--allow-large` 重复或用于非 `x` 命令；空密码（`-p ""` 或 `--password-stdin` 空行/仅 BOM/EOF）；密码超过 4096 字符；未知哈希算法；`formats`/`diag` 带位置参数；`help`/`--version` 尾部多余参数 |
| `3` | 缺少密码、密码错误或取消 | 加密归档（含仅数据加密的 `t`/`x`/`a` 追加/`d`/`rn`）未提供密码或密码错误；`l` 仅在头/文件名加密且缺密码/密码错误时退出 `3`；`d`/`rn` 对加密归档使用 `--he` 但缺密码；首次 Ctrl+C 优雅取消长耗时命令（`t`/`x`/`a`/`d`/`rn`/`combine`/`h`）、只读命令（`l`/`formats`/`diag`）以及 `--password-stdin` 等待输入阶段，清理临时文件（如有）后退出 `3`。注意：对部分仅加密数据的 7z，密码错误与密文损坏底层都报告 data error，都会被映射为 `3`，无法总是区分 |

补充说明：

- **空/空白位置参数与 `rn` 路径语法**：所有命令（`l`/`t`/`x`/`h` 的路径、`a` 的输出与全部输入、`d`/`rn` 的归档/新路径、`combine` 的路径）的空/空白位置参数统一在 CLI 层本地化报用法错误并退出 `2`，不再落到 Core/Worker 的英文 .NET 参数异常（退出 `1`）。`rn` 的新路径额外由共享 `PathNameRules` 做纯语法预校验（空/空白、`..`、绝对路径、冒号/ADS、通配符、非法字符、尾点/尾空格、保留设备名、空段）并退出 `2`；重复路径、文件/目录树冲突、目录移入自身子孙、索引越界等引擎冲突仍退出 `1`。
- **`--files-from` 清单**：仅 `a` 支持；严格 UTF-8 解码（单句柄有界读取，仅接受并剥离 UTF-8 BOM，UTF-16/32 按非法 UTF-8 拒绝），空行与首字符 `#` 的注释行忽略，条目逐字保留、不自动去重；大小上限 32 MiB、最多 100000 条（含位置输入合计）、单行最多 32767 字符且不得含 NUL，违反均退出 `2`（详见 5.4）。
- **`HZ_PASSWORD` 空值**：空字符串/未设置视为无密码；对加密归档随后退出 `3`，而不是 `2`。`-p ""` 与 `--password-stdin` 未读到内容才退出 `2`。
- **`--he` 矩阵**：`a` 仅允许 `--he` 用于 7z 且必须有密码，否则退出 `2`；`d`/`rn` 在未加密归档上使用退出 `1`，在加密归档上缺密码退出 `3`，加密 7z 保持/启用头加密，加密 zip 接受并忽略 `--he`（见 5.5/5.6）。
- **脚本约定**：只依赖退出码，不要解析 `stderr` 文本（可能混有未本地化的引擎/框架消息）。

---

## 7. 高频实用示例

以下示例假定 `hz` 已在 `PATH` 中；否则请使用完整路径（如 `& "$env:LOCALAPPDATA\Programs\HelloZip\hz.exe"`）。

```powershell
# 1) 列出归档内容并输出 JSON（便于脚本处理；JSON 字符串按不可信数据处理）
hz l archive.7z --json

# 1b) 传统非 UTF-8 ZIP 文件名：按 GBK / Shift-JIS 代码页列出、校验或解压
hz l legacy-gbk.zip --encoding gbk --json
hz x legacy-sjis.zip -o D:\restore --encoding 932

# 2) 校验完整性并显示进度到 stderr
hz t archive.7z --progress

# 3) 解压到指定目录并覆盖同名文件
hz x archive.7z -o D:\restore --overwrite

# 3b) 显式放行默认解压安全上限（如大型备份/高压缩比样本；仍受磁盘与 Worker 上限约束）
hz x large.7z -o D:\restore --allow-large

# 4) 从文件读取密码（stdin 按 UTF-8 解码，仅读取一行，行首 UTF-8 BOM 会被剥离），解压时去掉单一顶层目录
Get-Content .\pwd.txt | hz x secret.7z -o D:\restore --strip --password-stdin

# 5) 创建带文件头加密的 7z 归档（密码来自 stdin；PowerShell 7 管道默认 UTF-8，中文/Emoji 密码可直接使用）
Get-Content .\pwd.txt | hz a D:\backup\docs.7z D:\docs -m LZMA2 -l 5 --he --password-stdin

# 6) 创建带真实 TAR 层的 zstd 归档（目录输入自动先打 TAR）
hz a D:\backup\project.tar.zst D:\project -f zstd -l 5 -m ZSTD

# 7) 向已有归档追加文件；或整体覆盖已有归档
hz a archive.7z newfile.txt --append
hz a archive.7z D:\new-tree --overwrite --quiet

# 7b) 从 UTF-8 路径清单读取大量输入（每行一个路径，空行与 # 注释忽略）
hz a D:\backup\many.zip --files-from D:\backup\inputs.txt

# 8) 按索引维护归档：删除 3、5 号条目，并把 1 号条目重命名为 docs/readme.md
hz d archive.7z 3 5 --quiet
hz rn archive.7z 1 docs/readme.md --quiet

# 9) 合并分卷（自动校验 .hz-parts.json 清单与 SHA-256），合并后核对哈希
hz combine backup.bin.001 -o backup-restored.bin
hz h backup-restored.bin --algo sha256

# 10) 计算大文件 SHA-256（单遍读取），并查看诊断/格式能力
hz h big.iso --algo sha256
hz diag
hz formats --json
```

其他常用命令：

```powershell
# 强制英文输出
hz --lang en t archive.7z

# 处理以 - 开头的文件名/归档名
hz a -- -dash.zip "-dash input.txt"

# 仅查看帮助 / 版本
hz --help
hz --version --verbose
```

---

## 8. 注意事项与边界

- **无交互式密码提示**：CLI 不会在终端询问密码；缺少密码时直接退出 `3`。脚本中请通过 `--password-stdin`（标准输入重定向时按 UTF-8 解码并剥离行首 BOM）或 `HZ_PASSWORD` 提供，并避免把密码写入日志。`HZ_PASSWORD` 对 `a` 同样全局生效，不需要密码的命令前应清除该变量。
- **`-f` 与扩展名一致性**：显式指定的 `-f` 必须与输出扩展名推断出的格式一致；否则请修改扩展名或省略 `-f`。
- **单流格式命名**：`hz a out.zst single.txt` 生成不含 TAR 层的原始 zstd 流；`hz a out.tar.zst dir/`（或任何 `.tar.<ext>` / `.tzst` 等命名）先生成 TAR 层再压缩。目录或多输入写入未带 `.tar` 的单流文件名时也会使用 TAR 层，且输出文件名不会自动补 `.tar`，建议显式使用 `.tar.<ext>` 命名以便识别。TAR 包装临时目录位于 `%TEMP%\HelloZip\Cli\.hz-tar-*`（或回退的 `%TEMP%\HelloZip\Tar\.hz-tar-*`），结束后删除私有 `.hz-tar-*` 子目录，但可能留下空的 `%TEMP%\HelloZip\Cli` 父目录；若请求的父目录与回退目录都位于输入树内则拒绝执行并退出 `1`。
- **只读/限制格式**：`d`、`rn` 仅支持 7z 与 zip，且拒绝多分卷 `.001` 集合和 PE/SFX 容器；`--append` 在 CLI 层仅允许 `7z`/`zip`/`tar`/`wim`（流式格式按用法错误退出 `2`），是否可追加及加密约束由引擎校验，失败退出 `1`（密码错误退出 `3`）。
- **加密 7z 的错误分类**：仅数据加密的 7z 在密码错误或密文损坏时都可能表现为 data error，并以退出码 `3` 结束；但其 `l` 列表无需数据密码，可正常退出 `0`。
- **并发更新**：同一归档的并发更新由跨进程更新锁串行化，冲突返回 HRESULT `0x80070020`（退出码 `1`），稍后重试即可。
- **Ctrl+C 取消**：首次 Ctrl+C/Ctrl+Break 触发优雅取消，CLI 通过共享控制对象通知 Worker/引擎中止当前操作并清理临时文件（包括压缩 staging `.hz-tmp-*`、解压 `hz-ext-*`、合并 `.hz-merge-*`、TAR 包装 `.hz-tar-*` 等），随后以退出码 `3` 退出并输出 `hz: 操作已取消。`；该行为同样覆盖 `--password-stdin` 阻塞等待输入阶段与 `l`/`formats`/`diag` 只读命令。取消期间第二次 Ctrl+C 改为由系统强制终止进程（Worker 由 Job Object 清理，但可能残留临时文件）。
- **传统 ZIP 文件名编码（`--encoding`）**：仅 `l`/`t`/`x` 支持；`auto`/`0` 保持默认启发式；仅 ZIP 归档，非 ZIP 使用非 0 编码退出 `1`；带 UTF-8 flag（`0x0800`）或有效 Info-ZIP Unicode Path（`0x7075`）的条目始终按自身编码优先于 `--encoding`；`65001` 仅覆盖无 flag/无 `0x7075` 条目的默认 HostOS 启发式；非法字节按代码页解码为 `U+FFFD` 后继续走既有路径安全与覆盖策略；`a`/`d`/`rn`/`combine`/`h`/`formats`/`diag` 不接受 `--encoding`（退出 `2`），GUI 侧对自定义编码会话也禁止删除/重命名/追加。
- **`--files-from` 清单**：仅 `a` 可用，单次清单与位置输入合计上限 100000 个；清单文件大小上限 32 MiB、单行最多 32767 字符且不得含 NUL；读取为单句柄有界严格 UTF-8 解码，仅接受 UTF-8 BOM，UTF-16/32 BOM 与非法 UTF-8、空清单与非法条目退出 `2`；以 `#` 开头的路径不可放入清单（会被当作注释忽略），请改用位置参数；清单不进行 shell 展开或去重。
- **`HelloZip.exe --paths-file` 清单截断边界**：`--paths-file <file>` 由 GUI 可执行文件 `HelloZip.exe` 解析（供资源管理器大批量选择交接使用，`hz.exe` 不接受该选项）。清单须位于当前用户临时目录，是文件名匹配 `hz-paths-*.lst` 的普通文件；读取在单一文件句柄上完成，以打开时的长度为 32 MiB 上限并严格按 UTF-8 解码（仅接受并剥离 UTF-8 BOM）。若文件在打开后、读取完成前被外部截断，不按“大小超出范围”报错，而是按实际读取到的字节解码：截断落在多字节 UTF-8 序列中间仍按非法 UTF-8 拒绝，截断到 0 字节或空内容按空清单拒绝；读取期间的增长超出原长度则按大小超限拒绝；该读取不是一致性快照，清单文件读取后会被删除。
- **自动探测与显式格式（A2）**：默认自动探测仅覆盖 29 个安全归档/压缩流 handler；PE/ELF/NSIS/CHM/HXS/Compound 等 36 个 handler 需用 `l`/`t`/`x --format <name>` 显式开启。已知 opt-in 扩展名（如 `.msi`、`.chm`）不会落入 Base64 等无签名流解码器；显式格式不回退到其他 handler；合法 PE+7z SFX 仍自动以 7z 打开。
- **默认解压安全策略（A3）**：`x` 默认拒绝单文件 >4 GiB、单次总量 >10 GiB、输出 ≥64 MiB 且压缩比 >100:1、零字节/未知大小条目 >20,000；拒绝时不写目标文件并返回 `0x8004F001`。`--allow-large` 只跳过该策略，不跳过磁盘预算、实际写入硬上限、500,000 条目上限与 Worker 内存上限；`t` 与纯数据校验不受策略影响。
- **临时文件**：进程被强杀、第二次 Ctrl+C 或断电可能留下 `.hz-tmp-*`、`.hz-vol-*`、`hz-ext-*`、`.hz-merge-*`、`.hz-tar-*` 等临时文件或缺少 `.001` 的分卷片段；重试前请清理。
- **本地化范围**：`--lang` 不翻译原生引擎详情、.NET 框架异常与部分 Core 硬编码消息（如部分合并错误）；脚本只应依赖退出码。
- **文本输出**：人类可读输出会转义控制字符与双向格式字符；`--json` 保留原始字符串，使用方需自行防注入/防终端伪造。
- **手册与实现**：本手册依据当前源码（`src/HelloZip.Cli` 与 `src/HelloZip.Core`）整理；若后续版本增减选项，请以 `hz --help` 与源码为准并同步更新本文档。
