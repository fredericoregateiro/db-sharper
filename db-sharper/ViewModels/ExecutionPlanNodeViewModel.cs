using System.Collections.ObjectModel;
using DbSharper.Core.Models;

namespace DbSharper.ViewModels;

public sealed class ExecutionPlanNodeViewModel
{
    public string Title { get; }
    public string Detail { get; }
    public bool HasMisestimate { get; }
    public bool HasDetail => !string.IsNullOrWhiteSpace(Detail);
    public ObservableCollection<ExecutionPlanNodeViewModel> Children { get; } = [];

    public ExecutionPlanNodeViewModel(ExecutionPlanNode node)
    {
        Title = node.SummaryLabel;
        HasMisestimate = node.HasMisestimate;

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(node.IndexName)) parts.Add($"Index: {node.IndexName}");
        if (!string.IsNullOrWhiteSpace(node.Filter)) parts.Add($"Filter: {node.Filter}");
        if (!string.IsNullOrWhiteSpace(node.Detail)) parts.Add(node.Detail);
        Detail = string.Join("  |  ", parts);

        foreach (var child in node.Children)
            Children.Add(new ExecutionPlanNodeViewModel(child));
    }
}
