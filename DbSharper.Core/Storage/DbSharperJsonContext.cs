using System.Text.Json.Serialization;
using DbSharper.Core.Models;
using DbSharper.Core.Transfer;

namespace DbSharper.Core.Storage;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(List<ConnectionProfile>))]
[JsonSerializable(typeof(List<ConnectionGroup>))]
[JsonSerializable(typeof(SshTunnelConfig))]
[JsonSerializable(typeof(List<QueryHistoryEntry>))]
[JsonSerializable(typeof(WorkspaceSession))]
[JsonSerializable(typeof(DatabaseTabWorkspace))]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(CliToolsConfig))]
public sealed partial class DbSharperJsonContext : JsonSerializerContext
{
}
