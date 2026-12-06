using System.Data.Common;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Import;

namespace NovaCdr.Tests;

public sealed class FolderImporterTests : IDisposable
{
    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeDbException : DbException
    {
        public FakeDbException() : base("down") { }
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "novacdr-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly List<string> _saved = new();
    private Exception? _saveError;
    private readonly ImportFolders _folders;
    private readonly FolderImporter _importer;

    public FolderImporterTests()
    {
        _folders = new ImportFolders(Path.Combine(_root, "in"), Path.Combine(_root, "archive"), Path.Combine(_root, "failed"));
        Directory.CreateDirectory(_folders.Incoming);
        _importer = new FolderImporter(_folders, (name, records, _) =>
        {
            if (_saveError is not null) throw _saveError;
            _saved.Add(name);
            return Task.FromResult(new ImportResult(records.Count, 0));
        }, TimeSpan.FromSeconds(30), _clock);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Good => Sample.Csv(new Dictionary<string, string>());

    private string Drop(string name, string content)
    {
        var path = Path.Combine(_folders.Incoming, name);
        File.WriteAllText(path, content);
        return path;
    }

    private Task<ScanResult> Scan() => _importer.ScanOnceAsync(CancellationToken.None);

    private async Task<ScanResult> ScanTwice()
    {
        await Scan();
        _clock.Now += TimeSpan.FromSeconds(31);
        return await Scan();
    }

    private string Archived(string name) => Path.Combine(_folders.Archive, "2026-01-15", name);

    [Fact]
    public async Task GrowingFileWaits()
    {
        var path = Drop("cdr_a", Good);
        await Scan();
        _clock.Now += TimeSpan.FromSeconds(31);
        File.AppendAllText(path, "more");

        Assert.Equal(new ScanResult(0, 0, 1), await Scan());
        Assert.Equal(0, _saved.Count);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task SettledFileImportedAndArchived()
    {
        var path = Drop("cdr_a", Good);
        Assert.Equal(new ScanResult(0, 0, 1), await Scan());
        _clock.Now += TimeSpan.FromSeconds(31);

        Assert.Equal(new ScanResult(1, 0, 0), await Scan());
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(Archived("cdr_a")));
    }

    [Fact]
    public async Task BadFileMovesToFailed_WithErrorTextFile()
    {
        Drop("cdr_bad", "not,a,cdr\n1,2,3\n");

        Assert.Equal(new ScanResult(0, 1, 0), await ScanTwice());
        Assert.Equal(0, _saved.Count);
        Assert.True(File.Exists(Path.Combine(_folders.Failed, "cdr_bad")));
        Assert.True(File.ReadAllText(Path.Combine(_folders.Failed, "cdr_bad.error.txt")).Contains("Line 1"));
    }

    [Fact]
    public async Task InvalidUtf8_MovesToFailed()
    {
        File.WriteAllBytes(Path.Combine(_folders.Incoming, "cdr_bin"), new byte[] { 0x61, 0xC3, 0x28 });

        Assert.Equal(new ScanResult(0, 1, 0), await ScanTwice());
    }

    [Fact]
    public async Task RecordTooLargeForStorage_MovesToFailed()
    {
        _saveError = new InvalidDataException("too long");
        Drop("cdr_a", Good);

        Assert.Equal(new ScanResult(0, 1, 0), await ScanTwice());
    }

    [Fact]
    public async Task DatabaseDown_LeavesFileInIncoming()
    {
        _saveError = new FakeDbException();
        var first = Drop("cdr_a", Good);
        var second = Drop("cdr_b", Good);

        Assert.Equal(new ScanResult(0, 0, 2), await ScanTwice());
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));

        _saveError = null;
        Assert.Equal(new ScanResult(2, 0, 0), await Scan());
    }

    [Fact]
    public async Task CmrFileArchivedNotParsed()
    {
        Drop("cmr_a", "anything");

        Assert.Equal(new ScanResult(0, 0, 0), await ScanTwice());
        Assert.Equal(0, _saved.Count);
        Assert.True(File.Exists(Archived("cmr_a")));
    }

    [Fact]
    public async Task SameNameInArchive_IsNotOverwritten()
    {
        Drop("cdr_a", Good);
        await ScanTwice();
        Drop("cdr_a", Good);
        await ScanTwice();

        Assert.True(File.Exists(Archived("cdr_a")));
        Assert.True(File.Exists(Archived("cdr_a.1")));
    }

    [Fact]
    public async Task ArchiveFailure_DoesNotSaveAgain()
    {
        // A file where the day folder should be makes the move fail.
        Directory.CreateDirectory(_folders.Archive);
        var blocker = Path.Combine(_folders.Archive, "2026-01-15");
        File.WriteAllText(blocker, "x");
        var path = Drop("cdr_a", Good);

        Assert.Equal(new ScanResult(0, 0, 1), await ScanTwice());
        Assert.Equal(new ScanResult(0, 0, 1), await Scan());
        Assert.Equal(1, _saved.Count);

        File.Delete(blocker);
        Assert.Equal(new ScanResult(1, 0, 0), await Scan());
        Assert.Equal(1, _saved.Count);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task LockedFile_Waits()
    {
        var path = Drop("cdr_a", Good);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(new ScanResult(0, 0, 1), await ScanTwice());
        }

        Assert.Equal(new ScanResult(1, 0, 0), await Scan());
    }
}
