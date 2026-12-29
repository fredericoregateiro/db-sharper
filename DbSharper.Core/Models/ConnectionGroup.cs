namespace DbSharper.Core.Models;

public sealed class ConnectionGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New Group";
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    public ConnectionGroup Clone() => new()
    {
        Id = Id,
        Name = Name,
        CreatedAtUtc = CreatedAtUtc
    };
}
