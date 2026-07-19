using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Mapa curado quest_stat → texto de marco diegético (<c>lore/quests.json</c>). Quando o poll de
/// build vê um quest_stat novo (uma quest concluída / chefe derrotado, via a API REST), este mapa dá
/// o nome do feito ("derrotou Count Geonor"); sem mapeamento, o marco sai genérico. Molde de
/// <see cref="NpcLore"/>. Valores desconhecidos → null (o chamador loga a chave crua p/ curadoria).
/// </summary>
public sealed class QuestLore
{
    private readonly Dictionary<string, string> _map;

    public QuestLore(string? path = null) => _map = Load(path);

    /// <summary>Texto do marco para um quest_stat, ou null se não mapeado.</summary>
    public string? Name(string questStat)
    {
        if (string.IsNullOrWhiteSpace(questStat)) return null;
        return _map.TryGetValue(questStat.Trim(), out var v) ? v : null;
    }

    private static Dictionary<string, string> Load(string? path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var file = Resolve(path);
        if (file is null) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name.StartsWith('_') || prop.Value.ValueKind != JsonValueKind.String) continue;
                var v = prop.Value.GetString();
                if (!string.IsNullOrWhiteSpace(v)) map[prop.Name] = v!;
            }
        }
        catch { /* missing/corrupt → sem mapeamentos */ }
        return map;
    }

    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", "quests.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
