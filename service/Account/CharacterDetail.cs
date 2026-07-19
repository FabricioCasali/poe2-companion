using System.Text.Json;

namespace PoeCompanion.Service.Account;

/// <summary>
/// A diff-friendly snapshot of a character's build, parsed from the GGG API's
/// <c>GET /character/poe2/&lt;name&gt;</c>. Persisted per character so build changes can be detected
/// between polls (and across restarts). Everything here is JSON-serializable.
/// </summary>
/// <param name="Skills">Active skill (gem baseType) → its support gems (socketed into it).</param>
/// <param name="Equipment">Gear slot (inventoryId, flasks/charms excluded) → item name.</param>
/// <param name="Runes">Gear slot → socketed rune names.</param>
/// <param name="QuestStats">Quest-reward stat strings; the set grows as reward quests complete.</param>
public sealed record BuildSnapshot(
    int Level,
    string ClassRaw,
    int PassiveCount,
    int SpecCount,
    IReadOnlyDictionary<string, List<string>> Skills,
    IReadOnlyDictionary<string, string> Equipment,
    IReadOnlyDictionary<string, List<string>> Runes,
    IReadOnlyList<string> QuestStats,
    DateTime CapturedAtUtc,
    IReadOnlyList<int>? PassiveHashes = null)
{
    public static BuildSnapshot Parse(JsonElement c)
    {
        var level = c.TryGetProperty("level", out var l) && l.TryGetInt32(out var lv) ? lv : 0;
        var cls = c.TryGetProperty("class", out var cl) ? cl.GetString() ?? "" : "";

        var skills = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (c.TryGetProperty("skills", out var sk) && sk.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in sk.EnumerateArray())
            {
                if (g.TryGetProperty("support", out var sup) && sup.ValueKind == JsonValueKind.True) continue; // skip loose supports
                var name = GemName(g);
                if (name is null) continue;
                var supports = new List<string>();
                if (g.TryGetProperty("socketedItems", out var si) && si.ValueKind == JsonValueKind.Array)
                    foreach (var s in si.EnumerateArray())
                        if (GemName(s) is { } sn) supports.Add(sn);
                supports.Sort(StringComparer.Ordinal);
                skills[name] = supports;
            }
        }

        var equipment = new Dictionary<string, string>(StringComparer.Ordinal);
        var runes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (c.TryGetProperty("equipment", out var eq) && eq.ValueKind == JsonValueKind.Array)
        {
            foreach (var it in eq.EnumerateArray())
            {
                var slot = it.TryGetProperty("inventoryId", out var iv) ? iv.GetString() : null;
                if (string.IsNullOrEmpty(slot) || slot is "Flask") continue; // flasks/charms: noise for narration
                var itemName = it.TryGetProperty("typeLine", out var tl) ? tl.GetString()
                    : it.TryGetProperty("baseType", out var bt) ? bt.GetString() : null;
                if (!string.IsNullOrEmpty(itemName)) equipment[slot!] = itemName!;
                if (it.TryGetProperty("socketedItems", out var si) && si.ValueKind == JsonValueKind.Array)
                {
                    var rs = new List<string>();
                    foreach (var s in si.EnumerateArray())
                        if (GemName(s) is { } rn) rs.Add(rn);
                    if (rs.Count > 0) { rs.Sort(StringComparer.Ordinal); runes[slot!] = rs; }
                }
            }
        }

        var passiveCount = 0;
        var passiveHashes = new List<int>();
        var specCount = 0;
        var quest = new List<string>();
        if (c.TryGetProperty("passives", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            if (p.TryGetProperty("hashes", out var h) && h.ValueKind == JsonValueKind.Array)
            {
                passiveCount = h.GetArrayLength();
                foreach (var x in h.EnumerateArray())
                    if (x.TryGetInt32(out var hv)) passiveHashes.Add(hv);
            }
            if (p.TryGetProperty("specialisations", out var sp))
            {
                if (sp.ValueKind == JsonValueKind.Array) specCount = sp.GetArrayLength();
                else if (sp.ValueKind == JsonValueKind.Object)
                    foreach (var set in sp.EnumerateObject())
                        if (set.Value.ValueKind == JsonValueKind.Array) specCount += set.Value.GetArrayLength();
            }
            if (p.TryGetProperty("quest_stats", out var qs) && qs.ValueKind == JsonValueKind.Array)
                foreach (var q in qs.EnumerateArray())
                    if (q.ValueKind == JsonValueKind.String && q.GetString() is { } qstr) quest.Add(qstr);
        }

        return new BuildSnapshot(level, cls, passiveCount, specCount, skills, equipment, runes, quest, DateTime.UtcNow, passiveHashes);
    }

    private static string? GemName(JsonElement g)
    {
        var name = g.TryGetProperty("baseType", out var bt) ? bt.GetString()
            : g.TryGetProperty("typeLine", out var tl) ? tl.GetString() : null;
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (name.Contains("Blank", StringComparison.OrdinalIgnoreCase)) return null; // empty socket
        return name;
    }
}
