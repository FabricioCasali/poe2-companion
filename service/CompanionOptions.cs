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
}
