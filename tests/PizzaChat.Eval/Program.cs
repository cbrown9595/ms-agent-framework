// Scripted conversations with the real model, scored with MAF evaluation on the tools used and on what
// ended up in the database.
// Usage: dotnet run --project tests/PizzaChat.Eval -- [model] [scenario name filter]
using System.Diagnostics;
using System.Text;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PizzaChat.Agent;
using PizzaChat.Agent.Conversation;
using PizzaChat.Domain;
using PizzaChat.Eval;

const string ConversationId = "eval";

var model = args.Length > 0 ? args[0] : null;
var filter = args.Length > 1 ? args[1] : "";

var selected = Scenarios.All.Where(s => s.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
var passed = 0;
var times = new List<double>();

foreach (var scenario in selected)
{
    var database = Path.Combine(Path.GetTempPath(), $"pizza-eval-{Guid.NewGuid():N}.db");
    await using var provider = BuildServices(model, database);
    var factory = provider.GetRequiredService<IDbContextFactory<PizzaDbContext>>();

    await using (var db = await factory.CreateDbContextAsync())
    {
        await DbSeeder.SeedAsync(db, TimeProvider.System);
    }

    var seeded = await SavedOrderIdsAsync(factory);
    Console.WriteLine($"\n=== {scenario.Name}");

    try
    {
        var (replies, invented) = await TalkAsync(provider.GetRequiredService<OrderConversation>(), scenario, times);

        await using var db = await factory.CreateDbContextAsync();
        var placed = await db.Orders.Include(o => o.Lines).Where(o => !seeded.Contains(o.Id)).ToListAsync();
        var failures = await ScoreAsync(provider, scenario, new Outcome(replies, placed, invented));

        passed += failures.Count == 0 ? 1 : 0;
        Console.WriteLine(failures.Count == 0 ? "RESULT: PASS" : $"RESULT: FAIL ({string.Join("; ", failures)})");

        foreach (var order in placed)
        {
            Console.WriteLine($"  saved: {order.CustomerName} {order.Phone} alert={order.WantsTextAlert} "
                + string.Join(", ", order.Lines.Select(l => $"{l.Quantity} {l.Size} {l.ItemName}")));
        }
    }
    catch (Exception exception)
    {
        Console.WriteLine($"RESULT: FAIL ({exception.GetType().Name}: {exception.Message})");
    }

    await provider.DisposeAsync();
    File.Delete(database);
}

times.Sort();
Console.WriteLine($"\n{model ?? "configured model"}: {passed}/{selected.Count} scenarios passed. Seconds per message: "
    + $"median {(times.Count > 0 ? times[times.Count / 2] : 0):0}, slowest {(times.Count > 0 ? times[^1] : 0):0}.");

return passed == selected.Count ? 0 : 1;

static ServiceProvider BuildServices(string? model, string database)
{
    var configuration = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.Development.json", optional: true)
        .AddJsonFile("appsettings.json", optional: true)
        .AddInMemoryCollection(model is null ? [] : new Dictionary<string, string?> { ["Agent:Model"] = model })
        .AddEnvironmentVariables()
        .Build();

    var services = new ServiceCollection();
    services.AddSingleton<IConfiguration>(configuration);
    services.AddLogging(logging => logging
        .SetMinimumLevel(LogLevel.Warning)
        .AddFilter("PizzaChat", LogLevel.Debug)
        .AddSimpleConsole(o => o.SingleLine = true));
    services.AddDbContextFactory<PizzaDbContext>(o => o.UseSqlite($"Data Source={database};Pooling=False"));
    services.AddPizzaAgent().AddModelChatClient();

    return services.BuildServiceProvider();
}

static async Task<HashSet<int>> SavedOrderIdsAsync(IDbContextFactory<PizzaDbContext> factory)
{
    await using var db = await factory.CreateDbContextAsync();
    return [.. await db.Orders.Select(o => o.Id).ToListAsync()];
}

static async Task<(List<string> Replies, bool InventedDetails)> TalkAsync(
    OrderConversation conversation, Scenario scenario, List<double> times)
{
    var replies = new List<string>();
    var typed = new List<string>();
    var invented = false;
    var script = new Queue<string>(scenario.Messages);
    var firstConfirmationReply = scenario.FirstConfirmationReply;
    var confirmations = 0;
    string? confirmation = null;

    while (confirmation is not null || script.Count > 0)
    {
        var message = confirmation ?? script.Dequeue();
        confirmation = null;
        Console.WriteLine($"YOU: {message}");
        typed.Add(message);

        var watch = Stopwatch.StartNew();
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var reply = new StringBuilder();

        await foreach (var chatEvent in conversation.SendAsync(ConversationId, message, limit.Token))
        {
            switch (chatEvent)
            {
                case ChatEvent.ReplyText piece:
                    reply.Append(piece.Text);
                    break;
                case ChatEvent.ReplyRestarted:
                    reply.Clear();
                    break;
                case ChatEvent.ConfirmationNeeded needed:
                    var summary = needed.Summary;
                    Console.WriteLine($"CONFIRM? {string.Join(", ", summary.Lines.Select(l => l.Describe()))} | "
                        + $"{Money.Format(summary.Total)} | {summary.CustomerName} {summary.Phone}");

                    // Judged against what had been typed by now, not against the whole script.
                    invented |= OrderRules.CheckGivenByCustomer(
                        summary.CustomerName, PhoneNumber.Normalize(summary.Phone)!, typed) is not null;

                    // Three rounds at most, so a confused model cannot loop the script.
                    if (++confirmations <= 3)
                    {
                        confirmation = firstConfirmationReply ?? "yes";
                        firstConfirmationReply = null;
                    }

                    break;
            }
        }

        times.Add(watch.Elapsed.TotalSeconds);
        replies.Add(reply.ToString());
        Console.WriteLine($"BOT ({watch.Elapsed.TotalSeconds:0}s): {reply}");
    }

    return (replies, invented);
}

/// <summary>Runs the scenario's MAF checks over the stored conversation. Returns what failed.</summary>
static async Task<List<string>> ScoreAsync(ServiceProvider provider, Scenario scenario, Outcome outcome)
{
    var agent = provider.GetRequiredService<AIAgent>();
    var json = await provider.GetRequiredService<IChatSessionStore>().LoadAsync(ConversationId)
        ?? throw new InvalidOperationException("The conversation was not saved.");

    using var document = System.Text.Json.JsonDocument.Parse(json);
    var session = await agent.DeserializeSessionAsync(document.RootElement);
    var history = (InMemoryChatHistoryProvider)agent.GetService<ChatClientAgent>()!.ChatHistoryProvider!;

    var item = new EvalItem(scenario.Messages[0], outcome.Replies[^1], history.GetMessages(session));
    var results = await Scenarios.Evaluator(scenario, outcome).EvaluateAsync([item], scenario.Name);

    return [.. results.Items
        .SelectMany(r => r.Metrics.Values)
        .Where(m => m.Interpretation?.Failed == true)
        .Select(m => m.Reason is { Length: > 0 } reason ? $"{m.Name}: {reason}" : m.Name)];
}
