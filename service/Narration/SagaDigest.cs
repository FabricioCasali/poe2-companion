using System.Text;

namespace PoeCompanion.Service;

/// <summary>
/// A compact, DERIVED "story so far" for the narration — built from the structured timeline (no LLM
/// call), so the chronicle's memory lives on OUR side and survives a lost claude session (and is
/// ready for a stateless API). Weaves in the world's regions (via <see cref="Narration.WorldLore"/>)
/// so the digest reads as the character's place in the game's arc, not generic milestones.
/// </summary>
public static class SagaDigest
{
    /// <summary>
    /// Build the digest from the timeline (oldest→newest). Compact by design: distinct regions
    /// traversed, deaths survived, and the people met. Empty string if there's nothing yet.
    /// </summary>
    public static string Build(IReadOnlyList<ChronicleEntry> timeline, Narration.WorldLore world)
    {
        var regions = new List<string>();
        string? lastRegion = null;
        var deaths = 0;
        var seenPeople = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var people = new List<string>();

        foreach (var e in timeline)
        {
            switch (e.Kind)
            {
                case "act":
                case "endgame":
                    var rn = world.RegionName(e.Location);
                    if (!string.IsNullOrWhiteSpace(rn) && rn != lastRegion) { regions.Add(rn!); lastRegion = rn; }
                    break;
                case "death":
                    deaths++;
                    break;
                case "beat":
                    var speaker = e.Text.Split(':', 2)[0].Trim();
                    if (speaker.Length > 0 && seenPeople.Add(speaker)) people.Add(speaker);
                    break;
            }
        }

        var sb = new StringBuilder();
        if (regions.Count > 0)
            sb.Append("Já percorreu: ").Append(string.Join(" → ", regions.TakeLast(5))).Append(".\n");
        if (deaths > 0)
            sb.Append("Tombou em combate ").Append(deaths).Append(deaths == 1 ? " vez" : " vezes").Append(" e se reergueu.\n");
        if (people.Count > 0)
            sb.Append("Cruzou caminho com: ").Append(string.Join(", ", people.TakeLast(8))).Append('.');
        return sb.ToString().Trim();
    }
}
