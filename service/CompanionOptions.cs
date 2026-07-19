namespace PoeCompanion.Service;

/// <summary>App configuration, bound from the "Companion" section of appsettings.json
/// (env vars override, e.g. Companion__ClientTxtPath).</summary>
public sealed class CompanionOptions
{
    public const string SectionName = "Companion";

    /// <summary>Full path to Path of Exile 2's Client.txt. Required for the log watcher.</summary>
    public string ClientTxtPath { get; set; } = "";

    /// <summary>Model alias passed to the CLI (sonnet | haiku | opus | fable).</summary>
    public string Model { get; set; } = "sonnet";

    /// <summary>Path to the editable lore system prompt; falls back to the built-in default.</summary>
    public string SystemPromptPath { get; set; } = Path.Combine("prompts", "lore-system.txt");

    /// <summary>Executable name/path for the Claude Code CLI.</summary>
    public string ClaudeExecutable { get; set; } = "claude";

    /// <summary>Model for the Assist coach (heavier, agentic tool-use). Opus by default.</summary>
    public string AssistModel { get; set; } = "opus";

    /// <summary>Path to the .mcp.json that launches pob_mcp. Empty → resolved to the repo-root .mcp.json.</summary>
    public string AssistMcpConfigPath { get; set; } = "";

    /// <summary>MCP server name in that config (for --allowedTools mcp__&lt;name&gt;).</summary>
    public string AssistServerName { get; set; } = "path-of-building-2";

    /// <summary>Path to the editable Assist coach system prompt; falls back to the built-in default.</summary>
    public string AssistSystemPromptPath { get; set; } = Path.Combine("prompts", "assist-system.txt");

    /// <summary>Model for the live Story narration. Sonnet by default (prose quality at low cost).</summary>
    public string NarrationModel { get; set; } = "sonnet";

    /// <summary>Path to the narration MCP config (lore tools). Empty → repo-root .mcp.narration.json.</summary>
    public string NarrationMcpConfigPath { get; set; } = "";

    /// <summary>MCP server name for the narration lore tools (for --allowedTools mcp__&lt;name&gt;).</summary>
    public string NarrationServerName { get; set; } = "poe2-lore";

    /// <summary>Path to the editable Story narration system prompt; falls back to the built-in default.</summary>
    public string StorySystemPromptPath { get; set; } = Path.Combine("prompts", "story-system.txt");

    /// <summary>DEPRECATED — the segment state machine no longer debounces by quiet time. Kept for compat.</summary>
    public int NarrationQuietSeconds { get; set; } = 12;

    /// <summary>Floor between narration flushes, used now only to coalesce a rapid death-loop into one passage.</summary>
    public int NarrationMinIntervalSeconds { get; set; } = 20;

    /// <summary>Safety cap: trim the oldest buffered cues once a segment buffer grows past this.</summary>
    public int NarrationMaxBufferEvents { get; set; } = 40;

    /// <summary>How often (minutes) to poll the GGG API for the current character's build, to diff it.</summary>
    public int BuildPollMinutes { get; set; } = 5;

    /// <summary>Minimum spacing (seconds) between REAL character-detail API calls — the rate-limit guard
    /// for bouncing in/out of town. Calls within this window reuse the cached detail.</summary>
    public int BuildPollMinSpacingSeconds { get; set; } = 15;

    /// <summary>TTL (seconds) of the cached per-character detail, reused when a poll is requested again soon.</summary>
    public int CharacterDetailCacheSeconds { get; set; } = 60;

    /// <summary>Path to the curated NPC fact sheet (name → gender/role) used to ground narration.</summary>
    public string NpcLorePath { get; set; } = Path.Combine("lore", "npcs.json");

    /// <summary>Path to the curated world lore (acts/regions) used to weave the saga into the game's arc.</summary>
    public string WorldLorePath { get; set; } = Path.Combine("lore", "world.json");

    /// <summary>Path to the pob_mcp OAuth token cache. Empty → %LOCALAPPDATA%/pob2-mcp/token.json.</summary>
    public string PoeTokenPath { get; set; } = "";

    /// <summary>Liga do trade/economia. Vazio → auto-detecta a liga de desafio atual.</summary>
    public string League { get; set; } = "";

    /// <summary>Pasta dos loot filters do PoE2. Vazio → Documentos/My Games/Path of Exile 2.</summary>
    public string LootFilterDir { get; set; } = "";

    /// <summary>Nome do filtro gerado (o jogador seleciona no jogo). O arquivo é &lt;nome&gt;.filter.</summary>
    public string LootFilterName { get; set; } = "Companion";
}
