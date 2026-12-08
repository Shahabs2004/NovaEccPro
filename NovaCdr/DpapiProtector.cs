using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace NovaCdr;

/// <summary>Windows DPAPI, machine scope: the text can only be read back on this computer.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NovaCdr.settings.v1");

    public string Protect(string plain) => Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.LocalMachine));

    public string Unprotect(string protectedText) => Encoding.UTF8.GetString(
        ProtectedData.Unprotect(Convert.FromBase64String(protectedText), Entropy, DataProtectionScope.LocalMachine));
}
