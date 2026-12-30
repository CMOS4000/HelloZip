namespace HelloZip.Cli;

internal static partial class CliApplication
{
    private static void PrintHelp()
    {
        if (CliText.IsEnglish)
        {
            Console.WriteLine(
                """
                HelloZip standalone command-line tool hz

                Usage:
                  hz l <archive> [-p <pwd>] [--encoding <cp|name>] [-f <fmt>] [--json]
                      List archive entries; --json prints machine-readable JSON.
                  hz t <archive> [-p <pwd>] [--encoding <cp|name>] [-f <fmt>] [--quiet|--progress]
                      Test archive integrity.
                  hz x <archive> [-o <dir>] [-p <pwd>] [--encoding <cp|name>] [-f <fmt>] [--allow-large] [--strip]
                       [--overwrite|--skip|--rename] [--quiet|--progress]
                      Extract (default output: current directory). If targets exist, choose one of --overwrite, --skip, or --rename.
                  hz a <output> <inputs...> [-f <fmt>] [-m <method>] [-l <level>]
                       [-d <dict>] [-t <threads>] [-v <vol>] [-p <pwd>]
                       [--he] [--append] [--overwrite] [--files-from <file>] [--quiet|--progress]
                      Create or append an archive; without -f the format is inferred from the output extension (7z when unknown).
                      Stream formats wrap directories or multiple inputs in .tar first, then compress to .tar.<ext>.
                  hz d <archive> <index>... [-p <pwd>] [--he] [--quiet|--progress]
                      Delete entries by index from a 7z/zip archive (atomic rewrite).
                  hz rn <archive> <index> <newRelativePath> [-p <pwd>] [--he] [--quiet|--progress]
                      Rename one entry (or a directory prefix) in a 7z/zip archive.
                  hz combine <first.001> [-o <output>] [--quiet|--progress]
                      Combine split volumes; validates the .hz-parts.json manifest and SHA-256 when present.
                  hz h <file> [--algo crc32|crc64|sha1|sha256|md5|sha512|blake3|xxhash64]
                      Compute a file hash (default sha256) and print "<hex>  <path>".
                  hz formats [--json]
                      List capabilities of the single official 7-Zip kernel and HelloZip.Codecs plugin.
                  hz diag
                      Print version, ABI, backend paths/SHA-256 pins, runtime and OS (same as --version --verbose).
                  hz --version [--verbose]
                      Show version (with --verbose also print diagnostics).

                Conventions:
                  --            End option parsing; all following tokens are paths.
                  -p <pwd>      Password; prefer --password-stdin or HZ_PASSWORD to keep it out of command history.
                  --password-stdin  Read one password line from standard input.
                  HZ_PASSWORD   Password from the environment (used when neither -p nor --password-stdin is given).
                  --lang zh|en  Select output language (default: zh).
                  --quiet       Suppress success status messages and progress (exit codes still report results).
                  --progress    Print a compact progress indicator to stderr (cannot be combined with --quiet).
                  --encoding <cp|name>  Decode legacy ZIP entry names with the given code page (l/t/x only): auto, utf-8, gbk, shift-jis, big5, euc-kr, cp437, windows-1252, or 0/437/932/936/949/950/1252/65001.
                  -f <fmt>, --format <fmt>  l/t/x only: open with the named handler instead of automatic probing
                                (for example PE, ELF, Nsis, Chm or Compound). Automatic probing is limited to safe
                                archive formats; an explicit format never falls back to another handler.
                  --allow-large  x only: bypass the default extraction safety limits (4 GiB per file, 10 GiB total,
                                100:1 ratio above 64 MiB, 20,000 zero-byte/unknown entries). Disk space, actual-write
                                hard cap, item limits and Worker memory limits still apply.
                  --files-from <file>  Only for a: read additional input paths from a UTF-8 text file (one path per line).
                  Repeated options  Each option may be given at most once; short/long aliases (for example -o and --output)
                                are the same option. Repeating one is a usage error (exit 2); values are never silently overwritten.
                  Top-level help/version  help accepts no extra arguments; --version accepts at most one --verbose
                                (hz --version --verbose works; --help --help and --version --verbose --verbose exit 2).
                                Extra trailing arguments after help/version are usage errors, never silently ignored.
                  Text output   Human-readable stdout/stderr (success, errors, warnings, diagnostics) escapes control and
                                bidirectional format characters in untrusted text such as file names as \xNN or \uNNNN.
                                --json deliberately keeps raw string values; JSON consumers must handle them as untrusted data.
                  -h, --help    Show this help.
                  Exit codes: 0 success; 1 operation/test failure; 2 usage error; 3 missing or wrong password, or cancelled.

                Examples:
                  hz a backup.7z "Project folder" -m LZMA2 -l 5
                  hz a bundle.tar.zst .\folder -f zstd -l 5
                  hz x backup.7z -o restored --strip
                  hz l suspicious.exe -f PE
                  hz x large.7z -o restored --allow-large
                  hz d backup.7z 3 5
                  hz rn backup.7z 1 "docs/readme.md"
                  hz combine backup.7z.001 -o backup-restored.7z
                  hz a -- -dash.zip "-dash input.txt"
                """);
            return;
        }
        Console.WriteLine(
            """
            HelloZip 独立命令行工具 hz

            用法:
              hz l <archive> [-p <pwd>] [--encoding <编码>] [-f <格式>] [--json]
                  列出归档条目；--json 输出机器可读 JSON。
              hz t <archive> [-p <pwd>] [--encoding <编码>] [-f <格式>] [--quiet|--progress]
                  校验归档完整性。
              hz x <archive> [-o <dir>] [-p <pwd>] [--encoding <编码>] [-f <格式>] [--allow-large] [--strip]
                   [--overwrite|--skip|--rename] [--quiet|--progress]
                  解压（默认输出到当前目录）。目标已存在时必须三选一：覆盖、跳过或自动重命名。
              hz a <output> <inputs...> [-f <fmt>] [-m <method>] [-l <level>]
                   [-d <dict>] [-t <threads>] [-v <vol>] [-p <pwd>]
                   [--he] [--append] [--overwrite] [--files-from <file>] [--quiet|--progress]
                  创建或追加归档；未指定 -f 时按输出扩展名推断（未知则用 7z）。
                  流格式遇到目录或多文件输入时，自动先打包为 .tar 再压缩为 .tar.<ext>。
              hz d <archive> <index>... [-p <pwd>] [--he] [--quiet|--progress]
                  按索引删除 7z/zip 归档中的条目（原子重写）。
              hz rn <archive> <index> <newRelativePath> [-p <pwd>] [--he] [--quiet|--progress]
                  重命名 7z/zip 归档中的单个条目（或目录前缀）。
              hz combine <first.001> [-o <output>] [--quiet|--progress]
                  合并分卷；存在 .hz-parts.json 清单时校验卷数、逐卷长度与 SHA-256。
              hz h <file> [--algo crc32|crc64|sha1|sha256|md5|sha512|blake3|xxhash64]
                  计算文件哈希（默认 sha256），输出 "<hex>  <path>"。
              hz formats [--json]
                  列出单官方 7-Zip 内核与 HelloZip.Codecs 插件的格式/编解码器能力。
              hz diag
                  输出版本、ABI、后端路径/SHA-256 固定值与运行时/系统信息（等同 --version --verbose）。
              hz --version [--verbose]
                  显示版本；加 --verbose 同时输出诊断信息。

            约定:
              --            终止选项解析；之后的 - 开头参数一律视为路径。
              -p <pwd>      密码；推荐改用 --password-stdin 或 HZ_PASSWORD，避免在命令行历史中暴露。
              --password-stdin  从标准输入读取一行密码（去除行尾换行）。
              HZ_PASSWORD   环境变量密码（未指定 -p 与 --password-stdin 时使用）。
              --lang zh|en  选择输出语言（默认 zh）。
              --quiet       静默模式：不输出成功状态与进度（退出码仍表示结果）。
              --progress    向 stderr 输出紧凑进度（不能与 --quiet 同时使用）。
              --encoding <编码>  l/t/x 专用：按指定代码页解码传统 ZIP 条目名（auto、utf-8、gbk、shift-jis、big5、euc-kr、cp437、windows-1252，或 0/437/932/936/949/950/1252/65001）。
              -f <格式>, --format <格式>  l/t/x 专用：按指定处理器显式打开（如 PE、ELF、Nsis、Chm、Compound），
                            绕过自动探测白名单且不回退到其他格式；自动探测仅限安全归档格式。
              --allow-large  x 专用：放行默认解压安全上限（单文件 4 GiB、总量 10 GiB、输出 ≥64 MiB 时 100:1 压缩比、
                            20000 个零字节/未知大小条目）。磁盘空间、实际写入硬上限、条目上限与 Worker 内存上限仍然生效。
              --files-from <file>  仅 a 子命令：从 UTF-8 文本文件读取额外输入路径（每行一个路径）。
              重复选项      每个选项最多指定一次；短/长别名（如 -o 与 --output）视为同一选项，重复给出按用法错误退出 2，
                            不会静默覆盖先前的值。
              顶层 help/version  help 不接受额外参数；--version 最多可跟一次 --verbose（--version --verbose 仍有效；
                            --help --help 与 --version --verbose --verbose 均按用法错误退出 2）；尾部多余参数一律报错而非忽略。
              文本输出      人类可读的 stdout/stderr（成功、错误、警告、诊断）会把文件名等不可信文本中的控制字符与
                            双向格式字符转义为 \xNN 或 \uNNNN；--json 有意保留原始字符串，JSON 消费方须按不可信数据处理。
              -h, --help    显示本帮助。
              退出码: 0 成功；1 操作/校验失败；2 参数错误；3 缺少密码、密码错误或取消。

            示例:
              hz a backup.7z "项目 目录" -m LZMA2 -l 5
              hz a bundle.tar.zst .\folder -f zstd -l 5
              hz x backup.7z -o restored --strip
              hz l suspicious.exe -f PE
              hz x large.7z -o restored --allow-large
              hz d backup.7z 3 5
              hz rn backup.7z 1 "docs/readme.md"
              hz combine backup.7z.001 -o backup-restored.7z
              hz a -- -dash.zip "-dash input.txt"
            """);
    }
}
