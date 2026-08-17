namespace LocalRag.SyncState.Tests;

/// <summary>Deterministic in-memory secret protector for tests.</summary>
internal sealed class FakeSecretProtector : ISecretProtector
{
    public string Protect(string plaintext) => "enc:" + plaintext;

    public string Unprotect(string ciphertext) => ciphertext.StartsWith("enc:", StringComparison.Ordinal)
        ? ciphertext["enc:".Length..]
        : ciphertext;
}
