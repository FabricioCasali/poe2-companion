using System.Text;
using PoeCompanion.Service.Account;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Turns the character's <see cref="BuildSnapshot"/> (weapon, active skills, class, runes) into a
/// compact "how the hero fights" line for the narration — so passages describe the hero's real
/// combat style (a crossbow-wielder loosing bolts, a caster hurling fire) instead of a generic
/// warrior. The narrator is told to translate gem/skill names into diegetic arts (the system prompt
/// already forbids meta terms).
/// </summary>
public static class CombatIdentity
{
    public static string? Describe(BuildSnapshot? b)
    {
        if (b is null) return null;
        var parts = new List<string>();

        var weapons = b.Equipment
            .Where(kv => kv.Key.Contains("Weapon", StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct()
            .ToList();
        if (weapons.Count > 0) parts.Add("empunha " + string.Join(" e ", weapons));

        var skills = b.Skills.Keys.Take(4).ToList();
        if (skills.Count > 0) parts.Add("domina as artes de " + string.Join(", ", skills));

        if (!string.IsNullOrWhiteSpace(b.ClassRaw)) parts.Add($"segue o caminho de {b.ClassRaw}");

        if (parts.Count == 0) return null;
        var sb = new StringBuilder();
        sb.Append("COMO O HERÓI LUTA (traduza armas e artes para o mundo, sem termos de jogo): ");
        sb.Append(string.Join("; ", parts)).Append('.');
        return sb.ToString();
    }
}
