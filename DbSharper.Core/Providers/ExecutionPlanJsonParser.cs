using System.Text.Json;
using DbSharper.Core.Models;

namespace DbSharper.Core.Providers;

public static class ExecutionPlanJsonParser
{
    public static List<ExecutionPlanNode> ParsePostgresJson(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
            return [];

        using var doc = JsonDocument.Parse(jsonText);
        var roots = new List<ExecutionPlanNode>();

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("Plan", out var planEl))
                    roots.Add(ParsePostgresNode(planEl));
            }
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                 doc.RootElement.TryGetProperty("Plan", out var singlePlan))
        {
            roots.Add(ParsePostgresNode(singlePlan));
        }

        return roots;
    }

    private static ExecutionPlanNode ParsePostgresNode(JsonElement el)
    {
        var children = new List<ExecutionPlanNode>();
        if (el.TryGetProperty("Plans", out var childArray) && childArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in childArray.EnumerateArray())
                children.Add(ParsePostgresNode(child));
        }

        return new ExecutionPlanNode
        {
            NodeType = GetString(el, "Node Type") ?? "Plan Node",
            RelationName = GetString(el, "Relation Name"),
            Alias = GetString(el, "Alias"),
            StartupCost = GetDouble(el, "Startup Cost"),
            TotalCost = GetDouble(el, "Total Cost"),
            EstimatedRows = GetDouble(el, "Plan Rows"),
            ActualRows = GetDouble(el, "Actual Rows"),
            ActualTimeMs = GetDouble(el, "Actual Total Time"),
            Filter = GetString(el, "Filter") ?? GetString(el, "Index Cond") ?? GetString(el, "Hash Cond"),
            IndexName = GetString(el, "Index Name"),
            Detail = GetString(el, "Join Type") is { } jt ? $"Join: {jt}" : null,
            Children = children
        };
    }

    public static List<ExecutionPlanNode> ParseMySqlJson(string jsonText)
    {
        if (string.IsNullOrWhiteSpace(jsonText))
            return [];

        using var doc = JsonDocument.Parse(jsonText);
        if (doc.RootElement.TryGetProperty("query_block", out var qb))
            return [ParseMySqlQueryBlock(qb)];

        return [];
    }

    private static ExecutionPlanNode ParseMySqlQueryBlock(JsonElement qb)
    {
        var children = new List<ExecutionPlanNode>();

        if (qb.TryGetProperty("table", out var singleTable))
            children.Add(ParseMySqlTableNode(singleTable));

        if (qb.TryGetProperty("nested_loop", out var nestedLoop) && nestedLoop.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in nestedLoop.EnumerateArray())
            {
                if (entry.TryGetProperty("table", out var tbl))
                    children.Add(ParseMySqlTableNode(tbl));
            }
        }

        if (qb.TryGetProperty("ordering_operation", out var ordering))
        {
            var sortNode = new ExecutionPlanNode
            {
                NodeType = "Ordering / Filesort",
                Children = ordering.TryGetProperty("nested_loop", out _) || ordering.TryGetProperty("table", out _)
                    ? [ParseMySqlQueryBlock(ordering)]
                    : []
            };
            children.Add(sortNode);
        }

        double? totalCost = null;
        if (qb.TryGetProperty("cost_info", out var ci))
            totalCost = ParseFlexibleDouble(ci, "query_cost");

        return new ExecutionPlanNode
        {
            NodeType = "Query Block",
            TotalCost = totalCost,
            Detail = qb.TryGetProperty("select_id", out var sid) ? $"select_id={sid}" : null,
            Children = children
        };
    }

    private static ExecutionPlanNode ParseMySqlTableNode(JsonElement tbl)
    {
        double? totalCost = null;
        if (tbl.TryGetProperty("cost_info", out var ci))
            totalCost = ParseFlexibleDouble(ci, "prefix_cost") ?? ParseFlexibleDouble(ci, "read_cost");

        return new ExecutionPlanNode
        {
            NodeType = $"Access ({GetString(tbl, "access_type") ?? "scan"})",
            RelationName = GetString(tbl, "table_name"),
            EstimatedRows = GetDouble(tbl, "rows_examined_per_scan") ?? GetDouble(tbl, "rows_produced_per_join"),
            TotalCost = totalCost,
            IndexName = GetString(tbl, "key"),
            Filter = GetString(tbl, "attached_condition")
        };
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? GetDouble(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static double? ParseFlexibleDouble(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v))
            return null;
        if (v.ValueKind == JsonValueKind.Number)
            return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }
}
