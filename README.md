# Slice House: pizza ordering chat with Microsoft Agent Framework

A small ordering chat that shows Microsoft Agent Framework (MAF) with C#, .NET 10, Blazor, SQLite and
Claude Haiku. The model runs the conversation and calls C# tools. C# decides what is allowed, and
the customer approves every order before it is saved.

## Run it

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and access to the Claude API.

In `src/PizzaChat.Web`, copy `appsettings.Development.json` to `appsettings.json` and put your API key in
`Agent:ApiKey`. Git ignores `appsettings.json`; the Development file is checked in and must never hold a key.
Where both set the same value, `appsettings.json` wins. The evaluation and samples read the same files.

Or leave the key empty and run `ant auth login` or set `ANTHROPIC_API_KEY` (ant CLI:
https://platform.claude.com/docs/en/cli-sdks-libraries/cli/quickstart). Then:

```powershell
dotnet run --project src/PizzaChat.Web
```

Then open http://localhost:5280. The database is created and seeded on the first start, and upgraded by EF Core
migrations on later ones. What customers type, including names and phone numbers, is sent to the Claude API.

Try:

- `cheese pizza medium size 1, 4 bread sticks with marinara sauce`
- `one large cheese pizza. name: steve donald, phone: 123-456-7890. nothing to add. no text please`
- `4 breadsticks`, then `can I have marinara with those?`
- `do you deliver?`
- `status for Maria Lopez` or `order status 555-010-0102`

## How an order is placed

1. The model adds items with `add_item` and changes them with `remove_item` and `set_note`. Prices come from the
   database.
2. With a name and phone number it calls `place_order`. That tool needs approval, so MAF stops before
   running it.
3. The app shows the items, total, ready time, name and phone from the database.
4. A reply of `yes` or `yes please` approves the call and the order is saved. Any other reply refuses it and
   goes to the model as a normal message.

So a model mistake can produce a wrong reply, but not a saved order the customer did not see and approve.
Each approval is saved with the order under a unique key, so one approval cannot save two orders, even if the
app stops before it saves the conversation. When a reply fails, its changes to the cart are undone, so sending
the message again does not add the items twice.
No code edits what the model says. One thing is left out: what it wrote before a tool call, when it goes on to
answer after the call, so that the customer does not read the same question twice. Code looks at the customer's
own words in two places: the
confirmation word, and a check that the name and phone number in an order appear in something the customer
typed. The second exists because the model was seen to fill in a phone number that nobody had given.

## What shapes the model's answers

Agent Framework runs the tool loop, approval, history and evaluation. It does not improve what the model says.
That comes from:

- [`Instructions.md`](src/PizzaChat.Agent/Instructions.md): how to take an order and how to talk.
- Context: the menu names are given to the model, so it can turn down what is not sold at once.
- Tools: their descriptions, and results that say what to do next.
- Thinking: the model reasons before it answers, instead of reasoning in the reply.

Prices, menu names, the approval and the name and phone check are enforced in C# and do not depend on the model.
If a run ends with nothing to show, the app says so itself, so that the customer is not left waiting.

## Layout

| Project | What it holds |
|---|---|
| `src/PizzaChat.Domain` | Menu, cart, order rules, database and seeding. No AI references. |
| `src/PizzaChat.Agent` | The MAF agent: tools, middleware, caching, compaction, approval flow. |
| `src/PizzaChat.Web` | The Blazor chat page. |
| `samples/PizzaChat.Samples` | MAF features the chat has no real use for. |
| `tests/PizzaChat.Tests` | Tests that run the real MAF pipeline with a scripted model or a stand-in Claude API. |
| `tests/PizzaChat.Eval` | Scripted conversations with the real model. |

Start reading at [`OrderAgent.cs`](src/PizzaChat.Agent/OrderAgent.cs), which assembles the pipeline.

## MAF features in the chat

| Feature | What it does here | Where |
|---|---|---|
| Chat client agent | The order assistant | `OrderAgent.cs` |
| Function tools | Menu, shop facts, cart, orders, status | `Ordering/` |
| Tool approval (human in the loop) | Nothing is saved without a yes | `OrderingContextProvider.cs`, `OrderConversation.cs` |
| Context provider | Gives each run the menu names and tools bound to that conversation's cart | `OrderingContextProvider.cs` |
| Agent session and session state | History, cart and a waiting approval | `OrderingState.cs` |
| Session serialization | A reload or restart continues the conversation | `OrderConversation.cs`, `ChatSessionStore.cs` |
| Chat history provider | In-memory history stored in the session | `OrderAgent.cs` |
| Streaming | Replies appear as they are written | `OrderConversation.cs`, `Home.razor` |
| Agent run middleware | Refuses oversized messages before the model | `Middleware/AgentMiddleware.cs` |
| Function invocation middleware | Logs each tool call and failure; stops identical repeat calls | `Middleware/AgentMiddleware.cs` |
| Chat client middleware | Logs tokens, cached tokens and time per model call | `Middleware/UsageLoggingChatClient.cs` |
| Chat client middleware | Runs other tool calls before the one that needs approval | `Middleware/ApprovalLastChatClient.cs` |
| Compaction (experimental) | Keeps long chats inside the model's context, leaving out thinking that no longer matches the history | `OrderAgent.cs` |
| Response caching | Reuses the response to an identical request | `OrderAgent.cs` |
| OpenTelemetry | Traces agent, model and tool calls | `OrderAgent.cs`, `Program.cs` |
| Evaluation | Checks tools used and orders saved | `tests/PizzaChat.Eval` |

## Features shown as samples

```powershell
dotnet run --project samples/PizzaChat.Samples            # lists them
dotnet run --project samples/PizzaChat.Samples -- handoff
```

| Sample | MAF feature |
|---|---|
| `structured-output` | Typed results with `RunAsync<T>` |
| `agent-as-tool` | One agent calls another |
| `skills` | Agent skills, loaded on demand |
| `rag` | `TextSearchProvider` over shop documents, with a keyword search |
| `memory` | `ChatHistoryMemoryProvider` across conversations, with a word-matching stand-in for an embedding model |
| `mcp` | Model Context Protocol server and client |
| `sequential`, `concurrent`, `handoff`, `group-chat`, `magentic` | Multi-agent orchestrations |
| `workflow` | Graph workflow, conditional edges, request port for a person, checkpoint to disk and resume |

## Not included

| Feature | Why |
|---|---|
| Hosted code interpreter, file search, web search, hosted MCP | An ordering chat has no job for them. |
| Service-stored conversations, background responses, Microsoft Foundry agents | The app keeps sessions in its own database. |
| DevUI, AG-UI and A2A hosting | Their .NET packages were preview only when this was written. |
| Declarative agents | Release candidate when this was written. |
| Durable agents | Need Azure Functions. |

## Saving time and tokens

- **Prompt cache.** Each request to Claude asks for its prefix to be cached. The instructions and tool list
  never change during a chat, and history is only added to until compaction starts. The log shows how many
  input tokens came from the cache.
- **Response cache.** An identical request gets the stored response. It sits inside the tool loop, so tools
  still run and read the database each time. In practice it helps with repeated opening questions.

## Settings

The `Agent` section of your `appsettings.json` (starting values in
[`appsettings.Development.json`](src/PizzaChat.Web/appsettings.Development.json)), or environment variables such
as `Agent__Model`. `Think` (on by default) lets the model reason before answering; see
[Model results](#model-results).

| Setting | Default | What it limits |
|---|---|---|
| `MessagesPerMinute` | 20 | Messages from one chat |
| `TotalMessagesPerMinute` | 200 | Messages from all chats, which caps what the model can cost |
| `MaxMessageLength` | 1000 | Characters in one message |
| `ChatRetentionDays` | 30 | Days a saved chat is kept after its last message |

For another model provider, register a different `IChatClient` in place of `AddModelChatClient()` in `Program.cs`.
The agent and tools use only that interface.

For traces, set `OTEL_EXPORTER_OTLP_ENDPOINT`, for example to the Aspire dashboard.

## Database changes

The schema is kept as EF Core migrations in `src/PizzaChat.Domain/Migrations`. After changing an entity:

```powershell
dotnet tool restore
dotnet ef migrations add <Name> --project src/PizzaChat.Domain --startup-project src/PizzaChat.Domain
```

The app applies new migrations when it starts.

## Tests

```powershell
dotnet test --project tests/PizzaChat.Tests     # no model or key needed
dotnet run --project tests/PizzaChat.Eval       # real model, billed per token
```

GitHub Actions builds, checks formatting and runs the tests on every push; see
[`ci.yml`](.github/workflows/ci.yml).

## Model results

Claude Haiku 5.5, measured with `tests/PizzaChat.Eval` in December 2026: 13 scripted conversations, two runs each way.

| Setting | Passed | Time per message | Cost of one run |
|---|---|---|---|
| `Think: true` (default) | 26 of 26 | median 1 s, slowest 4 s | under 1 US cent |
| `Think: false` | 24 of 26 | median 1 s, slowest 3 s | under 1 US cent |

Both failures without thinking were the same: after refusing a small pepperoni pizza, the model gave the veg
pizza ordered next that small size instead of asking. In earlier runs, replies without thinking also said their
steps aloud ("Adding the pizza, then placing the order"). Neither appeared with thinking on.

The instructions were tuned against these scenarios, and two runs is a small sample. Treat the score as a
regression check, not as a measure of how the assistant handles requests it has not seen.

## Limits of the demo

- Pickup only. The shop facts and sample orders are made up.
- Code requires a size for a pizza but cannot tell whether the customer chose it. That rests on the model, and the
  customer sees the size on the order before approving it.
- The text alert choice is saved, but no message is sent.
- Nothing moves a new order past "in progress".
- Saved chats are deleted after 30 days, but orders, with their names and phone numbers, are kept.
- There is no sign-in. Anyone who knows a phone number can see that order's items; a name alone shows only the
  order number and status.
- One machine only: the response cache, conversation locks and message limits live in memory.
