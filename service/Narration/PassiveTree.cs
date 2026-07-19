using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>Um nó da árvore de talentos: id (= hash da API), nome, e se é notável/pedra-chave.</summary>
public sealed record PassiveNode(int Id, string Name, bool Notable, bool Keystone);

/// <summary>
/// Mapa id-de-nó → nó da árvore de talentos do PoE2, de <c>fork/src/TreeData/&lt;versão&gt;/tree.json</c>
/// (o mesmo dado que o PoB usa). NOMEIA os <c>passives.hashes</c> da API (notáveis/pedras-chave
/// alocados) para colorir a narração e fundamentar o coach. Carregado uma vez no boot.
/// </summary>
public sealed class PassiveTree
{
    private readonly Dictionary<int, PassiveNode> _nodes;

    public PassiveTree(string? path = null) => _nodes = Load(path);

    public int Count => _nodes.Count;
    public PassiveNode? Node(int id) => _nodes.TryGetValue(id, out var n) ? n : null;

    private static Dictionary<int, PassiveNode> Load(string? path)
    {
        var map = new Dictionary<int, PassiveNode>();
        var file = Resolve(path);
        if (file is null) return map;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Object)
                return map;
            foreach (var prop in nodes.EnumerateObject())
            {
                if (!int.TryParse(prop.Name, out var id)) continue;
                var v = prop.Value;
                if (v.ValueKind != JsonValueKind.Object) continue;
                var name = v.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                var notable = v.TryGetProperty("isNotable", out var nb) && nb.ValueKind == JsonValueKind.True;
                var keystone = v.TryGetProperty("isKeystone", out var ks) && ks.ValueKind == JsonValueKind.True;
                map[id] = new PassiveNode(id, name!, notable, keystone);
            }
        }
        catch { /* faltando/corrompido → sem nomes (cai no cue genérico) */ }
        return map;
    }

    private static string? Resolve(string? path)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(path)) candidates.Add(path!);
        foreach (var ver in new[] { "0_5", "0_4", "0_3" })
            candidates.Add(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fork", "src", "TreeData", ver, "tree.json"));
        return candidates.FirstOrDefault(File.Exists);
    }
}
