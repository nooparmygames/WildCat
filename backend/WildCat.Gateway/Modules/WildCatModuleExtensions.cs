using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WildCat.Protocol;
using WildCat.Protocol.Modules;

namespace WildCat.Gateway.Modules;

public interface IWildCatModule
{
    void ConfigureServices(IServiceCollection services);
}

public static class WildCatModuleExtensions
{
    public static IServiceCollection AddWildCatModule<TModule>(this IServiceCollection services)
        where TModule : IWildCatModule, new()
    {
        ArgumentNullException.ThrowIfNull(services);
        new TModule().ConfigureServices(services);
        return services;
    }

    public static IServiceCollection AddModuleOperation<THandler, TRequest, TResponse>(
        this IServiceCollection services, string operation, Func<byte[], TRequest> decode,
        Func<TResponse, byte[]> encode)
        where THandler : class, IModuleOperation<TRequest, TResponse>
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(decode);
        ArgumentNullException.ThrowIfNull(encode);
        if (!ModuleOperationRequest.IsValidOperation(operation))
            throw new ArgumentException("Invalid module operation name.", nameof(operation));
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ModuleOperationBinding)
            && descriptor.ImplementationInstance is ModuleOperationBinding binding && binding.Name == operation))
            throw new InvalidOperationException($"Module operation '{operation}' is already registered.");

        services.TryAddScoped<THandler>();
        services.AddSingleton(new ModuleOperationBinding(operation, async (provider, context, payload) =>
        {
            TRequest request;
            try
            {
                request = decode(payload);
            }
            catch (WireFormatException)
            {
                throw new ModuleOperationException(ModuleOperationStatus.InvalidRequest);
            }

            var handler = provider.GetRequiredService<THandler>();
            return encode(await handler.ExecuteAsync(context, request));
        }));
        return services;
    }
}
