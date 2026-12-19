using Avalonia;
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

    private Func<IReadOnlyList<SchemaTreeNodeViewModel>>? _lazyChildrenFactory;
    private IReadOnlyList<SchemaTreeNodeViewModel> _children = EmptyChildren;

    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string IconGlyph { get; init; } = string.Empty;
    public SchemaNodeKind Kind { get; init; }
    public string? SchemaName { get; init; }
    public string? TableName { get; init; }
    public int Depth { get; init; }
    public Thickness IndentMargin => new(Depth * 16, 0, 0, 0);
    public SchemaTreeNodeViewModel? Parent { get; init; }

    [ObservableProperty]
    private bool _isExpanded;

    public bool HasChildren => _lazyChildrenFactory is not null || _children.Count > 0;

    public IReadOnlyList<SchemaTreeNodeViewModel> Children => _children;

    public void SetChildren(IReadOnlyList<SchemaTreeNodeViewModel> children)
    {
        _lazyChildrenFactory = null;
        _children = children.Count == 0 ? EmptyChildren : children;
        OnPropertyChanged(nameof(HasChildren));
    }

    public void SetLazyChildren(Func<IReadOnlyList<SchemaTreeNodeViewModel>> factory)
    {
        _lazyChildrenFactory = factory;
        _children = EmptyChildren;
        OnPropertyChanged(nameof(HasChildren));
    }

    public IReadOnlyList<SchemaTreeNodeViewModel> MaterializeChildren()
    {
        if (_lazyChildrenFactory is not null)
        {
            var factory = _lazyChildrenFactory;
            _lazyChildrenFactory = null;
            var materialized = factory();
            _children = materialized.Count == 0 ? EmptyChildren : materialized;
            OnPropertyChanged(nameof(HasChildren));
        }

        return _children;
    }
}
