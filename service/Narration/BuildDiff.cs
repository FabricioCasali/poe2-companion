using PoeCompanion.Service.Account;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Turns the difference between two <see cref="BuildSnapshot"/>s into a handful of ALREADY-DIEGETIC
/// pt-BR cues framed as the hero <em>learning/remembering arts</em> and growing in power — never as
/// "gems", "supports", "passives" or "ascendancy". These cues are fed to the narration as context;
/// the model weaves them into the next passage. Pure and unit-testable.
///
/// If <paramref name="old"/> is null (first snapshot for a character) it returns nothing — we store
/// the baseline silently instead of narrating the whole build as newly learned.
/// </summary>
/// <summary>Resultado de um diff de build: cues de CONTEXTO (folded na próxima passagem) e FEATS
/// (marcos próprios — quedas de chefe/quests concluídas, ascensão — que disparam uma passagem).</summary>
public sealed record BuildChanges(IReadOnlyList<string> Cues, IReadOnlyList<string> Feats)
{
    public static readonly BuildChanges Empty = new(Array.Empty<string>(), Array.Empty<string>());
    public bool Any => Cues.Count > 0 || Feats.Count > 0;
}

public static class BuildDiff
{
    private const int MaxCues = 6;

    /// <summary>
    /// Diffs two snapshots. <paramref name="questName"/> nomeia um quest_stat (ex.: "derrotou Count
    /// Geonor"); se null/sem mapeamento, o feat vira genérico. Ascensão e quests viram FEATS (marcos);
    /// o resto (gemas/arma/maestria) vira cue de contexto.
    /// </summary>
    public static BuildChanges Summarize(BuildSnapshot? old, BuildSnapshot cur, Func<string, string?>? questName = null)
    {
        var cues = new List<string>();
        var feats = new List<string>();
        if (old is null || cur is null) return BuildChanges.Empty;

        // Newly learned arts + refined techniques (support gems socketed into a skill).
        foreach (var (skill, supports) in cur.Skills)
        {
            if (!old.Skills.ContainsKey(skill))
            {
                cues.Add($"aprendeu a arte de {skill}");
            }
            else
            {
                var oldSup = old.Skills[skill];
                foreach (var s in supports.Where(s => !oldSup.Contains(s)))
                    cues.Add($"refinou sua técnica de {skill}, aprimorando-a com {s}");
            }
        }

        // A calling answered — MARCO, só na PRIMEIRA ascensão: a escolha da classe ascendente
        // (ClassRaw muda) ou o 1º ponto de especialização (0 → >0). Pontos alocados depois NÃO
        // re-disparam o marco (antes, cada ponto reemitia a mesma passagem).
        if (cur.ClassRaw != old.ClassRaw || (old.SpecCount == 0 && cur.SpecCount > 0))
            feats.Add("atendeu a um chamado maior e trilhou uma nova senda de poder");

        // Grew in mastery (more nodes on the path).
        if (cur.PassiveCount > old.PassiveCount)
            cues.Add("cresceu em maestria, mais forte em seu caminho");

        // A new weapon in hand (only the weapon slot — the narratively meaningful one).
        if (cur.Equipment.TryGetValue("Weapon", out var w) &&
            (!old.Equipment.TryGetValue("Weapon", out var ow) || ow != w))
            cues.Add($"empunhou uma nova arma, {w}");

        // Quest rewards gained ⇒ um feito concluído (quest_stats novos). MARCO, nomeado se possível.
        foreach (var q in cur.QuestStats.Where(q => !old.QuestStats.Contains(q)))
        {
            var named = questName?.Invoke(q);
            feats.Add(!string.IsNullOrWhiteSpace(named)
                ? named!
                : "concluiu uma provação de sua jornada, colhendo sua recompensa");
        }

        if (cues.Count > MaxCues) cues = cues.GetRange(0, MaxCues);
        return new BuildChanges(cues, feats);
    }
}
