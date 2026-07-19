using System.Text.Json;

namespace PoeCompanion.Service.Stats;

/// <summary>Um ponto de progresso de XP no tempo (amostrado do poll da API GGG).</summary>
public sealed record XpSample(DateTime Ts, long Xp, int Level);

/// <summary>Estatísticas derivadas de um personagem, para o painel/WS.</summary>
public sealed record StatsSummary(
    string Character, int Level, long Xp,
    double PlayMinutesTotal, double PlayMinutesToday, double SessionMinutes, int Sessions,
    double XpPerHour, long XpGainedSession, long XpGainedToday, int Samples);

/// <summary>
/// Coletor de estatísticas por personagem: cruza duas correntes —
///  • <b>atividade</b> (todo evento do <c>Client.txt</c>, via <see cref="GameState"/>) → janelas de
///    sessão (clustering por gap) = TEMPO DE JOGO, inclusive de char maxado que só roda mapa.
///  • <b>XP</b> (amostrado do <c>GET /character/poe2</c> a cada poll) → deltas de XP = XP/HORA.
/// XP/hora = ganho de XP ÷ tempo ativo. Sessões são derivadas do log (recriadas a cada boot pelo
/// replay, efêmeras); as amostras de XP são ao vivo e PERSISTIDAS (o log rotaciona, o XP não volta).
/// Thread-safe. Molde de forma dos outros stores (VisitedAreas/Scars).
/// </summary>
public sealed class StatsStore
{
    private const int SessionGapMinutes = 12;   // gap acima disso = nova sessão (logout/pausa)
    private const int MaxSamplesPerChar = 3000; // teto por char (poda as mais antigas)

    private readonly string _path;
    private readonly object _lock = new();
    private readonly Dictionary<string, List<XpSample>> _xp;                              // persistido
    private readonly Dictionary<string, List<(DateTime Start, DateTime End)>> _sessions   // efêmero (do log)
        = new(StringComparer.OrdinalIgnoreCase);

    public StatsStore(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "poe2-companion", "stats-xp.json");
        _xp = Load();
    }

    /// <summary>Um "tique" de atividade (qualquer evento do log daquele char) → funde na sessão atual
    /// ou abre uma nova se o gap for grande. Idempotente contra o replay (recria as mesmas sessões).</summary>
    public void RecordActivity(string? character, DateTime ts)
    {
        if (string.IsNullOrWhiteSpace(character) || ts == default || ts == DateTime.MinValue) return;
        lock (_lock)
        {
            if (!_sessions.TryGetValue(character, out var s)) _sessions[character] = s = new();
            if (s.Count == 0) { s.Add((ts, ts)); return; }
            var last = s[^1];
            if ((ts - last.End).TotalMinutes > SessionGapMinutes) s.Add((ts, ts));
            else if (ts > last.End) s[^1] = (last.Start, ts);
        }
    }

    /// <summary>Uma amostra de XP do poll (ao vivo). Só grava quando XP/nível mudam (mantém compacto).</summary>
    public void RecordXp(string? character, long xp, int level, DateTime ts)
    {
        if (string.IsNullOrWhiteSpace(character) || xp <= 0) return;
        lock (_lock)
        {
            if (!_xp.TryGetValue(character, out var list)) _xp[character] = list = new();
            if (list.Count > 0 && list[^1].Xp == xp && list[^1].Level == level) return; // sem progresso
            list.Add(new XpSample(ts, xp, level));
            if (list.Count > MaxSamplesPerChar) list.RemoveRange(0, list.Count - MaxSamplesPerChar);
            Save();
        }
    }

    public StatsSummary Summary(string? character)
    {
        if (string.IsNullOrWhiteSpace(character))
            return new StatsSummary("", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        lock (_lock)
        {
            var sessions = _sessions.TryGetValue(character!, out var s) ? s : new();
            var samples = _xp.TryGetValue(character!, out var x) ? x : new();
            var now = DateTime.Now;
            var today = now.Date;

            double total = 0, todayMin = 0, current = 0;
            foreach (var (start, end) in sessions)
            {
                total += (end - start).TotalMinutes;
                // fração da sessão que caiu HOJE (interseção com [today, amanhã))
                var lo = start > today ? start : today;
                var hi = end;
                if (hi > lo && end >= today) todayMin += (hi - lo).TotalMinutes;
            }
            if (sessions.Count > 0)
            {
                var lastS = sessions[^1];
                if ((now - lastS.End).TotalMinutes <= SessionGapMinutes) current = (lastS.End - lastS.Start).TotalMinutes;
            }

            var level = samples.Count > 0 ? samples[^1].Level : 0;
            var xp = samples.Count > 0 ? samples[^1].Xp : 0;

            // XP/hora e ganho da SESSÃO: corrida contígua de amostras terminando na última (gaps pequenos).
            long xpSession = 0; double sessionHours = 0;
            if (samples.Count >= 2)
            {
                var i = samples.Count - 1;
                while (i > 0 && (samples[i].Ts - samples[i - 1].Ts).TotalMinutes <= SessionGapMinutes) i--;
                var run0 = samples[i]; var runN = samples[^1];
                xpSession = runN.Xp - run0.Xp;
                sessionHours = (runN.Ts - run0.Ts).TotalHours;
            }
            var xpPerHour = sessionHours > 0.0166 ? xpSession / sessionHours : 0; // >~1min p/ evitar ruído

            // Ganho de HOJE: XP é cumulativo → última amostra de hoje menos a primeira de hoje.
            long xpToday = 0;
            var todaySamples = samples.Where(v => v.Ts.Date == today).ToList();
            if (todaySamples.Count >= 2) xpToday = todaySamples[^1].Xp - todaySamples[0].Xp;

            return new StatsSummary(
                character!, level, xp,
                Math.Round(total, 1), Math.Round(todayMin, 1), Math.Round(current, 1), sessions.Count,
                Math.Round(xpPerHour, 0), xpSession, xpToday, samples.Count);
        }
    }

    private Dictionary<string, List<XpSample>> Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, List<XpSample>>>(File.ReadAllText(_path));
                if (raw is not null) return new(raw, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch { /* corrupt/missing → começa do zero */ }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(_xp));
        }
        catch { /* best-effort */ }
    }
}
