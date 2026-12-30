#pragma once

/*
 * HelloZip.Engine - minimal, UI-free C ABI over the 7-Zip COM interfaces.
 *
 * ABI version: 3 (x64 Windows, UTF-16 strings, C calling convention)
 *
 * Design rules:
 *   - No HWND, MessageBox, Win32 dialog, HMENU or UWP/XAML dependency.
 *   - All strings are UTF-16. Arrays returned through structs are copied into
 *     caller-provided fixed buffers. HZ_EntryInfo::relPath is the only borrowed
 *     pointer; it is owned by the archive and stays valid until the next call
 *     on that archive or HZ_CloseArchive(), whichever comes first.
 *   - Functions return an HRESULT-style int32_t (0 == S_OK, negative == failure).
 *   - Human-readable failure details are available through
 *     HZ_GetLastErrorMessage() (or HZ_GetStartupError() when creation itself
 *     failed and no engine exists).
 */

#include <stdint.h>
#include <wchar.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(HZ_ENGINE_EXPORTS)
#define HZ_API __declspec(dllexport)
#elif defined(HZ_ENGINE_IMPORTS)
#define HZ_API __declspec(dllimport)
#else
#define HZ_API
#endif

#define HZ_ABI_VERSION 3u

/*
 * Set by HZ_GetFormatInfo in HZ_FormatInfo::flags when the handler takes part
 * in automatic content probing. Handlers without this bit are opt-in only and
 * must be selected explicitly with HZ_OpenArchiveWithFormat. The low bits keep
 * the 7-Zip handler flags unchanged.
 */
#define HZ_FORMAT_FLAG_AUTO_OPEN 0x80000000u

/*
 * Credential failure: password missing, wrong, or a password prompt was cancelled.
 * Kept distinct from E_ACCESSDENIED (which is also a normal filesystem ACL error)
 * so hosts can classify password failures without matching English error text.
 * Added as a new HRESULT value only; existing signatures and ABI version are unchanged.
 */
#define HZ_E_CREDENTIAL_FAILURE ((int32_t)0x8007052EL) /* HRESULT_FROM_WIN32(ERROR_WRONG_PASSWORD) */

/*
 * Extraction refused by the default A3 safety policy (single file > 4 GiB,
 * total output > 10 GiB, compression ratio > 100:1 with output >= 64 MiB, or
 * more than 20,000 zero-byte/unknown-size entries). Callers may confirm with
 * the user and retry after HZ_SetExtractAllowLarge(archive, 1); disk-space
 * budget, actual-write hard cap, item limits and Worker memory limits still
 * apply.
 */
#define HZ_E_EXTRACT_POLICY_LIMIT ((int32_t)0x8004F001)

typedef struct HZ_Engine  HZ_Engine;
typedef struct HZ_Archive HZ_Archive;

/*
 * Progress callback. Return value is reserved and currently ignored.
 * currentPath is NULL or a human-readable path being processed.
 * packedBytes is currently 0 (reserved for a future compressed-byte metric).
 */
typedef int32_t (__stdcall *HZ_ProgressCallback)(
    void* userData,
    uint64_t completed,
    uint64_t total,
    const wchar_t* currentPath,
    uint64_t packedBytes);

/*
 * Password callback. Return 1 after writing a NUL-terminated password into
 * outPassword, or 0 to cancel. maxChars includes the trailing NUL.
 */
typedef int32_t (__stdcall *HZ_PasswordCallback)(
    void* userData,
    wchar_t* outPassword,
    uint32_t maxChars);

typedef enum HZ_OverwriteAction {
    HZ_OW_CANCEL        = 0,
    HZ_OW_OVERWRITE     = 1,
    HZ_OW_SKIP          = 2,
    HZ_OW_RENAME        = 3,
    HZ_OW_OVERWRITE_ALL = 4,
    HZ_OW_SKIP_ALL      = 5
} HZ_OverwriteAction;

typedef enum HZ_HashAlgorithm {
    HZ_HASH_CRC32  = 1,
    HZ_HASH_CRC64  = 2,
    HZ_HASH_SHA1   = 3,
    HZ_HASH_SHA256 = 4
} HZ_HashAlgorithm;

/*
 * Overwrite callback, invoked only when the destination file already exists.
 * existTimeUtc/newTimeUtc are Windows FILETIME values (100 ns since 1601 UTC).
 * For HZ_OW_RENAME, write the full destination path into outRenamePath.
 * maxRenameChars includes the trailing NUL.
 */
typedef int32_t (__stdcall *HZ_OverwriteCallback)(
    void* userData,
    const wchar_t* destPath,
    uint64_t existSize,
    int64_t existTimeUtc,
    uint64_t newSize,
    int64_t newTimeUtc,
    wchar_t* outRenamePath,
    uint32_t maxRenameChars);

/*
 * File-committed callback, used by HZ_ExtractArchiveEx. It is invoked once
 * for every regular file only after the temporary output has been
 * successfully promoted to its final name by a handle-relative rename
 * (FILE_RENAME_INFO::RootDirectory = guarded parent directory handle).
 * Directories,
 * skipped items, failed items and cancelled items are never reported, and
 * temporary paths are never reported. finalPath is the committed destination
 * (including an overwrite-callback RENAME destination) and is valid only for
 * the duration of the callback. The callback runs without engine locks held;
 * exceptions escaping it are caught and ignored by the engine.
 */
typedef void (__stdcall *HZ_FileCommittedCallback)(
    void* userData,
    const wchar_t* finalPath);

/*
 * Cancellation/pause flags are optional. A non-NULL pointer must remain valid
 * for the duration of the call. Non-zero cancelFlag requests E_ABORT;
 * non-zero pauseFlag suspends the worker while it remains non-zero.
 */
typedef struct HZ_Control {
    volatile int32_t* cancelFlag;
    volatile int32_t* pauseFlag;
} HZ_Control;

typedef struct HZ_FormatInfo {
    uint32_t index;
    int32_t  canUpdate;
    uint32_t flags;
    wchar_t  name[64];
    wchar_t  extension[512];
} HZ_FormatInfo;

typedef struct HZ_MethodInfo {
    uint32_t index;
    int32_t  hasEncoder;
    wchar_t  name[64];
} HZ_MethodInfo;

typedef struct HZ_EntryInfo {
    uint32_t index;
    int32_t  isDir;
    int32_t  isEncrypted;
    int32_t  crcDefined;
    uint32_t attrib;
    uint32_t crc32;
    uint64_t size;
    uint64_t packedSize;
    int64_t  mtimeUtcFileTime;
    const wchar_t* relPath; /* borrowed; valid until next archive call/close */
    uint32_t relPathChars;
} HZ_EntryInfo;

/* ---------------- Lifecycle and capability discovery ---------------- */

HZ_API uint32_t HZ_GetAbiVersion(void);

HZ_API int32_t HZ_CreateEngine(
    const wchar_t* sevenZipDllPath,
    const wchar_t* officialSevenZipDllPath,
    HZ_Engine** outEngine);

/*
 * Releases the caller's engine reference. Existing HZ_Archive objects keep the
 * underlying 7z.dll loaded until they are closed.
 */
HZ_API void HZ_DestroyEngine(HZ_Engine* engine);

HZ_API int32_t HZ_GetFormatCount(HZ_Engine* engine, uint32_t* outCount);
HZ_API int32_t HZ_GetFormatInfo(
    HZ_Engine* engine, uint32_t index, HZ_FormatInfo* outInfo);

HZ_API int32_t HZ_GetMethodCount(HZ_Engine* engine, uint32_t* outCount);
HZ_API int32_t HZ_GetMethodInfo(
    HZ_Engine* engine, uint32_t index, HZ_MethodInfo* outInfo);

/*
 * Returns the required message length in wchar_t (excluding NUL). If buf is
 * non-NULL and maxChars > 0, writes a truncated NUL-terminated message.
 */
HZ_API uint32_t HZ_GetLastErrorMessage(
    HZ_Engine* engine, wchar_t* buf, uint32_t maxChars);

/* Thread-local startup error for a failed HZ_CreateEngine call. */
HZ_API uint32_t HZ_GetStartupError(wchar_t* buf, uint32_t maxChars);

/* ---------------- Open / enumerate ---------------- */

/*
 * Opens an archive by file path using automatic content detection. Only
 * handlers marked HZ_FORMAT_FLAG_AUTO_OPEN participate in extension, signature
 * and IsArc probing. Executable/firmware/filesystem/document/multimedia
 * parsers require HZ_OpenArchiveWithFormat. For archives with encrypted
 * headers, pwdCb is invoked during Open; otherwise it can be NULL here and
 * supplied to HZ_ExtractArchive. userData is passed to pwdCb.
 * When extension, magic-signature and IsArc probing all fail, a PE image is
 * additionally checked for an embedded 7z signature within the first 1 MiB
 * (SFX archives built from a PE stub + 7z payload). Plain PE files without a
 * valid embedded 7z archive are never selected as 7z by this fallback.
 */
HZ_API int32_t HZ_OpenArchive(
    HZ_Engine* engine,
    const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb,
    void* userData,
    HZ_Archive** outArchive);

/*
 * Explicit opt-in open. formatName is matched case-insensitively against the
 * 65-handler capability table (for example L"PE", L"ELF", L"Nsis", L"Chm",
 * L"Compound" or L"7z") and bypasses the automatic-probing allowlist. Only
 * the named handler is attempted; there is no fallback to another format.
 * An unknown formatName fails with ERROR_NOT_FOUND; null/empty returns
 * E_INVALIDARG. All existing
 * HZ_OpenArchive behavior remains unchanged for automatic opens. ABI version
 * stays 3 because this is an additive export.
 */
HZ_API int32_t HZ_OpenArchiveWithFormat(
    HZ_Engine* engine,
    const wchar_t* archivePath,
    HZ_PasswordCallback pwdCb,
    void* userData,
    const wchar_t* formatName,
    HZ_Archive** outArchive);

/*
 * Overrides the code page used to decode legacy ZIP entry names that do not carry
 * the UTF-8 flag (0x0800) and have no valid Info-ZIP Unicode Path (0x7075) extra
 * field. Must be called after HZ_OpenArchive succeeded and before reading entry
 * paths (HZ_GetItemInfo / HZ_HasSingleTopLevelItem) or extracting. It applies to
 * the already-open handler and never reopens or modifies the archive file.
 *
 * codePage == 0 is a no-op that keeps 7-Zip's default automatic heuristic and is
 * never forwarded to the handler (forwarding cp=0 would force CP_ACP).
 * Supported non-zero Windows code pages: 437, 932, 936, 949, 950, 1252, 65001.
 * Entries with the UTF-8 flag or a valid Info-ZIP Unicode Path keep their own
 * encoding regardless of codePage.
 *
 * Returns S_OK on success; E_NOTIMPL for non-ZIP formats or a handler without
 * ISetProperties; E_INVALIDARG for a null archive or unsupported/unavailable
 * code page. On failure the archive stays open and usable.
 */
HZ_API int32_t HZ_SetArchiveCodePage(HZ_Archive* archive, uint32_t codePage);

/*
 * Sets whether the next HZ_ExtractArchive(Ex) call on this archive may bypass
 * the default A3 extraction policy limits. 0 = enforce defaults (initial state),
 * non-zero = allow large extraction (policy limits only; all hard limits remain).
 * The value is stored on the open archive handle; Core sets it before every call.
 * HZ_ExtractArchiveVerifyData and testOnly passes ignore this policy.
 */
HZ_API int32_t HZ_SetExtractAllowLarge(HZ_Archive* archive, int32_t allowLarge);

HZ_API int32_t HZ_GetItemCount(HZ_Archive* archive, uint32_t* outCount);

HZ_API int32_t HZ_GetItemInfo(
    HZ_Archive* archive, uint32_t index, HZ_EntryInfo* outInfo);

/*
 * Sets *outSingle to 1 when all non-empty entry paths share exactly one
 * top-level name and at least one nested entry exists (single folder), or 0
 * otherwise. This only scans path properties; it never decompresses data.
 */
HZ_API int32_t HZ_HasSingleTopLevelItem(
    HZ_Archive* archive, int32_t* outSingle);

/* Returns the detected handler name (e.g. "7z", "zip", "Brotli"). */
HZ_API uint32_t HZ_GetArchiveFormatName(
    HZ_Archive* archive, wchar_t* buf, uint32_t maxChars);

/*
 * Returns "official" or "zs" for the backend that owns the opened archive.
 * The backends are both mandatory; this diagnostic is used by routing tests.
 */
HZ_API uint32_t HZ_GetArchiveBackendName(
    HZ_Archive* archive, wchar_t* buf, uint32_t maxChars);

/*
 * Diagnostic for routing tests: number of handler-open attempts made on a backend
 * (0 = ZS, non-zero = official). A failed LZX-capable format open must still report zero ZS attempts.
 */
HZ_API uint64_t HZ_GetBackendAttemptCount(HZ_Engine* engine, int32_t official);

/*
 * Sets *outEncrypted to 1 if opening the archive required a password
 * (e.g. 7z with encrypted headers), or 0 otherwise.
 */
HZ_API int32_t HZ_GetArchiveHeadersEncrypted(
    HZ_Archive* archive, int32_t* outEncrypted);

HZ_API void HZ_CloseArchive(HZ_Archive* archive);

/* ---------------- Extract / test ---------------- */

/*
 * Extracts or tests selected items.
 *   indices/indexCount : NULL/0 means all items; otherwise sorted internally.
 *   destDir            : ignored when testOnly != 0.
 *   stripSingleTopFolder: when non-zero and the archive is a single-folder
 *                         tree, removes that leading folder from outputs.
 *   overwriteCb        : NULL means overwrite existing files silently.
 * Default extraction never writes outside destDir. Unsafe entry paths
 * (absolute, drive, ADS, wildcard, Windows reserved device name, trailing
 * dot/space, or containing '..') are rejected in extract AND test/validation
 * mode. The destination is opened component by component from the volume or
 * UNC share root as directory handles; every component is checked to be a
 * plain directory, so existing junctions/symlinks below destDir are rejected.
 * All extraction I/O is handle-relative and never re-parses a path: each file
 * is created as a unique sibling temporary file (exclusive create, 128-bit
 * random name component) relative to its guarded parent directory handle and
 * promoted to its final leaf name relative to that same handle only after
 * 7-Zip reports a verified item. Because the kernel resolves relative to the
 * opened directory object, a guarded directory that is converted in place to
 * a junction (FSCTL_SET_REPARSE_POINT) after it was opened cannot redirect
 * the create or the rename; the operation fails and nothing is written
 * outside. Failed/cancelled items are cleaned up through their file handle,
 * and directory metadata is written through the held directory handle. A
 * decode error or cancellation leaves a pre-existing target intact and
 * removes the temp file. An explicit overwrite-callback RENAME path is
 * caller-selected and may point outside destDir; its parent chain is guarded
 * with the same rules before use.
 *
 * Overwrite authorization: an existing destination is replaced only when it
 * existed at the existence check AND an overwrite was actually chosen for it
 * (overwriteCb returned OVERWRITE/OVERWRITE_ALL, or overwriteCb is NULL and the
 * documented default "overwrite existing files" applies). A target that did
 * not exist at the check, a RENAME destination, SKIP/SKIP_ALL and CANCEL never
 * authorize a replace: if a file appears at that name before commit, the
 * non-replacing promote fails, the file is preserved and extraction reports an
 * error (ERROR_FILE_EXISTS when the new destination is a complete file). An
 * authorized overwrite of a read-only target clears only the READONLY bit on
 * that target through a handle-relative, no-follow open and then replaces it
 * (the new item's metadata is applied afterwards). The RENAME destination leaf
 * must be a valid Windows file name (no reserved device name, trailing dot or
 * space, ADS colon, wildcard or control character).
 *
 * Metadata: for regular files the archived Attrib (ReadOnly/Hidden/System/
 * Archive/NotContentIndexed), CreationTime, LastAccessTime and LastWriteTime
 * are restored after the file is committed. Directories are restored after
 * all items have been processed, deepest first, so child creation cannot
 * overwrite a directory timestamp. Reparse-point attribute bits are never
 * copied from archive metadata.
 *
 * TAR link entries are materialized as real links through guarded, handle-
 * relative creation. Symbolic-link targets are lexically confined to destDir
 * and must resolve through plain directories to an existing plain file or
 * directory; pre-existing symlinks/junctions are rejected, while chains of
 * symlinks created by this extraction are followed through their recorded
 * targets. Hard links may only target regular files committed by the same
 * extraction. Test-only mode validates the lexical link-target rules, but
 * cannot validate target existence or ownership without extracting. Alternate
 * data streams and ACLs (NtSecurity) are not restored (Zone.Identifier is
 * propagated best-effort by the host callback).
 */
HZ_API int32_t HZ_ExtractArchive(
    HZ_Archive* archive,
    const uint32_t* indices,
    uint32_t indexCount,
    const wchar_t* destDir,
    int32_t testOnly,
    int32_t stripSingleTopFolder,
    const HZ_Control* control,
    HZ_ProgressCallback progressCb,
    HZ_PasswordCallback pwdCb,
    HZ_OverwriteCallback overwriteCb,
    void* userData);

/*
 * Extended extraction entry point. Same as HZ_ExtractArchive with an
 * additional file-committed callback; fileUserData is passed to it.
 * HZ_ExtractArchive(archive, ..., userData) is exactly equivalent to
 * HZ_ExtractArchiveEx(archive, ..., userData, NULL, NULL).
 */
HZ_API int32_t HZ_ExtractArchiveEx(
    HZ_Archive* archive,
    const uint32_t* indices,
    uint32_t indexCount,
    const wchar_t* destDir,
    int32_t testOnly,
    int32_t stripSingleTopFolder,
    const HZ_Control* control,
    HZ_ProgressCallback progressCb,
    HZ_PasswordCallback pwdCb,
    HZ_OverwriteCallback overwriteCb,
    void* userData,
    HZ_FileCommittedCallback fileCommittedCb,
    void* fileUserData);

/* ---------------- Create ---------------- */

/*
 * Creates a new archive, or appends new inputs to an existing 7z/zip archive.
 * inputPaths are files/directories; each is stored under its own base name,
 * directories recursively with '/' separators.
 *
 * Output I/O is handle-relative, matching extraction: the output directory is
 * opened component by component from the volume/UNC share root as verified
 * directory handles (existing junctions/symlinks are rejected), and every
 * creation path (plain new, overwrite=1, append=1 and volume= staging) writes
 * a unique sibling temporary file created relative to that guarded parent
 * handle. The final name is published only after the handler completed
 * successfully, by a handle-relative rename (FILE_RENAME_INFO::RootDirectory)
 * whose target parent must be the staged file's own parent; a parent converted
 * to a junction mid-operation makes the operation fail instead of redirecting
 * it. Failed or cancelled creates remove their temporary file through its open
 * file handle. A plain new archive is published without replacing an existing
 * file, so a target that appears concurrently is never overwritten; only
 * overwrite=1/append=1 of an archive that existed when the update lock was
 * taken use a replacing publish, and an explicit overwrite of a read-only
 * target clears only its READONLY bit through a handle-relative, no-follow
 * open before retrying. volume= keeps its split-into-volumes semantics with
 * temporary volumes created and published relative to the same parent handle.
 * The full ancestor chain remains pinned and reparse-point checks remain in
 * place as defense in depth.
 *
 * Cross-process serialization: append=1 and overwrite=1 of an EXISTING archive
 * take an exclusive sidecar lock ".hz-lock-<24 hex>.tmp" (a fixed-length hash of
 * the folded archive leaf name, so 255-character leaf names still work) in the
 * archive's directory, opened relative to the guarded parent directory handle,
 * before the old archive is read/replaced, and hold it until the replacement is
 * published (or the call fails). Another updater of the same archive fails
 * immediately with ERROR_SHARING_VIOLATION (0x80070020) and a message naming
 * the lock; it must be retried. The lock is a DELETE_ON_CLOSE handle, so it is
 * released and removed by the OS when the process exits for any reason. A
 * target that does not exist is not locked: plain creation (also overwrite=1
 * on a missing target) publishes without replacing and never leaves a lock
 * file behind. HZ_DeleteArchiveItems(Ex) and HZ_RenameArchiveItem(Ex) take the
 * same lock for their whole read-modify-write-publish cycle.
 *
 * formatName: archive handler name, e.g. "7z", "zip", "tar" (case-insensitive).
 * optionsKv : optional ';' or newline separated key=value list:
 *               level=0..22 | method=ZSTD|LZMA2|Deflate|... | threads=1..256
 *               solid=0|1|on|off|[e][Nf][N{b|k|m|g|t}] (7z) | dict=16m (7z method dictionary)
 *               overwrite=1  atomic replace of an existing output archive
 *               append=1     copy all existing entries and add new inputs
 *                            (existing 7z/zip only; encrypted archives require
 *                            the correct password; duplicate archive paths
 *                            are rejected; original preserved on failure).
 *                            For he=on 7z archives header encryption is always
 *                            preserved on append, even with raw=he=off.
 *                            The supplied password is verified (at Open for
 *                            header-encrypted archives, otherwise against every
 *                            existing encrypted item) before anything is
 *                            written; a wrong password fails with
 *                            E_ACCESSDENIED and leaves the archive unchanged.
 *                            Appending with a non-empty password, with
 *                            encryptHeaders=1 (or a raw he=on) to an archive
 *                            that still contains unencrypted data items is
 *                            rejected with E_NOTIMPL: 7-Zip would copy the old
 *                            plaintext streams and only encrypt new data or
 *                            headers. Create a new encrypted archive instead.
 *                            PE/SFX containers (a PE stub followed by an
 *                            embedded 7z payload opened through the SFX
 *                            fallback) are read-only: append fails with
 *                            E_NOTIMPL without touching the file, because
 *                            rewriting the 7z payload would discard the PE
 *                            stub. The classification is content-based (PE
 *                            image prefix + 7z payload), so renaming a SFX
 *                            file to ".7z" does not make it writable.
 *               volume=16k|64m|1g
 *                            split the new archive into raw volumes named
 *                            output.001, output.002, ...; cannot be combined
 *                            with append/overwrite. Opening the ".001" path
 *                            transparently reads all consecutive volumes.
 *                            Volumes are first written to random temporary
 *                            leaves relative to the guarded parent directory
 *                            handle and only then published by handle-relative
 *                            non-replacing renames: output.002..N first,
 *                            output.001 last. A failure (or a killed process)
 *                            therefore never leaves a partial final-named
 *                            volume; any publish conflict removes the volumes
 *                            published by this call and all temporary volumes
 *                            through their open handles.
 *                            Existing multi-volume sets cannot be modified by
 *                            this ABI; extract or recreate them instead.
 *             Unknown keys are rejected to avoid silent misconfiguration.
 *             snl/snh/sns/snt are NOT accepted here (rejected with
 *             E_NOTIMPL); they are not forwarded to the handler. raw= is an
 *             expert escape hatch that forwards arbitrary key=value tokens to
 *             the 7-Zip handler without validation.
 * password  : NULL/empty means unencrypted. Maximum length is 4096 wchar_t
 *             characters (NUL not included; callback buffers are 4097
 *             wchar_t); longer passwords are rejected with E_INVALIDARG
 *             instead of being truncated on reopen.
 * encryptHeaders: non-zero only supported for 7z with a non-empty password.
 *             Password-protected 7z/zip archives can be appended, renamed and
 *             deleted when the correct password is supplied. Omitting or
 *             mistyping the password on an archive with encrypted items fails
 *             with E_ACCESSDENIED and leaves the archive bytes unchanged.
 */
HZ_API int32_t HZ_CreateOrUpdateArchive(
    HZ_Engine* engine,
    const wchar_t* const* inputPaths,
    uint32_t inputCount,
    const wchar_t* outputArchivePath,
    const wchar_t* formatName,
    const wchar_t* optionsKv,
    const wchar_t* password,
    int32_t encryptHeaders,
    const HZ_Control* control,
    HZ_ProgressCallback progressCb,
    void* userData);

/*
 * Removes selected entry indices from an existing 7z/zip archive using a
 * temporary rewrite created relative to the archive's guarded parent directory
 * handle and published by a handle-relative replacing rename. Original archive
 * is preserved on any failure; an explicit replace of a read-only archive
 * clears only its READONLY bit handle-relatively. Compatibility entry point:
 * encrypted archives need the Ex variant below. Multi-volume ".001" sets and
 * out-of-range indices are rejected. The update holds
 * ".hz-lock-<24 hex>.tmp" (see HZ_CreateOrUpdateArchive); a concurrent updater
 * fails with ERROR_SHARING_VIOLATION.
 */
HZ_API int32_t HZ_DeleteArchiveItems(
    HZ_Engine* engine,
    const wchar_t* archivePath,
    const uint32_t* indices,
    uint32_t indexCount,
    const HZ_Control* control,
    HZ_ProgressCallback progressCb,
    void* userData);

/*
 * Renames one entry (or directory prefix) inside an existing 7z/zip archive
 * using a temporary rewrite created relative to the archive's guarded parent
 * directory handle and published by a handle-relative replacing rename. Rejects
 * empty names, '..', absolute paths, ADS colons, wildcards, trailing
 * dots/spaces, Windows reserved device names, duplicates, file/directory tree
 * conflicts in the resulting path set, and multi-volume ".001" sets. Path
 * rules are shared with extraction, so a rename cannot produce an entry that
 * extraction would reject. Original archive is preserved on any failure; an
 * explicit replace of a read-only archive clears only its READONLY bit
 * handle-relatively. Holds ".hz-lock-<24 hex>.tmp" for the whole update; a
 * concurrent updater fails with ERROR_SHARING_VIOLATION.
 * Compatibility entry point: encrypted archives need the Ex variant below.
 */
HZ_API int32_t HZ_RenameArchiveItem(
    HZ_Engine* engine,
    const wchar_t* archivePath,
    uint32_t index,
    const wchar_t* newRelPath,
    const HZ_Control* control,
    HZ_ProgressCallback progressCb,
    void* userData);

/*
 * Removes selected entry indices from an existing 7z/zip archive using a
 * temporary rewrite created relative to the archive's guarded parent directory
 * handle and published by a handle-relative replacing rename. Original archive
 * is preserved on any failure; an explicit replace of a read-only archive
 * clears only its READONLY bit handle-relatively. Multi-volume ".001" sets are
 * rejected. Holds ".hz-lock-<24 hex>.tmp" for the whole
 * read-modify-write-publish cycle; a concurrent updater of the same archive
 * fails with ERROR_SHARING_VIOLATION.
 * PE/SFX containers opened through the SFX fallback are rejected with
 * E_NOTIMPL (a rewrite would drop the PE stub); the file is left unchanged.
 * encryptHeaders: -1 preserves existing header encryption, 0 off, 1 on.
 *             Mode 1 requires a non-empty password and applies only when the
 *             archive is already encrypted. Converting an entirely unencrypted
 *             archive to an encrypted one by update is rejected with E_NOTIMPL
 *             (7-Zip would otherwise copy plain compressed streams and only
 *             encrypt headers); create a new encrypted archive instead.
 */
HZ_API int32_t HZ_DeleteArchiveItemsEx(
    HZ_Engine* engine,
    const wchar_t* archivePath,
    const uint32_t* indices,
    uint32_t indexCount,
    const wchar_t* password,
    int32_t encryptHeaders,
    const HZ_Control* control,
    HZ_ProgressCallback progressCb,
    void* userData);

/*
 * Renames one entry (or directory prefix) inside an existing 7z/zip archive
 * using a temporary rewrite created relative to the archive's guarded parent
 * directory handle and published by a handle-relative replacing rename. Rejects
 * empty names, '..', absolute paths, ADS colons, wildcards, trailing
 * dots/spaces, Windows reserved device names, self-descendant directory moves,
 * duplicates, and file/directory tree conflicts in the resulting path set
 * (path rules are shared with extraction). Multi-volume ".001" sets are
 * rejected. Original archive is preserved on any failure; an explicit replace
 * of a read-only archive clears only its READONLY bit handle-relatively.
 * Holds ".hz-lock-<24 hex>.tmp" for the whole update; a concurrent updater
 * fails with ERROR_SHARING_VIOLATION.
 * encryptHeaders has the same tri-state
 * behavior and plain-to-encrypted restriction as HZ_DeleteArchiveItemsEx.
 * PE/SFX containers opened through the SFX fallback are rejected with
 * E_NOTIMPL (a rewrite would drop the PE stub); the file is left unchanged.
 */
HZ_API int32_t HZ_RenameArchiveItemEx(
    HZ_Engine* engine,
    const wchar_t* archivePath,
    uint32_t index,
    const wchar_t* newRelPath,
    const wchar_t* password,
    int32_t encryptHeaders,
    const HZ_Control* control,
    HZ_ProgressCallback progressCb,
    void* userData);

/*
 * Streaming file hash implemented inside the native engine.
 * outHex receives lowercase hexadecimal and must hold at least
 * 9 / 17 / 41 / 65 wchar_t respectively (trailing NUL included).
 */
HZ_API int32_t HZ_ComputeFileHash(
    HZ_Engine* engine,
    const wchar_t* filePath,
    HZ_HashAlgorithm algorithm,
    wchar_t* outHex,
    uint32_t maxChars);

#ifdef __cplusplus
}
#endif
