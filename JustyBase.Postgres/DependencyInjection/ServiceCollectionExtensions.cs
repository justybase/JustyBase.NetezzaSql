using JustyBase.Postgres.Abstractions;
using JustyBase.Postgres.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.Postgres.DependencyInjection;

/// <summary>
/// Extension methods for registering JustyBase.Postgres services with the DI container.
/// <code>
/// services.AddJustyBasePostgres();
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers all JustyBase.Postgres services as singletons.</summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddJustyBasePostgres(this IServiceCollection services)
    {
        services.AddSingleton<IPostgresSchemaProviderAdapter>(_ => PostgresSchemaProviderAdapter.Default);
        services.AddSingleton(_ => new PostgresSchemaCache());
        return services;
    }
}
