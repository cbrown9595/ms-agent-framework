using Microsoft.Extensions.AI;
using PizzaChat.Domain;

namespace PizzaChat.Agent.Ordering;

/// <summary>
/// The state of one conversation that is not chat history. It is stored in the MAF agent session,
/// so it is saved and restored with the conversation.
/// </summary>
public sealed class OrderingState
{
    public Cart Cart { get; init; } = new();

    /// <summary>The last order placed in this conversation.</summary>
    public int? PlacedOrderId { get; set; }

    /// <summary>
    /// The menu names the model is told about. Written once, because instructions that change during a
    /// conversation break prompt caching and the model's earlier thinking.
    /// </summary>
    public string? MenuNote { get; set; }

    /// <summary>Tool calls waiting for an answer before the agent can continue.</summary>
    public List<ToolApprovalRequestContent> PendingApprovals { get; set; } = [];

    /// <summary>The order the customer was shown and asked to confirm. Null if none is waiting.</summary>
    public OrderSummary? AwaitingConfirmation { get; set; }

    /// <summary>
    /// Identifies the order last put to the customer. It is saved with the order, so that an order saved just
    /// before the application stopped is recognised afterwards and not placed again.
    /// </summary>
    public Guid? ConfirmationKey { get; set; }

    /// <summary>
    /// What the chat showed that chat history does not hold: order cards, and the replies that confirmed
    /// an order, which reach the agent as tool approvals. A reload puts them back.
    /// </summary>
    public List<ShownOutsideHistory> Shown { get; set; } = [];
}

/// <summary>An order card or a confirming reply.</summary>
/// <param name="Position">How many history messages came before it.</param>
public sealed record ShownOutsideHistory(int Position, string? CustomerText, OrderSummary? Card);

/// <summary>What the customer is asked to confirm, and what the receipt shows. Built only from the database.</summary>
public sealed record OrderSummary(
    IReadOnlyList<CartLine> Lines,
    decimal Total,
    int ReadyInMinutes,
    string CustomerName,
    string Phone,
    bool? WantsTextAlert,
    int? OrderNumber = null);
