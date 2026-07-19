using System.Text.Json;

namespace PoeCompanion.Service.Narration;

/// <summary>Um nó da árvore de talentos: id (= hash da API), nome, e se é notável/pedra-chave.</summary>
public sealed record PassiveNode(int Id, string Name, bool Notable, bool Keystone);

/// <summary>
/// Mapa id-de-nó → nó da árvore de talentos do PoE2, de <c>fork/src/TreeData/&lt;versão&gt;/tree.json</c>
/// (o mesmo dado que o PoB usa). Faz duas coisas:
///  • <b>Nomear</b> os <c>passives.hashes</c> da API (notáveis/pedras-chave alocados).
///  • <b>Layout</b>: posição (x,y) de cada nó + arestas, para desenhar o grafo no overlay. As posições
///    seguem a fórmula do PoB: <c>grupo + orbitRadii[orbit]·(sin θ, −cos θ)</c>, com θ de
///    <c>orbitAnglesByOrbit</c>. Carregado e computado uma vez no boot.
/// </summary>
public sealed class PassiveTree
{
    private readonly Dictionary<int, PassiveNode> _nodes;
    private readonly object _layout; // pré-computado p/ servir no GET /tree

    public PassiveTree(string? path = null)
    {
        (_nodes, _layout) = Load(path);
    }

    public int Count => _nodes.Count;
    public PassiveNode? Node(int id) => _nodes.TryGetValue(id, out var n) ? n : null;

    /// <summary>Layout do grafo (nós com x/y/kind + arestas + limites), para render no overlay.</summary>
    public object Layout() => _layout;

    private static (Dictionary<int, PassiveNode>, object) Load(string? path)
    {
        var map = new Dictionary<int, PassiveNode>();
        var emptyLayout = new { nodes = Array.Empty<object>(), edges = Array.Empty<int[]>(), minX = 0, minY = 0, maxX = 0, maxY = 0 };
        var file = Resolve(path);
        if (file is null) return (map, emptyLayout);
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            if (!root.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Object)
                return (map, emptyLayout);

            // constantes de layout
            var co = root.GetProperty("constants");
            var orbitRadii = co.GetProperty("orbitRadii").EnumerateArray().Select(e => e.GetDouble()).ToArray();
            var orbitAngles = co.GetProperty("orbitAnglesByOrbit").EnumerateArray()
                .Select(o => o.EnumerateArray().Select(a => a.GetDouble()).ToArray()).ToArray();

            // grupos (lista) → centro (x,y). Alguns podem vir null/sem x,y.
            var groups = root.GetProperty("groups").EnumerateArray()
                .Select(g => g.ValueKind == JsonValueKind.Object
                    ? (x: g.TryGetProperty("x", out var gx) && gx.ValueKind == JsonValueKind.Number ? gx.GetDouble() : 0.0,
                       y: g.TryGetProperty("y", out var gy) && gy.ValueKind == JsonValueKind.Number ? gy.GetDouble() : 0.0)
                    : (x: 0.0, y: 0.0)).ToArray();

            var layoutNodes = new List<object>();
            var pos = new Dictionary<int, (double x, double y)>();
            var edges = new HashSet<(int, int)>();
            var conns = new List<(int a, int[] to)>();
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;

            foreach (var prop in nodes.EnumerateObject())
            {
                if (!int.TryParse(prop.Name, out var id)) continue;
                var v = prop.Value;
                if (v.ValueKind != JsonValueKind.Object) continue;

                var name = v.TryGetProperty("name", out var n) ? n.GetString() : null;
                var notable = v.TryGetProperty("isNotable", out var nb) && nb.ValueKind == JsonValueKind.True;
                var keystone = v.TryGetProperty("isKeystone", out var ks) && ks.ValueKind == JsonValueKind.True;
                if (!string.IsNullOrWhiteSpace(name)) map[id] = new PassiveNode(id, name!, notable, keystone);

                if (!v.TryGetProperty("group", out var gEl) || !gEl.TryGetInt32(out var gi) || gi < 0 || gi >= groups.Length) continue;
                if (!v.TryGetProperty("orbit", out var oEl) || !oEl.TryGetInt32(out var orbit)) continue;
                var orbitIndex = v.TryGetProperty("orbitIndex", out var oiEl) && oiEl.TryGetInt32(out var oiv) ? oiv : 0;
                if (orbit < 0 || orbit >= orbitRadii.Length) continue;
                var angles = orbit < orbitAngles.Length ? orbitAngles[orbit] : null;
                var angle = angles is not null && orbitIndex < angles.Length ? angles[orbitIndex] : 0;
                var r = orbitRadii[orbit];
                var x = groups[gi].x + r * Math.Sin(angle);
                var y = groups[gi].y - r * Math.Cos(angle);
                pos[id] = (x, y);

                var kind = keystone ? 2 : notable ? 1 : 0;
                layoutNodes.Add(new { id, x = (int)Math.Round(x), y = (int)Math.Round(y), k = kind });
                if (x < minX) minX = x; if (y < minY) minY = y; if (x > maxX) maxX = x; if (y > maxY) maxY = y;

                if (v.TryGetProperty("connections", out var cs) && cs.ValueKind == JsonValueKind.Array)
                {
                    var to = new List<int>();
                    foreach (var c in cs.EnumerateArray())
                        if (c.TryGetProperty("id", out var cid) && cid.TryGetInt32(out var cv)) to.Add(cv);
                    if (to.Count > 0) conns.Add((id, to.ToArray()));
                }
            }

            // arestas (só entre nós que temos posição; dedupe a<b)
            foreach (var (a, to) in conns)
                foreach (var b in to)
                    if (pos.ContainsKey(a) && pos.ContainsKey(b))
                        edges.Add(a < b ? (a, b) : (b, a));

            var layout = new
            {
                nodes = layoutNodes,
                edges = edges.Select(e => new[] { e.Item1, e.Item2 }).ToList(),
                minX = (int)Math.Round(minX), minY = (int)Math.Round(minY),
                maxX = (int)Math.Round(maxX), maxY = (int)Math.Round(maxY),
            };
            return (map, layout);
        }
        catch { return (map, emptyLayout); }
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
