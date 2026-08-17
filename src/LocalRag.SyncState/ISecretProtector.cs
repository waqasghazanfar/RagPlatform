namespace LocalRag.SyncState;

/// <summary>Encrypts/decrypts sensitive values (connection strings, API keys) at rest.</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);

    string Unprotect(string ciphertext);
}
