using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace ShiftScheduler.Api.Data;

internal static class DatabaseSetup
{
    internal const string DefaultSqlite = "Data Source=shift-scheduler.db";

    internal static IServiceCollection AddSchedulingDatabase(this IServiceCollection services)
    {
        services.AddDbContext<SqliteSchedulingDbContext>((provider, options) =>
        {
            var configuration = provider.GetRequiredService<IConfiguration>();
            options.UseSqlite(SqliteConnection(configuration.GetConnectionString("Scheduling") ?? DefaultSqlite));
        });
        services.AddDbContext<SqlServerSchedulingDbContext>((provider, options) =>
        {
            var connection = provider.GetRequiredService<IConfiguration>().GetConnectionString("Scheduling");
            if (string.IsNullOrWhiteSpace(connection))
            {
                throw new InvalidOperationException("Configure ConnectionStrings:Scheduling to use SQL Server.");
            }
            options.UseSqlServer(connection);
        });
        services.AddScoped<SchedulingDbContext>(provider =>
            (provider.GetRequiredService<IConfiguration>()["Database:Provider"] ?? "Sqlite") switch
            {
                "Sqlite" => provider.GetRequiredService<SqliteSchedulingDbContext>(),
                "SqlServer" => provider.GetRequiredService<SqlServerSchedulingDbContext>(),
                _ => throw new InvalidOperationException("Database:Provider must be Sqlite or SqlServer.")
            });
        return services;
    }

    internal static string SqliteConnection(string connection) =>
        new SqliteConnectionStringBuilder(connection) { ForeignKeys = true }.ToString();
}

public sealed class SqliteDesignFactory : IDesignTimeDbContextFactory<SqliteSchedulingDbContext>
{
    public SqliteSchedulingDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<SqliteSchedulingDbContext>().UseSqlite(DatabaseSetup.SqliteConnection(
            Environment.GetEnvironmentVariable("ConnectionStrings__Scheduling") ?? DatabaseSetup.DefaultSqlite)).Options);
}

public sealed class SqlServerDesignFactory : IDesignTimeDbContextFactory<SqlServerSchedulingDbContext>
{
    public SqlServerSchedulingDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<SqlServerSchedulingDbContext>().UseSqlServer(
            Environment.GetEnvironmentVariable("ConnectionStrings__Scheduling") ??
            "Server=localhost;Database=ShiftScheduler;Integrated Security=true;Encrypt=true").Options);
}
