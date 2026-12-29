using Anthropic;
using Anthropic.Models.Messages;
using Microsoft.Extensions.AI;

namespace PizzaChat.Agent;

/// <summary>Creates the Claude client. Settings only the Claude API understands are applied here.</summary>
public static class AnthropicChatClient
{
    /// <summary>Uses <see cref="AgentOptions.ApiKey"/> when set, and the environment otherwise.</summary>
    public static IChatClient Create(AgentOptions settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds);

        // Setting ApiKey at all, even to nothing, stops the SDK from looking elsewhere for a credential.
        return Create(settings, string.IsNullOrWhiteSpace(settings.ApiKey)
            ? new AnthropicClient { Timeout = timeout }
            : new AnthropicClient { Timeout = timeout, ApiKey = settings.ApiKey });
    }

    public static IChatClient Create(AgentOptions settings, IAnthropicClient client)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(client);

        return client.AsIChatClient(settings.Model, settings.MaxOutputTokens)
            .AsBuilder()
            .ConfigureOptions(chat =>
            {
                if (!settings.Think)
                {
                    chat.Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None };
                }

                // Prompt caching: the API marks the end of each request, so the next one in the
                // conversation reads the instructions, tools and earlier turns from the cache.
                chat.RawRepresentationFactory = _ => new MessageCreateParams
                {
                    Model = settings.Model,
                    MaxTokens = chat.MaxOutputTokens ?? settings.MaxOutputTokens,
                    Messages = [],
                    CacheControl = new CacheControlEphemeral(),
                };
            })
            .Build();
    }
}
