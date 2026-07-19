using System.Text.RegularExpressions;
using PoeCompanion.Service.Account;

namespace PoeCompanion.Service.Narration;

/// <summary>
/// Diff estruturado entre dois <see cref="BuildSnapshot"/>s. Separa:
/// • <b>Cues</b> — contexto diegético (artes/arma/maestria) que dobra na próxima passagem;
/// • <b>Ascension</b> — a escolha da classe ascendente / 1º ponto (marco);
/// • <b>Rewards</b> — recompensas de quest novas (os <c>quest_stats</c> são as recompensas
///   permanentes acumuladas: vida/atributos/resistências/slots), já <b>des-marcadas</b> do markup
///   interno <c>[id|label]</c> da API;
/// • <b>BossKills</b> — quantos chefes tombaram desde o último poll, lido do contador agregado
///   "Broken Boss Faces" (o único sinal de queda-de-chefe disponível na REST — não diz QUAL chefe;
///   o nome vem do log, resolvido a jusante).
///
/// Se <paramref name="old"/> é null (1º snapshot) retorna vazio — o baseline é guardado em silêncio
/// em vez de narrar a build inteira como recém-adquirida.
/// </summary>
public sealed record BuildChanges(
    IReadOnlyList<string> Cues, bool Ascension, IReadOnlyList<CompletedQuest> Quests, int BossKills)
{
    public static readonly BuildChanges Empty = new(Array.Empty<string>(), false, Array.Empty<CompletedQuest>(), 0);
    public bool Any => Cues.Count > 0 || Ascension || Quests.Count > 0 || BossKills > 0;
}

public static class BuildDiff
{
    private const int MaxCues = 6;
    // Markup interno da API: "[id|label]" → label; "[label]" → label.
    private static readonly Regex MarkupRe = new(@"\[([^\]|]*)\|?([^\]]*)\]", RegexOptions.Compiled);

    /// <summary>
    /// <paramref name="completed"/> resolve o STATUS de quests a partir do quest_stats cumulativo
    /// (ver <see cref="QuestStatus.Completed"/>); as quests recém-concluídas (agora menos antes) viram
    /// marcos nomeados. Se null (testes), nenhuma quest é reportada.
    /// </summary>
    public static BuildChanges Summarize(BuildSnapshot? old, BuildSnapshot cur,
        Func<IReadOnlyList<string>, IReadOnlyList<CompletedQuest>>? completed = null, PassiveTree? tree = null)
    {
        if (old is null || cur is null) return BuildChanges.Empty;

        var cues = new List<string>();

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

        // A calling answered — só na PRIMEIRA ascensão: a escolha da classe ascendente (ClassRaw muda)
        // ou o 1º ponto de especialização (0 → >0). Pontos alocados depois NÃO re-disparam.
        var ascension = cur.ClassRaw != old.ClassRaw || (old.SpecCount == 0 && cur.SpecCount > 0);

        // Árvore de talentos: nomeia os NOTÁVEIS/PEDRAS-CHAVE recém-alocados (o resto conta como "mais
        // forte no caminho"). Sem a árvore carregada, cai no cue genérico por contagem.
        var oldHashes = new HashSet<int>(old.PassiveHashes ?? Array.Empty<int>());
        var added = (cur.PassiveHashes ?? Array.Empty<int>()).Where(id => !oldHashes.Contains(id)).ToList();
        if (tree is not null && added.Count > 0)
        {
            var plain = 0;
            foreach (var id in added)
            {
                var node = tree.Node(id);
                if (node is null) { plain++; continue; }
                if (node.Keystone) cues.Add($"gravou a pedra-chave {node.Name}");
                else if (node.Notable) cues.Add($"trilhou o notável {node.Name}");
                else plain++;
            }
            if (plain > 0) cues.Add("cresceu em maestria, mais forte em seu caminho");
        }
        else if (cur.PassiveCount > old.PassiveCount)
        {
            cues.Add("cresceu em maestria, mais forte em seu caminho");
        }

        // A new weapon in hand (only the weapon slot — the narratively meaningful one).
        if (cur.Equipment.TryGetValue("Weapon", out var w) &&
            (!old.Equipment.TryGetValue("Weapon", out var ow) || ow != w))
            cues.Add($"empunhou uma nova arma, {w}");

        // Quedas de chefe: delta do contador agregado "Broken Boss Faces" (não é uma recompensa).
        var bossKills = Math.Max(0, BossFaces(cur.QuestStats) - BossFaces(old.QuestStats));

        // Quests de recompensa recém-concluídas: decompõe o quest_stats cumulativo (agora vs antes).
        IReadOnlyList<CompletedQuest> quests = Array.Empty<CompletedQuest>();
        if (completed is not null)
        {
            var before = new HashSet<string>(completed(old.QuestStats).Select(QuestKey), StringComparer.Ordinal);
            quests = completed(cur.QuestStats).Where(q => !before.Contains(QuestKey(q))).ToList();
        }

        if (cues.Count > MaxCues) cues = cues.GetRange(0, MaxCues);
        return new BuildChanges(cues, ascension, quests, bossKills);
    }

    private static string QuestKey(CompletedQuest q) => $"{q.Act}|{q.Area}|{q.Info}";

    /// <summary>Remove o markup "[id|label]" → label (ex.: "+100 to [Spirit|Spirit]" → "+100 to Spirit").</summary>
    public static string DeMark(string s) =>
        MarkupRe.Replace(s ?? "", m => m.Groups[2].Value.Length > 0 ? m.Groups[2].Value : m.Groups[1].Value).Trim();

    private static bool IsBossCounter(string s) =>
        s.Contains("BrokenFace", StringComparison.OrdinalIgnoreCase) ||
        s.Contains("Broken Boss Faces", StringComparison.OrdinalIgnoreCase);

    private static int BossFaces(IEnumerable<string> stats)
    {
        foreach (var s in stats)
            if (IsBossCounter(s))
                return LeadingInt(s);
        return 0;
    }

    private static int LeadingInt(string s)
    {
        var i = 0;
        while (i < s.Length && !char.IsDigit(s[i])) i++;
        var j = i;
        while (j < s.Length && char.IsDigit(s[j])) j++;
        return i < j && int.TryParse(s[i..j], out var n) ? n : 0;
    }
}
