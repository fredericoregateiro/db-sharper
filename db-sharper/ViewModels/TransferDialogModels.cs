using CommunityToolkit.Mvvm.ComponentModel;
using DbSharper.Core.Models;
using DbSharper.Core.Transfer;

namespace DbSharper.ViewModels;

public sealed record BackupFormatOption(string Label, BackupFormat Format)
{
    public override string ToString() => Label;
}

public sealed record TransferMethodOption(string Label, TransferMethod Method)
{
    public override string ToString() => Label;
}

public sealed record TransferScopeOption(string Label, TransferScope Scope)
{
    public override string ToString() => Label;
}

public sealed record TargetDatabaseModeOption(string Label, TargetDatabaseMode Mode)
{
    public override string ToString() => Label;
}

public partial class SelectableTableViewModel : ObservableObject
{
    public string Schema { get; }
    public string Name { get; }
    public long? EstimatedRowCount { get; }
    public string DisplayName { get; }
    public string RowsText { get; }

    [ObservableProperty]
    public partial bool IsSelected { get; set; } = true;

    public SelectableTableViewModel(TableInfo table, bool isSelected = true)
    {
        Schema = table.Schema;
        Name = table.Name;
        EstimatedRowCount = table.EstimatedRowCount;
        DisplayName = string.IsNullOrWhiteSpace(table.Schema) || table.Schema.Equals("main", StringComparison.OrdinalIgnoreCase)
            ? table.Name
            : $"{table.Schema}.{table.Name}";
        RowsText = table.EstimatedRowCount.HasValue ? $"~{table.EstimatedRowCount.Value:N0} rows" : string.Empty;
        IsSelected = isSelected;
    }

    public TableRef ToTableRef() => new(Schema, Name);
}

public static class TransferUiFormatting
{
    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int idx = 0;
        while (value >= 1024 && idx < units.Length - 1)
        {
            value /= 1024;
            idx++;
        }
        return idx == 0 ? $"{bytes:N0} B" : $"{value:F1} {units[idx]}";
    }
}
