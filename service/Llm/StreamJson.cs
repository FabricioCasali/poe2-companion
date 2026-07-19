using System.Text.Json;

namespace PoeCompanion.Service.Llm;

/// <summary>Where a text fragment came from in the claude stream-json output.</summary>
public enum TextSource { None, Delta, Assistant }

/// <summary>One parsed NDJSON line from <c>claude --output-format stream-json</c>.</summary>
public readonly record struct ParsedLine(
    IReadOnlyList<string> Texts,
    TextSource Source,
    IReadOnlyList<string> Tools,
    bool IsError,
    string? Error,
    string? SessionId = null,
    long InputTokens = 0,
    long OutputTokens = 0,
    long CacheCreation = 0,
    long CacheRead = 0,
    double CostUsd = 0,
    bool HasUsage = false);

/// <summary>
/// Parser for the newline-delimited JSON that <c>claude --output-format stream-json
/// --include-partial-messages</c> emits. Shared by the Lore provider (text only) and the
/// Assist provider (text + tool-use, for live status). Kept transport-agnostic so both
/// the CLI today and an API-based provider later can reuse the shape.
/// </summary>
public static class StreamJson
{
    private static readonly ParsedLine Empty =
        new([], TextSource.None, [], false, null);

    private static long LongProp(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    private static string? ReadSessionId(JsonElement root) =>
        root.TryGetProperty("session_id", out var s) && s.ValueKind == JsonValueKind.String
            ? s.GetString() : null;

    public static ParsedLine Parse(string line)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException) { return Empty; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeEl))
                return Empty;

            switch (typeEl.GetString())
            {
                case "stream_event":
                    return ParseStreamEvent(root);

                case "assistant":
                    return ParseAssistant(root);

                case "system":
                    // {"type":"system","subtype":"init","session_id":"..."} — start of a run.
                    return new ParsedLine([], TextSource.None, [], false, null, ReadSessionId(root));

                case "result":
                    var isError = root.TryGetProperty("is_error", out var ie) &&
                                  ie.ValueKind == JsonValueKind.True;
                    string? err = null;
                    if (isError)
                    {
                        err = root.TryGetProperty("result", out var r) ? r.GetString() : null;
                        err ??= root.TryGetProperty("subtype", out var st) ? st.GetString() : "erro desconhecido";
                    }
                    // Uso de tokens do run inteiro: {"usage":{input_tokens,output_tokens,cache_*}} + total_cost_usd.
                    long inp = 0, outp = 0, cc = 0, cr = 0; double cost = 0; var hasUsage = false;
                    if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                    {
                        inp = LongProp(usage, "input_tokens");
                        outp = LongProp(usage, "output_tokens");
                        cc = LongProp(usage, "cache_creation_input_tokens");
                        cr = LongProp(usage, "cache_read_input_tokens");
                        hasUsage = true;
                    }
                    if (root.TryGetProperty("total_cost_usd", out var tc) && tc.TryGetDouble(out var tcv)) { cost = tcv; hasUsage = true; }
                    return new ParsedLine([], TextSource.None, [], isError, err, ReadSessionId(root), inp, outp, cc, cr, cost, hasUsage);

                default:
                    return Empty;
            }
        }
    }

    // {"event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"..."}}}
    // {"event":{"type":"content_block_start","content_block":{"type":"tool_use","name":"..."}}}
    private static ParsedLine ParseStreamEvent(JsonElement root)
    {
        if (!root.TryGetProperty("event", out var ev) ||
            !ev.TryGetProperty("type", out var evType))
            return Empty;

        switch (evType.GetString())
        {
            case "content_block_delta":
                if (ev.TryGetProperty("delta", out var delta) &&
                    delta.TryGetProperty("type", out var dType) &&
                    dType.GetString() == "text_delta" &&
                    delta.TryGetProperty("text", out var dText))
                {
                    var s = dText.GetString();
                    if (!string.IsNullOrEmpty(s))
                        return new ParsedLine([s], TextSource.Delta, [], false, null);
                }
                return Empty;

            case "content_block_start":
                if (ev.TryGetProperty("content_block", out var block) &&
                    block.TryGetProperty("type", out var bType) &&
                    bType.GetString() == "tool_use" &&
                    block.TryGetProperty("name", out var nameEl))
                {
                    var name = nameEl.GetString();
                    if (!string.IsNullOrEmpty(name))
                        return new ParsedLine([], TextSource.None, [name], false, null);
                }
                return Empty;

            default:
                return Empty;
        }
    }

    // {"message":{"content":[{"type":"text","text":"..."}, {"type":"tool_use","name":"..."}]}}
    private static ParsedLine ParseAssistant(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var msg) ||
            !msg.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Array)
            return new ParsedLine([], TextSource.Assistant, [], false, null);

        var texts = new List<string>();
        var tools = new List<string>();
        foreach (var b in content.EnumerateArray())
        {
            if (!b.TryGetProperty("type", out var t)) continue;
            switch (t.GetString())
            {
                case "text" when b.TryGetProperty("text", out var bText):
                    var s = bText.GetString();
                    if (!string.IsNullOrEmpty(s)) texts.Add(s);
                    break;
                case "tool_use" when b.TryGetProperty("name", out var n):
                    var name = n.GetString();
                    if (!string.IsNullOrEmpty(name)) tools.Add(name);
                    break;
            }
        }
        return new ParsedLine(texts, TextSource.Assistant, tools, false, null);
    }
}
