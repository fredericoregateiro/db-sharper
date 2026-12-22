using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using DbSharper.Core.Models;

namespace DbSharper.ViewModels;

public enum SchemaNodeKind
{
    Database,
    Schema,
    Folder,
    Table,
    View,
    Procedure,
    Function,
    Trigger,
    Sequence,
    Event,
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
    public string? ObjectName { get; init; }
    public string? SpecificIdentifier { get; init; }
    public bool IsMaterializedView { get; init; }
    public int Depth { get; init; }
    public Thickness IndentMargin => new(Depth * 16, 0, 0, 0);
    public SchemaTreeNodeViewModel? Parent { get; init; }

    public SchemaObjectRef? ToSchemaObjectRef()
    {
        return Kind switch
        {
            SchemaNodeKind.Table when !string.IsNullOrWhiteSpace(TableName ?? ObjectName) =>
                new SchemaObjectRef(SchemaObjectKind.Table, SchemaName, (TableName ?? ObjectName)!),
            SchemaNodeKind.View when !string.IsNullOrWhiteSpace(TableName ?? ObjectName) =>
                new SchemaObjectRef(
                    IsMaterializedView ? SchemaObjectKind.MaterializedView : SchemaObjectKind.View,
                    SchemaName,
                    (TableName ?? ObjectName)!),
            SchemaNodeKind.Procedure when !string.IsNullOrWhiteSpace(ObjectName ?? Title) =>
                new SchemaObjectRef(SchemaObjectKind.Procedure, SchemaName, (ObjectName ?? Title)!, SpecificIdentifier: SpecificIdentifier),
            SchemaNodeKind.Function when !string.IsNullOrWhiteSpace(ObjectName ?? Title) =>
                new SchemaObjectRef(SchemaObjectKind.Function, SchemaName, (ObjectName ?? Title)!, SpecificIdentifier: SpecificIdentifier),
            SchemaNodeKind.Trigger when !string.IsNullOrWhiteSpace(ObjectName ?? Title) =>
                new SchemaObjectRef(SchemaObjectKind.Trigger, SchemaName, (ObjectName ?? Title)!, ParentTableName: TableName, SpecificIdentifier: SpecificIdentifier),
            SchemaNodeKind.Sequence when !string.IsNullOrWhiteSpace(ObjectName ?? Title) =>
                new SchemaObjectRef(SchemaObjectKind.Sequence, SchemaName, (ObjectName ?? Title)!),
            SchemaNodeKind.Event when !string.IsNullOrWhiteSpace(ObjectName ?? Title) =>
                new SchemaObjectRef(SchemaObjectKind.Event, SchemaName, (ObjectName ?? Title)!),
            _ => null
        };
    }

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
