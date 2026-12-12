using JustyBase.Db2.Abstractions;
using JustyBase.Db2.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.Db2.DependencyInjection;

/// <summary>
/// Extension methods for registering JustyBase.Db2 services with the DI container.
/// <code>
/// services.AddJustyBaseDb2();
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers all JustyBase.Db2 services as singletons.</summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddJustyBaseDb2(this IServiceCollection services)
    {
        services.AddSingleton<IDb2SchemaProviderAdapter>(_ => Db2SchemaProviderAdapter.Default);
        services.AddSingleton(_ => new Db2SchemaCache());
        return services;
    }
}
