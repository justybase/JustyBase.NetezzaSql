using JustyBase.DuckDb.Abstractions;
using JustyBase.DuckDb.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.DuckDb.DependencyInjection;

/// <summary>
/// Extension methods for registering JustyBase.DuckDb services with the DI container.
/// <code>
/// services.AddJustyBaseDuckDb();
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers all JustyBase.DuckDb services as singletons.</summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddJustyBaseDuckDb(this IServiceCollection services)
    {
        services.AddSingleton<IDuckDbSchemaProviderAdapter>(_ => DuckDbSchemaProviderAdapter.Default);
        services.AddSingleton(_ => new DuckDbSchemaCache());
        return services;
    }
}
