using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Flowshop.BuildingBlocks.Messaging;

public static class MessagingServiceCollectionExtensions
{
    private static MessageTypeRegistry Registry(IServiceCollection services)
    {
        var existing = services.FirstOrDefault(d => d.ServiceType == typeof(MessageTypeRegistry))?.ImplementationInstance;
        if (existing is MessageTypeRegistry registry) return registry;
        registry = new MessageTypeRegistry();
        services.AddSingleton(registry);
        return registry;
    }

    /// <summary>Lets outbox workers read this message type back from storage.</summary>
    public static IServiceCollection AddMessageType<TMessage>(this IServiceCollection services) where TMessage : IMessage
    {
        Registry(services).Add(typeof(TMessage));
        return services;
    }

    public static IServiceCollection AddMessageHandler<TMessage, THandler>(this IServiceCollection services)
        where TMessage : IMessage
        where THandler : class, IMessageHandler<TMessage>
    {
        services.AddMessageType<TMessage>();
        services.AddScoped<IMessageHandler<TMessage>, THandler>();
        return services;
    }

    /// <summary>Runs a background worker that delivers the outbox stored in <typeparamref name="TContext"/>.</summary>
    public static IServiceCollection AddOutboxProcessor<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        Registry(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddOptions<OutboxOptions>().BindConfiguration("Outbox");
        services.TryAddSingleton<OutboxProcessor<TContext>>();
        services.AddHostedService(sp => sp.GetRequiredService<OutboxProcessor<TContext>>());
        return services;
    }
}
