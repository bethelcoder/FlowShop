using Flowshop.BuildingBlocks.Messaging;
using Flowshop.Platform.Host;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Flowshop.DatabaseTests;

/// <summary>
/// A throwaway Postgres 17 in Docker, set up like production: migrations run as the admin user, and the
/// app connects as <c>flowshop_app</c> (not a superuser, not the table owner), so row-level security applies.
/// One container for all tests in this assembly.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private const string AppPassword = "app_test_only";
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17")
        .WithDatabase("flowshop")
        .Build();

    public WebApplicationFactory<Program> App { get; private set; } = default!;
    public string AdminConnectionString => _postgres.GetConnectionString();
    public string AppConnectionString { get; private set; } = default!;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        await using (var admin = new NpgsqlConnection(AdminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand(
                $"CREATE ROLE flowshop_app LOGIN PASSWORD '{AppPassword}' NOSUPERUSER NOBYPASSRLS; GRANT CONNECT ON DATABASE flowshop TO flowshop_app;", admin);
            await create.ExecuteNonQueryAsync();
        }

        AppConnectionString = new NpgsqlConnectionStringBuilder(AdminConnectionString) { Username = "flowshop_app", Password = AppPassword }.ToString();

        App = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.UseSetting("ConnectionStrings:Flowshop", AppConnectionString);
            b.UseSetting("Migrations:AdminConnectionString", AdminConnectionString);
            b.UseSetting("Outbox:Enabled", "false"); // tests drive the processor themselves
            b.UseSetting("RateLimits:Enabled", "false");
            b.UseSetting("Themes:ThemesRoot", "../../themes");
            b.ConfigureServices(s =>
            {
                s.AddMessageHandler<Ping, PingHandler>();
                s.AddMessageHandler<Explode, ExplodeHandler>();
            });
        });

        // The real migrations, exactly as `dotnet Flowshop.Platform.Host.dll migrate` runs them.
        await DatabaseMigrator.MigrateAsync(App.Services, App.Services.GetRequiredService<IConfiguration>());
    }

    public async Task DisposeAsync()
    {
        await App.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
