using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using DbSharper.Core.Models;

namespace DbSharper.ViewModels;

public sealed record ConnectionGroupOption(string? Id, string Name)
{
    public override string ToString() => Name;
}

public partial class ConnectionGroupItemViewModel(ConnectionGroup group) : ObservableObject
{
    public ConnectionGroup Group { get; } = group;

    public string Id => Group.Id;
    public string Name => Group.Name;

    [ObservableProperty]
    public partial bool IsExpanded { get; set; } = true;

    [ObservableProperty]
    public partial int ConnectedCount { get; set; }

    [ObservableProperty]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    public partial bool CanMoveUp { get; set; }

    [ObservableProperty]
    public partial bool CanMoveDown { get; set; }

    [ObservableProperty]
    public partial bool IsPendingDelete { get; set; }

    [ObservableProperty]
    public partial bool IsDropTargetBefore { get; set; }

    [ObservableProperty]
    public partial bool IsDropTargetAfter { get; set; }

    [ObservableProperty]
    public partial bool IsDropTargetInside { get; set; }

    public string CountBadge => $"{ConnectedCount}/{TotalCount}";
    public bool CanDelete => TotalCount == 0;
    public bool HasConnections => TotalCount > 0;
    public string DeleteTooltip => TotalCount > 0
        ? ConnectionGrouping.GetDeleteBlockedMessage(Name, TotalCount)
        : "Delete group";

    partial void OnConnectedCountChanged(int value) => OnPropertyChanged(nameof(CountBadge));

    partial void OnTotalCountChanged(int value)
    {
        OnPropertyChanged(nameof(CountBadge));
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(HasConnections));
        OnPropertyChanged(nameof(DeleteTooltip));
    }

    public void NotifyMetadataChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DeleteTooltip));
    }
}

public partial class ConnectionTreeRowViewModel : ObservableObject
{
    public ConnectionGroupItemViewModel? Group { get; private init; }
    public ConnectionItemViewModel? Connection { get; private init; }

    public bool IsGroup => Group is not null;
    public bool IsConnection => Connection is not null;
    public bool IsGroupedConnection => Connection is not null && !string.IsNullOrWhiteSpace(Connection.GroupId);
    public Thickness RowIndentMargin => IsGroupedConnection ? new Thickness(18, 0, 0, 0) : new Thickness(0);

    [ObservableProperty]
    public partial bool IsDropTargetBefore { get; set; }

    [ObservableProperty]
    public partial bool IsDropTargetAfter { get; set; }

    [ObservableProperty]
    public partial bool IsDropTargetInside { get; set; }

    public static ConnectionTreeRowViewModel FromGroup(ConnectionGroupItemViewModel group) =>
        new() { Group = group };

    public static ConnectionTreeRowViewModel FromConnection(ConnectionItemViewModel connection) =>
        new() { Connection = connection };
}

public sealed class QuickConnectionRowViewModel
{
    public ConnectionGroupItemViewModel? Group { get; init; }
    public ConnectionItemViewModel? Connection { get; init; }
    public string? SectionLabel { get; init; }

    public bool IsGroupHeader => Group is not null;
    public bool IsSectionHeader => Group is null && Connection is null && !string.IsNullOrWhiteSpace(SectionLabel);
    public bool IsConnection => Connection is not null;
    public bool IsIndented { get; init; }
    public Thickness ItemMargin => IsIndented ? new Thickness(12, 0, 0, 0) : new Thickness(0);
}
