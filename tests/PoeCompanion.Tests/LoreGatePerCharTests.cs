using PoeCompanion.Service.Lore;
using PoeCompanion.Service.Logging;

namespace PoeCompanion.Tests;

/// <summary>
/// A fronteira de spoiler e os beats são POR PERSONAGEM: um char de campanha não herda o endgame de
/// outro (senão o Lore responderia com spoilers e o rótulo mostraria endgame no char errado).
/// </summary>
public class LoreGatePerCharTests
{
    private static LogEvent Area(string code, int lvl) =>
        LogParser.ParseLine($"2026/07/19 10:00:00 123 abc123 [DEBUG Client 1] Generating level {lvl} area \"{code}\" with seed 1")!;

    [Fact]
    public void Frontier_IsPerCharacter()
    {
        var gate = new LoreGate();
        gate.Feed(Area("MapWetlands", 72), "Pocavoia"); // endgame
        gate.Feed(Area("G1_2", 2), "Fenrahl");          // campanha, Ato 1

        Assert.Contains("Endgame", gate.FrontierLabelFor("Pocavoia"));
        Assert.Contains("Ato 1", gate.FrontierLabelFor("Fenrahl"));
        Assert.NotEqual(gate.FrontierLabelFor("Pocavoia"), gate.FrontierLabelFor("Fenrahl"));
    }

    [Fact]
    public void BuildPrompt_GatesToTheCharsFrontier()
    {
        var gate = new LoreGate();
        gate.Feed(Area("MapWetlands", 72), "Pocavoia");
        gate.Feed(Area("G1_2", 2), "Fenrahl");
        Assert.Contains("Ato 1", gate.BuildPrompt("quem é o chefe?", "Fenrahl").Frontier);
        Assert.DoesNotContain("Endgame", gate.BuildPrompt("quem é o chefe?", "Fenrahl").Frontier);
    }
}
