using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using PizzaChat.Agent;
using PizzaChat.Agent.Conversation;
using PizzaChat.Domain;

namespace PizzaChat.Tests;

/// <summary>The application's services over a seeded throwaway database and a scripted model.</summary>
internal sealed class TestShop : IAsyncDisposable
{
    public const int SeededOrders = 3;

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"pizza-test-{Guid.NewGuid():N}.db");
    private readonly List<ServiceProvider> _providers = [];
    private readonly Dictionary<string, string?> _settings;

    private TestShop(Dictionary<string, string?> settings) => _settings = settings;

    public ScriptedChatClient Model { get; } = new();

    public OrderConversation Conversation { get; private set; } = null!;

    public IChatSessionStore Sessions { get; private set; } = null!;

    private IChatClient? _client;

    public static Task<TestShop> CreateAsync(params (string Key, string Value)[] settings) =>
        CreateAsync(client: null, settings);

    /// <summary>Uses a given model client in place of the scripted one.</summary>
    public static async Task<TestShop> CreateAsync(IChatClient? client, params (string Key, string Value)[] settings)
    {
        var shop = new TestShop(settings.ToDictionary(s => $"Agent:{s.Key}", s => (string?)s.Value)) { _client = client };
        shop.Restart();

        await using var db = shop.OpenDatabase();
        await DbSeeder.SeedAsync(db, TimeProvider.System, TestContext.Current.CancellationToken);
        return shop;
    }

    /// <summary>Builds fresh services over the same database, as a restarted application would.</summary>
    public void Restart()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder().AddInMemoryCollection(_settings).Build());
        services.AddLogging();
        services.AddDbContextFactory<PizzaDbContext>(o => o.UseSqlite($"Data Source={_database};Pooling=False"));
        services.AddPizzaAgent();
        services.AddSingleton(_client ?? Model);

        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        Conversation = provider.GetRequiredService<OrderConversation>();
        Sessions = provider.GetRequiredService<IChatSessionStore>();
    }

    public PizzaDbContext OpenDatabase() => new(new DbContextOptionsBuilder<PizzaDbContext>()
        .UseSqlite($"Data Source={_database};Pooling=False").Options);

    /// <summary>Orders saved on top of the seeded ones.</summary>
    public async Task<List<Order>> NewOrdersAsync()
    {
        await using var db = OpenDatabase();
        return await db.Orders.Include(o => o.Lines).Where(o => o.Id > SeededOrders)
            .ToListAsync(TestContext.Current.CancellationToken);
    }

    public async Task<Turn> SendAsync(string text, string conversationId = "test")
    {
        var events = new List<ChatEvent>();

        await foreach (var chatEvent in Conversation.SendAsync(conversationId, text, TestContext.Current.CancellationToken))
        {
            events.Add(chatEvent);
        }

        return new Turn(events);
    }

    /// <summary>What the model was told by tools, across all requests.</summary>
    public string ToolResults() => string.Join("\n", Model.Requests
        .SelectMany(r => r)
        .SelectMany(m => m.Contents.OfType<FunctionResultContent>())
        .Select(r => r.Result?.ToString()));

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers)
        {
            await provider.DisposeAsync();
        }

        File.Delete(_database);
    }
}

internal sealed record Turn(List<ChatEvent> Events)
{
    public string Reply => Events.Aggregate(new StringBuilder(), (text, e) => e switch
    {
        ChatEvent.ReplyText piece => text.Append(piece.Text),
        ChatEvent.ReplyRestarted => text.Clear(),
        _ => text,
    }).ToString();

    public ChatEvent.ConfirmationNeeded? Confirmation => Events.OfType<ChatEvent.ConfirmationNeeded>().SingleOrDefault();

    public ChatEvent.OrderPlaced? Placed => Events.OfType<ChatEvent.OrderPlaced>().SingleOrDefault();
}
