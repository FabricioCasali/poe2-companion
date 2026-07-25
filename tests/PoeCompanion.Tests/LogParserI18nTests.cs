using PoeCompanion.Service.Logging;

// O LogParser tem estado global de idioma (Configure). Serializa a suíte para evitar corrida entre
// classes de teste que dependem do parser. A suíte é pequena (ms), então rodar serial é irrelevante.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PoeCompanion.Tests;

/// <summary>
/// i18n do parser do Client.txt: level-up, morte e sussurro localizados. No default (pt-BR + inglês
/// como fallback) EN e PT são reconhecidos juntos. Configure() troca o idioma ativo.
/// </summary>
public class LogParserI18nTests
{
    private const string Prefix = "2026/07/19 10:00:00 123 a1b2c3 [INFO Client 100] ";

    // Volta ao default (pt-BR + EN) — outras classes de teste contam com o comportamento bilíngue.
    private static void ResetDefault() => LogParser.Configure(null);

    [Fact]
    public void LevelUp_EN_and_PT_bothParse_underDefault()
    {
        ResetDefault();

        var en = LogParser.ParseLine(Prefix + ": Fenrahl (Warrior) is now level 12");
        Assert.Equal("level_up", en!.Kind);
        Assert.Equal("Fenrahl", en.GetString("char"));
        Assert.Equal(12, en.Get<int>("level"));

        var pt = LogParser.ParseLine(Prefix + ": Fenrahl (Guerreiro) chegou ao nível 12");
        Assert.Equal("level_up", pt!.Kind);
        Assert.Equal("Fenrahl", pt.GetString("char"));
        Assert.Equal(12, pt.Get<int>("level"));
    }

    [Fact]
    public void Death_EN_and_PT_bothParse_underDefault()
    {
        ResetDefault();
        Assert.Equal("death", LogParser.ParseLine(Prefix + ": Fenrahl has been slain.")!.Kind);
        Assert.Equal("death", LogParser.ParseLine(Prefix + ": Fenrahl morreu.")!.Kind);
    }

    [Fact]
    public void Whisper_direction_from_and_to_EN_and_PT()
    {
        ResetDefault();

        Assert.Equal("from", LogParser.ParseLine(Prefix + "@From Alva: oi")!.GetString("dir"));
        Assert.Equal("to", LogParser.ParseLine(Prefix + "@To Alva: oi")!.GetString("dir"));
        Assert.Equal("from", LogParser.ParseLine(Prefix + "@De Alva: oi")!.GetString("dir"));
        Assert.Equal("to", LogParser.ParseLine(Prefix + "@Para Alva: oi")!.GetString("dir"));
    }

    [Fact]
    public void NpcName_acceptsAccentedNames()
    {
        ResetDefault();
        var ev = LogParser.ParseLine(Prefix + "Última: guarde-se, viajante.");
        Assert.NotNull(ev);
        Assert.Equal("dialogue", ev!.Kind);
        Assert.True(ev.Get<bool>("likely_npc"));
    }

    [Fact]
    public void Configure_en_recognizesEnglish_andDropsPuredPortuguese()
    {
        try
        {
            LogParser.Configure("en");
            Assert.Equal("en", LogParser.ActiveLanguage);

            // Inglês parseia normalmente.
            Assert.Equal("level_up", LogParser.ParseLine(Prefix + ": Fenrahl (Warrior) is now level 5")!.Kind);
            // A frase SÓ-português não é reconhecida sob "en" (um cliente inglês não a emite).
            Assert.Null(LogParser.ParseLine(Prefix + ": Fenrahl (Guerreiro) chegou ao nível 5"));
        }
        finally
        {
            ResetDefault();
        }
    }

    [Fact]
    public void Resolve_mapsLanguageCodes()
    {
        Assert.Equal("en", LogLocale.Resolve("en").Code);
        Assert.Equal("en", LogLocale.Resolve("en-US").Code);
        Assert.Equal("pt-BR", LogLocale.Resolve("pt").Code);
        Assert.Equal("pt-BR", LogLocale.Resolve("pt-BR").Code);
        Assert.Equal("pt-BR", LogLocale.Resolve(null).Code);   // default histórico
        Assert.Equal("en", LogLocale.Resolve("xx").Code);      // desconhecido → inglês
    }
}
