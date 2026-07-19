using System.Text;
using System.Text.RegularExpressions;
using PoeCompanion.Service;

namespace PoeCompanion.Service.Narration;

/// <summary>Um momento do jogador dentro de um ato, para o ramo da Cronologia.</summary>
/// <param name="Kind">arrival | quest | boss | death — controla o glifo/cor no ramo.</param>
/// <param name="Tale">A passagem narrada mais próxima no tempo (o "conto"), ou vazio.</param>
public sealed record ArcEvent(string Kind, string Title, string Sub, string Tale);

/// <summary>Um ato = um nó da espinha do mundo, com o ramo da jornada do jogador.</summary>
public sealed record ArcAct(
    int Act, string Label, string Title, string World, bool Current, bool Locked, IReadOnlyList<ArcEvent> Events);

/// <summary>
/// Constrói a Cronologia como um ARCO ramificado: a espinha é a história do mundo (um nó por ato
/// alcançado, com região + beats canônicos), e cada nó carrega o ramo dos marcos do jogador naquele
/// trecho (chegada/provações/quedas/mortes). Cada marco aponta para o "conto" — a passagem narrada
/// mais próxima no tempo. Spoiler-safe: só atos já vividos entram; um nó "selado" teasa o próximo.
/// </summary>
public static partial class SagaArc
{
    private const int EndgameAct = StoryBeat.EndgameActOrder;
    private static readonly TimeSpan TaleWindow = TimeSpan.FromMinutes(45);

    public static IReadOnlyList<ArcAct> Build(
        IReadOnlyList<ChronicleEntry> timeline, StoryBeats beats, WorldLore world,
        IReadOnlyList<ChroniclePassage>? passages)
    {
        // Quando cada ato foi PRIMEIRO alcançado (âncora do trecho), + endgame.
        var actFirstTs = new Dictionary<int, DateTime>();
        DateTime? endgameTs = null;
        foreach (var e in timeline)
        {
            if (e.Kind == "act") { var a = ActOf(e); if (a > 0 && !actFirstTs.ContainsKey(a)) actFirstTs[a] = e.Ts; }
            else if (e.Kind == "origin") { if (!actFirstTs.ContainsKey(1)) actFirstTs[1] = e.Ts; } // o cadafalso ancora o Ato 1
            else if (e.Kind == "endgame") endgameTs ??= e.Ts;
        }

        // Fronteiras ordenadas: cada ato alcançado, depois o endgame.
        var stops = actFirstTs.Keys.OrderBy(x => x).Select(a => (act: a, start: actFirstTs[a])).ToList();
        if (endgameTs is not null) stops.Add((EndgameAct, endgameTs.Value));
        if (stops.Count == 0) return Array.Empty<ArcAct>();

        var maxAct = actFirstTs.Count > 0 ? actFirstTs.Keys.Max() : 0;
        var allBeats = beats.Upto(maxAct, endgameTs is not null);

        var acts = new List<ArcAct>();
        for (var i = 0; i < stops.Count; i++)
        {
            var (act, start) = stops[i];
            var end = i + 1 < stops.Count ? stops[i + 1].start : DateTime.MaxValue;
            var isEndgame = act == EndgameAct;
            var key = isEndgame ? "endgame" : act.ToString();
            var arc = world.Arc(key);
            var label = isEndgame ? "Endgame" : $"Ato {act}";
            var title = arc?.Name is { Length: > 0 } n ? n : label;
            var worldText = BuildWorld(arc?.Situation, allBeats, act);

            var events = new List<ArcEvent>();
            foreach (var e in timeline)
            {
                if (e.Ts < start || e.Ts >= end) continue;
                var (kind, evTitle) = MapEvent(e);
                if (kind is null) continue;
                events.Add(new ArcEvent(kind, evTitle, e.Location ?? "", NearestTale(passages, e.Ts)));
            }

            acts.Add(new ArcAct(isEndgame ? 0 : act, label, title, worldText, Current: i == stops.Count - 1, Locked: false, events));
        }

        // Nó "selado": teasa o próximo ato (sem spoiler) enquanto a campanha não acabou.
        if (endgameTs is null && maxAct is > 0 and < 6)
            acts.Add(new ArcAct(maxAct + 1, $"Ato {maxAct + 1}", "As terras adiante", "", Current: false, Locked: true, Array.Empty<ArcEvent>()));

        return acts;
    }

    // Classifica uma entrada da timeline como um marco do jogador (Kind null = ignorar).
    private static (string? Kind, string Title) MapEvent(ChronicleEntry e) => e.Kind switch
    {
        "origin" => ("arrival", e.Text), // o item de origem: o cadafalso, primeiro nó de todo herói
        "death" => ("death", "Tombou em combate"),
        "feat" when e.Text.Contains("chamado maior", StringComparison.OrdinalIgnoreCase) => ("arrival", e.Text),
        "feat" when e.Text.Contains("derrotou", StringComparison.OrdinalIgnoreCase) => ("boss", e.Text),
        "feat" => ("quest", e.Text),
        _ => (null, ""),
    };

    // O "conto": a passagem narrada cuja hora é mais próxima do marco (dentro de uma janela).
    private static string NearestTale(IReadOnlyList<ChroniclePassage>? passages, DateTime ts)
    {
        if (passages is null || passages.Count == 0) return "";
        ChroniclePassage? best = null;
        var bestGap = TaleWindow;
        foreach (var p in passages)
        {
            var gap = (p.Ts - ts).Duration();
            if (gap <= bestGap) { bestGap = gap; best = p; }
        }
        return best?.Text.Trim() ?? "";
    }

    // Situação da região + os beats canônicos daquele ato, em parágrafos.
    private static string BuildWorld(string? situation, IReadOnlyList<StoryBeat> allBeats, int act)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(situation)) sb.Append(situation!.Trim());
        foreach (var b in allBeats.Where(b => b.ActOrder == act))
        {
            if (string.IsNullOrWhiteSpace(b.Text)) continue;
            if (sb.Length > 0) sb.Append("\n\n");
            if (!string.IsNullOrWhiteSpace(b.Title)) sb.Append(b.Title.Trim()).Append(" — ");
            sb.Append(b.Text.Trim());
        }
        return sb.ToString();
    }

    private static int ActOf(ChronicleEntry e)
    {
        var m = ActRe().Match(e.Location ?? "");
        return m.Success ? int.Parse(m.Groups[1].Value) : 0;
    }

    [GeneratedRegex(@"Ato\s+(\d+)")]
    private static partial Regex ActRe();
}
