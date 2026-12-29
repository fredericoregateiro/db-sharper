namespace DbSharper.Core.Models;

public enum DatabaseEngine
{
    Sqlite,
    PostgreSql,
    MySql,
    MariaDb
}

public enum EnvironmentKind
{
    Development,
    Staging,
    Production,
    Custom
}

public enum AccessMode
{
    ReadOnly,
    ReadWriteSafe,
    Full
}

public enum SqlDangerLevel
{
    SafeRead,
    Write,
    Destructive
}

public enum CompletionItemKind
{
    Keyword,
    Table,
    View,
    Column,
    Procedure,
    JoinCondition,
    Function
}

public enum ResultViewMode
{
    Table,
    Json
}

public enum CsvEncoding
{
    Utf8,
    Utf8Bom,
    Iso88591,
    Windows1252,
    Utf16Le
}

public enum SshAuthMethod
{
    AgentOrConfig,
    PrivateKey,
    Password
}

public enum SshHostKeyPolicy
{
    AcceptNew,
    Strict,
    Disabled
}
