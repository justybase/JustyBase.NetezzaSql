using JustyBase.Oracle.Abstractions;
using JustyBase.Oracle.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.Oracle.DependencyInjection;

/// <summary>
/// Extension methods for registering JustyBase.Oracle services with the DI container.
/// <code>
/// services.AddJustyBaseOracle();
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers all JustyBase.Oracle services as singletons.</summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddJustyBaseOracle(this IServiceCollection services)
    {
        services.AddSingleton<IOracleSchemaProviderAdapter>(_ => OracleSchemaProviderAdapter.Default);
        services.AddSingleton(_ => new OracleSchemaCache());
        return services;
    }
}
