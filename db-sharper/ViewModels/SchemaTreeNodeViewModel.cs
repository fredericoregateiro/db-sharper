using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DbSharper.ViewModels;

public enum SchemaNodeKind
{
    Database,
    Schema,
    Folder,
    Table,
    View,
    Column,
    Index,
    ForeignKey
}

public partial class SchemaTreeNodeViewModel : ObservableObject
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = string.Empty;
    public SchemaNodeKind Kind { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }

    [ObservableProperty]
    private bool _isExpanded;

    public ObservableCollection<SchemaTreeNodeViewModel> Children { get; } = [];
}
