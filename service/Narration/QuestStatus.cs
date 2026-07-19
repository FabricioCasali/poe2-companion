using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoeCompanion.Service.Narration;

/// <summary>Uma quest de recompensa concluída (identificada por Ato/Área/quem-a-dá).</summary>
public sealed record CompletedQuest(int Act, string Label, string Area, string Info);

/// <summary>
/// Deriva o STATUS de conclusão das quests de recompensa a partir do campo cumulativo
/// <c>passives.quest_stats</c> da API GGG. Porta o algoritmo de <c>ImportTab:ImportQuestRewardConfig</c>
/// do fork do Path of Building: reduz cada stat a um template sem número + valor, soma por template,
/// resolve os stats empilháveis (Spirit) por total exato, e consome gulosamente os totais quest a
/// quest. Dados em <c>lore/quest-rewards.json</c> (derivados do GGPK, curáveis por patch).
/// </summary>
public sealed class QuestStatus
{
    private sealed record QuestDef(int Act, string Label, string Area, string Info, string? Stat, IReadOnlyList<string>? Options);

    private static readonly Regex NumRe = new(@"\d+(?:\.\d+)?", RegexOptions.Compiled);

    // Stats que 3+ quests dividem não dão para separar gulosamente (dois +30 Spirit → 40/70 é ambíguo):
    // resolvidos por total exato → quais quests. (Tabela do PoB.)
    private static readonly Dictionary<string, Dictionary<int, string[]>> Disambig = new()
    {
        ["+# to spirit"] = new()
        {
            [30] = new[] { "King In The Mists" },
            [40] = new[] { "Lythara" },
            [60] = new[] { "King In The Mists", "Ignagduk" },
            [70] = new[] { "King In The Mists", "Lythara" },
            [100] = new[] { "King In The Mists", "Ignagduk", "Lythara" },
        },
    };

    private readonly List<QuestDef> _quests;

    public QuestStatus(string? path = null) => _quests = Load(path);

    /// <summary>Quantas quests de recompensa este reader conhece (0 = dado não carregado).</summary>
    public int KnownQuests => _quests.Count;

    /// <summary>As quests de recompensa concluídas, dado o <c>quest_stats</c> cumulativo do personagem.</summary>
    public IReadOnlyList<CompletedQuest> Completed(IReadOnlyList<string>? questStats)
    {
        var totals = new Dictionary<string, double>(StringComparer.Ordinal);
        if (questStats is not null)
            foreach (var s in questStats)
            {
                var (key, val) = StatKey(s);
                if (key.Length == 0 || key == "# broken boss faces") continue; // contador tratado no BuildDiff
                totals[key] = totals.GetValueOrDefault(key) + val;
            }

        // Empilháveis (Spirit): resolve por total exato e zera, para o guloso não reclamá-los.
        var resolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (tmpl, byTotal) in Disambig)
        {
            var total = (int)Math.Round(totals.GetValueOrDefault(tmpl));
            if (byTotal.TryGetValue(total, out var infos))
            {
                foreach (var i in infos) resolved.Add(i);
                totals[tmpl] = 0;
            }
        }

        var done = new List<CompletedQuest>();
        foreach (var q in _quests)
        {
            bool complete;
            if (q.Stat is not null)
                complete = resolved.Contains(q.Info) || MatchConsume(Lines(q.Stat), totals);
            else if (q.Options is not null)
                complete = q.Options.Any(opt => MatchConsume(Lines(opt), totals));
            else
                complete = false;
            if (complete) done.Add(new CompletedQuest(q.Act, q.Label, q.Area, q.Info));
        }
        return done;
    }

    // "+30 to [Spirit|Spirit]" → ("+# to spirit", 30). Des-marca o markup, minúsculas, número → '#'.
    private static (string key, double val) StatKey(string text)
    {
        var t = BuildDiff.DeMark(text).ToLowerInvariant().Trim();
        double val = 0;
        var seen = false;
        var key = NumRe.Replace(t, m =>
        {
            if (!seen && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            {
                val = n;
                seen = true;
            }
            return "#";
        });
        return (key, val);
    }

    private static List<(string key, double val)> Lines(string text)
    {
        var res = new List<(string, double)>();
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) res.Add(StatKey(trimmed));
        }
        return res;
    }

    // True se os totais ainda cobrem todas as linhas da recompensa; consome-os para outra quest não
    // reclamar o mesmo stat.
    private static bool MatchConsume(List<(string key, double val)> lines, Dictionary<string, double> totals)
    {
        if (lines.Count == 0) return false;
        foreach (var (key, val) in lines)
            if (totals.GetValueOrDefault(key) < val - 1e-9) return false;
        foreach (var (key, val) in lines)
            totals[key] -= val;
        return true;
    }

    private static List<QuestDef> Load(string? path)
    {
        var list = new List<QuestDef>();
        var file = Resolve(path);
        if (file is null) return list;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("quests", out var qs) || qs.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var q in qs.EnumerateArray())
            {
                var act = q.TryGetProperty("act", out var a) && a.TryGetInt32(out var ai) ? ai : 0;
                var label = q.TryGetProperty("label", out var l) ? l.GetString() ?? $"Ato {act}" : $"Ato {act}";
                var area = q.TryGetProperty("area", out var ar) ? ar.GetString() ?? "" : "";
                var info = q.TryGetProperty("info", out var inf) ? inf.GetString() ?? "" : "";
                string? stat = q.TryGetProperty("stat", out var st) ? st.GetString() : null;
                List<string>? options = null;
                if (q.TryGetProperty("options", out var op) && op.ValueKind == JsonValueKind.Array)
                    options = op.EnumerateArray().Select(o => o.GetString() ?? "").Where(x => x.Length > 0).ToList();
                list.Add(new QuestDef(act, label, area, info, stat, options));
            }
        }
        catch { /* corrupt/missing → sem status de quest */ }
        return list;
    }

    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "lore", "quest-rewards.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
