namespace PizzaChat.Agent.Ordering;

/// <summary>The names the model calls the tools by.</summary>
public static class ToolNames
{
    public const string GetMenu = "get_menu";
    public const string GetShopInfo = "get_shop_info";
    public const string AddItem = "add_item";
    public const string RemoveItem = "remove_item";
    public const string SetNote = "set_note";
    public const string ClearOrder = "clear_order";
    public const string PlaceOrder = "place_order";
    public const string SetTextAlert = "set_text_alert";
    public const string FindOrders = "find_orders";
}

internal static class ToolReplies
{
    /// <summary>Starts the reply of a tool that could not change the order as asked.</summary>
    public const string Refused = "Not done. ";
}
