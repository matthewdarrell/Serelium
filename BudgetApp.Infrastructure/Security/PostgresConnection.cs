using Npgsql;

namespace BudgetApp.Infrastructure.Security;

public static class PostgresConnection
{
    /// <summary>
    /// When <paramref name="requireSsl"/> is true, force Npgsql SSL Mode to Require
    /// unless the connection string already asks for VerifyCA or VerifyFull.
    /// </summary>
    public static string ApplySsl(string connectionString, bool requireSsl)
    {
        if (!requireSsl)
            return connectionString;

        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (builder.SslMode is SslMode.VerifyCA or SslMode.VerifyFull or SslMode.Require)
            return connectionString;

        builder.SslMode = SslMode.Require;
        return builder.ConnectionString;
    }
}
