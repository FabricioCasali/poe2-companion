namespace PoeCompanion.Service.Gems;

// ===== Shapes da mensagem WS "tag-catalog" (contrato com o front) =====
public sealed record TagCatalogGemDto(
    string Id, string Name, string Kind, string Type, IReadOnlyList<string> Tags, bool Used);
public sealed record TagCooccurrenceDto(int Count, IReadOnlyDictionary<string, int> Co);
public sealed record TagArchetypeDto(IReadOnlyList<string> Tags, IReadOnlyList<string> GemIds);
public sealed record TagCatalogDto(
    IReadOnlyList<TagCatalogGemDto> Gems,
    IReadOnlyDictionary<string, TagCooccurrenceDto> Cooccurrence,
    IReadOnlyList<TagArchetypeDto> Archetypes,
    IReadOnlyDictionary<string, string> Glossary);

/// <summary>
/// Catálogo de tags derivado do <see cref="GemCatalog"/> (offline, calculado uma vez no boot): a lista
/// de gemas com id-slug, o índice de co-ocorrência de tags, e os arquétipos derivados. Alimenta a aba
/// "Explorar" da janela Tags. A parte estática é cacheada; só o flag <c>used</c> (por personagem) é
/// aplicado a cada requisição.
/// </summary>
public sealed class TagCatalog
{
    // Tags fora do índice: o suporte não é sinergia e os atributos são ruído (o tagString já os omite).
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Strength", "Dexterity", "Intelligence", "Support",
    };

    private readonly IReadOnlyList<(string Id, string Name, string Kind, string Type, IReadOnlyList<string> Tags)> _gems;
    private readonly IReadOnlyDictionary<string, TagCooccurrenceDto> _cooc;
    private readonly IReadOnlyList<TagArchetypeDto> _archetypes;
    private readonly IReadOnlyDictionary<string, string> _glossary;

    public TagCatalog(GemCatalog catalog)
    {
        _gems = catalog.Gems.Select(g => (
            Id: GemCatalog.Slug(g.Name),
            g.Name,
            Kind: g.Kind == "support" ? "support" : "skill",
            g.Type,
            Tags: g.Tags)).ToList();
        _cooc = BuildCooccurrence(catalog);
        _archetypes = DeriveArchetypes(catalog, _cooc);
        _glossary = Glossary;
    }

    /// <summary>Monta o payload por personagem — a parte estática é reusada; só o <c>used</c> muda.</summary>
    public TagCatalogDto Build(ISet<string> usedNames)
    {
        var gems = _gems
            .Select(g => new TagCatalogGemDto(g.Id, g.Name, g.Kind, g.Type, g.Tags, usedNames.Contains(g.Name)))
            .ToList();
        return new TagCatalogDto(gems, _cooc, _archetypes, _glossary);
    }

    /// <summary>count(T) e co[T][X] sobre o catálogo, ignorando as tags excluídas.</summary>
    private static IReadOnlyDictionary<string, TagCooccurrenceDto> BuildCooccurrence(GemCatalog catalog)
    {
        var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var co = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);

        foreach (var gem in catalog.Gems)
        {
            var tags = gem.Tags.Where(t => !Excluded.Contains(t))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var t in tags)
            {
                count[t] = count.TryGetValue(t, out var c) ? c + 1 : 1;
                if (!co.TryGetValue(t, out var inner)) co[t] = inner = new(StringComparer.OrdinalIgnoreCase);
                foreach (var x in tags)
                    if (!x.Equals(t, StringComparison.OrdinalIgnoreCase))
                        inner[x] = inner.TryGetValue(x, out var cc) ? cc + 1 : 1;
            }
        }

        return count.ToDictionary(
            kv => kv.Key,
            kv => new TagCooccurrenceDto(
                kv.Value,
                co.TryGetValue(kv.Key, out var i)
                    ? (IReadOnlyDictionary<string, int>)i
                    : new Dictionary<string, int>()),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Arquétipos derivados (porta 1:1 do protótipo): por tag T em frequência desc, pega as co-tags com
    /// pct(T→X) &gt;= 40% (top 2), forma o cluster [T]+co; emite se ≥2 tags e assinatura inédita, com os
    /// ids das gemas que têm TODAS as tags do cluster. Máx. 6. Clusters sem gema são descartados.
    /// </summary>
    private static IReadOnlyList<TagArchetypeDto> DeriveArchetypes(
        GemCatalog catalog, IReadOnlyDictionary<string, TagCooccurrenceDto> cooc)
    {
        var gemSets = catalog.Gems
            .Select(g => (Id: GemCatalog.Slug(g.Name),
                Set: new HashSet<string>(g.Tags, StringComparer.OrdinalIgnoreCase)))
            .ToList();

        var archetypes = new List<TagArchetypeDto>();
        var seen = new HashSet<string>();

        foreach (var t in cooc.Keys
            .OrderByDescending(k => cooc[k].Count)
            .ThenBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var info = cooc[t];
            if (info.Count == 0) continue;

            var top = info.Co
                .Where(kv => (double)kv.Value / info.Count >= 0.40)
                .OrderByDescending(kv => (double)kv.Value / info.Count)
                .ThenByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(2).Select(kv => kv.Key).ToList();

            var cluster = new List<string> { t };
            cluster.AddRange(top);
            if (cluster.Count < 2) continue;

            var sig = string.Join("|", cluster.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
            if (!seen.Add(sig)) continue;

            var gemIds = gemSets.Where(g => cluster.All(g.Set.Contains)).Select(g => g.Id).Distinct().ToList();
            if (gemIds.Count == 0) continue; // garante ≥1 gema por arquétipo (critério de aceite)

            archetypes.Add(new TagArchetypeDto(cluster, gemIds));
            if (archetypes.Count >= 6) break;
        }

        return archetypes;
    }

    /// <summary>Glossário curado (pt-BR) das tags que mais importam. Ausência → o front usa texto genérico.</summary>
    private static readonly IReadOnlyDictionary<string, string> Glossary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Cold"] = "Dano de Frio; acumula Congelamento e Lentidão (Chill).",
        ["Fire"] = "Dano de Fogo; aplica Queimadura (Ignite) e ateia o alvo.",
        ["Lightning"] = "Dano de Raio; Choca (Shock) para aumentar o dano recebido.",
        ["Physical"] = "Dano Físico; base para Sangramento e conversão de dano.",
        ["Chaos"] = "Dano de Caos; ignora boa parte da defesa e aplica Veneno.",
        ["Spell"] = "Habilidade lançada (escala com dano de feitiço e crítico de feitiço).",
        ["Attack"] = "Habilidade de ataque (escala com a arma e velocidade de ataque).",
        ["Projectile"] = "Dispara projéteis; ganha de perfuração, forquilha e projéteis extras.",
        ["AoE"] = "Área de efeito; ganha de aumento de área e dano em área.",
        ["Melee"] = "Corpo a corpo; sinergia com golpes próximos e armas físicas.",
        ["Minion"] = "Invoca lacaios que lutam por você (escala com dano de lacaio).",
        ["Duration"] = "Tem duração; ganha de aumento de duração de habilidade.",
        ["Channelling"] = "Canaliza enquanto segura; escala com o tempo de canalização.",
        ["Trigger"] = "Disparada por uma condição, não lançada manualmente.",
        ["Buff"] = "Concede um bônus temporário a você ou aliados.",
        ["Persistent"] = "Efeito persistente/aura que fica ativo enquanto mantido.",
        ["Chill"] = "Lentidão por frio: reduz a velocidade de ação do alvo.",
        ["Poison"] = "Veneno: dano de caos ao longo do tempo, empilhável.",
    };
}
