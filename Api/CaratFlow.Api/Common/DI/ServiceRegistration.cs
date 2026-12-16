using System.Reflection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CaratFlow.Api.Common.DI;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ScopedAttribute : Attribute;

[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SingletonAttribute : Attribute;

public sealed class BindingBuilder(IServiceCollection services, HashSet<Type> boundInterfaces)
{
    public void Scoped<TInterface, TImpl>()
        where TInterface : class
        where TImpl : class, TInterface
    {
        boundInterfaces.Add(typeof(TInterface));
        services.TryAddScoped<TImpl>();
        services.AddScoped<TInterface>(sp => sp.GetRequiredService<TImpl>());
    }

    public void Singleton<TInterface, TImpl>()
        where TInterface : class
        where TImpl : class, TInterface
    {
        boundInterfaces.Add(typeof(TInterface));
        services.TryAddSingleton<TImpl>();
        services.AddSingleton<TInterface>(sp => sp.GetRequiredService<TImpl>());
    }
}

public static class ServiceRegistration
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        var boundInterfaces = new HashSet<Type>();

        // 1. Apply central overrides first (wins over everything)
        ServiceBindings.Configure(new BindingBuilder(services, boundInterfaces));

        // 2. Auto-register single-implementation [Scoped] and [Singleton] classes
        var types = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false });

        foreach (var type in types)
        {
            var isScoped = type.IsDefined(typeof(ScopedAttribute), false);
            var isSingleton = type.IsDefined(typeof(SingletonAttribute), false);
            if (!isScoped && !isSingleton) continue;

            if (isSingleton) services.TryAddSingleton(type);
            else services.TryAddScoped(type);

            // Auto-bind I{ClassName} only if not already overridden in ServiceBindings
            var iface = type.GetInterfaces().FirstOrDefault(i => i.Name == $"I{type.Name}");
            if (iface is not null && boundInterfaces.Add(iface))
            {
                if (isSingleton) services.AddSingleton(iface, sp => sp.GetRequiredService(type));
                else services.AddScoped(iface, sp => sp.GetRequiredService(type));
            }

            // Multi-implementation: every [Scoped] document repository joins IEnumerable<IVoidableDocument>.
            if (isScoped && typeof(Data.IVoidableDocument).IsAssignableFrom(type))
            {
                services.AddScoped(typeof(Data.IVoidableDocument), sp => sp.GetRequiredService(type));
            }

            // Multi-implementation: every [Singleton] lookup provider joins IEnumerable<ILookupProvider>.
            if (isSingleton && typeof(Core.Lookup.ILookupProvider).IsAssignableFrom(type))
            {
                services.AddSingleton(typeof(Core.Lookup.ILookupProvider), sp => sp.GetRequiredService(type));
            }
        }

        return services;
    }

    public static class ServiceBindings
    {
        public static void Configure(BindingBuilder bind)
        {
            // Register multi-implementation interfaces here when needed:
            // bind.Scoped<IPartyRepo, NewPartyRepo>();
        }
    }
}