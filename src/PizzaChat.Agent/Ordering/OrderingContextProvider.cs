using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PizzaChat.Domain;

namespace PizzaChat.Agent.Ordering;

/// <summary>
/// A MAF context provider that gives each run the ordering tools, bound to that conversation's state.
/// The agent is shared by all customers; the cart is not.
/// </summary>
/// <remarks>
/// The tool names, descriptions and order never change between runs. Prompt caching reuses an unchanged
/// request prefix, and tool definitions are part of that prefix.
/// </remarks>
public sealed class OrderingContextProvider(IOrderService orders, TimeProvider clock) : AIContextProvider
{
    private readonly ProviderSessionState<OrderingState> _state = new(
        _ => new OrderingState(),
        nameof(OrderingState),
        new JsonSerializerOptions(AIJsonUtilities.DefaultOptions));

    public override IReadOnlyList<string> StateKeys => [_state.StateKey];

    public OrderingState GetState(AgentSession session) => _state.GetOrInitializeState(session);

    public void SaveState(AgentSession session, OrderingState state) => _state.SaveState(session, state);

    protected override async ValueTask<AIContext> ProvideAIContextAsync(
        InvokingContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var session = context.Session
            ?? throw new InvalidOperationException("The ordering agent needs a session to hold the cart.");

        var state = GetState(session);

        if (state.MenuNote is null)
        {
            state.MenuNote = DescribeMenu(await orders.GetMenuAsync(cancellationToken));
            SaveState(session, state);
        }

        var shop = new ShopTools(orders, clock);
        var cart = new CartTools(orders, state);

        // Each tool saves the state after it runs, so a serialized session is always up to date.
        AIFunction Tool(Delegate method, string name) =>
            new SavingFunction(AIFunctionFactory.Create(method, name), () => SaveState(session, state));

        return new AIContext
        {
            Instructions = state.MenuNote,
            Tools =
            [
                Tool(shop.GetMenuAsync, ToolNames.GetMenu),
                Tool(shop.GetShopInfoAsync, ToolNames.GetShopInfo),
                Tool(cart.AddItemAsync, ToolNames.AddItem),
                Tool(cart.RemoveItemAsync, ToolNames.RemoveItem),
                Tool(cart.SetNoteAsync, ToolNames.SetNote),
                Tool(cart.ClearOrder, ToolNames.ClearOrder),

                // Human in the loop: MAF will not run this until the customer approves it.
                new ApprovalRequiredAIFunction(Tool(cart.PlaceOrderAsync, ToolNames.PlaceOrder)),

                Tool(cart.SetTextAlertAsync, ToolNames.SetTextAlert),
                Tool(shop.FindOrdersAsync, ToolNames.FindOrders),
            ],
        };
    }

    // Names only: prices stay behind get_menu. Without this the model takes an order for anything.
    private static string DescribeMenu(Menu menu)
    {
        var items = menu.Names.Select(n => menu.HasSizes(n) ? $"{n} (small, medium or large)" : n);

        return $"Everything we sell: {string.Join(", ", items)}. If the customer asks for anything else, say at "
            + "once that we do not have it and name what we do have. Never ask a size or sauce for it, and do not offer "
            + "its size for something else.";
    }

    private sealed class SavingFunction(AIFunction inner, Action save) : DelegatingAIFunction(inner)
    {
        protected override async ValueTask<object?> InvokeCoreAsync(
            AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            var result = await base.InvokeCoreAsync(arguments, cancellationToken);
            save();
            return result;
        }
    }
}
