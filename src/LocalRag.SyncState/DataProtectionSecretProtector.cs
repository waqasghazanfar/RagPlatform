using Microsoft.AspNetCore.DataProtection;

namespace LocalRag.SyncState;

/// <summary>
/// <see cref="ISecretProtector"/> backed by ASP.NET Core Data Protection.
/// </summary>
public sealed class DataProtectionSecretProtector : ISecretProtector
{
    private readonly IDataProtector _protector;

    public DataProtectionSecretProtector(IDataProtectionProvider provider) =>
        _protector = provider.CreateProtector("LocalRag.AdminSettings");

    public string Protect(string plaintext) => _protector.Protect(plaintext);

    public string Unprotect(string ciphertext) => _protector.Unprotect(ciphertext);
}
