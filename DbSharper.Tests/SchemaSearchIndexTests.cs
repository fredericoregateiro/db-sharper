using System.Collections.Specialized;
using System.Diagnostics;
using DbSharper.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace DbSharper.Tests;

public sealed class SchemaSearchIndexTests
{
    private readonly ITestOutputHelper _output;

    public SchemaSearchIndexTests(ITestOutputHelper output)
    {
        _output = output;
    }

    private static DatabaseSchema CreateSampleSchema() => new()
    {
        DatabaseName = "solria_web",
        Schemas =
        [
            new SchemaGroup
            {
                Name = "billing",
                Tables =
                [
                    new TableInfo
                    {
                        Schema = "billing",
                        Name = "billing_documents",
                        EstimatedRowCount = 12500,
                        Columns =
                        [
                            new ColumnInfo { Name = "Id", DataType = "int(11)", IsPrimaryKey = true, IsNullable = false },
                            new ColumnInfo { Name = "DocumentTypeId", DataType = "int(11)", IsNullable = false },
                            new ColumnInfo { Name = "CustomerName", DataType = "varchar(120)", IsNullable = true }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "billing",
                        Name = "billing_documents_constraint",
                        Columns =
                        [
                            new ColumnInfo { Name = "Id", DataType = "int(11)", IsPrimaryKey = true, IsNullable = false },
                            new ColumnInfo { Name = "ConstraintName", DataType = "varchar(64)", IsNullable = false }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "billing",
                        Name = "invoices",
                        IsView = true,
                        Columns =
                        [
                            new ColumnInfo { Name = "InvoiceId", DataType = "bigint", IsPrimaryKey = true, IsNullable = false },
                            new ColumnInfo { Name = "BillingPeriod", DataType = "varchar(16)", IsNullable = false },
                            new ColumnInfo { Name = "Total", DataType = "decimal(10,2)", IsNullable = false }
                        ]
                    }
                ]
            },
            new SchemaGroup
            {
                Name = "public",
                Tables =
                [
                    new TableInfo
                    {
                        Schema = "public",
                        Name = "users",
                        Columns =
                        [
                            new ColumnInfo { Name = "id", DataType = "uuid", IsPrimaryKey = true, IsNullable = false },
                            new ColumnInfo { Name = "email", DataType = "text", IsNullable = false }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "public",
                        Name = "user_roles",
                        Columns =
                        [
                            new ColumnInfo { Name = "user_id", DataType = "uuid", IsNullable = false },
                            new ColumnInfo { Name = "role_id", DataType = "int", IsNullable = false }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "public",
                        Name = "audit_user_log",
                        Columns =
                        [
                            new ColumnInfo { Name = "log_id", DataType = "bigint", IsPrimaryKey = true, IsNullable = false }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "public",
                        Name = "abusers_cache",
                        Columns =
                        [
                            new ColumnInfo { Name = "cache_key", DataType = "text", IsPrimaryKey = true, IsNullable = false }
                        ]
                    },
                    new TableInfo
                    {
                        Schema = "public",
                        Name = "accounts",
                        Columns =
                        [
                            new ColumnInfo { Name = "owner_user", DataType = "uuid", IsNullable = true },
                            new ColumnInfo { Name = "status", DataType = "text", IsNullable = false }
                        ]
                    }
                ]
            }
        ]
    };

    [Fact]
    public void Search_EmptyOrWhitespace_ReturnsAllSchemasAndTablesInOrder()
    {
        var index = SchemaSearchIndex.Build(CreateSampleSchema());

        var emptyResult = index.Search("");
        var wsResult = index.Search("   ");

        Assert.False(emptyResult.IsFiltered);
        Assert.False(wsResult.IsFiltered);
        Assert.Equal(8, emptyResult.TotalMatchedTables);
        Assert.Equal(2, emptyResult.Groups.Count);
        Assert.Equal("billing", emptyResult.Groups[0].Schema.Name);
        Assert.Equal("billing_documents", emptyResult.Groups[0].Matches[0].Table.Name);
        Assert.Equal("invoices", emptyResult.Groups[0].Matches[2].Table.Name);
        Assert.Equal("public", emptyResult.Groups[1].Schema.Name);
        Assert.Equal(5, emptyResult.Groups[1].Matches.Count);
        Assert.All(emptyResult.Groups[0].Matches, m =>
        {
            Assert.True(m.MatchedByTableName);
            Assert.Empty(m.MatchingColumns);
        });
    }

    [Fact]
    public void Search_TableNameAndQualifiedName_AreCaseInsensitive()
    {
        var index = SchemaSearchIndex.Build(CreateSampleSchema());

        var tableResult = index.Search("INVOICES");
        Assert.True(tableResult.IsFiltered);
        Assert.Equal(1, tableResult.TotalMatchedTables);
        Assert.Equal("invoices", tableResult.Groups[0].Matches[0].Table.Name);
        Assert.True(tableResult.Groups[0].Matches[0].MatchedByTableName);
        Assert.Equal(400, tableResult.Groups[0].Matches[0].Score);

        var qualifiedResult = index.Search("BILLING.INVO");
        Assert.True(qualifiedResult.IsFiltered);
        Assert.Equal(1, qualifiedResult.TotalMatchedTables);
        Assert.Equal("invoices", qualifiedResult.Groups[0].Matches[0].Table.Name);
        Assert.True(qualifiedResult.Groups[0].Matches[0].MatchedByTableName);
    }

    [Fact]
    public void Search_ByColumnOnly_ReturnsOnlyMatchingColumnsAndMarksTableNameFalse()
    {
        var index = SchemaSearchIndex.Build(CreateSampleSchema());

        var result = index.Search("ConstraintName");

        Assert.True(result.IsFiltered);
        Assert.Equal(1, result.TotalMatchedTables);
        var match = result.Groups[0].Matches[0];
        Assert.Equal("billing_documents_constraint", match.Table.Name);
        Assert.False(match.MatchedByTableName);
        Assert.Single(match.MatchingColumns);
        Assert.Equal("ConstraintName", match.MatchingColumns[0].Name);
        Assert.Equal("varchar(64) NOT NULL", match.MatchingColumns[0].Subtitle);
    }

    [Fact]
    public void Search_TableMatchWithNoMatchingColumns_KeepsMatchingColumnsEmpty()
    {
        var index = SchemaSearchIndex.Build(CreateSampleSchema());

        var result = index.Search("billing_doc");

        Assert.Equal(2, result.TotalMatchedTables);
        var first = result.Groups[0].Matches[0];
        Assert.Equal("billing_documents", first.Table.Name);
        Assert.True(first.MatchedByTableName);
        Assert.Empty(first.MatchingColumns);
    }

    [Fact]
    public void Search_MultiToken_MatchesTablePlusRemainingColumnTokens()
    {
        var index = SchemaSearchIndex.Build(CreateSampleSchema());

        var result = index.Search("billing id");

        Assert.True(result.IsFiltered);
        Assert.Equal(3, result.TotalMatchedTables);
        var billingGroup = result.Groups.Single(g => g.Schema.Name == "billing");

        var docs = billingGroup.Matches.Single(m => m.Table.Name == "billing_documents");
        Assert.False(docs.MatchedByTableName);
        Assert.Equal(["Id", "DocumentTypeId"], docs.MatchingColumns.Select(c => c.Name).ToArray());

        var constraint = billingGroup.Matches.Single(m => m.Table.Name == "billing_documents_constraint");
        Assert.Equal(["Id"], constraint.MatchingColumns.Select(c => c.Name).ToArray());

        var invoices = billingGroup.Matches.Single(m => m.Table.Name == "invoices");
        Assert.Equal(["InvoiceId"], invoices.MatchingColumns.Select(c => c.Name).ToArray());
    }

    [Fact]
    public void Search_RanksExactThenPrefixThenWordBoundaryThenSubstringThenColumnOnly()
    {
        var schema = new DatabaseSchema
        {
            DatabaseName = "rank_db",
            Schemas =
            [
                new SchemaGroup
                {
                    Name = "public",
                    Tables =
                    [
                        new TableInfo
                        {
                            Schema = "public",
                            Name = "accounts",
                            Columns = [new ColumnInfo { Name = "owner_user", DataType = "int" }]
                        },
                        new TableInfo { Schema = "public", Name = "abusers_cache" },
                        new TableInfo { Schema = "public", Name = "audit_user_log" },
                        new TableInfo { Schema = "public", Name = "user_roles" },
                        new TableInfo { Schema = "public", Name = "users" },
                        new TableInfo { Schema = "public", Name = "user" }
                    ]
                }
            ]
        };

        var index = SchemaSearchIndex.Build(schema);
        var result = index.Search("user");
        var names = result.Groups[0].Matches.Select(m => m.Table.Name).ToArray();

        Assert.Equal(
            ["user", "users", "user_roles", "audit_user_log", "abusers_cache", "accounts"],
            names);
    }

    [Fact]
    public void BulkObservableCollection_EmitsSingleEventForBatchOperations()
    {
        var collection = new BulkObservableCollection<string>();
        var events = new List<NotifyCollectionChangedEventArgs>();
        collection.CollectionChanged += (_, e) => events.Add(e);

        collection.ReplaceAll(["a", "b", "c"]);
        Assert.Equal(["a", "b", "c"], collection);
        Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Reset, events[0].Action);

        events.Clear();
        collection.InsertRange(1, ["x", "y"]);
        Assert.Equal(["a", "x", "y", "b", "c"], collection);
        Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Add, events[0].Action);
        Assert.Equal(1, events[0].NewStartingIndex);
        Assert.Equal(2, events[0].NewItems?.Count);
        Assert.Equal("x", events[0].NewItems?[0]);
        Assert.Equal("y", events[0].NewItems?[1]);

        events.Clear();
        collection.RemoveRange(1, 2);
        Assert.Equal(["a", "b", "c"], collection);
        Assert.Single(events);
        Assert.Equal(NotifyCollectionChangedAction.Remove, events[0].Action);
        Assert.Equal(1, events[0].OldStartingIndex);
        Assert.Equal(2, events[0].OldItems?.Count);
        Assert.Equal("x", events[0].OldItems?[0]);
        Assert.Equal("y", events[0].OldItems?[1]);
    }

    [Fact]
    public void Performance_LargeSchema30000Columns_SearchesUnder50Ms()
    {
        const int tableCount = 1_000;
        const int columnsPerTable = 30;
        var tables = new List<TableInfo>(tableCount);

        for (int t = 0; t < tableCount; t++)
        {
            string prefix = (t % 5) switch
            {
                0 => "billing",
                1 => "catalog",
                2 => "orders",
                3 => "users",
                _ => "audit"
            };

            var cols = new List<ColumnInfo>(columnsPerTable);
            for (int c = 0; c < columnsPerTable; c++)
            {
                cols.Add(new ColumnInfo
                {
                    Name = c == 0 ? "id" : $"col_{c:D2}_value",
                    DataType = c == 0 ? "bigint" : "varchar(100)",
                    IsPrimaryKey = c == 0,
                    IsNullable = c != 0
                });
            }

            tables.Add(new TableInfo
            {
                Schema = "public",
                Name = $"{prefix}_entity_{t:D4}",
                Columns = cols
            });
        }

        var schema = new DatabaseSchema
        {
            DatabaseName = "perf_db",
            Schemas = [new SchemaGroup { Name = "public", Tables = tables }]
        };

        var buildSw = Stopwatch.StartNew();
        var index = SchemaSearchIndex.Build(schema);
        buildSw.Stop();

        Assert.Equal(tableCount, index.TotalTableCount);
        Assert.Equal(tableCount * columnsPerTable, index.TotalColumnCount);

        // Warm up JIT once
        _ = index.Search("warm");

        string[] queries = ["a", "bi", "col_15", "billing id"];
        foreach (var query in queries)
        {
            var sw = Stopwatch.StartNew();
            var result = index.Search(query);
            sw.Stop();

            _output.WriteLine($"Build={buildSw.ElapsedMilliseconds}ms Query='{query}' Matches={result.TotalMatchedTables} Elapsed={sw.Elapsed.TotalMilliseconds:F2}ms");
            Assert.True(result.TotalMatchedTables > 0);
            Assert.True(sw.Elapsed.TotalMilliseconds < 50, $"Query '{query}' took {sw.Elapsed.TotalMilliseconds:F2}ms (budget: 50ms).");
        }
    }

    [Fact]
    public void Search_IndexesAndFiltersProceduresFunctionsTriggersSequencesAndEvents()
    {
        var schema = new DatabaseSchema
        {
            DatabaseName = "app_db",
            Schemas =
            [
                new SchemaGroup
                {
                    Name = "public",
                    Tables =
                    [
                        new TableInfo { Schema = "public", Name = "orders" }
                    ],
                    Procedures =
                    [
                        new RoutineInfo { Schema = "public", Name = "sp_close_order", Kind = RoutineKind.Procedure, Arguments = "order_id int" }
                    ],
                    Functions =
                    [
                        new RoutineInfo { Schema = "public", Name = "fn_calc_tax", Kind = RoutineKind.Function, Arguments = "amount numeric", ReturnType = "numeric", Language = "plpgsql" }
                    ],
                    Triggers =
                    [
                        new TriggerInfo { Schema = "public", Name = "trg_orders_audit", TableName = "orders", Timing = "AFTER", Event = "INSERT" }
                    ],
                    Sequences =
                    [
                        new SequenceInfo { Schema = "public", Name = "orders_id_seq", DataType = "bigint" }
                    ],
                    Events =
                    [
                        new EventInfo { Schema = "public", Name = "ev_nightly_cleanup", Status = "ENABLED", Schedule = "EVERY 1 DAY" }
                    ]
                }
            ]
        };

        var index = SchemaSearchIndex.Build(schema);
        Assert.Equal(6, index.TotalObjectCount);
        Assert.Equal(1, index.TotalTableCount);

        var all = index.Search("");
        Assert.Equal(6, all.TotalMatchedObjects);
        Assert.Single(all.Groups[0].ProcedureMatches);
        Assert.Single(all.Groups[0].FunctionMatches);
        Assert.Single(all.Groups[0].TriggerMatches);
        Assert.Single(all.Groups[0].SequenceMatches);
        Assert.Single(all.Groups[0].EventMatches);

        // Single-token matches across object names and trigger parent table detail
        var ordersSearch = index.Search("orders");
        Assert.Single(ordersSearch.Groups[0].Matches);
        Assert.Single(ordersSearch.Groups[0].TriggerMatches);
        Assert.Single(ordersSearch.Groups[0].SequenceMatches);

        // Match routine only (no matching table)
        var taxSearch = index.Search("calc_tax");
        Assert.Equal(0, taxSearch.TotalMatchedTables);
        Assert.Equal(1, taxSearch.TotalMatchedObjects);
        Assert.Equal("fn_calc_tax", taxSearch.Groups[0].FunctionMatches[0].Object.Name);

        // Multi-token match using name + detail
        var eventSearch = index.Search("cleanup enabled");
        Assert.Equal(1, eventSearch.TotalMatchedObjects);
        Assert.Equal("ev_nightly_cleanup", eventSearch.Groups[0].EventMatches[0].Object.Name);

        var procSearch = index.Search("public order_id");
        Assert.Single(procSearch.Groups[0].ProcedureMatches);
        Assert.Equal("sp_close_order", procSearch.Groups[0].ProcedureMatches[0].Object.Name);
    }
}
