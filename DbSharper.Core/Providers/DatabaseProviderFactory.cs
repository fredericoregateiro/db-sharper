using DbSharper.Core.Models;

namespace DbSharper.Core.Providers;

public static class DatabaseProviderFactory
{
    public static IDatabaseProvider Create(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => new SqliteProvider(),
        DatabaseEngine.PostgreSql => new PostgresProvider(),
        DatabaseEngine.MySql => new MySqlProvider(DatabaseEngine.MySql),
        DatabaseEngine.MariaDb => new MySqlProvider(DatabaseEngine.MariaDb),
        _ => throw new NotSupportedException($"Database engine '{engine}' is not supported.")
    };
}
