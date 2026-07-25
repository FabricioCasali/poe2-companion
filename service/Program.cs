using System.Net.WebSockets;
using Microsoft.Extensions.Options;
using PoeCompanion.Service;
using PoeCompanion.Service.Account;
using PoeCompanion.Service.Api;
using PoeCompanion.Service.Assist;
using PoeCompanion.Service.Llm;
using PoeCompanion.Service.Lore;
using PoeCompanion.Service.Narration;
using PoeCompanion.Service.Scars;
using PoeCompanion.Service.Stats;
using PoeCompanion.Service.Usage;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<CompanionOptions>(builder.Configuration.GetSection(CompanionOptions.SectionName));

// Default the Assist MCP config to the repo-root .mcp.json (4 levels up from the built
// service: service/bin/Debug/net10.0 -> repo root).
builder.Services.PostConfigure<CompanionOptions>(o =>
{
    if (string.IsNullOrWhiteSpace(o.AssistMcpConfigPath))
        o.AssistMcpConfigPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".mcp.json"));
    if (string.IsNullOrWhiteSpace(o.NarrationMcpConfigPath))
        o.NarrationMcpConfigPath = Path.GetFullPath(
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".mcp.narration.json"));
    if (string.IsNullOrWhiteSpace(o.LootFilterDir))
        o.LootFilterDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Path of Exile 2");
    // OCR do mapa segue o idioma do jogo quando não há override explícito (BCP-47 serve pro WinRT).
    if (string.IsNullOrWhiteSpace(o.OcrLanguage) && !string.IsNullOrWhiteSpace(o.GameLanguage))
        o.OcrLanguage = o.GameLanguage;
});

// LoreGate seeded with the editable system prompt (falls back to the built-in default).
builder.Services.AddSingleton<GameState>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    string? systemOverride = null;
    var promptPath = opts.SystemPromptPath;
    if (!string.IsNullOrWhiteSpace(promptPath) && File.Exists(promptPath))
        systemOverride = File.ReadAllText(promptPath).Trim();
    var lastCharPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "poe2-companion", "last-character.json");
    return new GameState(new LoreGate(systemOverride), new Chronicle(), new CharacterTracker(lastCharPath),
        sp.GetRequiredService<BossLore>(), sp.GetRequiredService<ScarBook>(), sp.GetRequiredService<WorldAreas>(),
        sp.GetRequiredService<StatsStore>(), sp.GetRequiredService<ILogger<GameState>>());
});

// Cicatrizes: memória permanente forjada pelas mortes, por personagem (viés do Lore + Assist).
builder.Services.AddSingleton<ScarBook>();
// Estatísticas: tempo de jogo (do log) + XP/hora (amostrado do poll da API), por personagem.
builder.Services.AddSingleton<StatsStore>();
// Net worth: série de snapshots do valor de currency (abas públicas) para o "ganho" no tempo.
builder.Services.AddSingleton<NetWorthStore>();

// Medidor de tokens: contabiliza o uso (input/output/cache) de cada run do CLI, por fonte.
builder.Services.AddSingleton<UsageStore>();

// Lore: subscription CLI, NO MCP and NO API key (guardrail — pure lore Q&A).
builder.Services.AddSingleton<ILlmProvider>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    return new ClaudeCliProvider(opts.ClaudeExecutable, sp.GetRequiredService<UsageStore>());
});

// Assist: subscription CLI + pob_mcp (agentic coaching). Swap to an API provider later
// without touching the socket/UI — same IAssistProvider, same pob_mcp.
builder.Services.AddSingleton<IAssistProvider>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    return new CliAssistProvider(
        new McpSettings(opts.AssistMcpConfigPath, opts.AssistServerName), opts.ClaudeExecutable,
        sp.GetRequiredService<UsageStore>(), "assist");
});

builder.Services.AddSingleton<AssistGate>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    string? systemOverride = null;
    if (!string.IsNullOrWhiteSpace(opts.AssistSystemPromptPath) && File.Exists(opts.AssistSystemPromptPath))
        systemOverride = File.ReadAllText(opts.AssistSystemPromptPath).Trim();
    return new AssistGate(systemOverride, sp.GetRequiredService<PoeCompanion.Service.Gems.GemCatalog>());
});

// Per-character coaching memory (claude session id per char, persisted to disk).
builder.Services.AddSingleton<AssistSessions>();
builder.Services.AddSingleton<AssistTranscript>();
builder.Services.AddSingleton<PoeCompanion.Service.Api.TradeService>();

// Account character list from the official GGG API (reuses the pob_mcp OAuth token).
builder.Services.AddSingleton<PoeAccount>();

// ===== Story: live chronicle narration =====
builder.Services.AddSingleton<NarrationHub>();
builder.Services.AddSingleton<NarrationSessions>();
builder.Services.AddSingleton<NarrationPrefs>();
builder.Services.AddSingleton<NarrationCheckpoint>();
builder.Services.AddSingleton<ChronicleStore>();
builder.Services.AddSingleton<VisitedAreasStore>();
builder.Services.AddSingleton<NpcLore>(sp =>
    new NpcLore(sp.GetRequiredService<IOptions<CompanionOptions>>().Value.NpcLorePath));
builder.Services.AddSingleton<WorldLore>(sp =>
    new WorldLore(sp.GetRequiredService<IOptions<CompanionOptions>>().Value.WorldLorePath));
builder.Services.AddSingleton<BossLore>();
builder.Services.AddSingleton<StoryBeats>();
builder.Services.AddSingleton<QuestStatus>();
builder.Services.AddSingleton<WorldAreas>();
// Árvore de talentos: mapa id-de-nó → nome (nomeia as passivas alocadas). Carrega o tree.json do PoB.
builder.Services.AddSingleton<PassiveTree>(_ => new PassiveTree());
// Catálogo completo de gemas (com tags), parseado do Gems.lua do PoB. Base da sinergia por tags.
builder.Services.AddSingleton<PoeCompanion.Service.Gems.GemCatalog>(_ => new PoeCompanion.Service.Gems.GemCatalog());
// Catálogo de tags derivado (slug + co-ocorrência + arquétipos), calculado uma vez no boot.
builder.Services.AddSingleton<PoeCompanion.Service.Gems.TagCatalog>();
// Mapa bilíngue de nomes de gema (EN do catálogo + PT curado em gem-names.json). Base do i18n de gemas.
builder.Services.AddSingleton<PoeCompanion.Service.Gems.GemNames>();
// Descrições de gema (tooltip) por idioma — sob demanda do poe2db.tw, cacheadas em disco.
builder.Services.AddSingleton<PoeCompanion.Service.Gems.GemDescriptions>();

builder.Services.AddSingleton<NarrationGate>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    string? systemOverride = null;
    if (!string.IsNullOrWhiteSpace(opts.StorySystemPromptPath) && File.Exists(opts.StorySystemPromptPath))
        systemOverride = File.ReadAllText(opts.StorySystemPromptPath).Trim();
    return new NarrationGate(systemOverride);
});

// Narration reuses the assist CLI provider, agora COM um MCP de lore dedicado (poe2-lore): o
// cronista pode consultar pessoas/chefes/lugares/facções/monstros e a própria saga quando o
// contexto vier raso. Config separado (só as tools de lore, sem o engine do PoB). Wrapped so DI
// can tell it apart from the coaching IAssistProvider.
builder.Services.AddSingleton<NarrationProvider>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<CompanionOptions>>().Value;
    McpSettings? loreMcp = File.Exists(opts.NarrationMcpConfigPath)
        ? new McpSettings(opts.NarrationMcpConfigPath, opts.NarrationServerName)
        : null; // sem o config → narração segue funcionando só com prosa (sem tools)
    return new NarrationProvider(new CliAssistProvider(loreMcp, opts.ClaudeExecutable,
        sp.GetRequiredService<UsageStore>(), "narration"));
});

// Build-diff poll (GGG API): feeds "learning arts" + completed-quest cues into the narration.
builder.Services.AddSingleton<ReturnToTownSignal>();
builder.Services.AddSingleton<SwitchSuspectedSignal>();
builder.Services.AddSingleton<BuildSnapshotStore>();
builder.Services.AddSingleton<BuildPollService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<BuildPollService>());

builder.Services.AddSingleton<NarrationEngine>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NarrationEngine>());

builder.Services.AddHostedService<LogWatcherService>();

// Map OCR: ao apertar Tab (com o jogo em foco), captura o painel do mapa e passa OCR nativo do
// Windows, empurrando o texto pro overlay (mesmo NarrationHub do area-guide).
builder.Services.AddHostedService<PoeCompanion.Service.Ocr.MapOcrService>();

var app = builder.Build();

// Wire the narration engine to the milestone stream before any events flow.
{
    var gameState = app.Services.GetRequiredService<GameState>();
    var engine = app.Services.GetRequiredService<NarrationEngine>();
    gameState.Observe(engine.Enqueue);

    // Carrega o catálogo de gemas no boot e loga a contagem (confirma o parse do Gems.lua).
    var catalog = app.Services.GetRequiredService<PoeCompanion.Service.Gems.GemCatalog>();
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("GemCatalog")
        .LogInformation("Catálogo de gemas: {Count} gemas (skills + suportes) do Gems.lua.", catalog.Count);

    // Mapa bilíngue de nomes: loga a cobertura de PT (quantos nomes já traduzidos).
    var gemNames = app.Services.GetRequiredService<PoeCompanion.Service.Gems.GemNames>();
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("GemNames")
        .LogInformation("Nomes de gema: {Pt}/{Total} com PT preenchido (o resto cai no inglês).",
            gemNames.PtCount, gemNames.Count);
}

app.UseWebSockets();

app.MapGet("/health", (GameState state) =>
{
    var snap = state.Snapshot();
    return Results.Ok(new { ok = true, frontier = snap.Frontier, characters = snap.Characters });
});

app.Map("/ws", async (HttpContext ctx, GameState state, ILlmProvider llm,
    IAssistProvider assist, AssistGate assistGate, AssistSessions sessions, AssistTranscript transcript,
    NarrationHub narrationHub, NarrationEngine narration, ChronicleStore chronicles,
    PoeAccount account, PoeCompanion.Service.Api.TradeService trade, StoryBeats storyBeats,
    WorldLore worldLore, QuestStatus questStatus, BuildSnapshotStore builds, WorldAreas worldAreas,
    UsageStore usage, PassiveTree passiveTree, PoeCompanion.Service.Gems.GemCatalog gemCatalog,
    PoeCompanion.Service.Gems.TagCatalog tagCatalog, PoeCompanion.Service.Gems.GemDescriptions gemDescriptions,
    IOptions<CompanionOptions> options, ILoggerFactory loggerFactory) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }
    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    var logger = loggerFactory.CreateLogger("CompanionSocket");
    await CompanionSocket.HandleAsync(socket, state, llm, assist, assistGate, sessions, transcript,
        narrationHub, narration, chronicles, account, trade, storyBeats, worldLore, questStatus, builds,
        worldAreas, usage, passiveTree, gemCatalog, tagCatalog, gemDescriptions, options.Value, logger, ctx.RequestAborted);
});

app.Run();
