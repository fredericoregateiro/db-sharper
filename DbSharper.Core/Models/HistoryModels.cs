namespace DbSharper.Core.Models;

public sealed class QueryHistoryEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ConnectionId { get; set; } = string.Empty;
    public string ConnectionName { get; set; } = string.Empty;
    public DatabaseEngine Engine { get; set; }
    public string Sql { get; set; } = string.Empty;
    public DateTimeOffset ExecutedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public double DurationMs { get; set; }
    public int RowCount { get; set; }
    public bool Succeeded { get; set; }
    public string? ErrorMessage { get; set; }
}
