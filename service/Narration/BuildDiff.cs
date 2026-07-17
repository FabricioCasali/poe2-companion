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
public static class BuildDiff
{
    private const int MaxCues = 6;

    public static IReadOnlyList<string> Summarize(BuildSnapshot? old, BuildSnapshot cur)
    {
        var cues = new List<string>();
        if (old is null || cur is null) return cues;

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

        // A calling answered (ascendancy / specialisation growth).
        if (cur.ClassRaw != old.ClassRaw || cur.SpecCount > old.SpecCount)
            cues.Add("atendeu a um chamado maior e trilhou uma nova senda de poder");

        // Grew in mastery (more nodes on the path).
        if (cur.PassiveCount > old.PassiveCount)
            cues.Add("cresceu em maestria, mais forte em seu caminho");

        // A new weapon in hand (only the weapon slot — the narratively meaningful one).
        if (cur.Equipment.TryGetValue("Weapon", out var w) &&
            (!old.Equipment.TryGetValue("Weapon", out var ow) || ow != w))
            cues.Add($"empunhou uma nova arma, {w}");

        // Quest rewards gained ⇒ a trial completed (quest_stats set grew).
        if (cur.QuestStats.Any(q => !old.QuestStats.Contains(q)))
            cues.Add("concluiu uma provação de sua jornada, colhendo sua recompensa");

        return cues.Count > MaxCues ? cues.GetRange(0, MaxCues) : cues;
    }
}
