using JustyBase.Access.Abstractions;
using JustyBase.Access.Schema;
using Microsoft.Extensions.DependencyInjection;

namespace JustyBase.Access.DependencyInjection;

/// <summary>
/// Extension methods for registering JustyBase.Access services with the DI container.
/// <code>
/// services.AddJustyBaseAccess();
/// </code>
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>Registers all JustyBase.Access services as singletons.</summary>
    /// <param name="services">The <see cref="IServiceCollection"/> to add services to.</param>
    /// <returns>The same service collection for chaining.</returns>
    public static IServiceCollection AddJustyBaseAccess(this IServiceCollection services)
    {
        services.AddSingleton<IAccessSchemaProviderAdapter>(_ => AccessSchemaProviderAdapter.Default);
        services.AddSingleton(_ => new AccessSchemaCache());
        return services;
    }
}
