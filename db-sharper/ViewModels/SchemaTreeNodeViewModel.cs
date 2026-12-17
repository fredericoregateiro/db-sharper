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
    private static readonly IReadOnlyList<SchemaTreeNodeViewModel> EmptyChildren = [];
    private static readonly SchemaTreeNodeViewModel LazyPlaceholder = new()
    {
        Title = "Loading...",
        Kind = SchemaNodeKind.Folder
    };

    private Func<IReadOnlyList<SchemaTreeNodeViewModel>>? _lazyChildrenFactory;
    private IReadOnlyList<SchemaTreeNodeViewModel> _children = EmptyChildren;

    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = string.Empty;
    public SchemaNodeKind Kind { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }

    [ObservableProperty]
    private bool _isExpanded;

    public IReadOnlyList<SchemaTreeNodeViewModel> Children => _children;

    public void SetChildren(IReadOnlyList<SchemaTreeNodeViewModel> children)
    {
        _lazyChildrenFactory = null;
        _children = children.Count == 0 ? EmptyChildren : children;
    }

    public void SetLazyChildren(Func<IReadOnlyList<SchemaTreeNodeViewModel>> factory)
    {
        _lazyChildrenFactory = factory;
        _children = new ObservableCollection<SchemaTreeNodeViewModel> { LazyPlaceholder };
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (!value || _lazyChildrenFactory is null)
            return;

        var factory = _lazyChildrenFactory;
        _lazyChildrenFactory = null;
        var materialized = factory();

        if (_children is ObservableCollection<SchemaTreeNodeViewModel> obs)
        {
            obs.Clear();
            foreach (var child in materialized)
                obs.Add(child);
        }
        else
        {
            _children = materialized.Count == 0 ? EmptyChildren : materialized;
            OnPropertyChanged(nameof(Children));
        }
    }
}
