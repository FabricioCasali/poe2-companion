using PoeCompanion.Service;
using PoeCompanion.Service.Logging;
using PoeCompanion.Service.Lore;

namespace PoeCompanion.Tests;

/// <summary>
/// A detecção do personagem atual e o pin manual. O bug: um pin salvo de uma sessão antiga (Pocavoia)
/// travava a Story mesmo depois de começar outro char. Regra: um re-pin AUTOMÁTICO obsoleto é
/// descartado; um pick MANUAL é honrado; e um level-up de outro char solta qualquer pin.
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
    public void StaleAutoRepin_IsIgnored_ManualPin_IsHonored()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 5, "10:00:00"));
        gs.Feed(Lvl("NovoDruida", "Druid", 2, "10:05:00")); // char ativo agora

        // Re-pin automático do char antigo (o renderer reenvia na conexão) → descartado.
        gs.SetCharacterOverride("Pocavoia", manual: false);
        Assert.Equal("NovoDruida", gs.CurrentCharacter()?.Name);

        // Pick MANUAL do char antigo (o usuário quer ver a saga dele) → honrado.
        gs.SetCharacterOverride("Pocavoia", manual: true);
        Assert.Equal("Pocavoia", gs.CurrentCharacter()?.Name);
    }

    [Fact]
    public void ApiCurrent_WinsOverStaleLogDetection()
    {
        // O caso real: você joga um char de campanha cujo último level-up é mais ANTIGO que o de um
        // char de endgame. A detecção por log pegaria o endgame; a API sabe quem é o atual.
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Witchhunter", 80, "10:00:00"));
        gs.NoteApiCurrent("NovoDruida", "Druid");
        Assert.Equal("NovoDruida", gs.CurrentCharacter()?.Name);
    }

    [Fact]
    public void ApiCurrent_ReleasesAStalePin()
    {
        // Pin de uma sessão antiga (Pocavoia). Ao detectar por XP que você joga outro char, solta o pin.
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Witchhunter", 80, "10:00:00"));
        gs.SetCharacterOverride("Pocavoia", manual: true);
        gs.NoteApiCurrent("Fenharl", "Druid");
        Assert.Equal("Fenharl", gs.CurrentCharacter()?.Name);
    }

    [Fact]
    public void LevelUpOfAnotherChar_ClearsEvenAManualPin()
    {
        var gs = New();
        gs.Feed(Lvl("Pocavoia", "Deadeye", 5, "10:00:00"));
        gs.SetCharacterOverride("Pocavoia", manual: true);
        Assert.Equal("Pocavoia", gs.CurrentCharacter()?.Name);

        // Você começou a jogar outro char (ele sobe de nível) → a Story segue você.
        gs.Feed(Lvl("NovoDruida", "Druid", 2, "10:05:00"));
        Assert.Equal("NovoDruida", gs.CurrentCharacter()?.Name);
    }
}
