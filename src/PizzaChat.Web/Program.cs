using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Trace;
using PizzaChat.Agent;
using PizzaChat.Domain;
using PizzaChat.Web.Components;

var builder = WebApplication.CreateBuilder(args);

// appsettings.Development.json is checked in and holds no secrets. appsettings.json is each developer's own
// file, ignored by git, with the API key. It is read again so that it wins over the checked-in file;
// environment variables and command-line arguments still win over both.
builder.Configuration
    .AddJsonFile("appsettings.json", optional: true, reloadOnChange: true)
    .AddEnvironmentVariables()
    .AddCommandLine(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

var connectionString = builder.Configuration.GetConnectionString("Shop") ?? "Data Source=slicehouse.db";
builder.Services.AddDbContextFactory<PizzaDbContext>(options => options.UseSqlite(connectionString));

builder.Services.AddPizzaAgent().AddModelChatClient();

// Traces of agent runs, model calls and tool calls. Exported only when a collector is configured,
// for example the Aspire dashboard.
if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing
        .AddSource(OrderAgent.TelemetrySource)
        .AddAspNetCoreInstrumentation()
        .AddOtlpExporter());
}

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var factory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PizzaDbContext>>();
    await using var db = await factory.CreateDbContextAsync();
    await DbSeeder.SeedAsync(db, TimeProvider.System);
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseAntiforgery();
app.MapStaticAssets();
app.MapGet("/error", () => Results.Problem("Something went wrong. Please try again."));
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();
