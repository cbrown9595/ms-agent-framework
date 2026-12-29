using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace PizzaChat.Tests;

/// <summary>
/// A stand-in model that replays a script, so the real MAF pipeline runs without a real one.
/// Each call to the model takes the next step.
/// </summary>
internal sealed class ScriptedChatClient : IChatClient
{
    private readonly Queue<Func<ChatMessage>> _steps = new();
    private int _calls;

    /// <summary>The messages of every request the model received.</summary>
    public List<List<ChatMessage>> Requests { get; } = [];

    public List<ChatOptions?> Options { get; } = [];

    public ScriptedChatClient Say(string text)
    {
        _steps.Enqueue(() => new ChatMessage(ChatRole.Assistant, text));
        return this;
    }

    /// <summary>One response with text followed by a tool call.</summary>
    public ScriptedChatClient SayAndCall(string text, string tool, params (string Name, object? Value)[] arguments)
    {
        _steps.Enqueue(() => new ChatMessage(ChatRole.Assistant,
        [
            new TextContent(text),
            new FunctionCallContent($"call-{++_calls}", tool, arguments.ToDictionary(a => a.Name, a => a.Value)),
        ]));
        return this;
    }

    public ScriptedChatClient Call(string tool, params (string Name, object? Value)[] arguments) =>
        CallMany((tool, arguments));

    /// <summary>Several tool calls in one response.</summary>
    public ScriptedChatClient CallMany(params (string Tool, (string Name, object? Value)[] Arguments)[] calls)
    {
        _steps.Enqueue(() => new ChatMessage(ChatRole.Assistant,
        [
            .. calls.Select(c => (AIContent)new FunctionCallContent(
                $"call-{++_calls}", c.Tool, c.Arguments.ToDictionary(a => a.Name, a => a.Value))),
        ]));
        return this;
    }

    public ScriptedChatClient Fail()
    {
        _steps.Enqueue(() => throw new HttpRequestException("The model is not reachable."));
        return this;
    }

    public int RemainingSteps => _steps.Count;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        Requests.Add([.. messages]);
        Options.Add(options);

        if (!_steps.TryDequeue(out var step))
        {
            throw new InvalidOperationException("The script has no step for this model call.");
        }

        return Task.FromResult(new ChatResponse(step()));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);

        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
