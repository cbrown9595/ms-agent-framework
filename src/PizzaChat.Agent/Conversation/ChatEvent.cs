using PizzaChat.Agent.Ordering;

namespace PizzaChat.Agent.Conversation;

/// <summary>Something for the user interface to show while the agent answers.</summary>
public abstract record ChatEvent
{
    private ChatEvent()
    {
    }

    /// <summary>The next piece of the reply.</summary>
    public sealed record ReplyText(string Text) : ChatEvent;

    /// <summary>The model is answering again after a tool call: the text that follows replaces the reply so far.</summary>
    public sealed record ReplyRestarted : ChatEvent;

    public sealed record ToolCalled(string Name) : ChatEvent;

    /// <summary>The order is waiting for the customer to approve it.</summary>
    public sealed record ConfirmationNeeded(OrderSummary Summary) : ChatEvent;

    /// <summary>The order was saved. This comes from the database, not from the model's reply.</summary>
    public sealed record OrderPlaced(OrderSummary Receipt) : ChatEvent;
}

/// <summary>One thing the chat showed: a message, or an order card when <paramref name="Order"/> is set.</summary>
public sealed record TranscriptMessage(bool FromCustomer, string Text, OrderSummary? Order = null);

/// <summary>A restored conversation, in the order the chat showed it.</summary>
public sealed record ConversationSnapshot(IReadOnlyList<TranscriptMessage> Messages);
