using CommunityToolkit.Mvvm.ComponentModel;
using DbSharper.Core.Models;
using DbSharper.Core.Storage;

namespace DbSharper.ViewModels;

public partial class SqlPreviewDialogViewModel : ObservableObject
{
    public string Summary { get; }
    public string PreviewSql { get; }

    public SqlPreviewDialogViewModel(string summary, string previewSql)
    {
        Summary = summary;
        PreviewSql = previewSql;
    }
}

public partial class DestructiveConfirmDialogViewModel : ObservableObject
{
    public string EnvironmentName { get; }
    public string Reason { get; }
    public string SqlPreview { get; }

    public DestructiveConfirmDialogViewModel(string environmentName, string reason, string sqlPreview)
    {
        EnvironmentName = environmentName;
        Reason = reason;
        SqlPreview = sqlPreview;
    }
}

public sealed record CredentialsPromptResult(string? DatabasePassword, string? SshSecret);

public static class ConnectionSecretsResolver
{
    public static async Task<ConnectionSecrets?> ResolveAsync(
        AppStorageService storage,
        ConnectionProfile profile,
        string connectionName,
        string? sshExecutablePath,
        Func<string, bool, bool, string, Task<CredentialsPromptResult?>>? promptCredentialsAsync)
    {
        if (profile.Engine == DatabaseEngine.Sqlite)
            return ConnectionSecrets.Empty;

        bool promptDb = profile.PromptForPassword;
        bool promptSsh = profile.UsesSshTunnel
            && profile.SshTunnel is { PromptForSecret: true, AuthMethod: SshAuthMethod.Password or SshAuthMethod.PrivateKey };

        string? dbPassword = promptDb ? null : storage.DecryptPassword(profile);
        string? sshPassword = null;
        string? sshPassphrase = null;

        if (profile.UsesSshTunnel && profile.SshTunnel is { } ssh)
        {
            if (ssh.AuthMethod == SshAuthMethod.Password && !promptSsh)
                sshPassword = storage.DecryptSshPassword(profile);
            else if (ssh.AuthMethod == SshAuthMethod.PrivateKey && !promptSsh)
                sshPassphrase = storage.DecryptSshPassphrase(profile);
        }

        if (promptDb || promptSsh)
        {
            if (promptCredentialsAsync is null)
                return null;

            var sshLabel = profile.SshTunnel?.AuthMethod == SshAuthMethod.PrivateKey
                ? "SSH Key Passphrase"
                : "SSH Password";

            var prompted = await promptCredentialsAsync(connectionName, promptDb, promptSsh, sshLabel);
            if (prompted is null)
                return null;

            if (promptDb)
                dbPassword = prompted.DatabasePassword;

            if (promptSsh && profile.SshTunnel is { } activeSsh)
            {
                if (activeSsh.AuthMethod == SshAuthMethod.Password)
                    sshPassword = prompted.SshSecret;
                else if (activeSsh.AuthMethod == SshAuthMethod.PrivateKey)
                    sshPassphrase = prompted.SshSecret;
            }
        }

        return new ConnectionSecrets(
            DatabasePassword: dbPassword,
            SshPassword: sshPassword,
            SshPassphrase: sshPassphrase,
            SshExecutablePath: sshExecutablePath);
    }
}

public partial class PasswordPromptDialogViewModel : ObservableObject
{
    public string ConnectionName { get; }
    public bool PromptDatabasePassword { get; }
    public bool PromptSshSecret { get; }
    public string DatabasePasswordLabel { get; }
    public string SshSecretLabel { get; }

    [ObservableProperty]
    public partial string DatabasePassword { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SshSecret { get; set; } = string.Empty;

    public string Title => PromptDatabasePassword && PromptSshSecret
        ? "Enter Credentials"
        : PromptSshSecret
            ? $"Enter {SshSecretLabel}"
            : "Enter Database Password";

    public string HeaderText => PromptDatabasePassword && PromptSshSecret
        ? $"Enter credentials for {ConnectionName}:"
        : PromptSshSecret
            ? $"Enter {SshSecretLabel.ToLowerInvariant()} for {ConnectionName}:"
            : $"Enter password for {ConnectionName}:";

    public PasswordPromptDialogViewModel(
        string connectionName,
        bool promptDatabasePassword = true,
        bool promptSshSecret = false,
        string sshSecretLabel = "SSH Password")
    {
        ConnectionName = connectionName;
        PromptDatabasePassword = promptDatabasePassword;
        PromptSshSecret = promptSshSecret;
        DatabasePasswordLabel = "Database Password";
        SshSecretLabel = sshSecretLabel;
    }
}

public partial class GroupNameDialogViewModel : ObservableObject
{
    private readonly Func<string?, string?> _validateName;

    public string Title { get; }
    public string PromptText { get; }
    public string ConfirmButtonText { get; }

    [ObservableProperty]
    public partial string GroupName { get; set; }

    [ObservableProperty]
    public partial string ValidationError { get; set; } = string.Empty;

    public bool HasValidationError => !string.IsNullOrWhiteSpace(ValidationError);
    public bool CanConfirm => !HasValidationError && !string.IsNullOrWhiteSpace(GroupName);

    public GroupNameDialogViewModel(
        string title,
        string promptText,
        string confirmButtonText,
        string? initialName,
        Func<string?, string?> validateName)
    {
        Title = title;
        PromptText = promptText;
        ConfirmButtonText = confirmButtonText;
        _validateName = validateName;
        GroupName = initialName ?? string.Empty;
        Revalidate(GroupName);
    }

    partial void OnGroupNameChanged(string value) => Revalidate(value);

    private void Revalidate(string value)
    {
        ValidationError = _validateName(value) ?? string.Empty;
        OnPropertyChanged(nameof(HasValidationError));
        OnPropertyChanged(nameof(CanConfirm));
    }
}
