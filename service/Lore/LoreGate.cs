using System.Text;
using PoeCompanion.Service.Logging;

namespace PoeCompanion.Service.Lore;

/// <summary>A spoiler-safe prompt bundle for an LLM to answer a lore question.</summary>
public sealed record LorePrompt(string System, string Context, string Question, string Frontier);

/// <summary>
/// Tracks the spoiler frontier and witnessed story beats, and builds gated prompts. Faithful port of
/// <c>LoreGate</c> in <c>pob_mcp/lore.py</c> — but PER PERSONAGEM: cada char tem sua própria fronteira,
/// beats e chefes ouvidos, para que um char de campanha não herde o endgame de outro (spoiler) nem
/// misture NPCs. As sobrecargas sem char usam um balde "" (usado pelos testes de port).
///
/// The LLM supplies the lore; this class constrains *how much* it may reveal: only up to the frontier
/// the current character has actually reached, anchored on the beats they witnessed.
/// </summary>
public sealed class LoreGate
{
    public const string DefaultSystem =
        "Você é um lore-master de Path of Exile 2 que responde SEM SPOILER. " +
        "Regra absoluta: só revele elementos da história ATÉ a fronteira de progresso " +
        "informada. Se a pergunta exigir algo além dela, diga que está adiante do ponto " +
        "atual do jogador e ofereça só o que é seguro, sem entregar o que vem depois. " +
        "Prefira ancorar a resposta no que o jogador comprovadamente já viu.";

    private sealed class Lore
    {
        public Frontier Frontier = new();
        public readonly List<Beat> Beats = new();
        public readonly HashSet<(string, string)> Seen = new();
        public readonly Dictionary<string, int> Bosses = new(); // speaker -> times heard
    }

    private readonly string _system;
    private readonly Dictionary<string, Lore> _byChar = new(StringComparer.OrdinalIgnoreCase);

    public LoreGate(string? systemPromptOverride = null)
    {
        _system = string.IsNullOrWhiteSpace(systemPromptOverride) ? DefaultSystem : systemPromptOverride;
    }

    private Lore For(string? character)
    {
        var key = character ?? "";
        if (!_byChar.TryGetValue(key, out var st)) _byChar[key] = st = new Lore();
        return st;
    }

    public void Feed(LogEvent ev, string? character = null)
    {
        var st = For(character);
        var d = ev.Data;
        if (ev.Kind == "area")
        {
            var cand = new Frontier(
                Difficulty: d.GetValueOrDefault("difficulty") as string ?? "normal",
                Act: IntOr(d, "act", st.Frontier.Act),
                AreaLevel: IntOr(d, "area_level", st.Frontier.AreaLevel),
                AreaCode: d.GetValueOrDefault("code") as string,
                Kind: d.GetValueOrDefault("kind") as string);

            // Only advance the ceiling; backtracking to town never lowers it.
            if (cand.IsAheadOf(st.Frontier))
                st.Frontier = cand;
            else
                st.Frontier = st.Frontier with
                {
                    AreaCode = d.GetValueOrDefault("code") as string,
                    Kind = d.GetValueOrDefault("kind") as string ?? st.Frontier.Kind,
                };
        }
        else if (ev.Kind == "dialogue" && d.GetValueOrDefault("likely_npc") is true)
        {
            var speaker = (string)d["speaker"]!;
            var text = (string)d["text"]!;
            var beat = new Beat(speaker, text, ev.Ts, st.Frontier.Label());
            st.Bosses[speaker] = st.Bosses.GetValueOrDefault(speaker) + 1;
            if (st.Seen.Add(beat.Key()))
                st.Beats.Add(beat);
        }
    }

    private static int IntOr(IReadOnlyDictionary<string, object?> d, string key, int fallback)
    {
        if (d.TryGetValue(key, out var v) && v is int i && i != 0) return i;
        return fallback;
    }

    // ---- parameterless overloads (balde "", usadas pelos testes de port) ----
    public Frontier Frontier => For("").Frontier;
    public IReadOnlyList<string> CharactersMet() => CharactersMetFor("");
    public IReadOnlyList<Beat> Journal(int limit = 15) => JournalFor("", limit);
    public LorePrompt BuildPrompt(string question) => BuildPrompt(question, "");

    // ---- por personagem ----
    public string FrontierLabelFor(string? character) => For(character).Frontier.Label();

    /// <summary>Distinct NPC/boss speakers this character has heard, most-heard first.</summary>
    public IReadOnlyList<string> CharactersMetFor(string? character) =>
        For(character).Bosses.OrderByDescending(kv => kv.Value).Select(kv => kv.Key).ToList();

    public IReadOnlyList<Beat> JournalFor(string? character, int limit = 15)
    {
        var b = For(character).Beats;
        return b.Count <= limit ? b.ToList() : b.GetRange(b.Count - limit, limit);
    }

    /// <summary>Build a spoiler-safe prompt bundle for the LLM, gated to <paramref name="character"/>'s progress.</summary>
    public LorePrompt BuildPrompt(string question, string? character)
    {
        var st = For(character);
        var recent = st.Beats.Count <= 8 ? st.Beats : st.Beats.GetRange(st.Beats.Count - 8, 8);
        string journal;
        if (recent.Count == 0)
        {
            journal = "  (sem falas de NPC capturadas ainda)";
        }
        else
        {
            var sb = new StringBuilder();
            for (var i = 0; i < recent.Count; i++)
            {
                if (i > 0) sb.Append('\n');
                var b = recent[i];
                sb.Append($"  - [{b.FrontierLabel}] {b.Speaker}: {b.Text}");
            }
            journal = sb.ToString();
        }

        var met = CharactersMetFor(character);
        var metStr = met.Count > 0 ? string.Join(", ", met.Take(20)) : "(nenhum registrado no log)";
        var boundary = $"FRONTEIRA DE PROGRESSO DO JOGADOR: {st.Frontier.Label()}.\n" +
                       $"PERSONAGENS/BOSSES QUE O JOGADOR JÁ ENCONTROU (fala capturada no log): {metStr}.";

        var context = $"{boundary}\n\nBEATS RECENTES QUE O JOGADOR VIU (mais recentes):\n{journal}";
        return new LorePrompt(_system, context, question, st.Frontier.Label());
    }
}
