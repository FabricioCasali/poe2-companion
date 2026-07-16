using System.Net.WebSockets;
using Microsoft.Extensions.Options;
using PoeCompanion.Service;
using PoeCompanion.Service.Api;
using PoeCompanion.Service.Assist;
using PoeCompanion.Service.Llm;
using PoeCompanion.Service.Lore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<CompanionOptions>(builder.Configuration.GetSection(CompanionOptions.SectionName));

// Default the Assist MCP config to the repo-root .mcp.json (4 levels up from the built
// service: service/bin/Debug/net10.0 -> repo root).
builder.Services.PostConfigure<CompanionOptions>(o =>
{
    if (string.IsNullOrWhiteSpace(o.AssistMcpConfigPath))
        o.AssistMcpConfigPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".mcp.json"));
});

// LoreGate seeded with the editable system prompt (falls back to the built-in default).
builder.Services.AddSingleton<GameState>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    string? systemOverride = null;
    var promptPath = opts.SystemPromptPath;
    if (!string.IsNullOrWhiteSpace(promptPath) && File.Exists(promptPath))
        systemOverride = File.ReadAllText(promptPath).Trim();
    return new GameState(new LoreGate(systemOverride), new Chronicle(), new CharacterTracker());
});

// Lore: subscription CLI, NO MCP and NO API key (guardrail — pure lore Q&A).
builder.Services.AddSingleton<ILlmProvider>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    return new ClaudeCliProvider(opts.ClaudeExecutable);
});

// Assist: subscription CLI + pob_mcp (agentic coaching). Swap to an API provider later
// without touching the socket/UI — same IAssistProvider, same pob_mcp.
builder.Services.AddSingleton<IAssistProvider>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    return new CliAssistProvider(
        new McpSettings(opts.AssistMcpConfigPath, opts.AssistServerName), opts.ClaudeExecutable);
});

builder.Services.AddSingleton<AssistGate>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    string? systemOverride = null;
    if (!string.IsNullOrWhiteSpace(opts.AssistSystemPromptPath) && File.Exists(opts.AssistSystemPromptPath))
        systemOverride = File.ReadAllText(opts.AssistSystemPromptPath).Trim();
    return new AssistGate(systemOverride);
});

// Per-character coaching memory (claude session id per char, persisted to disk).
builder.Services.AddSingleton<AssistSessions>();

builder.Services.AddHostedService<LogWatcherService>();

var app = builder.Build();

app.UseWebSockets();

app.MapGet("/health", (GameState state) =>
{
    var snap = state.Snapshot();
    return Results.Ok(new { ok = true, frontier = snap.Frontier, characters = snap.Characters });
});

app.Map("/ws", async (HttpContext ctx, GameState state, ILlmProvider llm,
    IAssistProvider assist, AssistGate assistGate, AssistSessions sessions,
    IOptions<CompanionOptions> options, ILoggerFactory loggerFactory) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    var logger = loggerFactory.CreateLogger("CompanionSocket");
    await CompanionSocket.HandleAsync(socket, state, llm, assist, assistGate, sessions, options.Value, logger, ctx.RequestAborted);
});

app.Run();
