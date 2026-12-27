using System.Security.Cryptography;
using System.Text;

namespace Nova.Portal.Tests;

public class EccKeyStoreTests
{
    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "ecc-key-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void GenerateKey_IsBase64Url43Chars()
    {
        var key = EccKeyStore.GenerateKey();
        Assert.Equal(43, key.Length);
        Assert.DoesNotContain("=", key);
        Assert.DoesNotContain("+", key);
        Assert.DoesNotContain("/", key);
        foreach (var c in key)
            Assert.True(char.IsLetterOrDigit(c) || c == '-' || c == '_');
    }

    [Fact]
    public void FileDoesNotContainPlainKey()
    {
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        try
        {
            var store = new EccKeyStore(folder, new FakeProtector());
            var key = EccKeyStore.GenerateKey();
            store.SetKey(key);
            var bytes = File.ReadAllBytes(Path.Combine(folder, "ecc.key"));
            var text = Encoding.UTF8.GetString(bytes);
            Assert.DoesNotContain(key, text);
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void RoundtripFakeProtector()
    {
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        try
        {
            var store = new EccKeyStore(folder, new FakeProtector());
            var key = EccKeyStore.GenerateKey();
            store.SetKey(key);
            Assert.True(store.HasKey());
            Assert.Equal(key, store.GetKey());
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void CorruptFileMeansNoKey()
    {
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "ecc.key"), new byte[] { 1, 2, 3 });
            var store = new EccKeyStore(folder, new FakeProtector());
            Assert.False(store.HasKey());
            Assert.Null(store.GetKey());
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void RegenerateReplacesOldKey()
    {
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        try
        {
            var store = new EccKeyStore(folder, new FakeProtector());
            var k1 = EccKeyStore.GenerateKey();
            var k2 = EccKeyStore.GenerateKey();
            store.SetKey(k1);
            store.SetKey(k2);
            Assert.Equal(k2, store.GetKey());
            Assert.NotEqual(k1, store.GetKey());
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void ClearRemovesKey()
    {
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        try
        {
            var store = new EccKeyStore(folder, new FakeProtector());
            store.SetKey(EccKeyStore.GenerateKey());
            store.Clear();
            Assert.False(store.HasKey());
            Assert.Null(store.GetKey());
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void AtomicWrite_NoTmpLeft()
    {
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        try
        {
            var store = new EccKeyStore(folder, new FakeProtector());
            store.SetKey(EccKeyStore.GenerateKey());
            Assert.False(File.Exists(Path.Combine(folder, "ecc.key.tmp")));
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    // Real DPAPI roundtrip (Windows only)
    [Fact]
    public void RoundtripRealDpapi_Windows()
    {
        if (!OperatingSystem.IsWindows()) return;
        var folder = TempFolder();
        Directory.CreateDirectory(folder);
        try
        {
            var store = new EccKeyStore(folder); // default DPAPI
            var key = EccKeyStore.GenerateKey();
            store.SetKey(key);
            Assert.Equal(key, store.GetKey());
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    private sealed class FakeProtector : IKeyProtector
    {
        public byte[] Protect(byte[] data) { var b = data.ToArray(); Array.Reverse(b); return b; }
        public byte[] Unprotect(byte[] data)
        {
            if (data.Length == 3) throw new CryptographicException("corrupt");
            var b = data.ToArray(); Array.Reverse(b); return b;
        }
    }
}