using System.Text.Json;
using System.Text.RegularExpressions;

namespace PoeCompanion.Service.Account;

/// <summary>Uma linha de propriedade/requisito do item (rótulo + valor, com "aumentado" p/ tingir).</summary>
public sealed record EquippedProp(string Label, string Value, bool Augmented);

/// <summary>
/// Um item EQUIPADO, normalizado do JSON da API GGG (<c>equipment[]</c>) para render no tooltip do
/// overlay. A API usa markup do jogo (<c>[Physical]</c>, <c>[Critical|Critical Hit]</c>) — limpamos
/// para o texto exibível. Diferente do <see cref="BuildSnapshot"/> (só nomes p/ diff), aqui vem o
/// item inteiro (props, requisitos, mods) para comparar lado a lado com o item copiado.
/// </summary>
public sealed partial record EquippedItem(
    string Slot, string Rarity, string Name, string TypeLine, string ItemClass, int Ilvl, bool Corrupted,
    IReadOnlyList<EquippedProp> Properties, IReadOnlyList<EquippedProp> Requirements,
    IReadOnlyList<string> Implicits, IReadOnlyList<string> Explicits, IReadOnlyList<string> Runes)
{
    public static EquippedItem Parse(JsonElement it)
    {
        var slot = Str(it, "inventoryId");
        var frame = it.TryGetProperty("frameType", out var ft) && ft.TryGetInt32(out var fv) ? fv : 0;
        var name = Strip(Str(it, "name"));
        var typeLine = Strip(Str(it, "typeLine"));
        if (string.IsNullOrEmpty(typeLine)) typeLine = Strip(Str(it, "baseType"));
        var ilvl = it.TryGetProperty("ilvl", out var il) && il.TryGetInt32(out var iv) ? iv : 0;
        var corrupted = it.TryGetProperty("corrupted", out var cr) && cr.ValueKind == JsonValueKind.True;

        string itemClass = "";
        var props = new List<EquippedProp>();
        if (it.TryGetProperty("properties", out var pr) && pr.ValueKind == JsonValueKind.Array)
            foreach (var p in pr.EnumerateArray())
            {
                var label = Strip(Str(p, "name"));
                var (val, aug) = Values(p);
                // Propriedade sem valor = a CATEGORIA do item (ex.: "Talisman") → vira o Item Class.
                if (string.IsNullOrEmpty(val)) { if (itemClass.Length == 0 && label.Length > 0) itemClass = label; continue; }
                props.Add(new EquippedProp(label, val, aug));
            }

        var reqs = new List<EquippedProp>();
        if (it.TryGetProperty("requirements", out var rq) && rq.ValueKind == JsonValueKind.Array)
            foreach (var r in rq.EnumerateArray())
            {
                var (val, _) = Values(r);
                if (val.Length > 0) reqs.Add(new EquippedProp(Strip(Str(r, "name")), val, false));
            }

        return new EquippedItem(slot, RarityOf(frame), name, typeLine, itemClass, ilvl, corrupted,
            props, reqs, Mods(it, "implicitMods"), Mods(it, "explicitMods").Concat(Mods(it, "desecratedMods")).ToList(),
            Mods(it, "runeMods"));
    }

    private static (string Value, bool Augmented) Values(JsonElement p)
    {
        if (!p.TryGetProperty("values", out var vs) || vs.ValueKind != JsonValueKind.Array) return ("", false);
        var parts = new List<string>(); var aug = false;
        foreach (var v in vs.EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() == 0) continue;
            parts.Add(Strip(v[0].GetString() ?? ""));
            if (v.GetArrayLength() > 1 && v[1].TryGetInt32(out var t) && t == 1) aug = true; // valueType 1 = aumentado
        }
        return (string.Join(", ", parts), aug);
    }

    private static IReadOnlyList<string> Mods(JsonElement it, string key)
    {
        var list = new List<string>();
        if (it.TryGetProperty(key, out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var m in arr.EnumerateArray())
                if (m.ValueKind == JsonValueKind.String && Strip(m.GetString() ?? "") is { Length: > 0 } s) list.Add(s);
        return list;
    }

    private static string RarityOf(int frame) => frame switch
    {
        1 => "magic", 2 => "rare", 3 => "unique", 4 => "gem", 5 => "currency", 9 => "relic", _ => "normal",
    };

    private static string Str(JsonElement e, string key) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    // Remove o markup do jogo: "[Physical]" → "Physical"; "[Critical|Critical Hit]" → "Critical Hit".
    private static string Strip(string s) => string.IsNullOrEmpty(s) ? s : MarkupRe().Replace(s, "$1");

    [GeneratedRegex(@"\[(?:[^\[\]\|]*\|)?([^\[\]]*)\]")]
    private static partial Regex MarkupRe();
}
