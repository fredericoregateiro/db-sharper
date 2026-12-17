using DbSharper.Core.Providers;
using Xunit;

namespace DbSharper.Tests;

public sealed class ExecutionPlanParserTests
{
    [Fact]
    public void ParsePostgresJson_DetectsMisestimatesAndNestedNodes()
    {
        const string json = """
            [
              {
                "Plan": {
                  "Node Type": "Hash Join",
                  "Startup Cost": 12.5,
                  "Total Cost": 450.25,
                  "Plan Rows": 100,
                  "Actual Rows": 5000,
                  "Actual Total Time": 14.2,
                  "Plans": [
                    {
                      "Node Type": "Seq Scan",
                      "Relation Name": "orders",
                      "Plan Rows": 100,
                      "Actual Rows": 5000,
                      "Actual Total Time": 6.1
                    }
                  ]
                }
              }
            ]
            """;

        var roots = ExecutionPlanJsonParser.ParsePostgresJson(json);
        var root = Assert.Single(roots);
        Assert.Equal("Hash Join", root.NodeType);
        Assert.True(root.HasMisestimate);

        var child = Assert.Single(root.Children);
        Assert.Equal("orders", child.RelationName);
        Assert.True(child.HasMisestimate);
        Assert.Contains("[MISESTIMATE]", child.SummaryLabel);
    }

    [Fact]
    public void ParseMySqlJson_ParsesNestedLoopTables()
    {
        const string json = """
            {
              "query_block": {
                "select_id": 1,
                "cost_info": { "query_cost": "12.40" },
                "nested_loop": [
                  {
                    "table": {
                      "table_name": "orders",
                      "access_type": "ref",
                      "key": "idx_orders_customer",
                      "rows_examined_per_scan": 12,
                      "cost_info": { "prefix_cost": "4.20" }
                    }
                  }
                ]
              }
            }
            """;

        var roots = ExecutionPlanJsonParser.ParseMySqlJson(json);
        var root = Assert.Single(roots);
        Assert.Equal(12.40, root.TotalCost);
        var tbl = Assert.Single(root.Children);
        Assert.Equal("orders", tbl.RelationName);
        Assert.Equal("idx_orders_customer", tbl.IndexName);
    }
}
