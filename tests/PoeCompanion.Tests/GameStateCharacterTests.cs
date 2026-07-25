using PoeCompanion.Service;
using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Lore;
using PoeCompanion.Service.Scars;

namespace PoeCompanion.Tests;

/// <summary>
/// O personagem atual é SEMPRE o detectado (o que está logado/jogando) — sem pin manual. Detecção por
/// level-up no log e por ganho de XP na API (NoteApiCurrent), que resolve o caso de um char de campanha
/// cujo último level-up é mais antigo que o de um char de endgame.
/// </summary>
public class GameStateCharacterTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "poe2-gamestate-char-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private static GameState New() => new(new LoreGate(null), new Chronicle(), new CharacterTracker());

    // Igual a New(), mas com um ScarBook próprio (arquivo temporário isolado) — para os testes que
    // precisam checar se uma cicatriz foi (ou não) forjada, sem tocar o scars.json real do usuário.
    private GameState NewWithScars()
    {
        Directory.CreateDirectory(_dir);
        var path = Path.Combine(_dir, "scars.json");
        return new(new LoreGate(null), new Chronicle(), new CharacterTracker(), scars: new ScarBook(path));
    }

    private static LogEvent Lvl(string name, string cls, int lvl, string time) =>
        LogParser.ParseLine($"2026/07/19 {time} 123 a1b2c3 [INFO Client 100] : {name} ({cls}) is now level {lvl}")!;

    private static LogEvent Area(string code, int lvl, string time) =>
        LogParser.ParseLine($"2026/07/19 {time} 123 abc123 [DEBUG Client 1] Generating level {lvl} area \"{code}\" with seed 1")!;

    private static LogEvent Death(string name, string time) =>
        LogParser.ParseLine($"2026/07/19 {time} 123 a1b2c3 [INFO Client 100] : {name} has been slain.")!;

    [Fact]
    public void MostRecentLevelUp_IsTheCurrentCharacter()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 5, "10:00:00"));
        gs.Feed(Lvl("NovoDruida", "Druid", 2, "10:05:00"));
        Assert.Equal("NovoDruida", gs.CurrentCharacter()?.Name);
    }

    [Fact]
    public void ApiCurrent_WinsOverStaleLogDetection()
    {
        // Você joga um char de campanha cujo último level-up é mais ANTIGO que o de um char de endgame.
        // A detecção por log pegaria o endgame; o ganho de XP (API) sabe quem é o atual.
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Witchhunter", 80, "10:00:00"));
        gs.NoteApiCurrent("Fenrahl", "Druid", DateTime.UtcNow); // fora de quarentena → timestamp irrelevante
        Assert.Equal("Fenrahl", gs.CurrentCharacter()?.Name);
    }

    // Troca de char sem subir de nível: durante a janela incerta nada é escrito na crônica do char
    // anterior; ao reconfirmar (level-up OU XP da API), os eventos em quarentena entram no char CERTO.

    [Fact]
    public void SwitchSuspected_QuarantinesUntilLevelUp_DrainsToNewChar()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00")); // char anterior confirmado
        gs.MarkSwitchSuspected();                              // relog suspeito → quarentena
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));         // endgame: fica em quarentena

        // Nada foi atribuído ao char anterior durante a janela incerta.
        Assert.DoesNotContain(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");

        gs.Feed(Lvl("NovoDruida", "Druid", 2, "10:01:30"));   // reconfirma → drena pro NovoDruida

        Assert.Contains(gs.Timeline(character: "NovoDruida"), e => e.Kind == "endgame");
        Assert.DoesNotContain(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");
    }

    [Fact]
    public void SwitchSuspected_DrainsWhenApiConfirmsChar()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));
        Assert.DoesNotContain(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");

        gs.NoteApiCurrent("Fenrahl", "Druid", DateTime.UtcNow.AddSeconds(30)); // XP da API FRESCO reconfirma → drena

        Assert.Contains(gs.Timeline(character: "Fenrahl"), e => e.Kind == "endgame");
        Assert.DoesNotContain(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");
    }

    // BUG-0002: a reconfirmação via API só vale se o dado for MAIS NOVO que o início da quarentena.
    // Sem esse gate, um NoteApiCurrent com timestamp velho (ex.: resposta atrasada da API confirmando
    // o char ANTIGO) furava a quarentena e drenava os eventos pro char errado.
    [Fact]
    public void ApiReconfirm_StaleTimestamp_DoesNotDrainQuarantine()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        var t0 = DateTime.UtcNow;                              // marca ANTES da quarentena começar
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));          // em quarentena

        gs.NoteApiCurrent("Pocavoia", "Deadeye", t0);           // stale (<= início da quarentena) → não drena

        Assert.DoesNotContain(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");
    }

    [Fact]
    public void ApiReconfirm_NullTimestamp_DuringQuarantine_DoesNotDrain()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));          // em quarentena

        gs.NoteApiCurrent("Pocavoia", "Deadeye", observedAtUtc: null); // sem timestamp → não reconfirma

        Assert.DoesNotContain(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");
    }

    // AFK > 45s e voltar no MESMO char: bufferiza brevemente e drena pro mesmo char (sem perda,
    // sem contaminação).
    [Fact]
    public void AfkSameChar_BuffersThenDrainsToSameChar_NoLoss()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));           // em quarentena
        gs.Feed(Lvl("Pocavoia", "Deadeye", 81, "10:02:00"));    // mesmo char reconfirma → drena

        Assert.Contains(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");
    }

    // FIFO: os eventos em quarentena drenam na ordem em que chegaram.
    [Fact]
    public void Quarantine_DrainsInFifoOrder()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:01:00")); // 1º: endgame (map)
        gs.Feed(Area("HideoutFelshrine", 72, "10:01:10")); // 2º: → hideout (kind mudou)
        gs.Feed(Lvl("Fenrahl", "Druid", 2, "10:01:20")); // reconfirma → drena

        var kinds = gs.Timeline(character: "Fenrahl").Select(e => e.Kind).ToList();
        var iEndgame = kinds.IndexOf("endgame");
        var iArea = kinds.IndexOf("area");
        Assert.True(iEndgame >= 0 && iArea > iEndgame, $"ordem inesperada: {string.Join(",", kinds)}");
    }

    // Salvaguarda: char maxado que não sobe XP nem level não pode travar a crônica — ao passar do teto
    // de tempo, a quarentena drena pro Current atual (melhor palpite).
    [Fact]
    public void Safeguard_DrainsToCurrentWhenBufferTooOld()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:00:10"));   // em quarentena (mais antigo às 10:00:10)
        Assert.DoesNotContain(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");

        // > 3 min depois, ainda sem reconfirmar → salvaguarda drena pro Current (Pocavoia).
        gs.Feed(Area("HideoutFelshrine", 72, "10:05:00"));

        Assert.Contains(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");
    }

    // Regressão: sem MarkSwitchSuspected, o fluxo é idêntico ao de hoje (nada bufferiza).
    [Fact]
    public void NoSwitchSuspected_AppliesImmediately()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));
        Assert.Contains(gs.Timeline(character: "Pocavoia"), e => e.Kind == "endgame");
    }

    // BUG-0003: a salvaguarda drena um PALPITE, não uma confirmação — as entradas saem marcadas
    // Uncertain=true para a narração pular e a Cronologia poder sinalizar.
    [Fact]
    public void MaxedSwitch_SafeguardDrain_MarksUncertain()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:00:10"));   // em quarentena (mais antigo às 10:00:10)

        // > 3 min depois, ainda sem reconfirmar → salvaguarda drena pro Current (Pocavoia), incerto.
        gs.Feed(Area("HideoutFelshrine", 72, "10:05:00"));

        var endgame = gs.Timeline(character: "Pocavoia").Single(e => e.Kind == "endgame");
        Assert.True(endgame.Uncertain, "entrada drenada pela salvaguarda deveria sair marcada incerta");
    }

    // A salvaguarda é um palpite: nunca forja uma cicatriz permanente (morte colada no char errado
    // seria uma memória falsa e irreversível).
    [Fact]
    public void MaxedSwitch_SafeguardDrain_DoesNotForgeScar()
    {
        var gs = NewWithScars();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Death("Desconhecido", "10:00:10"));      // morte de char nunca visto → fica em quarentena

        // > 3 min depois, ainda sem reconfirmar → salvaguarda drena (a morte inclusa), incerta.
        gs.Feed(Area("HideoutFelshrine", 72, "10:05:00"));

        Assert.Empty(gs.ScarsFor("Pocavoia")); // nenhuma cicatriz forjada a partir do palpite
    }

    // Drenagem RECONFIRMADA (level-up do char novo) não é a salvaguarda — sai certa.
    [Fact]
    public void ReconfirmedDrain_IsNotUncertain()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:00"));
        gs.MarkSwitchSuspected();
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));    // em quarentena
        gs.Feed(Lvl("Fenrahl", "Druid", 2, "10:01:30")); // reconfirma → drena, CERTO

        var endgame = gs.Timeline(character: "Fenrahl").Single(e => e.Kind == "endgame");
        Assert.False(endgame.Uncertain);
    }

    // Morte de um char JÁ CONHECIDO (visto em level-up antes) reconfirma a identidade mesmo maxado
    // (sem precisar da salvaguarda) — a drenagem sai CERTA.
    [Fact]
    public void Death_DuringQuarantine_ReconfirmsKnownMaxedChar()
    {
        var gs = New();
        gs.Feed(Lvl("Fenrahl", "Druid", 2, "10:00:00"));   // Fenrahl vira conhecido
        gs.Feed(Lvl("Pocavoia", "Deadeye", 80, "10:00:30")); // Pocavoia é o char atual (maxado)
        gs.MarkSwitchSuspected();                            // relog suspeito
        gs.Feed(Area("MapWetlands", 72, "10:01:00"));        // em quarentena

        gs.Feed(Death("Fenrahl", "10:01:10"));                // morte de char CONHECIDO reconfirma

        var endgame = gs.Timeline(character: "Fenrahl").Single(e => e.Kind == "endgame");
        Assert.False(endgame.Uncertain, "morte de char conhecido reconfirma sem passar pela salvaguarda");
    }
}
