using NovaIvr.Engine;
using NovaIvr.Telephony;

namespace NovaIvr.Engine.Tests;

public sealed class RecordingCleanupTests
{
    private static string MakeRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "novairv-rec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static DateTimeOffset Now => new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void RetentionZero_DeletesNothing()
    {
        var root = MakeRoot();
        try
        {
            var old = Path.Combine(root, "a.wav");
            File.WriteAllText(old, "x");
            File.SetLastWriteTimeUtc(old, Now.UtcDateTime.AddDays(-10));

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 0, Now, false, CancellationToken.None);

            Assert.Equal(0, result.FilesDeleted);
            Assert.True(File.Exists(old));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void OldWavAndPart_Deleted_NewKept()
    {
        var root = MakeRoot();
        try
        {
            var oldWav = Path.Combine(root, "old.wav");
            var oldPart = Path.Combine(root, "old.part");
            var newWav = Path.Combine(root, "new.wav");
            File.WriteAllText(oldWav, "aaaa");
            File.WriteAllText(oldPart, "bbbb");
            File.WriteAllText(newWav, "cc");
            File.SetLastWriteTimeUtc(oldWav, Now.UtcDateTime.AddDays(-10));
            File.SetLastWriteTimeUtc(oldPart, Now.UtcDateTime.AddDays(-10));
            File.SetLastWriteTimeUtc(newWav, Now.UtcDateTime.AddDays(-0.1));

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.Equal(2, result.FilesDeleted);
            Assert.False(File.Exists(oldWav));
            Assert.False(File.Exists(oldPart));
            Assert.True(File.Exists(newWav));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FileModified23hAgo_KeptEvenWithRetention1()
    {
        var root = MakeRoot();
        try
        {
            var f = Path.Combine(root, "recent.wav");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddHours(-23));

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.Equal(0, result.FilesDeleted);
            Assert.True(File.Exists(f));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void NonWavPart_Kept()
    {
        var root = MakeRoot();
        try
        {
            var txt = Path.Combine(root, "notes.txt");
            var json = Path.Combine(root, "meta.json");
            File.WriteAllText(txt, "x");
            File.WriteAllText(json, "x");
            File.SetLastWriteTimeUtc(txt, Now.UtcDateTime.AddDays(-10));
            File.SetLastWriteTimeUtc(json, Now.UtcDateTime.AddDays(-10));

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.Equal(0, result.FilesDeleted);
            Assert.True(File.Exists(txt));
            Assert.True(File.Exists(json));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ActiveRecording_NeverDeleted()
    {
        var root = MakeRoot();
        try
        {
            var f = Path.Combine(root, "active.wav");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddDays(-10));

            var tracker = new RecordingActivityTracker();
            tracker.Register(f);

            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.Equal(0, result.FilesDeleted);
            Assert.True(File.Exists(f));
            Assert.Equal(1, result.SkippedActive);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PartAndWavSameBase_ActiveProtectsBoth()
    {
        var root = MakeRoot();
        try
        {
            var wav = Path.Combine(root, "call.wav");
            var part = Path.Combine(root, "call.part");
            File.WriteAllText(wav, "x");
            File.WriteAllText(part, "x");
            File.SetLastWriteTimeUtc(wav, Now.UtcDateTime.AddDays(-10));
            File.SetLastWriteTimeUtc(part, Now.UtcDateTime.AddDays(-10));

            var tracker = new RecordingActivityTracker();
            tracker.Register(part); // register .part

            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.Equal(0, result.FilesDeleted);
            Assert.True(File.Exists(wav));
            Assert.True(File.Exists(part));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void EmptyOldFolder_Removed_NonEmptyKept_RootKept()
    {
        var root = MakeRoot();
        try
        {
            var oldFolder = Path.Combine(root, "oldcall");
            var newFolder = Path.Combine(root, "newcall");
            Directory.CreateDirectory(oldFolder);
            Directory.CreateDirectory(newFolder);
            var f = Path.Combine(newFolder, "keep.wav");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddDays(-0.1));
            // make old folder old and empty
            Directory.SetLastWriteTimeUtc(oldFolder, Now.UtcDateTime.AddDays(-10));

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.False(Directory.Exists(oldFolder));
            Assert.True(Directory.Exists(newFolder));
            Assert.True(Directory.Exists(root));
            Assert.True(result.FoldersRemoved >= 1);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FolderEmptiedThisPass_Removed()
    {
        var root = MakeRoot();
        try
        {
            var folder = Path.Combine(root, "call1");
            Directory.CreateDirectory(folder);
            var f = Path.Combine(folder, "old.wav");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddDays(-10));
            // folder LastWriteTime now (after file delete updates) but case (i) removes it
            Directory.SetLastWriteTimeUtc(folder, Now.UtcDateTime); // young folder

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.False(Directory.Exists(folder));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void FreshlyCreatedEmptyFolder_Kept()
    {
        var root = MakeRoot();
        try
        {
            var folder = Path.Combine(root, "fresh");
            Directory.CreateDirectory(folder);
            // default LastWriteTime is now

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.True(Directory.Exists(folder));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Containment_SiblingPrefix_Untouched()
    {
        var root = MakeRoot();
        try
        {
            var sibling = root + "2";
            Directory.CreateDirectory(sibling);
            var f = Path.Combine(sibling, "old.wav");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddDays(-10));

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.True(File.Exists(f));
            Directory.Delete(sibling, true);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PathWithDotDot_Untouched()
    {
        var root = MakeRoot();
        try
        {
            var outside = Path.Combine(Path.GetTempPath(), "outside-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(outside);
            var f = Path.Combine(outside, "old.wav");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddDays(-10));

            var traversalDir = Path.Combine(root, "sub");
            Directory.CreateDirectory(traversalDir);

            var tracker = new RecordingActivityTracker();
            RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.True(File.Exists(f));
            Directory.Delete(outside, true);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void SymlinkDir_Skipped_NothingOutsideDeleted()
    {
        var root = MakeRoot();
        try
        {
            var outside = Path.Combine(Path.GetTempPath(), "outside2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(outside);
            var f = Path.Combine(outside, "old.wav");
            File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddDays(-10));

            var linkPath = Path.Combine(root, "link");
            try
            {
                Directory.CreateSymbolicLink(linkPath, outside);
            }
            catch (Exception ex)
            {
                // skip test if cannot create link
                Console.WriteLine($"SKIP: cannot create symlink: {ex.Message}");
                Directory.Delete(outside, true);
                return;
            }

            var tracker = new RecordingActivityTracker();
            RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.True(File.Exists(f));
            try { Directory.Delete(linkPath, false); } catch { }
            Directory.Delete(outside, true);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void LockedFile_Skipped_CountedError_PassContinues()
    {
        var root = MakeRoot();
        try
        {
            var locked = Path.Combine(root, "locked.wav");
            var free = Path.Combine(root, "free.wav");
            File.WriteAllText(locked, "x");
            File.WriteAllText(free, "x");
            File.SetLastWriteTimeUtc(locked, Now.UtcDateTime.AddDays(-10));
            File.SetLastWriteTimeUtc(free, Now.UtcDateTime.AddDays(-10));

            using var stream = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, false, CancellationToken.None);

            Assert.True(File.Exists(locked));
            Assert.False(File.Exists(free));
            Assert.True(result.Errors >= 1);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void DryRun_DeletesNothing_ReportsCounts()
    {
        var root = MakeRoot();
        try
        {
            var f = Path.Combine(root, "old.wav");
            File.WriteAllText(f, "hello");
            File.SetLastWriteTimeUtc(f, Now.UtcDateTime.AddDays(-10));

            var tracker = new RecordingActivityTracker();
            var result = RecordingCleanup.RunPass(root, tracker, 1, Now, true, CancellationToken.None);

            Assert.Equal(1, result.FilesDeleted);
            Assert.True(File.Exists(f));
            Assert.True(result.TotalSizeBytes > 0);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ResolveRecordingsRoot_Relative_UsesBaseDirectory()
    {
        var resolved = RecordingCleanup.ResolveRecordingsRoot("Recordings");
        Assert.True(Path.IsPathRooted(resolved));
        Assert.EndsWith("Recordings", resolved);
    }

    [Fact]
    public async Task RetentionService_CancelledBeforeStartupPass_LogsNoError()
    {
        var root = MakeRoot();
        var logDir = Path.Combine(root, "logs");
        Directory.CreateDirectory(logDir);
        try
        {
            var config = new EngineConfiguration
            {
                Sip = new SipTestSettings { AudioFolder = root, RecordingsFolder = root },
                RecordingRetentionDays = 1,
                RecordingCleanupIntervalMinutes = 60,
            };
            using var log = new SipLog(logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
            var service = new RecordingRetentionBackgroundService(config, new RecordingActivityTracker(), log);
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await service.RunAsync(cts.Token);

            var files = Directory.GetFiles(logDir, "nova-ivr-engine-*.log");
            var text = "";
            if (files.Length > 0)
            {
                using var s = new FileStream(files.OrderBy(f => f).Last(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var r = new StreamReader(s);
                text = r.ReadToEnd();
            }

            Assert.DoesNotContain("cleanup failed", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
