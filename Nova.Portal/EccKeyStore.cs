using System.Security.Cryptography;
using System.Text;

namespace Nova.Portal;

/// <summary>Seam for tests: protect/unprotect the stored key bytes.</summary>
public interface IKeyProtector
{
    byte[] Protect(byte[] data);
    byte[] Unprotect(byte[] data);
}

/// <summary>Machine-scope DPAPI protector (the real one used in production).</summary>
public sealed class DpapiKeyProtector : IKeyProtector
{
    public byte[] Protect(byte[] data) =>
        System.Security.Cryptography.ProtectedData.Protect(data, null, System.Security.Cryptography.DataProtectionScope.LocalMachine);

    public byte[] Unprotect(byte[] data) =>
        System.Security.Cryptography.ProtectedData.Unprotect(data, null, System.Security.Cryptography.DataProtectionScope.LocalMachine);
}

/// <summary>Stores the ECC portal key on disk, protected with machine-scope DPAPI.</summary>
public interface IEccKeyStore
{
    string? GetKey();
    bool HasKey();
    void SetKey(string key);
    void Clear();
}

public sealed class EccKeyStore : IEccKeyStore
{
    private readonly string _path;
    private readonly IKeyProtector _protector;
    private readonly Action<string>? _log;
    private readonly object _gate = new();
    private string? _cachedKey;
    private bool _loaded;

    public EccKeyStore(string dataFolder, IKeyProtector? protector = null, Action<string>? log = null)
    {
        _path = System.IO.Path.Combine(dataFolder, "ecc.key");
        _protector = protector ?? new DpapiKeyProtector();
        _log = log;
    }

    public string Path => _path;

    public string? GetKey()
    {
        lock (_gate)
        {
            if (_loaded) return _cachedKey;
            if (!System.IO.File.Exists(_path))
            {
                _cachedKey = null;
                _loaded = true;
                return null;
            }
            try
            {
                var bytes = System.IO.File.ReadAllBytes(_path);
                var plain = _protector.Unprotect(bytes);
                _cachedKey = Encoding.UTF8.GetString(plain);
            }
            catch (Exception e)
            {
                _log?.Invoke("ecc.key could not be read: " + e.Message);
                _cachedKey = null;
            }
            _loaded = true;
            return _cachedKey;
        }
    }

    public bool HasKey() => GetKey() is { Length: > 0 };

    public void SetKey(string key)
    {
        var plain = Encoding.UTF8.GetBytes(key);
        var protectedBytes = _protector.Protect(plain);

        lock (_gate)
        {
            var dir = System.IO.Path.GetDirectoryName(_path)!;
            System.IO.Directory.CreateDirectory(dir);
            var temp = _path + ".tmp";
            System.IO.File.WriteAllBytes(temp, protectedBytes);
            System.IO.File.Move(temp, _path, overwrite: true);
            _cachedKey = key;
            _loaded = true;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            try
            {
                if (System.IO.File.Exists(_path)) System.IO.File.Delete(_path);
            }
            catch (Exception e)
            {
                _log?.Invoke("ecc.key could not be cleared: " + e.Message);
            }
            _cachedKey = null;
            _loaded = true;
        }
    }

    /// <summary>32 random bytes as base64url text (43 chars, no padding).</summary>
    public static string GenerateKey()
    {
        var bytes = new byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}