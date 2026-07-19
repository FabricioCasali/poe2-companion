using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoeCompanion.Service.Account;

/// <summary>
/// Uma gema de habilidade ATIVA da build, normalizada do JSON da API GGG (<c>skills[]</c>) para render
/// no estilo do jogo: nome, nível, tags, custo, requisito e os SUPORTES socketados nela. Limpa o markup
/// do jogo (<c>[Attack]</c>, <c>[Cold]</c>). Molde do <see cref="EquippedItem"/>.
/// </summary>
public sealed partial record BuildGem(
    string Name, string Level, string Cost, string ReqLevel,
    IReadOnlyList<string> Tags, IReadOnlyList<string> Supports)
{
    public static BuildGem Parse(JsonElement g)
    {
        var name = Strip(Str(g, "typeLine"));
        if (string.IsNullOrEmpty(name)) name = Strip(Str(g, "baseType"));

        string level = "", cost = "";
        var tags = new List<string>();
        if (g.TryGetProperty("properties", out var pr) && pr.ValueKind == JsonValueKind.Array)
            foreach (var p in pr.EnumerateArray())
            {
                var label = Str(p, "name");
                var (val, _) = FirstValue(p);
                // Propriedade sem valor cujo nome é a lista de tags ("[Attack], [Cold], ...").
                if (string.IsNullOrEmpty(val) && label.Contains('['))
                {
                    foreach (var t in Strip(label).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        tags.Add(t);
                    continue;
                }
                if (string.Equals(label, "Level", StringComparison.OrdinalIgnoreCase)) level = val;
                else if (string.Equals(label, "Cost", StringComparison.OrdinalIgnoreCase)) cost = val;
            }

        var req = "";
        if (g.TryGetProperty("requirements", out var rq) && rq.ValueKind == JsonValueKind.Array)
            foreach (var r in rq.EnumerateArray())
                if (string.Equals(Str(r, "name"), "Level", StringComparison.OrdinalIgnoreCase)) { req = FirstValue(r).Value; break; }

        var supports = new List<string>();
        if (g.TryGetProperty("socketedItems", out var si) && si.ValueKind == JsonValueKind.Array)
            foreach (var s in si.EnumerateArray())
            {
                var sn = Strip(Str(s, "typeLine"));
                if (string.IsNullOrEmpty(sn)) sn = Strip(Str(s, "baseType"));
                if (!string.IsNullOrWhiteSpace(sn)) supports.Add(sn);
            }

        return new BuildGem(name, level, cost, req, tags, supports);
    }

    private static (string Value, bool _) FirstValue(JsonElement p)
    {
        if (p.TryGetProperty("values", out var vs) && vs.ValueKind == JsonValueKind.Array)
            foreach (var v in vs.EnumerateArray())
                if (v.ValueKind == JsonValueKind.Array && v.GetArrayLength() > 0)
                    return (Strip(v[0].GetString() ?? ""), false);
        return ("", false);
    }

    private static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Strip(string s) => string.IsNullOrEmpty(s) ? s : MarkupRe().Replace(s, "$1");

    [GeneratedRegex(@"\[(?:[^\[\]\|]*\|)?([^\[\]]*)\]")]
    private static partial Regex MarkupRe();
}
