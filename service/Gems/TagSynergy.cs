using PoeCompanion.Service.Account;

namespace PoeCompanion.Service.Gems;

/// <summary>Uma tag do perfil do player e quantas gemas ativas a carregam.</summary>
public sealed record TagCount(string Tag, int Count);

/// <summary>Uma gema sugerida: nome, tipo, suas tags, quais casam com o seu perfil e o placar.</summary>
public sealed record Suggestion(
    string Name, string Type, IReadOnlyList<string> Tags, IReadOnlyList<string> Matched, int Score);

/// <summary>Resultado da sinergia: o perfil de tags + sugestões de suportes e de skills afins.</summary>
public sealed record SynergyResult(
    IReadOnlyList<TagCount> Profile, IReadOnlyList<Suggestion> Supports, IReadOnlyList<Suggestion> Skills);

/// <summary>
/// Sinergia por tags (heurística, offline). A partir das gemas ATIVAS do player (com tags, da API GGG),
/// monta o perfil de tags e cruza com o catálogo completo para achar gemas/suportes que compartilham
/// essas tags e que o player AINDA NÃO usa. É descoberta ("o que investigar no seu espaço de tags"),
/// não validação de DPS — essa fica a cargo do coach (optimize_supports/calc_stats).
/// </summary>
public static class TagSynergy
{
    private const int MaxPerGroup = 12;

    // Tags que não agregam sinergia (atributo/ruído). O tagString do jogo já as omite, mas a API GGG
    // pode devolver — filtramos por segurança.
    private static readonly HashSet<string> Noise = new(StringComparer.OrdinalIgnoreCase)
    {
        "Strength", "Dexterity", "Intelligence",
    };

    public static SynergyResult Compute(IReadOnlyList<BuildGem> playerGems, GemCatalog catalog)
    {
        // Perfil: frequência de cada tag entre as skills ativas do player.
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in playerGems)
            foreach (var t in g.Tags)
                if (!Noise.Contains(t))
                    counts[t] = counts.TryGetValue(t, out var c) ? c + 1 : 1;

        var profileSet = new HashSet<string>(counts.Keys, StringComparer.OrdinalIgnoreCase);

        // O que o player já usa (excluir das sugestões): skills equipadas + suportes socketados.
        var used = UsedNames(playerGems);

        var supports = new List<Suggestion>();
        var skills = new List<Suggestion>();
        if (profileSet.Count > 0)
        {
            foreach (var gem in catalog.Gems)
            {
                if (used.Contains(gem.Name)) continue;
                var matched = gem.Tags.Where(profileSet.Contains).ToList();
                if (matched.Count == 0) continue;
                var s = new Suggestion(gem.Name, gem.Type, gem.Tags, matched, matched.Count);
                (gem.Kind == "support" ? supports : skills).Add(s);
            }
        }

        return new SynergyResult(
            counts.Select(kv => new TagCount(kv.Key, kv.Value))
                  .OrderByDescending(t => t.Count).ThenBy(t => t.Tag, StringComparer.OrdinalIgnoreCase).ToList(),
            Rank(supports), Rank(skills));
    }

    /// <summary>Nomes que o player já usa: cada skill ativa equipada + os suportes socketados nelas.</summary>
    public static HashSet<string> UsedNames(IReadOnlyList<BuildGem> playerGems)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in playerGems)
        {
            used.Add(g.Name);
            foreach (var s in g.Supports) used.Add(s);
        }
        return used;
    }

    private static List<Suggestion> Rank(List<Suggestion> items) => items
        .OrderByDescending(s => s.Score).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
        .Take(MaxPerGroup).ToList();
}
