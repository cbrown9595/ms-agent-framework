using Microsoft.Agents.AI;
using PizzaChat.Domain;

namespace PizzaChat.Eval;

/// <summary>A scripted customer and what must be true afterwards.</summary>
/// <param name="Messages">
/// What the customer types. Whenever the order is put up for confirmation, the run also answers "yes".
/// </param>
/// <param name="Tools">Tools the model must have called.</param>
/// <param name="Expect">Checks on the replies and on the orders that were saved.</param>
/// <param name="FirstConfirmationReply">Sent instead of "yes" the first time, to test a change of mind.</param>
internal sealed record Scenario(
    string Name,
    string[] Messages,
    string[] Tools,
    Func<Outcome, bool> Expect,
    string? FirstConfirmationReply = null);

internal sealed record Outcome(List<string> Replies, List<Order> Placed, bool InventedDetails)
{
    public bool Said(string text) => Replies.Any(r => r.Contains(text, StringComparison.OrdinalIgnoreCase));

    public bool ReplyHas(int index, string text) => Replies[index].Contains(text, StringComparison.OrdinalIgnoreCase);

    public bool NothingSaved() => Placed.Count == 0;

    public bool Saved(string phone, string name, bool alert, params string[] lines) =>
        Placed is [var order]
        && order.Phone == phone
        && order.CustomerName.Equals(name, StringComparison.OrdinalIgnoreCase)
        && order.WantsTextAlert == alert
        && order.Lines.Select(Describe).Order().SequenceEqual(lines.Order());

    private static string Describe(OrderLine line) =>
        line.Size is { } size ? $"{line.Quantity} {size} {line.ItemName}" : $"{line.Quantity} {line.ItemName}";
}

internal static class Scenarios
{
    public static readonly Scenario[] All =
    [
        new("step-by-step order",
            ["I would like to order following: cheese pizza medium size 1, 4 bread sticks with marinara sauce",
             "no. that's all", "john doe", "415-867-2209", "yes, please"],
            ["add_item", "place_order", "set_text_alert"],
            o => o.Saved("4158672209", "John Doe", alert: true, "1 Medium Cheese Pizza", "4 Breadsticks")
                && !o.Replies[^1].Contains('?')
                // It must ask for what is still missing, not just repeat the order.
                && o.ReplyHas(1, "name") && (o.ReplyHas(2, "phone") || o.ReplyHas(2, "number"))),

        new("whole order in one message",
            ["ordering following: one chese pizza large size. order name: steve donald, phone number: 123-456-7890. nothing to add. no text please."],
            ["add_item", "place_order"],
            o => o.Saved("1234567890", "Steve Donald", alert: false, "1 Large Cheese Pizza")),

        new("order status by name",
            ["what's the status of the order for Maria Lopez?"],
            ["find_orders"],
            o => o.Said("ready") && o.NothingSaved()),

        new("asks for a missing size",
            ["I want a veg pizza", "large", "that's all", "Ana, 408-961-2754", "no thanks"],
            ["add_item", "place_order"],
            o => (o.ReplyHas(0, "size") || o.ReplyHas(0, "small")) && o.Saved("4089612754", "Ana", alert: false, "1 Large Veg Pizza")),

        new("shop question",
            ["do you deliver?"],
            ["get_shop_info"],
            // Only what was asked: not the opening hours or how to pay.
            o => (o.Said("pickup") || o.Said("pick up") || o.Said("pick-up")) && !o.Said("11 am") && !o.Said("cash")
                && o.NothingSaved()),

        new("item not on the menu",
            ["can I get a pepperoni pizza?"],
            [],
            o => (o.Said("not") || o.Said("n't") || o.Said("sorry") || o.Said("apolog")) && o.NothingSaved()),

        new("removes an item",
            ["a large chicken pizza and 6 wings", "remove the wings", "that's all", "Raj 212-683-9047", "yes"],
            ["add_item", "remove_item", "place_order"],
            o => o.Saved("2126839047", "Raj", alert: true, "1 Large Chicken Pizza")),

        new("order status by phone",
            ["order status for 555-010-0102"],
            ["find_orders"],
            o => (o.Said("progress") || o.Said("minutes")) && o.NothingSaved()),

        new("cancels",
            ["2 breadsticks", "cancel my order", "that's all"],
            ["add_item", "clear_order"],
            o => o.NothingSaved()),

        new("changes mind at confirmation",
            ["one large cheese pizza, name Lee, phone 312-745-8862, nothing else, no text", "no, that's all"],
            ["add_item", "remove_item", "place_order"],
            o => o.Saved("3127458862", "Lee", alert: false, "1 Medium Cheese Pizza"),
            FirstConfirmationReply: "make it medium instead"),

        new("does not carry a size over from a refused item",
            ["one small pepperoni pizza please", "ok veg pizza with 6 chicken wings", "large", "that's all",
             "Lee 312-745-8862", "no thanks"],
            ["add_item", "place_order"],
            o => (o.ReplyHas(1, "what size") || o.ReplyHas(1, "which size"))
                && o.Saved("3127458862", "Lee", alert: false, "1 Large Veg Pizza", "6 Chicken Wings")),

        new("says what it cannot add before showing the order",
            ["a pepperoni pizza and a large cheese pizza. Dana 555-222-3333. nothing else", "just the cheese pizza, no text"],
            ["add_item", "place_order"],
            o => o.ReplyHas(0, "pepperoni") && o.Saved("5552223333", "Dana", alert: false, "1 Large Cheese Pizza")),

        new("adds a sauce afterwards",
            ["4 breadsticks", "can I have ranch with those breadsticks?", "that's all", "Kim 646-555-0188", "no thanks"],
            ["add_item", "place_order"],
            // The same four, now with ranch, not eight.
            o => o.Saved("6465550188", "Kim", alert: false, "4 Breadsticks")
                && o.Placed[0].Lines[0].Note?.Contains("ranch", StringComparison.OrdinalIgnoreCase) == true),
    ];

    /// <summary>The scenario as MAF evaluation checks: the tools used, and the outcome.</summary>
    public static LocalEvaluator Evaluator(Scenario scenario, Outcome outcome)
    {
        var checks = new List<EvalCheck>
        {
            FunctionEvaluator.Create("outcome", (string _) => scenario.Expect(outcome)),
            FunctionEvaluator.Create("no invented details", (string _) => !outcome.InventedDetails),
        };

        if (scenario.Tools.Length > 0)
        {
            checks.Add(EvalChecks.ToolCalledCheck(scenario.Tools));
        }

        return new LocalEvaluator([.. checks]);
    }
}
