using System.Text.RegularExpressions;
using CommunityToolkit.VectorData.InMemory;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PizzaChat.Agent;

namespace PizzaChat.Samples;

/// <summary>Retrieval and long-term memory. Both run with Claude alone, which has no embedding model.</summary>
internal static partial class KnowledgeSamples
{
    private const int Dimensions = 256;

    private static readonly string[] Documents =
    [
        "Refunds: if an order is wrong, we remake it free or refund it the same day. Keep the receipt.",
        "Parties: orders of ten pizzas or more need one day's notice.",
        "Loyalty: every tenth large pizza is free. Ask at the counter for a stamp card.",
    ];

    public static async Task RagAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);

        // The search behind the provider is the application's own. Here it matches keywords; a larger set of
        // documents would use embeddings or a search service, with the same provider.
        var agent = model.AsAIAgent(new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "Answer from the shop handbook only. Be brief." },
            AIContextProviders = [new TextSearchProvider(SearchAsync)],
        });

        Console.WriteLine(await agent.RunAsync("You sent me the wrong pizza. What happens now?"));
    }

    /// <summary>The handbook entry sharing the most keywords with the query; rarer words count for more.</summary>
    private static Task<IEnumerable<TextSearchProvider.TextSearchResult>> SearchAsync(
        string query, CancellationToken cancellationToken)
    {
        var wanted = Keywords(query).ToHashSet();
        var entries = Documents.Select(text => (Text: text, Words: Keywords(text).ToHashSet())).ToList();

        var best = entries
            .Select(entry => (entry.Text, Score: entry.Words
                .Where(wanted.Contains)
                .Sum(word => 1.0 / entries.Count(other => other.Words.Contains(word)))))
            .Where(match => match.Score > 0)
            .OrderByDescending(match => match.Score)
            .Take(1)
            .Select(match => new TextSearchProvider.TextSearchResult { SourceName = "Shop handbook", Text = match.Text })
            .ToList();

        best.ForEach(result => Console.WriteLine($"Found: {result.Text}"));
        return Task.FromResult<IEnumerable<TextSearchProvider.TextSearchResult>>(best);
    }

    public static async Task MemoryAsync(AgentOptions settings)
    {
        using var model = AnthropicChatClient.Create(settings);
        using var embeddings = new WordEmbeddings();
        using var store = new InMemoryVectorStore(new InMemoryVectorStoreOptions { EmbeddingGenerator = embeddings });
        using var memory = new ChatHistoryMemoryProvider(
            store,
            collectionName: "memories",
            vectorDimensions: Dimensions,
            stateInitializer: _ => new ChatHistoryMemoryProvider.State(
                storageScope: new() { UserId = "dana", SessionId = Guid.NewGuid().ToString("N") },
                searchScope: new() { UserId = "dana" }));

        var agent = model.AsAIAgent(new ChatClientAgentOptions
        {
            ChatOptions = new ChatOptions { Instructions = "You take pizza orders. Be brief." },
            AIContextProviders = [memory],
        });

        var firstVisit = await agent.CreateSessionAsync();
        Console.WriteLine(await agent.RunAsync("Remember that I never eat chicken.", firstVisit));

        // A new conversation: nothing carries over except what the memory provider finds.
        var secondVisit = await agent.CreateSessionAsync();
        Console.WriteLine(await agent.RunAsync("Suggest one of cheese, chicken or veg pizza for me.", secondVisit));
    }

    // Words of four letters or more, without a plural "s": enough to skip most filler words.
    private static IEnumerable<string> Keywords(string text) =>
        LongWord().Matches(text.ToUpperInvariant()).Select(match => match.Value.TrimEnd('S'));

    [GeneratedRegex("[A-Z]{4,}")]
    private static partial Regex LongWord();

    /// <summary>
    /// A stand-in for an embedding model: each keyword adds to one position of the vector, so texts that share
    /// words are close. It knows nothing about meaning. A real application passes an embedding model here.
    /// </summary>
    private sealed class WordEmbeddings : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(Embed)));

        private static Embedding<float> Embed(string text)
        {
            var vector = new float[Dimensions];

            foreach (var word in Keywords(text))
            {
                vector[(uint)word.GetHashCode(StringComparison.Ordinal) % Dimensions]++;
            }

            return new Embedding<float>(vector);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }
}
