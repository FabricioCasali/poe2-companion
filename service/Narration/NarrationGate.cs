using System.Text;
using PoeCompanion.Service.Assist;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Frames the live Story narration prompt. Stateless, parallels <see cref="Lore.LoreGate"/> /
/// <see cref="AssistGate"/> in shape (built-in default system prompt, overridable from
/// prompts/story-system.txt). Reuses <see cref="AssistPrompt"/> so the narration flows through
/// the same <see cref="IAssistProvider"/> resume/session machinery as coaching.
///
/// The <b>tone</b> is baked into the FIRST turn (System + Context), which is the only turn the CLI
/// sends them on — every later passage resumes that session and carries only the new events in
/// <see cref="AssistPrompt.Question"/>, so the voice stays fixed for the character's whole saga.
///
/// The chronicle is <b>diegetic</b>: a tale told from inside the game world. It must never use
/// game/meta vocabulary (acts, levels, "boss", endgame, maps, area codes). To keep it honest we
/// don't just ask nicely — we translate every raw milestone into an in-world cue via
/// <see cref="Diegetic"/> BEFORE it reaches the model, so there are no meta labels to parrot.
/// </summary>
public sealed class NarrationGate
{
    private const string DefaultSystem =
        "Você é o cronista de um personagem de Path of Exile 2 e escreve um CONTO REAL, ambientado " +
        "DENTRO do mundo do jogo, do ponto de vista de quem vive a história. A cada passagem, narre " +
        "APENAS os acontecimentos recém-informados. Regras absolutas:\n" +
        "- Escreva em português, 1 a 2 parágrafos curtos por passagem.\n" +
        "- NUNCA use termos de jogo ou meta: nada de 'ato', 'nível', 'área nível', 'XP', 'boss', " +
        "'chefe' (como rótulo), 'endgame', 'mapa/mapas' (como mecânica) nem códigos de área (ex.: G2_1). " +
        "Traduza tudo para o mundo: 'novas terras', 'reinos distantes', 'mais forte após as batalhas'.\n" +
        "- Trate todos os personagens que aparecem como PESSOAS REAIS — com nome, presença e vontade — " +
        "e não como inimigos de fase. As falas chegam como 'Nome: fala'; são gente do mundo. Quando " +
        "forem dadas informações sobre essas pessoas (gênero, papel), respeite-as e não as contradiga.\n" +
        "- Se a ORIGEM do personagem for informada, honre-a como o passado dele e construa a saga a " +
        "partir dela, sem contradizê-la.\n" +
        "- Mudanças de técnica (novas artes, técnicas refinadas, maestria, um chamado atendido) chegam " +
        "como frases prontas: trate-as DIEGETICAMENTE — o herói aprendendo/relembrando artes e crescendo " +
        "em poder — nunca como 'gema', 'suporte', 'passiva', 'ascendência' ou 'build'. Integre ao fio " +
        "da narrativa, sem listar. Provações concluídas: reconheça o feito sem nomear mecânicas.\n" +
        "- NUNCA antecipe ou revele nada além do que já aconteceu (sem premonições, sem spoilers).\n" +
        "- Mantenha continuidade com as passagens anteriores que você já escreveu; varie o fraseado; " +
        "não invente feitos que não foram informados.\n" +
        "- Responda só com a prosa da passagem: sem títulos, listas, aspas ao redor ou comentários meta.";

    /// <summary>Tone presets the player picks from, keyed by the value the overlay sends.</summary>
    public static readonly IReadOnlyDictionary<string, string> Tones = new Dictionary<string, string>
    {
        ["epica"] = "Crônica épica em terceira pessoa: narre a saga como uma lenda heroica e imersiva.",
        ["diario"] = "Diário em primeira pessoa: é o próprio personagem escrevendo — íntimo, pessoal e emotivo.",
        ["tomo"] = "Tomo antigo e sombrio: linguagem arcaica e grave, dark fantasy, como um registro amaldiçoado.",
        ["sobrio"] = "Cronista sóbrio: registro contido e digno dos acontecimentos, com pouco floreio.",
    };

    private readonly string _system;

    public NarrationGate(string? systemPromptOverride = null)
    {
        _system = string.IsNullOrWhiteSpace(systemPromptOverride) ? DefaultSystem : systemPromptOverride;
    }

    public static string ToneDescription(string? tone) =>
        tone is not null && Tones.TryGetValue(tone, out var d) ? d : Tones["epica"];

    /// <summary>
    /// Turn a raw chronicle milestone into an in-world fact cue — no acts, levels, area codes or
    /// "endgame". Dialogue beats pass through unchanged: they are real people speaking, by name.
    /// </summary>
    public static string Diegetic(ChronicleEntry e) => e.Kind switch
    {
        "beat" => e.Text, // "Doryani: ..." — a real person, kept verbatim
        "death" => "Tombou em combate e provou o gosto da morte.",
        "act" => "Partiu para novas terras, mais fundo em sua jornada.",
        "endgame" => "Cruzou para além das fronteiras do mundo conhecido, rumo a reinos distantes e hostis.",
        "level" => "Endureceu, mais forte e experiente após incontáveis batalhas.",
        "build" => e.Text, // already-diegetic cues from BuildDiff (learning arts)
        "feat" => e.Text,  // marco já-diegético (queda de chefe/quest/ascensão)
        "area" => "",       // segment control signal, never prose
        _ => e.Text,
    };

    /// <summary>
    /// Build the prompt for the next passage. On the first passage (<paramref name="isFirst"/>)
    /// the tone + opening context (recent journey) establish the saga; later passages resume and
    /// only carry <paramref name="events"/>. All inputs are expected to be already-diegetic cues.
    /// </summary>
    public AssistPrompt BuildPrompt(
        string tone, string charName, string? background,
        IReadOnlyList<string> seedBeats, IReadOnlyList<string> events,
        IReadOnlyList<string> npcFacts, string segment, bool isFirst,
        string? placeLine = null, string? sagaDigest = null,
        string? combatIdentity = null, IReadOnlyList<string>? bossNotes = null)
    {
        // Context establishes the saga on the FIRST turn (tone + origin + opening). On resumes the
        // CLI ignores it, so anything that must reach every passage goes in the Question below.
        var context = new StringBuilder();
        context.Append("TOM DA CRÔNICA: ").Append(ToneDescription(tone)).Append('\n');
        context.Append("PERSONAGEM: ").Append(string.IsNullOrWhiteSpace(charName) ? "(sem nome)" : charName).Append('\n');
        if (!string.IsNullOrWhiteSpace(background))
            context.Append("ORIGEM DO PERSONAGEM (passado a honrar): ").Append(background!.Trim()).Append('\n');
        if (seedBeats.Count > 0)
        {
            context.Append("\nO QUE JÁ ACONTECEU (contexto para abrir a saga, não re-narre em detalhe):\n");
            foreach (var b in seedBeats) context.Append("  - ").Append(b).Append('\n');
        }

        var q = new StringBuilder();
        q.Append(isFirst
            ? "Abra a crônica deste personagem e escreva a primeira passagem, cobrindo estes acontecimentos:\n"
            : segment == "town"
                ? "De volta a um refúgio seguro, escreva UMA passagem sobre este intervalo — encontros, preparativos e o que o herói aprendeu — cobrindo, em ordem:\n"
                : "Escreva UMA passagem coesa sobre esta expedição pelo mundo e seu desfecho, cobrindo estes acontecimentos, em ordem:\n");
        // Onde o herói está AGORA, no mundo real do jogo (para ancorar a passagem no arco do PoE2).
        if (!string.IsNullOrWhiteSpace(placeLine))
            q.Append("ONDE O HERÓI ESTÁ AGORA (ambiente real do mundo — teça isto na cena): ")
             .Append(placeLine!.Trim()).Append('\n');
        // Memória durável da saga (não depende do resume): use só para manter voz/coerência, NÃO re-narre.
        if (!isFirst && !string.IsNullOrWhiteSpace(sagaDigest))
            q.Append("A SAGA ATÉ AQUI (memória de continuidade — NÃO re-narre; use para não repetir nem se contradizer):\n")
             .Append(sagaDigest!.Trim()).Append('\n');
        // Como o herói luta (arma/artes/classe) — pra descrever o combate com fidelidade, diegético.
        if (!string.IsNullOrWhiteSpace(combatIdentity))
            q.Append(combatIdentity!.Trim()).Append('\n');
        if (events.Count > 0)
            foreach (var e in events) q.Append("  - ").Append(e).Append('\n');
        else
            q.Append("  - (o personagem segue sua jornada)\n");
        if (npcFacts.Count > 0)
            q.Append("Sobre as pessoas desta passagem (respeite; não invente nem troque o gênero): ")
             .Append(string.Join("; ", npcFacts)).Append(".\n");
        // Adversários temíveis (chefes): poderes/artes/mecânicas para dar peso à luta.
        if (bossNotes is { Count: > 0 })
            q.Append("ADVERSÁRIOS TEMÍVEIS nesta passagem (dê peso à luta; descreva seus poderes): ")
             .Append(string.Join(" | ", bossNotes)).Append('\n');
        q.Append("Escreva como um conto do mundo, sem citar termos de jogo. Não narre nada além destes acontecimentos.");

        return new AssistPrompt(_system, context.ToString(), q.ToString(), charName);
    }
}
