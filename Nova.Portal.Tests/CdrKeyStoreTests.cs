using System.Text;

namespace Nova.Portal.Tests;

public class CdrKeyStoreTests
{
    private sealed class ReversingProtector : IKeyProtector
    {
        public byte[] Protect(byte[] data) => data.Reverse().ToArray();
        public byte[] Unprotect(byte[] data) => data.Reverse().ToArray();
    }

    private sealed class FailingProtector : IKeyProtector
    {
        public byte[] Protect(byte[] data) => data;
        public byte[] Unprotect(byte[] data) =>
            throw new System.Security.Cryptography.CryptographicException("refused");
    }

    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "novaportal-cdrkey-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void SetThenGetReturnsTheSameKey()
    {
        var store = new CdrKeyStore(NewFolder(), new ReversingProtector());
        var key = EccKeyStore.GenerateKey();

        store.SetKey(key);

        Assert.True(store.HasKey());
        Assert.Equal(key, store.GetKey());
        Assert.Equal(key, new CdrKeyStore(Path.GetDirectoryName(store.Path)!, new ReversingProtector()).GetKey());
    }

    [Fact]
    public void FileIsNamedCdrKey()
    {
        var folder = NewFolder();
        var store = new CdrKeyStore(folder, new ReversingProtector());

        store.SetKey(EccKeyStore.GenerateKey());

        Assert.Equal(Path.Combine(folder, "cdr.key"), store.Path);
        Assert.True(File.Exists(Path.Combine(folder, "cdr.key")));
    }

    [Fact]
    public void KeyIsNotStoredInPlainText()
    {
        var folder = NewFolder();
        var store = new CdrKeyStore(folder, new ReversingProtector());
        var key = EccKeyStore.GenerateKey();

        store.SetKey(key);

        var raw = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(folder, "cdr.key")));
        Assert.DoesNotContain(key, raw);
    }

    [Fact]
    public void MissingFileHasNoKey()
    {
        var store = new CdrKeyStore(NewFolder(), new ReversingProtector());
        Assert.False(store.HasKey());
        Assert.Null(store.GetKey());
    }

    [Fact]
    public void ClearRemovesTheKey()
    {
        var folder = NewFolder();
        var store = new CdrKeyStore(folder, new ReversingProtector());
        store.SetKey(EccKeyStore.GenerateKey());

        store.Clear();

        Assert.False(store.HasKey());
        Assert.False(File.Exists(Path.Combine(folder, "cdr.key")));
    }

    [Fact]
    public void UnreadableFileLogsAndGivesNoKey()
    {
        var folder = NewFolder();
        File.WriteAllBytes(Path.Combine(folder, "cdr.key"), new byte[] { 1, 2, 3 });
        var messages = new List<string>();

        var store = new CdrKeyStore(folder, new FailingProtector(), messages.Add);

        Assert.Null(store.GetKey());
        Assert.Contains("cdr.key", Assert.Single(messages));
    }

    [Fact]
    public void CdrAndEccKeysAreSeparate()
    {
        var folder = NewFolder();
        var cdr = new CdrKeyStore(folder, new ReversingProtector());
        var ecc = new EccKeyStore(folder, new ReversingProtector());

        cdr.SetKey(EccKeyStore.GenerateKey());

        Assert.True(cdr.HasKey());
        Assert.False(ecc.HasKey());
    }

    [Fact]
    public void GeneratedKeyFitsTheGateRules()
    {
        var key = CdrKeyStore.GenerateKey();
        Assert.InRange(key.Length, 32, 200);
        Assert.Equal(key, key.Trim());
        Assert.True(key.All(c => !char.IsWhiteSpace(c)));
    }
}
