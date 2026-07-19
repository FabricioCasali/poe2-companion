using PoeCompanion.Service;
using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Lore;

namespace PoeCompanion.Tests;

/// <summary>
/// O personagem atual é SEMPRE o detectado (o que está logado/jogando) — sem pin manual. Detecção por
/// level-up no log e por ganho de XP na API (NoteApiCurrent), que resolve o caso de um char de campanha
/// cujo último level-up é mais antigo que o de um char de endgame.
/// </summary>
public class GameStateCharacterTests
{
    private static GameState New() => new(new LoreGate(null), new Chronicle(), new CharacterTracker());

    private static LogEvent Lvl(string name, string cls, int lvl, string time) =>
        LogParser.ParseLine($"2026/07/19 {time} 123 a1b2c3 [INFO Client 100] : {name} ({cls}) is now level {lvl}")!;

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
        gs.NoteApiCurrent("Fenrahl", "Druid");
        Assert.Equal("Fenrahl", gs.CurrentCharacter()?.Name);
    }
}
