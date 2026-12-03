using Flowshop.BuildingBlocks.Caching;
using Flowshop.BuildingBlocks.DataProtection;
using StackExchange.Redis;
using Flowshop.BuildingBlocks.Storefront;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Flowshop.ServiceDefaults;

/// <summary>
/// What every Flowshop app needs to run as many stateless instances behind a load balancer:
/// shared cache (Redis), shared Data Protection keys (Postgres), telemetry (OpenTelemetry),
/// health endpoints for the orchestrator, and correct client IPs behind a proxy.
/// </summary>
public static class ServiceDefaultsExtensions
{
    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder, string serviceName)
    {
        var config = builder.Configuration;
        var services = builder.Services;

        // ---- Telemetry: traces, metrics and logs over OTLP (Aspire dashboard locally; Grafana, Azure Monitor ... in production).
        builder.Logging.AddOpenTelemetry(o =>
        {
            o.IncludeFormattedMessage = true;
            o.IncludeScopes = true;
        });
        var otel = services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithMetrics(m => m
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter("Flowshop.*"))
            .WithTracing(t => t
                .AddAspNetCoreInstrumentation(o => o.Filter = http => !http.Request.Path.StartsWithSegments("/health"))
                .AddHttpClientInstrumentation()
                .AddSource("Npgsql")
                .AddSource("Flowshop.*"));
        if (!string.IsNullOrWhiteSpace(config["OTEL_EXPORTER_OTLP_ENDPOINT"])) otel.UseOtlpExporter();

        // ---- Shared cache. HybridCache = fast in-process copy (L1) + Redis shared by all instances (L2).
        var redis = config.GetConnectionString("Redis");
        // One shared connection for the data cache, the page cache and invalidation messages.
        var multiplexer = new Lazy<IConnectionMultiplexer>(() => ConnectionMultiplexer.Connect(redis!));
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddSingleton(_ => multiplexer.Value);
            services.AddStackExchangeRedisCache(o =>
            {
                o.ConnectionMultiplexerFactory = () => Task.FromResult(multiplexer.Value);
                o.InstanceName = "flowshop:";
            });
            services.AddSingleton<ICacheInvalidator, RedisCacheInvalidator>();
            services.AddHostedService<CacheInvalidationListener>();
        }
        services.TryAddSingleton<ICacheInvalidator, LocalCacheInvalidator>();
        services.AddHybridCache(o => o.DefaultEntryOptions = new()
        {
            Expiration = TimeSpan.FromMinutes(10),
            LocalCacheExpiration = TimeSpan.FromSeconds(30), // bounds how stale another instance's copy can be
        });

        // ---- Storefront pages: one shared output cache, so the Platform API can clear a store's pages on every instance.
        if (!string.IsNullOrWhiteSpace(redis))
            services.AddStackExchangeRedisOutputCache(o =>
            {
                o.ConnectionMultiplexerFactory = () => Task.FromResult(multiplexer.Value);
                o.InstanceName = "flowshop:pages:";
            });
        services.AddOutputCache();

        // ---- Data Protection keys in Postgres: cookies and protected values work across instances and restarts.
        var postgres = config.GetConnectionString("Flowshop");
        services.AddDbContext<KeysDbContext>(o => o.UseNpgsql(postgres,
            npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", KeysDbContext.Schema)));
        services.AddDataProtection()
            .SetApplicationName("Flowshop")
            .PersistKeysToDbContext<KeysDbContext>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<PreviewTokens>();

        // ---- Health: "live" = the process runs; "ready" = it can reach what it needs (send traffic).
        var health = services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);
        if (!string.IsNullOrWhiteSpace(postgres))
            health.AddCheck("postgres", new PostgresHealthCheck(postgres), tags: ["ready"]);
        if (!string.IsNullOrWhiteSpace(redis))
            health.AddCheck<RedisHealthCheck>("redis", tags: ["ready"]);

        // ---- Behind a load balancer / reverse proxy: trust X-Forwarded-For/Proto only when told to.
        if (config.GetValue<bool>("ForwardedHeaders:Enabled"))
        {
            services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
                // The platform's own network only: set ForwardedHeaders:KnownNetworks in production.
                o.KnownIPNetworks.Clear();
                o.KnownProxies.Clear();
                foreach (var network in config.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [])
                    o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            });
        }

        return builder;
    }

    /// <summary>Call first in the pipeline.</summary>
    public static WebApplication UseServiceDefaults(this WebApplication app)
    {
        if (app.Configuration.GetValue<bool>("ForwardedHeaders:Enabled")) app.UseForwardedHeaders();
        return app;
    }

    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = c => c.Tags.Contains("live") });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = _ => true });
        return app;
    }

    private sealed class PostgresHealthCheck(string connectionString) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            try
            {
                await using var connection = new NpgsqlConnection(connectionString);
                await connection.OpenAsync(ct);
                await using var command = new NpgsqlCommand("SELECT 1", connection);
                await command.ExecuteScalarAsync(ct);
                return HealthCheckResult.Healthy();
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy("Postgres is unreachable.", ex);
            }
        }
    }

    private sealed class RedisHealthCheck(IDistributedCache cache) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            try
            {
                await cache.GetAsync("health:ping", ct);
                return HealthCheckResult.Healthy();
            }
            catch (Exception ex)
            {
                return HealthCheckResult.Unhealthy("Redis is unreachable.", ex);
            }
        }
    }
}
