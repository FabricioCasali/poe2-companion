using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PoeCompanion.Service.Account;
using PoeCompanion.Service.Assist;
using PoeCompanion.Service.Llm;
using PoeCompanion.Service.Narration;

namespace PoeCompanion.Service.Api;

/// <summary>
/// The localhost WebSocket protocol between the Electron overlay and this service.
///
/// Client → server (one JSON object per message):
///   {"type":"state"}                                    → ask for current progress
///   {"type":"ask","question":"...","model":"..."}       → lore question (model optional)
///   {"type":"assist","question":"...","code":"...","character":"...","model":"..."}
///                                                       → coaching (code/character/model optional)
///   {"type":"assist-status"}                            → preflight (ready + detected/known characters)
///   {"type":"story-history","character":"..."}          → the saved saga so far (character optional)
///   {"type":"story-onboard","character":"...","tone":"...","background":"..."}
///                                                       → set a new character's tone + origin
///
/// Server → client:
///   {"type":"state","frontier":"...","characters":[...]}
///   {"type":"start","frontier":"...","turnId":"..."}  then N× {"type":"chunk","text":"..."}  then {"type":"done"}
///   {"type":"assist-blocks","turnId":"...","envelope":{"mode":"...","blocks":[...]}}
///                                                       → structured render for that assist turn (markdown fallback if absent)
///   {"type":"status","text":"..."}                      → live tool activity (assist)
///   {"type":"assist-status","ready":bool,"mcp":bool,"login":bool,"character":{...}|null}
///   {"type":"error","message":"..."}
///   Story (server-pushed, independent of the request/response cycle above):
///   {"type":"story-new-character","character":"...","cls":"..."}  → prompt the player for a tone
///   {"type":"story-history","character":"...","entries":[{ts,location,text}]}
///   {"type":"story-start","character":"..."} then N× {"type":"story-chunk","text":"..."} then {"type":"story-done"}
///   Map OCR (server-pushed on Tab): {"type":"map-ocr","text":"...","lines":[...],"ts":<ms>}
///   {"type":"timeline"}  → cronologia completa
///     reply: {"type":"timeline","entries":[{kind,ts,text,location,uncertain}]}  (uncertain = drenado
///     pela salvaguarda da quarentena como palpite, ver BUG-0003)
///   {"type":"tag-synergy","character":"..."}  → tag profile + gems/supports of related tags you don't use
///     reply: {"type":"tag-synergy","character":"...","profile":[{tag,count}],
///             "supports":[{name,type,tags,matched,score}],"skills":[...]}
///     ALSO pushes {"type":"tag-catalog",...} (below) so the Tags window gets both at once.
///   {"type":"gem-desc","gem":"<id|nome>","lang":"pt-BR"}  → tooltip da gema (descrição) por idioma, do poe2db (cache)
///     reply: {"type":"gem-desc","gem":"...","lang":"...","text":"..."|null}
///   {"type":"tag-catalog","character":"..."}  → full gem catalog + tag co-occurrence + archetypes
///     reply: {"type":"tag-catalog","character":"...","gems":[{id,name,kind,type,tags,used}],
///             "cooccurrence":{Tag:{count,co:{X:n}}},"archetypes":[{tags,gemIds}],"glossary":{Tag:"..."}}
/// </summary>
public static class CompanionSocket
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static async Task HandleAsync(WebSocket socket, GameState state, ILlmProvider llm,
        IAssistProvider assist, AssistGate assistGate, AssistSessions sessions, AssistTranscript transcript,
        NarrationHub narrationHub, NarrationEngine narration, ChronicleStore chronicles,
        PoeAccount account, TradeService trade, StoryBeats storyBeats, WorldLore worldLore,
        QuestStatus questStatus, BuildSnapshotStore builds, WorldAreas worldAreas,
        PoeCompanion.Service.Usage.UsageStore usage, PassiveTree passiveTree,
        PoeCompanion.Service.Gems.GemCatalog gemCatalog, PoeCompanion.Service.Gems.TagCatalog tagCatalog,
        PoeCompanion.Service.Gems.GemDescriptions gemDescriptions,
        CompanionOptions options, ILogger logger, CancellationToken ct)
    {
        // One gate serializes EVERY write to this socket — both request/response replies and the
        // server-pushed Story stream — since a WebSocket cannot be written concurrently. Not
        // disposed: a push may still be awaiting it as the handler unwinds.
        var sendGate = new SemaphoreSlim(1, 1);
        using var _sub = narrationHub.Subscribe((payload, token) => SendAsync(socket, payload, sendGate, token));

        while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            var raw = await ReceiveTextAsync(socket, ct).ConfigureAwait(false);
            if (raw is null) break; // close received

            string type;
            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(raw);
                type = doc.RootElement.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
                    ? t.GetString() ?? "" : "";
            }
            catch (JsonException)
            {
                await SendAsync(socket, new { type = "error", message = "JSON inválido." }, sendGate, ct).ConfigureAwait(false);
                continue;
            }

            using (doc)
            try
            {
                switch (type)
                {
                    case "state":
                    {
                        var snap = state.Snapshot();
                        var known = await KnownCharsAsync(state, account, ct).ConfigureAwait(false); // nota api-current
                        var cur = state.CurrentCharacter();
                        await SendAsync(socket, new
                        {
                            type = "state",
                            frontier = snap.Frontier,
                            characters = snap.Characters,
                            current = cur?.Name ?? "",
                            known,
                        }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "timeline":
                    {
                        var entries = state.Timeline().Select(e => new { kind = e.Kind, ts = e.Ts, text = e.Text, location = e.Location, uncertain = e.Uncertain });
                        await SendAsync(socket, new { type = "timeline", entries }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "context":
                    {
                        var c = state.Context();
                        await SendAsync(socket, new { type = "context", location = c.Location, recentDeaths = c.RecentDeaths, recentCharacters = c.RecentCharacters }, sendGate, ct)
                            .ConfigureAwait(false);
                        break;
                    }
                    case "scars":
                    {
                        // Cicatrizes do personagem (atual, ou o override no payload) — para a faixa Agora/UI.
                        var character = doc.RootElement.TryGetProperty("character", out var sc) ? sc.GetString() : null;
                        var items = state.ScarsFor(character).Select(s => new
                        {
                            id = s.Id, title = s.Title, cause = s.Cause, bornAt = s.BornAt, ts = s.Ts, avenged = s.Avenged,
                            // Item 3a: fala LIMPA da cicatriz (sem diretriz de narração) → card do front.
                            desc = PoeCompanion.Service.Scars.ScarCatalog.CardLine(s),
                        });
                        await SendAsync(socket, new { type = "scars", items }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "stats":
                    {
                        // Tempo de jogo + XP/hora do personagem (atual, ou o override no payload).
                        var character = doc.RootElement.TryGetProperty("character", out var st) ? st.GetString() : null;
                        var s = state.StatsFor(character);
                        await SendAsync(socket, new
                        {
                            type = "stats", character = s.Character, level = s.Level, xp = s.Xp,
                            playMinutesTotal = s.PlayMinutesTotal, playMinutesToday = s.PlayMinutesToday,
                            sessionMinutes = s.SessionMinutes, sessions = s.Sessions,
                            xpPerHour = s.XpPerHour, xpGainedSession = s.XpGainedSession,
                            xpGainedToday = s.XpGainedToday, samples = s.Samples,
                        }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "ask":
                    {
                        var question = doc.RootElement.TryGetProperty("question", out var q) ? q.GetString() : null;
                        if (string.IsNullOrWhiteSpace(question))
                        {
                            await SendAsync(socket, new { type = "error", message = "Pergunta vazia." }, sendGate, ct).ConfigureAwait(false);
                            break;
                        }
                        var model = doc.RootElement.TryGetProperty("model", out var m) && !string.IsNullOrWhiteSpace(m.GetString())
                            ? m.GetString()!
                            : options.Model;
                        await StreamAnswerAsync(socket, state, llm, question!, model, sendGate, logger, ct).ConfigureAwait(false);
                        break;
                    }
                    case "assist":
                    {
                        var root = doc.RootElement;
                        var question = root.TryGetProperty("question", out var q) ? q.GetString() : null;
                        if (string.IsNullOrWhiteSpace(question))
                        {
                            await SendAsync(socket, new { type = "error", message = "Pergunta vazia." }, sendGate, ct).ConfigureAwait(false);
                            break;
                        }
                        var code = root.TryGetProperty("code", out var c) ? c.GetString() : null;
                        var character = root.TryGetProperty("character", out var ch) ? ch.GetString() : null;
                        var reset = root.TryGetProperty("reset", out var rs) && rs.ValueKind == JsonValueKind.True;
                        // Fonte p/ o medidor de tokens: "trade" (item eval) vs "assist" (coaching). Default assist.
                        var source = root.TryGetProperty("source", out var sr) && !string.IsNullOrWhiteSpace(sr.GetString())
                            ? sr.GetString()! : "assist";
                        var model = root.TryGetProperty("model", out var m) && !string.IsNullOrWhiteSpace(m.GetString())
                            ? m.GetString()!
                            : options.AssistModel;
                        await StreamAssistAsync(socket, state, assist, assistGate, sessions, transcript,
                            account, passiveTree, question!, code, character, reset, model, source, options, sendGate, logger, ct).ConfigureAwait(false);
                        break;
                    }
                    case "trade-currencies":
                    {
                        var payload = await trade.GetCurrenciesAsync(ct).ConfigureAwait(false);
                        await SendAsync(socket, payload, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "trade-listings":
                    {
                        var payload = await trade.GetMyListingsAsync(ct).ConfigureAwait(false);
                        await SendAsync(socket, payload, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "trade-latest":
                    {
                        await SendAsync(socket, trade.GetLatest(), sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "networth":
                    {
                        var payload = await trade.GetNetWorthAsync(ct).ConfigureAwait(false);
                        await SendAsync(socket, payload, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "usage":
                    {
                        // Gasto de tokens da aplicação (por fonte, total, hoje, sessão).
                        await SendAsync(socket, usage.Summary(), sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "equipped":
                    {
                        // Itens equipados do char (atual, ou override) — para comparar com um item copiado.
                        var character = doc.RootElement.TryGetProperty("character", out var ec) ? ec.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var equip = string.IsNullOrWhiteSpace(ch)
                            ? Array.Empty<PoeCompanion.Service.Account.EquippedItem>()
                            : await account.GetEquipmentAsync(ch!, ct).ConfigureAwait(false);
                        var items = equip.Select(i => new
                        {
                            slot = i.Slot, rarity = i.Rarity, name = i.Name, typeLine = i.TypeLine,
                            itemClass = i.ItemClass, ilvl = i.Ilvl, corrupted = i.Corrupted,
                            properties = i.Properties.Select(p => new { label = p.Label, value = p.Value, augmented = p.Augmented }),
                            requirements = i.Requirements.Select(p => new { label = p.Label, value = p.Value }),
                            implicits = i.Implicits, explicits = i.Explicits, runes = i.Runes,
                        });
                        await SendAsync(socket, new { type = "equipped", character = ch, items }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "passives":
                    {
                        // Árvore de talentos: notáveis + pedras-chave alocados (nomeados via PassiveTree).
                        var character = doc.RootElement.TryGetProperty("character", out var pc) ? pc.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var snap = string.IsNullOrWhiteSpace(ch) ? null : await account.GetCharacterAsync(ch!, ct).ConfigureAwait(false);
                        var notables = new List<string>(); var keystones = new List<string>();
                        if (snap is not null)
                            foreach (var id in snap.PassiveHashes ?? Array.Empty<int>())
                            {
                                var node = passiveTree.Node(id);
                                if (node is null) continue;
                                if (node.Keystone) keystones.Add(node.Name);
                                else if (node.Notable) notables.Add(node.Name);
                            }
                        await SendAsync(socket, new { type = "passives", character = ch, count = snap?.PassiveCount ?? 0, notables, keystones }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "skills":
                    {
                        // Gemas ativas da build (com suportes) — para a ficha game-style do Assist.
                        var character = doc.RootElement.TryGetProperty("character", out var kc) ? kc.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var gems = string.IsNullOrWhiteSpace(ch)
                            ? Array.Empty<PoeCompanion.Service.Account.BuildGem>()
                            : await account.GetSkillsAsync(ch!, ct).ConfigureAwait(false);
                        var items = gems.Select(g => new
                        {
                            name = g.Name, level = g.Level, cost = g.Cost, reqLevel = g.ReqLevel,
                            tags = g.Tags, supports = g.Supports,
                        });
                        await SendAsync(socket, new { type = "skills", character = ch, gems = items }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "tag-synergy":
                    {
                        // Sinergia por tags: perfil do char + gemas/suportes afins do catálogo que ele não usa.
                        var character = doc.RootElement.TryGetProperty("character", out var kc) ? kc.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var gems = string.IsNullOrWhiteSpace(ch)
                            ? Array.Empty<PoeCompanion.Service.Account.BuildGem>()
                            : await account.GetSkillsAsync(ch!, ct).ConfigureAwait(false);
                        var syn = PoeCompanion.Service.Gems.TagSynergy.Compute(gems, gemCatalog);
                        await SendAsync(socket, new
                        {
                            type = "tag-synergy",
                            character = ch,
                            profile = syn.Profile,
                            supports = syn.Supports,
                            skills = syn.Skills,
                        }, sendGate, ct).ConfigureAwait(false);
                        // Junto do synergy vai o catálogo completo (Tags Explorer): estático + used por char.
                        var usedNames = PoeCompanion.Service.Gems.TagSynergy.UsedNames(gems);
                        var cat = tagCatalog.Build(usedNames);
                        await SendAsync(socket, new
                        {
                            type = "tag-catalog",
                            character = ch,
                            gems = cat.Gems,
                            cooccurrence = cat.Cooccurrence,
                            archetypes = cat.Archetypes,
                            glossary = cat.Glossary,
                        }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "tag-catalog":
                    {
                        // Requisição avulsa do catálogo (o front pode pedir sem o synergy).
                        var character = doc.RootElement.TryGetProperty("character", out var kc) ? kc.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var gems = string.IsNullOrWhiteSpace(ch)
                            ? Array.Empty<PoeCompanion.Service.Account.BuildGem>()
                            : await account.GetSkillsAsync(ch!, ct).ConfigureAwait(false);
                        var cat = tagCatalog.Build(PoeCompanion.Service.Gems.TagSynergy.UsedNames(gems));
                        await SendAsync(socket, new
                        {
                            type = "tag-catalog",
                            character = ch,
                            gems = cat.Gems,
                            cooccurrence = cat.Cooccurrence,
                            archetypes = cat.Archetypes,
                            glossary = cat.Glossary,
                        }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "gem-desc":
                    {
                        // Tooltip de gema (descrição) por idioma — sob demanda do poe2db, cacheada.
                        var gem = doc.RootElement.TryGetProperty("gem", out var gm) ? gm.GetString() : null;
                        var lang = doc.RootElement.TryGetProperty("lang", out var lg) ? lg.GetString() : null;
                        if (string.IsNullOrWhiteSpace(lang)) lang = options.GameLanguage;
                        var tip = string.IsNullOrWhiteSpace(gem) ? null
                            : await gemDescriptions.GetAsync(gem!, lang ?? "", ct).ConfigureAwait(false);
                        await SendAsync(socket, new
                        {
                            type = "gem-desc", gem, lang,
                            name = tip?.Name, kind = tip?.Kind, gemType = tip?.Type, tags = tip?.Tags, text = tip?.Text,
                        }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "saga-recap":
                    {
                        // "Previously, on…": resumo durável da saga — SÓ do personagem atual (a timeline é
                        // filtrada por char para não misturar a jornada de outros).
                        var ch = state.CurrentCharacter()?.Name;
                        var text = SagaDigest.Build(state.Timeline(400, ch), worldLore);
                        var snap = !string.IsNullOrWhiteSpace(ch) ? builds.Get(ch!) : null;
                        var done = snap is not null ? questStatus.Completed(snap.QuestStats) : new List<CompletedQuest>();
                        var quests = new
                        {
                            done = done.Count,
                            total = questStatus.KnownQuests,
                            items = done.Select(q => $"{q.Area} — {q.Info} ({q.Label})").ToList(),
                        };
                        await SendAsync(socket, new { type = "saga-recap", text, quests }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "area-guide":
                    {
                        // Guia da área atual (nome + objetivos), sob demanda — na conexão/reconexão.
                        var guide = worldAreas.Guide(state.CurrentAreaCode());
                        await SendAsync(socket, new { type = "area-guide", guide }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "saga-timeline":
                    {
                        // Cronologia ramificada: espinha do mundo (por ato) + o ramo dos marcos do jogador,
                        // cada marco apontando para o "conto" (passagem narrada mais próxima).
                        var root = doc.RootElement;
                        var character = root.TryGetProperty("character", out var sc0) ? sc0.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var passages = !string.IsNullOrWhiteSpace(ch) ? chronicles.Read(ch!) : null;
                        var acts = SagaArc.Build(state.Timeline(600, ch), storyBeats, worldLore, passages);
                        await SendAsync(socket, new { type = "saga-map", acts }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "assist-history":
                    {
                        var character = doc.RootElement.TryGetProperty("character", out var hc) ? hc.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var turns = string.IsNullOrWhiteSpace(ch)
                            ? (IReadOnlyList<AssistTurn>)Array.Empty<AssistTurn>()
                            : transcript.Read(ch!);
                        var items = turns.Select(t => new { ts = t.Ts, question = t.Question, answer = t.Answer });
                        await SendAsync(socket, new { type = "assist-history", character = ch, turns = items }, sendGate, ct)
                            .ConfigureAwait(false);
                        break;
                    }
                    case "assist-status":
                    {
                        var mcp = !string.IsNullOrWhiteSpace(options.AssistMcpConfigPath) && File.Exists(options.AssistMcpConfigPath);
                        var tokenPath = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                            "pob2-mcp", "token.json");
                        var login = File.Exists(tokenPath);
                        var known = await KnownCharsAsync(state, account, ct).ConfigureAwait(false); // nota api-current
                        var cur = state.CurrentCharacter();
                        await SendAsync(socket, new
                        {
                            type = "assist-status",
                            ready = mcp,
                            mcp,
                            login,
                            character = cur is null ? null : new { name = cur.Name, cls = cur.Class },
                            known,
                        }, sendGate, ct).ConfigureAwait(false);
                        break;
                    }
                    case "assist-forget":
                    {
                        // Reset leve: esquece a sessão salva do char; a próxima pergunta começa uma
                        // conversa nova (reimporta a build) sem rodar nada agora.
                        var name = doc.RootElement.TryGetProperty("character", out var fc) ? fc.GetString() : null;
                        var key = !string.IsNullOrWhiteSpace(name) ? name! : state.CurrentCharacter()?.Name;
                        var forgotten = !string.IsNullOrWhiteSpace(key) && sessions.Remove(key!);
                        if (!string.IsNullOrWhiteSpace(key)) transcript.Clear(key!); // nova conversa = chat limpo
                        await SendAsync(socket, new { type = "assist-forgotten", character = key, forgotten }, sendGate, ct)
                            .ConfigureAwait(false);
                        break;
                    }
                    case "story-history":
                    {
                        var character = doc.RootElement.TryGetProperty("character", out var c0) ? c0.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        var passages = string.IsNullOrWhiteSpace(ch)
                            ? (IReadOnlyList<ChroniclePassage>)Array.Empty<ChroniclePassage>()
                            : chronicles.Read(ch!);
                        var entries = passages.Select(p => new { ts = p.Ts, location = p.Location, text = p.Text });
                        await SendAsync(socket, new { type = "story-history", character = ch, entries }, sendGate, ct)
                            .ConfigureAwait(false);
                        break;
                    }
                    case "story-onboard":
                    {
                        var root = doc.RootElement;
                        var character = root.TryGetProperty("character", out var c1) ? c1.GetString() : null;
                        var tone = root.TryGetProperty("tone", out var t1) ? t1.GetString() : null;
                        var background = root.TryGetProperty("background", out var b1) ? b1.GetString() : null;
                        var ch = !string.IsNullOrWhiteSpace(character) ? character : state.CurrentCharacter()?.Name;
                        if (!string.IsNullOrWhiteSpace(ch) && !string.IsNullOrWhiteSpace(tone))
                            narration.OnOnboard(ch!, tone!, background);
                        break;
                    }
                    default:
                        await SendAsync(socket, new { type = "error", message = $"tipo desconhecido: '{type}'." }, sendGate, ct)
                            .ConfigureAwait(false);
                        break;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // Uma mensagem ruim (campo com tipo errado → InvalidOperationException do GetString,
                // ou qualquer falha numa case) NÃO pode derrubar o socket inteiro. Isola por-mensagem.
                logger.LogWarning(ex, "Falha ao tratar mensagem '{Type}'.", type);
                try { await SendAsync(socket, new { type = "error", message = "falha ao processar a mensagem." }, sendGate, ct).ConfigureAwait(false); }
                catch { /* pipe já meio quebrado; segue o loop */ }
            }
        }

        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None).ConfigureAwait(false); }
            catch { /* client already gone */ }
        }
    }

    private static async Task StreamAnswerAsync(WebSocket socket, GameState state, ILlmProvider llm,
        string question, string model, SemaphoreSlim sendGate, ILogger logger, CancellationToken ct)
    {
        var prompt = state.BuildPrompt(question);
        await SendAsync(socket, new { type = "start", frontier = prompt.Frontier }, sendGate, ct).ConfigureAwait(false);
        try
        {
            await foreach (var fragment in llm.StreamAsync(prompt, model, ct).ConfigureAwait(false))
                await SendAsync(socket, new { type = "chunk", text = fragment }, sendGate, ct).ConfigureAwait(false);
            await SendAsync(socket, new { type = "done" }, sendGate, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (LlmException ex)
        {
            logger.LogWarning(ex, "Falha do provedor LLM.");
            await SendAsync(socket, new { type = "error", message = ex.Message }, sendGate, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro inesperado ao responder.");
            await SendAsync(socket, new { type = "error", message = "Erro inesperado ao gerar a resposta." }, sendGate, ct)
                .ConfigureAwait(false);
        }
    }

    // Extrai o loot filter da resposta do agente: o ÚLTIMO bloco ```filter (ou fence) que começa
    // com Show/Hide. Null se a resposta não trouxe filtro (a maioria das perguntas de coaching).
    private static readonly System.Text.RegularExpressions.Regex FilterFenceRe =
        new(@"```(?:filter)?\s*\r?\n(.*?)```",
            System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex JsonFenceRe = new(
        @"```json\s*(\{.*?\})\s*```",
        System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.Compiled);
    /// <summary>Último bloco ```json da resposta que é um envelope válido ({mode:string, blocks:array}).</summary>
    private static string? ExtractAssistEnvelope(string answer)
    {
        string? best = null;
        foreach (System.Text.RegularExpressions.Match m in JsonFenceRe.Matches(answer))
        {
            var body = m.Groups[1].Value.Trim();
            try
            {
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object
                    && root.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String
                    && root.TryGetProperty("blocks", out var blocks) && blocks.ValueKind == JsonValueKind.Array)
                    best = body; // fica com o último envelope válido
            }
            catch (JsonException) { /* fence que não é JSON válido — ignora */ }
        }
        return best;
    }

    private static string? ExtractLootFilter(string answer)
    {
        string? best = null;
        foreach (System.Text.RegularExpressions.Match m in FilterFenceRe.Matches(answer))
        {
            var body = m.Groups[1].Value.Trim();
            if (System.Text.RegularExpressions.Regex.IsMatch(body, @"(^|\r?\n)\s*(Show|Hide)\b"))
                best = body; // fica com o último bloco que parece um filtro
        }
        return best;
    }

    // Grava o filtro em <LootFilterDir>/<LootFilterName>.filter (CRLF). O jogador seleciona no jogo.
    private static (bool ok, string path, string? err) TryWriteLootFilter(string content, CompanionOptions opts)
    {
        try
        {
            var dir = opts.LootFilterDir;
            var name = string.IsNullOrWhiteSpace(opts.LootFilterName) ? "Companion" : opts.LootFilterName;
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, name + ".filter");
            File.WriteAllText(path, content.Replace("\r\n", "\n").Replace("\n", "\r\n"));
            return (true, path, null);
        }
        catch (Exception ex) { return (false, "", ex.Message); }
    }

    // Resumo da árvore alocada (pedras-chave + notáveis, nomeados) para injetar no contexto do coach.
    private static async Task<string?> PassiveSummaryAsync(PoeAccount account, PassiveTree tree, string? ch, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(ch)) return null;
        var snap = await account.GetCharacterAsync(ch!, ct).ConfigureAwait(false);
        if (snap?.PassiveHashes is null || snap.PassiveHashes.Count == 0) return null;
        var ks = new List<string>(); var nt = new List<string>();
        foreach (var id in snap.PassiveHashes)
        {
            var node = tree.Node(id);
            if (node is null) continue;
            if (node.Keystone) ks.Add(node.Name); else if (node.Notable) nt.Add(node.Name);
        }
        if (ks.Count == 0 && nt.Count == 0) return null;
        var sb = new StringBuilder("ÁRVORE DE TALENTOS ATUAL (fundamente conselhos de passiva nisto; sugira o que pegar a seguir):");
        sb.Append("\n  Pedras-chave: ").Append(ks.Count > 0 ? string.Join(", ", ks) : "(nenhuma)");
        sb.Append("\n  Notáveis (").Append(nt.Count).Append("): ").Append(string.Join(", ", nt));
        sb.Append("\n  Total de nós alocados: ").Append(snap.PassiveCount);
        return sb.ToString();
    }

    private static async Task StreamAssistAsync(WebSocket socket, GameState state, IAssistProvider assist,
        AssistGate gate, AssistSessions sessions, AssistTranscript transcript,
        PoeAccount account, PassiveTree passiveTree, string question, string? code,
        string? characterOverride, bool reset, string model, string source, CompanionOptions options,
        SemaphoreSlim sendGate, ILogger logger, CancellationToken ct)
    {
        // Effective character: the request's explicit character wins; else the log-detected one.
        var detected = state.CurrentCharacter();
        var name = !string.IsNullOrWhiteSpace(characterOverride) ? characterOverride : detected?.Name;
        var cls = name == detected?.Name ? detected?.Class : null;
        var location = state.Context().Location;
        var scarBias = state.ScarAssistBlock(name); // padrões de morte do char → viés do coach
        // Árvore de talentos atual → fundamenta conselhos de passiva (só no coaching, não no item eval).
        var passiveSummary = source == "trade" ? null : await PassiveSummaryAsync(account, passiveTree, name, ct).ConfigureAwait(false);

        // Per-character memory: resume the char's prior session (build already imported) so
        // follow-ups are fast. Pasted-code runs are always fresh. "reset" forces a re-import.
        var charKey = string.IsNullOrWhiteSpace(code) ? (name ?? "") : "";
        var resumeId = (!reset && charKey.Length > 0) ? sessions.Get(charKey) : null;

        var prompt = gate.BuildPrompt(name, cls, code, question, location, scarBias, passiveSummary);
        // Id do turno: correlaciona o markdown (start/chunk/done) com o envelope estruturado (assist-blocks).
        var turnId = Guid.NewGuid().ToString("N");
        await SendAsync(socket, new { type = "start", frontier = prompt.BuildLabel, turnId }, sendGate, ct).ConfigureAwait(false);

        // Streams one attempt to the socket; returns whether any prose reached the client (so a
        // failed resume can safely be retried fresh only when nothing was shown yet).
        var sawText = false;
        var answer = new StringBuilder();
        async Task<bool> StreamOnceAsync(string? rid)
        {
            answer.Clear(); // a retry restarts the answer from scratch
            await foreach (var ev in assist.StreamAsync(prompt, model, rid, source, ct).ConfigureAwait(false))
            {
                switch (ev.Kind)
                {
                    case AssistEventKind.Text:
                        sawText = true;
                        answer.Append(ev.Text);
                        await SendAsync(socket, new { type = "chunk", text = ev.Text }, sendGate, ct).ConfigureAwait(false);
                        break;
                    case AssistEventKind.Tool:
                        await SendAsync(socket, new { type = "status", text = ToolLabel(ev.Text) }, sendGate, ct).ConfigureAwait(false);
                        break;
                    case AssistEventKind.Session:
                        if (charKey.Length > 0) sessions.Set(charKey, ev.Text); // remember for next time
                        break;
                }
            }
            return true;
        }

        try
        {
            try
            {
                await StreamOnceAsync(resumeId).ConfigureAwait(false);
            }
            catch (LlmException) when (resumeId is not null && !sawText)
            {
                // The stored session no longer exists in claude (expired/cleaned) — recomeça do zero
                // reimportando a build, em vez de estourar erro na cara do jogador.
                logger.LogWarning("Assist: resume da sessão de '{Char}' falhou, recomeçando do zero.", charKey);
                if (charKey.Length > 0) sessions.Remove(charKey);
                await StreamOnceAsync(null).ConfigureAwait(false);
            }
            // Persiste a troca (pergunta+resposta) no histórico do char, para reabrir depois.
            if (charKey.Length > 0 && answer.Length > 0)
                transcript.Append(charKey, DateTime.Now, question, answer.ToString());

            // Loot filter: se a resposta trouxe um bloco ```filter, grava o .filter na pasta do jogo.
            var filter = ExtractLootFilter(answer.ToString());
            if (filter is not null)
            {
                var (fok, fpath, ferr) = TryWriteLootFilter(filter, options);
                logger.LogInformation("[diag] loot filter {Res}: {Path}", fok ? "salvo" : "falhou", fok ? fpath : ferr);
                await SendAsync(socket, new { type = "filter-saved", ok = fok, path = fpath, name = options.LootFilterName, error = ferr }, sendGate, ct).ConfigureAwait(false);
            }

            // Contrato de blocos: se a resposta terminou com um envelope ```json válido, empurra o
            // assist-blocks (o front troca o markdown daquele turno pela renderização rica). Sem
            // envelope, o turno segue legível no markdown — degradação graciosa.
            var envelope = ExtractAssistEnvelope(answer.ToString());
            if (envelope is not null)
            {
                try
                {
                    using var edoc = JsonDocument.Parse(envelope);
                    await SendAsync(socket, new { type = "assist-blocks", turnId, envelope = edoc.RootElement },
                        sendGate, ct).ConfigureAwait(false);
                }
                catch { /* envelope malformado → fica só o markdown */ }
            }
            await SendAsync(socket, new { type = "done" }, sendGate, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (LlmException ex)
        {
            logger.LogWarning(ex, "Falha do provedor de assist.");
            await SendAsync(socket, new { type = "error", message = ex.Message }, sendGate, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Erro inesperado no coaching.");
            await SendAsync(socket, new { type = "error", message = "Erro inesperado ao gerar o conselho." }, sendGate, ct)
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

    // The character picker's list: the account's real characters (from the GGG API — includes a
    // brand-new level-1 char the log can't name yet) merged with any log-only names, deduped.
    private static async Task<object[]> KnownCharsAsync(GameState state, PoeAccount account, CancellationToken ct)
    {
        var known = new List<object>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in await account.ListAsync(ct).ConfigureAwait(false))
            if (seen.Add(a.Name)) known.Add(new { name = a.Name, cls = a.Class, level = a.Level });
        // Alimenta a detecção com o char que a API marca como atual (autoritativo, sem depender de log).
        if (account.ApiCurrent is { } ac) state.NoteApiCurrent(ac.Name, ac.Class, account.ApiCurrentAt);
        foreach (var l in state.KnownCharacters())
            if (seen.Add(l.Name)) known.Add(new { name = l.Name, cls = l.Class, level = 0 });
        return known.ToArray();
    }

    private static async Task SendAsync(WebSocket socket, object payload, SemaphoreSlim gate, CancellationToken ct)
    {
        if (socket.State != WebSocketState.Open) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (socket.State == WebSocketState.Open)
                await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally { gate.Release(); }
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
