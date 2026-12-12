using JustyBase.MsSql.Abstractions;
using JustyBase.MsSql.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.MsSql.DependencyInjection;

/// <summary>
/// Extension methods for registering JustyBase.MsSql services with the DI container.
/// <code>
/// services.AddJustyBaseMsSql();
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers all JustyBase.MsSql services as singletons.</summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddJustyBaseMsSql(this IServiceCollection services)
    {
        services.AddSingleton<IMsSqlSchemaProviderAdapter>(_ => MsSqlSchemaProviderAdapter.Default);
        services.AddSingleton(_ => new MsSqlSchemaCache());
        return services;
    }
}
