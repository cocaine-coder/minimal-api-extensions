using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MinimalApi.Extensions.Npgsql.Cache;
using MinimalApi.Extensions.Npgsql.Geo;
using MinimalApi.Extensions.Npgsql.MessageQueue;

namespace MinimalApi.Extensions.Npgsql;

/// <summary>
/// DI entry points for the PostgreSQL building blocks: distributed cache, message queue / event bus
/// and the PostGIS tile / GeoJSON reader.
/// </summary>
public static class Extensions
{
    /// <summary>
    /// Replaces any previously registered <see cref="IDistributedCache"/> with a PostgreSQL-backed one
    /// (e.g. call this instead of <c>AddStackExchangeRedis</c>).
    /// </summary>
    public static IServiceCollection AddNpgsqlCache(this IServiceCollection services, string connectionString) =>
        services.AddNpgsqlCache(options => options.ConnectionString = connectionString);

    /// <summary>
    /// Replaces any previously registered <see cref="IDistributedCache"/> with a PostgreSQL-backed one.
    /// </summary>
    public static IServiceCollection AddNpgsqlCache(this IServiceCollection services, string connectionString, Action<NpgsqlCacheOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);
        return services.AddNpgsqlCache(options =>
        {
            options.ConnectionString = connectionString;
            configureOptions(options);
        });
    }

    /// <summary>
    /// Replaces any previously registered <see cref="IDistributedCache"/> with a PostgreSQL-backed one.
    /// Options go through the standard <c>IOptions&lt;T&gt;</c> pipeline, so additional
    /// <c>services.Configure&lt;NpgsqlCacheOptions&gt;(...)</c> calls (e.g. configuration binding) are honored.
    /// Invalid options throw at host startup, when the cache or the cleanup service is first constructed.
    /// </summary>
    public static IServiceCollection AddNpgsqlCache(this IServiceCollection services, Action<NpgsqlCacheOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureOptions);

        services.AddOptions();
        services.Configure(configureOptions);

        services.TryAddSingleton<NpgsqlCache>();
        services.RemoveAll<IDistributedCache>();
        services.AddSingleton<IDistributedCache>(sp => sp.GetRequiredService<NpgsqlCache>());

        // TryAddEnumerable: repeated AddNpgsqlCache calls must not stack duplicate cleanup loops.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, NpgsqlCacheCleanupService>());

        return services;
    }

    /// <summary>
    /// Registers the PostgreSQL-backed <see cref="IWorkQueue"/> (competing consumers) and
    /// <see cref="IEventBus"/> (durable pub/sub), plus the background retention cleanup.
    /// Options go through the standard <c>IOptions&lt;T&gt;</c> pipeline; invalid options throw
    /// at host startup when the services are first constructed.
    /// </summary>
    public static IServiceCollection AddNpgsqlMessageQueue(
        this IServiceCollection services,
        string connectionString,
        Action<NpgsqlMessageQueueOptions>? configureOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(connectionString);

        services.AddOptions();
        services.Configure<NpgsqlMessageQueueOptions>(options =>
        {
            options.ConnectionString = connectionString;
            configureOptions?.Invoke(options);
        });

        services.TryAddSingleton<NpgsqlWorkQueue>();
        services.TryAddSingleton<NpgsqlEventBus>();
        services.TryAddSingleton<IWorkQueue>(sp => sp.GetRequiredService<NpgsqlWorkQueue>());
        services.TryAddSingleton<IEventBus>(sp => sp.GetRequiredService<NpgsqlEventBus>());

        // TryAddEnumerable: repeated registration must not stack duplicate cleanup loops.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, NpgsqlMessageQueueCleanupService>());

        return services;
    }


    /// <summary>
    /// Registers the PostGIS tile / GeoJSON reader. The connection string is a per-call argument
    /// (not options) on purpose, so one process can read tiles from several databases.
    /// </summary>
    public static IServiceCollection AddPostgisServices(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        // TryAdd: 重复注册不应覆盖或叠加实现
        services.TryAddSingleton<IPostgisGeoQuery, PostgisGeoQuery>();
        return services;
    }

    internal static void ThrowIfNullOrWhiteSpace(this string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentNullException(name);
    }
}
