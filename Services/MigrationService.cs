using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using DevClean.Models;
using DevClean.Utilities;

namespace DevClean.Services;

public sealed class MigrationService
{
    public sealed record FileStamp(string Path, long Length, string Hash);
    public sealed record Snapshot(string[] Directories, FileStamp[] Files, Dictionary<string, string> Access);
    public sealed class Journal
    {
        public string Id { get; set; } = "";
        public string Source { get; set; } = "";
        public string Target { get; set; } = "";
        public string Phase { get; set; } = "Copying";
        public Snapshot? Original { get; set; }
        public Snapshot? Restoring { get; set; }
    }

    private readonly IReadOnlyList<MigrationDefinition> _definitions;
    private readonly string _journalRoot;
    private readonly bool _testMode;
    public string TargetRoot { get; }
    internal Action<string>? Checkpoint { get; set; }

    public MigrationService() : this(MigrationCatalog.Create(),
        Path.Combine(@"D:\DevCleanData", Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile))),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DevClean", "migrations"), false) { }

    internal MigrationService(IReadOnlyList<MigrationDefinition> definitions, string targetRoot, string journalRoot, bool testMode)
    {
        _definitions = definitions;
        TargetRoot = Path.GetFullPath(targetRoot);
        _journalRoot = Path.GetFullPath(journalRoot);
        _testMode = testMode;
    }

    public IReadOnlyList<MigrationItem> Inspect()
    {
        return _definitions.Select(definition =>
        {
            var item = new MigrationItem { Definition = definition, Target = Target(definition) };
            try
            {
                Journal? journal = Read(definition);
                bool sourceExists = Directory.Exists(definition.Source);
                bool linked = DirectoryJunction.PointsTo(definition.Source, item.Target);
                if (journal is not null)
                {
                    bool restored = journal.Phase is "Restored" or "ReleasingRestoredBackup";
                    item.CanRestore = !restored;
                    item.CanRelease = journal.Original is not null && Directory.Exists(Backup(definition)) && (linked || restored);
                    item.SizeBytes = PathResolver.GetSize(linked ? item.Target : definition.Source);
                    item.Status = restored ? "已恢复原位置，旧备份待释放" : linked
                        ? Directory.Exists(Backup(definition)) ? "已切换到 D 盘；确认正常后释放 C 盘原备份" : "已迁移到 D 盘，可恢复"
                        : "迁移未完成，点击恢复 / 撤销；现有数据保留";
                }
                else if (!sourceExists) item.Status = "未检测到目录";
                else if (PathResolver.HasReparsePointInPath(definition.Source)) item.Status = "目录已链接到其他位置，不重复迁移";
                else
                {
                    item.SizeBytes = PathResolver.GetSize(definition.Source);
                    string? reason = GetBlockingReason(definition);
                    item.CanMigrate = reason is null;
                    item.Status = reason ?? "可迁移；切换后保留 C 盘原备份供确认";
                }
            }
            catch (Exception ex) { item.Status = "无法处理：" + ex.Message; }
            return item;
        }).ToArray();
    }

    public Task<string> MigrateAsync(MigrationDefinition definition, IProgress<string>? progress = null,
        CancellationToken token = default) => Task.Run(async () =>
    {
        using var operationLock = Lock();
        ValidateDefinition(definition);
        EnsureIdle(definition);
        if (Read(definition) is not null) throw new IOException("存在迁移记录，请先恢复或撤销未完成的操作。");
        string source = definition.Source, target = Target(definition), backup = Backup(definition);
        RequirePlainDirectory(source);
        if (Exists(target) || Exists(backup) || Exists(RestoreCopy(definition)))
            throw new IOException("目标目录或备份目录已存在，不会合并或覆盖。请先检查目录。");
        RequireTargetDrive();
        EnsureSpace(target, PathResolver.GetSize(source));
        var journal = new Journal { Id = definition.Id, Source = source, Target = target };
        Save(journal);
        try
        {
            progress?.Report("正在复制到 D 盘（保留文件权限与时间）…");
            await CopyAsync(source, target, token);
            progress?.Report("正在逐文件校验内容，请保持相关应用关闭…");
            Snapshot original = Capture(source, token);
            RequireEqual(original, Capture(target, token));
            journal.Original = original;
            journal.Phase = "Copied";
            Save(journal);
            Checkpoint?.Invoke("Copied");
            EnsureIdle(definition);
            RequirePlainDirectory(source);
            Directory.Move(source, backup);
            journal.Phase = "SourceRenamed";
            Save(journal);
            Checkpoint?.Invoke("SourceRenamed");
            RequireEqual(original, Capture(backup, token));
            DirectoryJunction.Create(source, target);
            if (!DirectoryJunction.PointsTo(source, target)) throw new IOException("兼容路径验证失败。");
            journal.Phase = "Linked";
            Save(journal);
            AppLog.Write($"MIGRATION linked id={definition.Id} source={source} target={target} backup={backup}");
            return "已切换到 D 盘。请检查工具是否正常，再点击“释放原备份”回收 C 盘空间。";
        }
        catch
        {
            // Before the link is installed the original directory remains recoverable in place.
            if (!Exists(source) && Directory.Exists(backup)) Directory.Move(backup, source);
            AppLog.Write($"MIGRATION interrupted id={definition.Id}; journal and copies retained");
            throw;
        }
    }, token);

    public Task<string> ReleaseBackupAsync(MigrationDefinition definition, IProgress<string>? progress = null,
        CancellationToken token = default) => Task.Run(() =>
    {
        using var operationLock = Lock();
        ValidateDefinition(definition);
        EnsureIdle(definition);
        Journal journal = Read(definition) ?? throw new IOException("没有可释放的迁移备份。");
        bool restored = journal.Phase is "Restored" or "ReleasingRestoredBackup";
        if (restored) RequirePlainDirectory(definition.Source);
        else RequireManagedLink(definition);
        if (journal.Original is null) throw new IOException("缺少原备份校验记录，不能删除。");
        progress?.Report("正在校验 C 盘原备份，确认没有未迁移的新内容…");
        Snapshot current = Capture(Backup(definition), token);
        bool partial = journal.Phase is "ReleasingBackup" or "ReleasingRestoredBackup";
        if (partial) RequireSubset(current, journal.Original);
        else RequireEqual(journal.Original, current);
        journal.Phase = restored ? "ReleasingRestoredBackup" : "ReleasingBackup";
        Save(journal);
        Checkpoint?.Invoke("BackupReleaseStarted");
        progress?.Report("正在释放已验证的原备份…");
        DeleteBackup(Backup(definition), token);
        journal.Phase = restored ? "Restored" : "Migrated";
        Save(journal);
        AppLog.Write($"MIGRATION backup released id={definition.Id}");
        if (restored) return FinishRestore(definition);
        return "C 盘原备份已释放。原路径继续访问 D 盘数据，仍可恢复到 C 盘。";
    }, token);

    public Task<string> RestoreAsync(MigrationDefinition definition, IProgress<string>? progress = null,
        CancellationToken token = default) => Task.Run(async () =>
    {
        using var operationLock = Lock();
        ValidateDefinition(definition);
        EnsureIdle(definition);
        Journal journal = Read(definition) ?? throw new IOException("没有可恢复的迁移记录。");
        string source = definition.Source, target = Target(definition), backup = Backup(definition), staging = RestoreCopy(definition);

        if (!Exists(source) && Directory.Exists(backup) && journal.Restoring is null)
        {
            RequirePlainDirectory(backup);
            Directory.Move(backup, source);
        }
        if (!Exists(source) && journal.Restoring is not null)
        {
            RequirePlainDirectory(target);
            DirectoryJunction.Create(source, target);
        }
        if (Directory.Exists(source) && !PathResolver.HasReparsePointInPath(source))
        {
            if (journal.Restoring is not null)
            {
                RequireEqual(journal.Restoring, Capture(source, token));
                journal.Phase = "Restored";
                Save(journal);
                if (Directory.Exists(backup)) return "原路径已恢复；旧备份仍保留，可检查后释放。";
            }
            else if (Exists(backup)) throw new IOException("原路径与备份同时存在，需人工核对，现有目录均已保留。");
            return FinishRestore(definition);
        }
        RequireManagedLink(definition);
        progress?.Report("正在校验 D 盘当前数据…");
        Snapshot latest = Capture(target, token);
        journal.Restoring = latest;
        journal.Phase = "Restoring";
        Save(journal);
        Checkpoint?.Invoke("RestoreCopyStarted");

        // Reuse an unchanged original backup without requiring a second full copy on C:.
        if (!Exists(staging) && Directory.Exists(backup) && Matches(latest, Capture(backup, token)))
            Directory.Move(backup, staging);
        if (!Exists(staging) || !Matches(latest, Capture(staging, token)))
        {
            EnsureSpace(source, latest.Files.Sum(f => f.Length));
            progress?.Report("正在把 D 盘当前数据复制回 C 盘…");
            await CopyAsync(target, staging, token);
        }
        progress?.Report("正在校验恢复副本…");
        RequireEqual(latest, Capture(staging, token));
        RequireEqual(latest, Capture(target, token));
        EnsureIdle(definition);
        RequireManagedLink(definition);
        journal.Phase = "RestoreSwitch";
        Save(journal);
        Directory.Delete(source, false); // Exact managed junction only; never its target.
        try { Checkpoint?.Invoke("RestoreUnlinked"); Directory.Move(staging, source); }
        catch
        {
            if (!Exists(source)) DirectoryJunction.Create(source, target);
            throw;
        }
        journal.Phase = "Restored";
        Save(journal);
        AppLog.Write($"MIGRATION restored id={definition.Id}");
        if (Directory.Exists(backup)) return "已恢复 D 盘当前数据到原位置；旧备份仍保留，可检查后释放。";
        return FinishRestore(definition);
    }, token);

    private string FinishRestore(MigrationDefinition definition)
    {
        RequirePlainDirectory(definition.Source);
        string? archive = null;
        if (Directory.Exists(Target(definition)))
        {
            RequirePlainDirectory(Target(definition));
            archive = Target(definition) + ".retained-" + Guid.NewGuid().ToString("N");
            Directory.Move(Target(definition), archive);
        }
        File.Delete(JournalPath(definition));
        return archive is null ? "原目录已恢复，迁移记录已撤销。" : "原目录已恢复。D 盘副本保留在：\n" + archive;
    }

    private string? GetBlockingReason(MigrationDefinition definition)
    {
        try
        {
            ValidateDefinition(definition);
            RequireTargetDrive();
            EnsureIdle(definition);
            if (Exists(Target(definition)) || Exists(Backup(definition)) || Exists(RestoreCopy(definition)))
                return "已有目标或备份目录，不覆盖现有数据";
            EnsureSpace(Target(definition), PathResolver.GetSize(definition.Source));
            return null;
        }
        catch (Exception ex) { return ex.Message; }
    }

    private void ValidateDefinition(MigrationDefinition definition)
    {
        if (!_definitions.Any(d => d.Id == definition.Id && Same(d.Source, definition.Source)))
            throw new IOException("目录不在迁移白名单中。");
        string source = Path.GetFullPath(definition.Source).TrimEnd('\\');
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\');
        if (definition.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-') ||
            !source.StartsWith(profile + "\\", StringComparison.OrdinalIgnoreCase) ||
            source.Length <= profile.Length + 1 ||
            AppContext.BaseDirectory.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("不允许迁移用户根目录、系统目录或本程序所在目录。");
        if (!_testMode && !Same(Path.GetPathRoot(source)!, @"C:\"))
            throw new IOException("目录已不在 C 盘，无需迁移。");
        if (TargetRoot.StartsWith(source + "\\", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith(TargetRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("原目录与目标目录不能互相包含。");
    }

    private void RequireTargetDrive()
    {
        var drive = new DriveInfo(Path.GetPathRoot(TargetRoot)!);
        if (!drive.IsReady || drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS")
            throw new IOException("迁移目标需要可用的本地 NTFS 磁盘。");
        if (!_testMode && !Same(drive.RootDirectory.FullName, @"D:\")) throw new IOException("当前仅支持迁移到 D 盘。");
        if (PathResolver.HasReparsePointInPath(TargetRoot)) throw new IOException("D 盘目标路径含有链接，不能迁移。");
    }

    private static void EnsureSpace(string destination, long bytes)
    {
        var drive = new DriveInfo(Path.GetPathRoot(destination)!);
        if (drive.AvailableFreeSpace < bytes + 64L * 1024 * 1024) throw new IOException("目标磁盘可用空间不足（需额外预留 64 MB）。");
    }

    private static void EnsureIdle(MigrationDefinition definition)
    {
        var busy = new List<string>();
        foreach (string name in definition.Processes)
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                using (process) { if (!process.HasExited) busy.Add(name); }
            }
        }
        if (busy.Count > 0) throw new IOException("请先退出相关程序：" + string.Join("、", busy.Distinct()));
    }

    private static bool Exists(string path) => Path.Exists(path);
    private static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    private string Target(MigrationDefinition definition) => Path.Combine(TargetRoot, definition.Id);
    private static string Backup(MigrationDefinition definition) => definition.Source + ".devclean-backup";
    private static string RestoreCopy(MigrationDefinition definition) => definition.Source + ".devclean-restore";
    private string JournalPath(MigrationDefinition definition) => Path.Combine(_journalRoot, definition.Id + ".json");

    private FileStream Lock()
    {
        Directory.CreateDirectory(_journalRoot);
        if (PathResolver.HasReparsePointInPath(_journalRoot)) throw new IOException("迁移记录路径包含链接。");
        try { return new FileStream(Path.Combine(_journalRoot, "operation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new IOException("另一个迁移操作正在运行，请稍后重试。"); }
    }

    private Journal? Read(MigrationDefinition definition)
    {
        string path = JournalPath(definition);
        if (!File.Exists(path)) return null;
        if (PathResolver.HasReparsePointInPath(path)) throw new IOException("迁移记录不能是链接。");
        Journal journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(path)) ?? throw new IOException("迁移记录无法读取。");
        if (journal.Id != definition.Id || !Same(journal.Source, definition.Source) || !Same(journal.Target, Target(definition)))
            throw new IOException("迁移记录与目录不匹配，已停止操作。");
        return journal;
    }

    private void Save(Journal journal)
    {
        RequirePlainDirectory(_journalRoot);
        string path = Path.Combine(_journalRoot, journal.Id + ".json");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, journal);
            file.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, true);
    }

    private void RequireManagedLink(MigrationDefinition definition)
    {
        RequireTargetDrive();
        RequirePlainDirectory(Target(definition));
        if (!DirectoryJunction.PointsTo(definition.Source, Target(definition)))
            throw new IOException("原路径不再指向本应用记录的目标，已停止操作。");
    }

    private static void RequirePlainDirectory(string path)
    {
        if (!Directory.Exists(path) || PathResolver.HasReparsePointInPath(path)) throw new IOException("目录缺失或包含链接：" + path);
    }

    private static async Task CopyAsync(string source, string destination, CancellationToken token)
    {
        RequirePlainDirectory(source);
        if (PathResolver.HasReparsePointInPath(destination)) throw new IOException("目标路径含有链接。");
        // Reject links and inaccessible entries before starting Robocopy, rather than silently skipping data.
        ValidateTree(source);
        Directory.CreateDirectory(destination);
        ValidateTree(destination);
        CopyAccess(source, destination);
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "robocopy.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (string argument in new[] { source, destination, "/E", "/COPY:DAT", "/DCOPY:DAT", "/XJ", "/SL", "/R:0", "/W:0", "/NFL", "/NDL", "/NJH", "/NJS", "/NP" })
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("无法启动文件复制。");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException) { process.Kill(true); await process.WaitForExitAsync(); throw; }
        string details = (await output) + (await error);
        if (process.ExitCode >= 8) throw new IOException("文件复制失败，原目录保留。" + details.Trim());
        // Materialize inherited source permissions explicitly so D: cannot broaden access.
        var pending = new Stack<string>();
        pending.Push(source);
        while (pending.TryPop(out string? dir))
            foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("复制过程中出现链接，停止迁移。");
                string copied = Path.Combine(destination, Path.GetRelativePath(source, entry.FullName));
                CopyAccess(entry.FullName, copied);
                if (entry is DirectoryInfo sub) pending.Push(sub.FullName);
            }
    }

    private static void CopyAccess(string source, string destination)
    {
        if (Directory.Exists(source))
        {
            var access = new DirectoryInfo(source).GetAccessControl(AccessControlSections.Access);
            access.SetAccessRuleProtection(true, true);
            new DirectoryInfo(destination).SetAccessControl(access);
        }
        else
        {
            var access = new FileInfo(source).GetAccessControl(AccessControlSections.Access);
            access.SetAccessRuleProtection(true, true);
            new FileInfo(destination).SetAccessControl(access);
        }
    }

    internal static string AccessFingerprint(string path)
    {
        FileSystemSecurity access = Directory.Exists(path)
            ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access)
            : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
        if (!access.AreAccessRulesCanonical) throw new IOException("目录权限顺序不规范，不能安全复制。");
        return string.Join("|", access.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Select(r => $"{r.AccessControlType}:{r.IdentityReference.Value}:{(long)r.FileSystemRights}:{r.InheritanceFlags}:{r.PropagationFlags}")
            .Order(StringComparer.Ordinal));
    }

    private static void ValidateTree(string root)
    {
        RequirePlainDirectory(root);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? dir))
            foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Encrypted | FileAttributes.Offline)) != 0)
                    throw new IOException("目录含有链接、加密或离线文件，不能自动迁移：" + entry.FullName);
                if (entry is DirectoryInfo sub) pending.Push(sub.FullName);
            }
    }

    internal static Snapshot Capture(string root, CancellationToken token = default)
    {
        RequirePlainDirectory(root);
        var directories = new List<string>();
        var files = new List<FileStamp>();
        var access = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [""] = AccessFingerprint(root) };
        var pending = new Stack<string>();
        pending.Push(root);
        void Stamp(string relative, string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            files.Add(new(relative, stream.Length, Convert.ToHexString(SHA256.HashData(stream))));
        }
        foreach (string stream in FileStreams.NamedStreams(root)) Stamp(stream, root + stream);
        while (pending.TryPop(out string? dir))
            foreach (FileSystemInfo entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if ((entry.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Encrypted | FileAttributes.Offline)) != 0)
                    throw new IOException("文件校验遇到链接、加密或离线文件：" + entry.FullName);
                string relative = Path.GetRelativePath(root, entry.FullName);
                access[relative] = AccessFingerprint(entry.FullName);
                if (entry is DirectoryInfo sub) { directories.Add(relative); pending.Push(sub.FullName); }
                else
                {
                    DateTime timestamp = entry.LastWriteTimeUtc;
                    using var file = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
                    long length = file.Length;
                    string hash = Convert.ToHexString(SHA256.HashData(file));
                    entry.Refresh();
                    if (entry.LastWriteTimeUtc != timestamp || file.Length != length) throw new IOException("文件在校验时发生变化，请退出相关程序后重试。");
                    files.Add(new(relative, length, hash));
                }
                foreach (string stream in FileStreams.NamedStreams(entry.FullName)) Stamp(relative + stream, entry.FullName + stream);
            }
        return new(directories.Order(StringComparer.OrdinalIgnoreCase).ToArray(), files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray(), access);
    }

    private static bool Matches(Snapshot a, Snapshot b) => a.Access.Count == b.Access.Count &&
        a.Access.All(p => b.Access.TryGetValue(p.Key, out string? value) && p.Value == value) &&
        a.Directories.SequenceEqual(b.Directories, StringComparer.OrdinalIgnoreCase) &&
        a.Files.Length == b.Files.Length && a.Files.Zip(b.Files).All(p =>
            string.Equals(p.First.Path, p.Second.Path, StringComparison.OrdinalIgnoreCase) && p.First.Length == p.Second.Length && p.First.Hash == p.Second.Hash);

    private static void RequireEqual(Snapshot a, Snapshot b)
    {
        if (Matches(a, b)) return;
        string[] differences = a.Directories.Except(b.Directories, StringComparer.OrdinalIgnoreCase)
            .Concat(b.Directories.Except(a.Directories, StringComparer.OrdinalIgnoreCase))
            .Concat(a.Files.Except(b.Files).Select(f => f.Path))
            .Concat(b.Files.Except(a.Files).Select(f => f.Path)).Distinct().Take(4).ToArray();
        throw new IOException("文件内容、权限或目录结构校验不一致：" + string.Join("、", differences) + "。所有副本已保留，请勿删除原备份。");
    }

    private static void RequireSubset(Snapshot actual, Snapshot original)
    {
        var expectedFiles = original.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        if (actual.Access.Any(p => !original.Access.TryGetValue(p.Key, out string? access) || access != p.Value) ||
            actual.Directories.Except(original.Directories, StringComparer.OrdinalIgnoreCase).Any() ||
            actual.Files.Any(f => !expectedFiles.TryGetValue(f.Path, out var expected) || f.Length != expected.Length || f.Hash != expected.Hash))
            throw new IOException("原备份含有新的或发生变化的文件，不能继续删除。");
    }

    private static void DeleteBackup(string root, CancellationToken token)
    {
        RequirePlainDirectory(root);
        if (!root.EndsWith(".devclean-backup", StringComparison.OrdinalIgnoreCase)) throw new IOException("不是本应用的备份目录。");
        ValidateTree(root);
        DeletePlainTree(root, token);
    }

    private static void DeletePlainTree(string path, CancellationToken token)
    {
        if (PathResolver.HasReparsePointInPath(path)) throw new IOException("备份路径变成了链接，停止删除。");
        foreach (FileSystemInfo entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("备份出现链接，停止删除。");
            if (entry is DirectoryInfo sub) DeletePlainTree(sub.FullName, token);
            else { entry.Attributes &= ~FileAttributes.ReadOnly; entry.Delete(); }
        }
        File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        Directory.Delete(path, false);
    }
}
