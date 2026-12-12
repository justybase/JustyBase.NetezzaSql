using JustyBase.MySql.Abstractions;
using JustyBase.MySql.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.MySql.DependencyInjection;

/// <summary>
/// Extension methods for registering JustyBase.MySql services with the DI container.
/// <code>
/// services.AddJustyBaseMySql();
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers all JustyBase.MySql services as singletons.</summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddJustyBaseMySql(this IServiceCollection services)
    {
        services.AddSingleton<IMySqlSchemaProviderAdapter>(_ => MySqlSchemaProviderAdapter.Default);
        services.AddSingleton(_ => new MySqlSchemaCache());
        return services;
    }
}
