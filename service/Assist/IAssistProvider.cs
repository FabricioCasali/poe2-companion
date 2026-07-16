namespace PoeCompanion.Service.Assist;

/// <summary>A coaching prompt bundle grounded in the player's real build.</summary>
/// <param name="System">Coach system prompt (from prompts/assist-system.txt).</param>
/// <param name="Context">Detected character, build source, current progress.</param>
/// <param name="Question">The player's coaching question.</param>
/// <param name="BuildLabel">Short label for the build under analysis (char name or "código colado").</param>
public sealed record AssistPrompt(string System, string Context, string Question, string BuildLabel);

/// <summary>What a streamed assist fragment is: model prose, or a tool-call happening.</summary>
public enum AssistEventKind { Text, Tool }

/// <summary>One streamed event from a coaching run.</summary>
/// <param name="Kind">Text = answer prose; Tool = a PoB tool the model just invoked.</param>
/// <param name="Text">The prose fragment, or the tool name.</param>
public readonly record struct AssistEvent(AssistEventKind Kind, string Text);

/// <summary>
/// Runs a coaching turn that may drive the PoB engine via tools, streaming prose and
/// tool-activity events in order. This is the seam that isolates <em>who owns the
/// agentic loop</em>: today <see cref="CliAssistProvider"/> (the claude CLI + MCP, on the
/// subscription), tomorrow an API-based provider (C# tool-runner over the same pob_mcp),
/// with no change to callers, the prompt, or the engine.
///
/// Throws <see cref="Llm.LlmException"/> on a provider/auth error.
/// </summary>
public interface IAssistProvider
{
    IAsyncEnumerable<AssistEvent> StreamAsync(AssistPrompt prompt, string model, CancellationToken ct = default);
}
