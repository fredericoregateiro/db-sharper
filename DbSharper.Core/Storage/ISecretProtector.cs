namespace DbSharper.Core.Storage;

public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedText);
}
