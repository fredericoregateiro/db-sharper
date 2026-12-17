using CommunityToolkit.Mvvm.ComponentModel;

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

public partial class PasswordPromptDialogViewModel : ObservableObject
{
    public string ConnectionName { get; }

    [ObservableProperty]
    private string _password = string.Empty;

    public PasswordPromptDialogViewModel(string connectionName)
    {
        ConnectionName = connectionName;
    }
}
