using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace MinimalApi.Extensions.Cache.Npgsql;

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
}
