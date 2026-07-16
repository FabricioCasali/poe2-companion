using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PoeCompanion.Service.Assist;
using PoeCompanion.Service.Llm;

namespace PoeCompanion.Service.Api;

/// <summary>
/// The localhost WebSocket protocol between the Electron overlay and this service.
///
/// Client → server (one JSON object per message):
///   {"type":"state"}                                    → ask for current progress
///   {"type":"ask","question":"...","model":"..."}       → lore question (model optional)
///   {"type":"assist","question":"...","code":"...","character":"...","model":"..."}
///                                                       → coaching (code/character/model optional)
///   {"type":"assist-status"}                            → preflight (ready + detected character)
///
/// Server → client:
///   {"type":"state","frontier":"...","characters":[...]}
///   {"type":"start","frontier":"..."}  then N× {"type":"chunk","text":"..."}  then {"type":"done"}
///   {"type":"status","text":"..."}                      → live tool activity (assist)
///   {"type":"assist-status","ready":bool,"mcp":bool,"login":bool,"character":{...}|null}
///   {"type":"error","message":"..."}
/// </summary>
public static class CompanionSocket
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task HandleAsync(WebSocket socket, GameState state, ILlmProvider llm,
        IAssistProvider assist, AssistGate assistGate, AssistSessions sessions,
        CompanionOptions options, ILogger logger, CancellationToken ct)
    {
        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var raw = await ReceiveTextAsync(socket, ct).ConfigureAwait(false);
            if (raw is null) break; // close received

            string type;
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(raw);
                type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            }
            catch (JsonException)
            {
                await SendAsync(socket, new { type = "error", message = "JSON inválido." }, ct).ConfigureAwait(false);
                continue;
            }

            using (doc)
            {
                switch (type)
                {
                    case "state":
                    {
                        var snap = state.Snapshot();
                        await SendAsync(socket, new { type = "state", frontier = snap.Frontier, characters = snap.Characters }, ct)
                            .ConfigureAwait(false);
                        break;
                    }
                    case "timeline":
                    {
                        var entries = state.Timeline().Select(e => new { kind = e.Kind, ts = e.Ts, text = e.Text, location = e.Location });
                        await SendAsync(socket, new { type = "timeline", entries }, ct).ConfigureAwait(false);
                        break;
                    }
                    case "context":
                    {
                        var c = state.Context();
                        await SendAsync(socket, new { type = "context", location = c.Location, recentDeaths = c.RecentDeaths, recentCharacters = c.RecentCharacters }, ct)
                            .ConfigureAwait(false);
                        break;
                    }
                    case "ask":
                    {
                        var question = doc.RootElement.TryGetProperty("question", out var q) ? q.GetString() : null;
                        if (string.IsNullOrWhiteSpace(question))
                        {
                            await SendAsync(socket, new { type = "error", message = "Pergunta vazia." }, ct).ConfigureAwait(false);
                            break;
                        }
                        var model = doc.RootElement.TryGetProperty("model", out var m) && !string.IsNullOrWhiteSpace(m.GetString())
                            ? m.GetString()!
                            : options.Model;
                        await StreamAnswerAsync(socket, state, llm, question!, model, logger, ct).ConfigureAwait(false);
                        break;
                    }
                    case "assist":
                    {
                        var root = doc.RootElement;
                        var question = root.TryGetProperty("question", out var q) ? q.GetString() : null;
                        if (string.IsNullOrWhiteSpace(question))
                        {
                            await SendAsync(socket, new { type = "error", message = "Pergunta vazia." }, ct).ConfigureAwait(false);
                            break;
                        }
                        var code = root.TryGetProperty("code", out var c) ? c.GetString() : null;
                        var character = root.TryGetProperty("character", out var ch) ? ch.GetString() : null;
                        var reset = root.TryGetProperty("reset", out var rs) && rs.ValueKind == JsonValueKind.True;
                        var model = root.TryGetProperty("model", out var m) && !string.IsNullOrWhiteSpace(m.GetString())
                            ? m.GetString()!
                            : options.AssistModel;
                        await StreamAssistAsync(socket, state, assist, assistGate, sessions,
                            question!, code, character, reset, model, logger, ct).ConfigureAwait(false);
                        break;
                    }
                    case "assist-status":
                    {
                        var mcp = !string.IsNullOrWhiteSpace(options.AssistMcpConfigPath) && File.Exists(options.AssistMcpConfigPath);
                        var tokenPath = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "pob2-mcp", "token.json");
                        var login = File.Exists(tokenPath);
                        var cur = state.CurrentCharacter();
                        await SendAsync(socket, new
                        {
                            type = "assist-status",
                            ready = mcp,
                            mcp,
                            login,
                            character = cur is null ? null : new { name = cur.Name, cls = cur.Class },
                        }, ct).ConfigureAwait(false);
                        break;
                    }
                    default:
                        await SendAsync(socket, new { type = "error", message = $"tipo desconhecido: '{type}'." }, ct)
                            .ConfigureAwait(false);
                        break;
                }
            }
        }

        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false); }
            catch { /* client already gone */ }
        }
    }

    private static async Task StreamAnswerAsync(WebSocket socket, GameState state, ILlmProvider llm,
        string question, string model, ILogger logger, CancellationToken ct)
    {
        var prompt = state.BuildPrompt(question);
        await SendAsync(socket, new { type = "start", frontier = prompt.Frontier }, ct).ConfigureAwait(false);
        try
        {
            await foreach (var fragment in llm.StreamAsync(prompt, model, ct).ConfigureAwait(false))
                await SendAsync(socket, new { type = "chunk", text = fragment }, ct).ConfigureAwait(false);
            await SendAsync(socket, new { type = "done" }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (LlmException ex)
        {
            logger.LogWarning(ex, "Falha do provedor LLM.");
            await SendAsync(socket, new { type = "error", message = ex.Message }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro inesperado ao responder.");
            await SendAsync(socket, new { type = "error", message = "Erro inesperado ao gerar a resposta." }, ct)
                .ConfigureAwait(false);
        }
    }

    private static async Task StreamAssistAsync(WebSocket socket, GameState state, IAssistProvider assist,
        AssistGate gate, AssistSessions sessions, string question, string? code, string? characterOverride,
        bool reset, string model, ILogger logger, CancellationToken ct)
    {
        // Effective character: the dropdown override wins; else the log-detected one.
        var detected = state.CurrentCharacter();
        var name = !string.IsNullOrWhiteSpace(characterOverride) ? characterOverride : detected?.Name;
        var cls = name == detected?.Name ? detected?.Class : null;
        var location = state.Context().Location;

        // Per-character memory: resume the char's prior session (build already imported) so
        // follow-ups are fast. Pasted-code runs are always fresh. "reset" forces a re-import.
        var charKey = string.IsNullOrWhiteSpace(code) ? (name ?? "") : "";
        var resumeId = (!reset && charKey.Length > 0) ? sessions.Get(charKey) : null;

        var prompt = gate.BuildPrompt(name, cls, code, question, location);
        await SendAsync(socket, new { type = "start", frontier = prompt.BuildLabel }, ct).ConfigureAwait(false);
        try
        {
            await foreach (var ev in assist.StreamAsync(prompt, model, resumeId, ct).ConfigureAwait(false))
            {
                switch (ev.Kind)
                {
                    case AssistEventKind.Text:
                        await SendAsync(socket, new { type = "chunk", text = ev.Text }, ct).ConfigureAwait(false);
                        break;
                    case AssistEventKind.Tool:
                        await SendAsync(socket, new { type = "status", text = ToolLabel(ev.Text) }, ct).ConfigureAwait(false);
                        break;
                    case AssistEventKind.Session:
                        if (charKey.Length > 0) sessions.Set(charKey, ev.Text); // remember for next time
                        break;
                }
            }
            await SendAsync(socket, new { type = "done" }, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (LlmException ex)
        {
            logger.LogWarning(ex, "Falha do provedor de assist.");
            await SendAsync(socket, new { type = "error", message = ex.Message }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro inesperado no coaching.");
            await SendAsync(socket, new { type = "error", message = "Erro inesperado ao gerar o conselho." }, ct)
                .ConfigureAwait(false);
        }
    }

    // Map an MCP tool name (mcp__path-of-building-2__import_character) to a friendly status.
    private static string ToolLabel(string tool)
    {
        var i = tool.LastIndexOf("__", StringComparison.Ordinal);
        var bare = i >= 0 ? tool[(i + 2)..] : tool;
        return bare switch
        {
            "import_build" => "▸ importando build…",
            "import_character" => "▸ importando personagem…",
            "list_characters" => "▸ listando personagens…",
            "calc_stats" => "▸ calculando stats…",
            "get_defenses" => "▸ analisando defesas…",
            "list_skills" => "▸ lendo skills…",
            "list_items" => "▸ lendo itens…",
            "optimize_supports" => "▸ testando suportes…",
            "optimize_runes" => "▸ testando runas…",
            "compare_builds" => "▸ comparando builds…",
            "set_config" => "▸ simulando config…",
            "ToolSearch" => "▸ preparando ferramentas…",
            _ => $"▸ {bare}…",
        };
    }

    private static async Task SendAsync(WebSocket socket, object payload, CancellationToken ct)
    {
        if (socket.State != WebSocketState.Open) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
    }

    private static async Task<string?> ReceiveTextAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        while (true)
        {
            WebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            }
            catch (WebSocketException)
            {
                return null;
            }
            if (result.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
