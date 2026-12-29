using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PizzaChat.Agent.Conversation;
using PizzaChat.Agent.Ordering;
using PizzaChat.Domain;

namespace PizzaChat.Agent;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the agent and its conversation service. The caller supplies the database
    /// and an <see cref="IChatClient"/>, so the model provider can be swapped.
    /// </summary>
    public static IServiceCollection AddPizzaAgent(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOptions<AgentOptions>().BindConfiguration(AgentOptions.SectionName)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IOrderService, OrderService>();
        services.AddSingleton<IChatSessionStore, DbChatSessionStore>();
        services.AddSingleton<OrderingContextProvider>();
        services.AddSingleton<AIAgent>(provider => OrderAgent.Create(
            provider.GetRequiredService<IChatClient>(),
            provider.GetRequiredService<OrderingContextProvider>(),
            provider.GetRequiredService<IOptions<AgentOptions>>(),
            provider.GetRequiredService<ILoggerFactory>()));
        services.AddSingleton<OrderConversation>();
        services.AddHostedService<ChatCleanupService>();

        return services;
    }

    /// <summary>Uses Claude, with the model named in <see cref="AgentOptions"/>.</summary>
    public static IServiceCollection AddModelChatClient(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IChatClient>(provider =>
            AnthropicChatClient.Create(provider.GetRequiredService<IOptions<AgentOptions>>().Value));

        return services;
    }
}
