using PoeCompanion.Service.Logging;

namespace PoeCompanion.Tests;

/// <summary>
/// O parser do Client.txt. Foco aqui: as falas de NPC/chefe carregam marcadores internos de
/// estilo/voz do jogo (ex.: «set:M»«set:S») que NÃO devem vazar para a crônica/lore.
/// </summary>
public class LogParserVoiceTests
{
    private const string Prefix = "2026/07/19 10:00:00 123 a1b2c3 [INFO Client 100] ";

    [Fact]
    public void Dialogue_StripsVoiceMarkers()
    {
        // No log real os marcadores são "<<set:M>>" (ASCII), que a fonte do jogo desenha como «».
        var ev = LogParser.ParseLine(Prefix + "Finnegan Pulguento: <<set:M>><<set:S>><<set:MS>>Fala sério, o Heinrich teve o que merecia.");
        Assert.NotNull(ev);
        Assert.Equal("dialogue", ev!.Kind);
        Assert.Equal("Finnegan Pulguento", ev.GetString("speaker"));
        Assert.Equal("Fala sério, o Heinrich teve o que merecia.", ev.GetString("text"));
        Assert.DoesNotContain('<', ev.GetString("text") ?? "");
    }

    [Fact]
    public void Dialogue_StripsGuillemetMarkers_Too()
    {
        var ev = LogParser.ParseLine(Prefix + "Murtagh: «set:M»Morra!");
        Assert.Equal("Morra!", ev!.GetString("text"));
    }

    [Fact]
    public void Dialogue_WithoutMarkers_IsUnchanged()
    {
        var ev = LogParser.ParseLine(Prefix + "Murtagh, o Inchado: Morra!");
        Assert.NotNull(ev);
        Assert.Equal("Murtagh, o Inchado", ev!.GetString("speaker"));
        Assert.Equal("Morra!", ev.GetString("text"));
    }
}
