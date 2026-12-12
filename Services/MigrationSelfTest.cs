using System.IO;
using System.Text.Json;
using DevClean.Models;

namespace DevClean.Services;

internal static class MigrationSelfTest
{
    public static int Run(TextWriter writer)
    {
        string sandbox = Path.Combine(Path.GetTempPath(), "DevCleanMigrationSelftest-" + Guid.NewGuid().ToString("N"));
        // Both volumes are used when D: is available; all fixtures are unique disposable test directories.
        string destination = Directory.Exists(@"D:\")
            ? Path.Combine(@"D:\DevCleanData\.selftests", Path.GetFileName(sandbox))
            : Path.Combine(sandbox, "target");
        Directory.CreateDirectory(sandbox);
        int checks = 0;
        void Check(bool success, string name)
        {
            if (!success) throw new IOException("FAIL: " + name);
            checks++;
            writer.WriteLine("PASS: " + name);
        }
        bool Refused(Action action)
        {
            try { action(); return false; }
            catch (IOException) { return true; }
        }
        MigrationDefinition Define(string id)
        {
            string path = Path.Combine(sandbox, "源 目录 & 100%", id);
            Directory.CreateDirectory(Path.Combine(path, "nested", "empty"));
            File.WriteAllText(Path.Combine(path, "nested", "data.txt"), "original-data");
            File.WriteAllText(Path.Combine(path, "readonly.txt"), "readonly");
            File.SetAttributes(Path.Combine(path, "readonly.txt"), FileAttributes.ReadOnly);
            return new(id, id, path, "Generated test fixture", Array.Empty<string>());
        }
        MigrationService Service(MigrationDefinition definition) => new(new[] { definition }, destination,
            Path.Combine(sandbox, "journals", definition.Id), true);
        try
        {
            var definition = Define("round-trip");
            var service = Service(definition);
            string target = Path.Combine(destination, definition.Id);
            string backup = definition.Source + ".devclean-backup";
            File.WriteAllText(Path.Combine(definition.Source, "nested", "data.txt:devclean-test"), "alternate-stream");
            string originalAcl = MigrationService.AccessFingerprint(definition.Source);
            service.MigrateAsync(definition).GetAwaiter().GetResult();
            Check(DirectoryJunction.PointsTo(definition.Source, target) && Directory.Exists(backup), "migration preserves original backup and original path");
            Check(File.ReadAllText(Path.Combine(target, "nested", "data.txt:devclean-test")) == "alternate-stream", "alternate data streams preserved");
            Check((File.GetAttributes(Path.Combine(target, "readonly.txt")) & FileAttributes.ReadOnly) != 0, "read-only attributes preserved");
            Check(MigrationService.AccessFingerprint(target) == originalAcl, "directory access permissions preserved");
            Check(PathResolver.ExpandAll(new[] { definition.Source, Path.Combine(definition.Source, "nested", "data.txt") }).Count == 0 &&
                PathResolver.GetSize(definition.Source) == 0, "C drive scan excludes migrated junction and descendants");
            Check(PathResolver.ExpandAll(new[] { backup, backup + @"\nested\data.txt" }).Count == 0 &&
                PathResolver.GetSize(backup) == 0, "migration backups are excluded from cleanup scans");
            var clean = new CleanItem { Id = "fixture", Name = "fixture", Group = "fixture", Mode = CleanMode.DeleteContents, Paths = new[] { definition.Source } };
            Cleaner.CleanAsync(clean).GetAwaiter().GetResult();
            Check(File.Exists(Path.Combine(target, "nested", "data.txt")), "cleanup does not follow migrated junction");
            File.WriteAllText(Path.Combine(backup, "nested", "data.txt"), "unmigrated-change");
            Check(Refused(() => service.ReleaseBackupAsync(definition).GetAwaiter().GetResult()) && Directory.Exists(backup), "changed original backup cannot be released");
            File.WriteAllText(Path.Combine(backup, "nested", "data.txt"), "original-data");
            File.WriteAllText(Path.Combine(backup, "nested", "data.txt:devclean-test"), "alternate-stream");
            service.ReleaseBackupAsync(definition).GetAwaiter().GetResult();
            Check(!Directory.Exists(backup) && DirectoryJunction.PointsTo(definition.Source, target), "verified backup release preserves active D drive data");
            File.WriteAllText(Path.Combine(target, "nested", "data.txt"), "updated-on-D");
            File.WriteAllText(Path.Combine(target, "added-on-D.txt"), "new-data");
            service.RestoreAsync(definition).GetAwaiter().GetResult();
            Check(!PathResolver.HasReparsePointInPath(definition.Source) && File.ReadAllText(Path.Combine(definition.Source, "nested", "data.txt")) == "updated-on-D" &&
                File.Exists(Path.Combine(definition.Source, "added-on-D.txt")), "restore uses latest D drive data after backup release");
            Check(!Directory.Exists(target) && service.Inspect().Single().CanMigrate, "restore retains D copy separately and allows another migration");
            service.MigrateAsync(definition).GetAwaiter().GetResult();
            service.RestoreAsync(definition).GetAwaiter().GetResult();
            Check(!Directory.Exists(backup) && Directory.Exists(definition.Source), "unchanged backup can restore without a second C drive copy");

            var interrupted = Define("interrupted");
            var brokenService = Service(interrupted);
            brokenService.Checkpoint = phase => { if (phase == "SourceRenamed") throw new IOException("Injected interruption"); };
            Check(Refused(() => brokenService.MigrateAsync(interrupted).GetAwaiter().GetResult()) && Directory.Exists(interrupted.Source), "failed junction switch restores original directory");
            Directory.Move(interrupted.Source, interrupted.Source + ".devclean-backup");
            Service(interrupted).RestoreAsync(interrupted).GetAwaiter().GetResult();
            Check(Directory.Exists(interrupted.Source) && !Directory.Exists(interrupted.Source + ".devclean-backup"), "restart recovers source renamed before junction creation");

            var changed = Define("changed-source");
            var changeService = Service(changed);
            changeService.Checkpoint = phase => { if (phase == "Copied") File.WriteAllText(Path.Combine(changed.Source, "new-before-switch.txt"), "must-preserve"); };
            Check(Refused(() => changeService.MigrateAsync(changed).GetAwaiter().GetResult()) &&
                File.Exists(Path.Combine(changed.Source, "new-before-switch.txt")), "source mutation before switch is detected and preserved");
            Service(changed).RestoreAsync(changed).GetAwaiter().GetResult();

            var locked = Define("locked-file");
            var lockService = Service(locked);
            using (var held = new FileStream(Path.Combine(locked.Source, "nested", "data.txt"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(Refused(() => lockService.MigrateAsync(locked).GetAwaiter().GetResult()) && Directory.Exists(locked.Source), "locked files stop migration without switching source");
            Service(locked).RestoreAsync(locked).GetAwaiter().GetResult();

            var link = Define("nested-link");
            string external = Path.Combine(sandbox, "unrelated");
            Directory.CreateDirectory(external);
            File.WriteAllText(Path.Combine(external, "keep.txt"), "keep");
            DirectoryJunction.Create(Path.Combine(link.Source, "external-link"), external);
            Check(Refused(() => Service(link).MigrateAsync(link).GetAwaiter().GetResult()) && File.Exists(Path.Combine(external, "keep.txt")), "nested junctions are rejected without touching targets");
            Service(link).RestoreAsync(link).GetAwaiter().GetResult();
            Directory.Delete(Path.Combine(link.Source, "external-link"), false);

            var collision = Define("existing-target");
            Directory.CreateDirectory(Path.Combine(destination, collision.Id));
            File.WriteAllText(Path.Combine(destination, collision.Id, "keep.txt"), "keep");
            Check(Refused(() => Service(collision).MigrateAsync(collision).GetAwaiter().GetResult()) &&
                File.ReadAllText(Path.Combine(destination, collision.Id, "keep.txt")) == "keep", "existing destination is never merged or overwritten");

            var interruptedRestore = Define("restore-interrupted");
            var restoreService = Service(interruptedRestore);
            restoreService.MigrateAsync(interruptedRestore).GetAwaiter().GetResult();
            restoreService.ReleaseBackupAsync(interruptedRestore).GetAwaiter().GetResult();
            restoreService.Checkpoint = phase => { if (phase == "RestoreUnlinked") throw new IOException("Injected restore interruption"); };
            Check(Refused(() => restoreService.RestoreAsync(interruptedRestore).GetAwaiter().GetResult()) &&
                DirectoryJunction.PointsTo(interruptedRestore.Source, Path.Combine(destination, interruptedRestore.Id)), "failed restore switch reconnects D drive data");
            Service(interruptedRestore).RestoreAsync(interruptedRestore).GetAwaiter().GetResult();
            Check(!PathResolver.HasReparsePointInPath(interruptedRestore.Source), "restart resumes verified restore copy");

            var partialRestore = Define("partial-restore");
            var partialRestoreService = Service(partialRestore);
            partialRestoreService.MigrateAsync(partialRestore).GetAwaiter().GetResult();
            partialRestoreService.ReleaseBackupAsync(partialRestore).GetAwaiter().GetResult();
            partialRestoreService.Checkpoint = phase =>
            {
                if (phase != "RestoreCopyStarted") return;
                Directory.CreateDirectory(Path.Combine(partialRestore.Source + ".devclean-restore", "nested"));
                File.WriteAllText(Path.Combine(partialRestore.Source + ".devclean-restore", "nested", "data.txt"), "partial");
                throw new IOException("Injected partial restore copy");
            };
            Check(Refused(() => partialRestoreService.RestoreAsync(partialRestore).GetAwaiter().GetResult()), "partial restore copy is journaled");
            Service(partialRestore).RestoreAsync(partialRestore).GetAwaiter().GetResult();
            Check(File.ReadAllText(Path.Combine(partialRestore.Source, "nested", "data.txt")) == "original-data", "restart retries incomplete restore copy without data loss");

            var partial = Define("release-interrupted");
            var partialService = Service(partial);
            partialService.MigrateAsync(partial).GetAwaiter().GetResult();
            partialService.Checkpoint = phase => { if (phase == "BackupReleaseStarted") throw new IOException("Injected release interruption"); };
            Check(Refused(() => partialService.ReleaseBackupAsync(partial).GetAwaiter().GetResult()), "interrupted backup release is journaled");
            File.Delete(Path.Combine(partial.Source + ".devclean-backup", "nested", "data.txt"));
            Service(partial).ReleaseBackupAsync(partial).GetAwaiter().GetResult();
            Check(!Directory.Exists(partial.Source + ".devclean-backup"), "restart safely resumes a partially deleted backup");
            Service(partial).RestoreAsync(partial).GetAwaiter().GetResult();

            var occupied = Define("busy-process");
            occupied = occupied with { Processes = new[] { System.Diagnostics.Process.GetCurrentProcess().ProcessName } };
            Check(Refused(() => Service(occupied).MigrateAsync(occupied).GetAwaiter().GetResult()), "related running process prevents migration");
            Check(Refused(() => Service(occupied).MigrateAsync(occupied with { Id = "not-whitelisted" }).GetAwaiter().GetResult()), "non-whitelisted directories are rejected");

            var tampered = Define("tampered-record");
            var tamperService = Service(tampered);
            tamperService.MigrateAsync(tampered).GetAwaiter().GetResult();
            string journalPath = Path.Combine(sandbox, "journals", tampered.Id, tampered.Id + ".json");
            string saved = File.ReadAllText(journalPath);
            var fake = JsonSerializer.Deserialize<MigrationService.Journal>(saved)!;
            fake.Source = external;
            File.WriteAllText(journalPath, JsonSerializer.Serialize(fake));
            Check(Refused(() => tamperService.ReleaseBackupAsync(tampered).GetAwaiter().GetResult()) &&
                File.Exists(Path.Combine(external, "keep.txt")), "tampered recovery paths cannot redirect deletion");
            File.WriteAllText(journalPath, saved);
            tamperService.RestoreAsync(tampered).GetAwaiter().GetResult();

            writer.WriteLine($"MIGRATION SELFTEST: PASS ({checks} checks)");
            return 0;
        }
        catch (Exception ex) { writer.WriteLine("MIGRATION SELFTEST: FAIL\n" + ex); return 1; }
        finally
        {
            try { DeleteFixture(sandbox, sandbox); DeleteFixture(destination, destination); }
            catch (Exception ex) { writer.WriteLine("Fixture cleanup: " + ex.Message); }
        }
    }

    private static void DeleteFixture(string path, string root)
    {
        string full = Path.GetFullPath(path), allowed = Path.GetFullPath(root);
        if (!full.Equals(allowed, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(allowed + "\\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Fixture path is outside the test root.");
        if (!Directory.Exists(full)) return;
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) { Directory.Delete(full, false); return; }
        foreach (FileSystemInfo entry in new DirectoryInfo(full).EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo sub) DeleteFixture(sub.FullName, root);
            else { entry.Attributes &= ~FileAttributes.ReadOnly; entry.Delete(); }
        }
        File.SetAttributes(full, File.GetAttributes(full) & ~FileAttributes.ReadOnly);
        Directory.Delete(full, false);
    }
}
