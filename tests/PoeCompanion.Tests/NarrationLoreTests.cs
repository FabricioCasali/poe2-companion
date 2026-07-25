using PoeCompanion.Service;
using PoeCompanion.Service.Account;
using PoeCompanion.Service.Narration;

namespace PoeCompanion.Tests;

/// <summary>
/// Verifies the world-lore grounding and the derived saga digest that make the narration's memory
/// durable (independent of the claude session) and anchored in the game's arc.
/// </summary>
public class NarrationLoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "poe2-world-tests", Guid.NewGuid().ToString("N"));
    private readonly string _worldPath;
    private readonly string _areasPath;

    public NarrationLoreTests()
    {
        Directory.CreateDirectory(_dir);
        _worldPath = Path.Combine(_dir, "world.json");
        _areasPath = Path.Combine(_dir, "areas.json");
        File.WriteAllText(_worldPath, """
        {
          "1": { "regiao": "as terras de Wraeclast", "situacao": "costa amaldiçoada." },
          "2": { "regiao": "os desertos de Vastiri", "situacao": "dunas sem fim." },
          "endgame": { "regiao": "reinos distantes", "situacao": "terras fraturadas." }
        }
        """);
        File.WriteAllText(_areasPath, """
        { "MapVaalFactory": { "nome": "O Conclave", "flavor": "O Conclave — engrenagens Vaal que moem a carne." } }
        """);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); } catch { }
    }

    private WorldLore World() => new(_worldPath, _areasPath);

    [Fact]
    public void PlaceLine_PrefersSpecificAreaFlavor_ByCode()
    {
        Assert.Contains("O Conclave", World().PlaceLine("MapVaalFactory", "Endgame / mapas (área nível 72)"));
    }

    [Fact]
    public void PlaceLine_ResolvesActAndEndgame_FromFrontierLabel()
    {
        var w = World();
        Assert.Contains("desertos de Vastiri", w.PlaceLine(null, "Ato 2 Normal (área nível 34)"));
        Assert.Contains("reinos distantes", w.PlaceLine(null, "Endgame / mapas (área nível 79)"));
        Assert.Null(w.PlaceLine(null, "lugar desconhecido"));
    }

    [Fact]
    public void PlaceLine_Cruel_AddsReturnNote()
    {
        var line = World().PlaceLine(null, "Ato 1 Cruel (área nível 45)");
        Assert.Contains("Wraeclast", line);
        Assert.Contains("sombra mais pesada", line); // nota de retorno em Cruel
    }

    [Fact]
    public void SagaDigest_SummarizesRegionsDeathsAndPeople()
    {
        var w = World();
        var ts = new DateTime(2026, 7, 18, 10, 0, 0);
        var timeline = new List<ChronicleEntry>
        {
            new("act", ts, "Ato 1 Normal", "Ato 1 Normal (área nível 5)"),
            new("beat", ts, "Una: bem-vindo", "Ato 1 Normal (área nível 5)"),
            new("death", ts, "Morreu", "Ato 1 Normal (área nível 6)"),
            new("act", ts, "Ato 2 Normal", "Ato 2 Normal (área nível 30)"),
            new("beat", ts, "Alva: um portal!", "Ato 2 Normal (área nível 30)"),
            new("endgame", ts, "Endgame", "Endgame / mapas (área nível 79)"),
        };
        var digest = SagaDigest.Build(timeline, w);

        Assert.Contains("as terras de Wraeclast", digest);
        Assert.Contains("os desertos de Vastiri", digest);
        Assert.Contains("reinos distantes", digest);
        Assert.Contains("→", digest);                 // trajetória encadeada
        Assert.Contains("Tombou em combate 1 vez", digest);
        Assert.Contains("Una", digest);
        Assert.Contains("Alva", digest);
    }

    [Fact]
    public void SagaDigest_Empty_WhenNothingHappened()
    {
        Assert.Equal("", SagaDigest.Build(new List<ChronicleEntry>(), World()));
    }

    [Fact]
    public void PlaceLine_AppendsMonsters_WhenPresent()
    {
        File.WriteAllText(_areasPath, """
        { "MapX": { "flavor": "uma caverna sombria.", "monstros": "aranhas gigantes" } }
        """);
        var line = new WorldLore(_worldPath, _areasPath).PlaceLine("MapX", "Endgame / mapas");
        Assert.Contains("caverna sombria", line);
        Assert.Contains("aranhas gigantes", line);
    }

    [Fact]
    public void CombatIdentity_DescribesWeaponSkillsAndClass()
    {
        var snap = new BuildSnapshot(
            79, "Witchhunter", 100, 8,
            new Dictionary<string, List<string>> { ["Galvanic Shards"] = new(), ["Crossbow Shot"] = new() },
            new Dictionary<string, string> { ["Weapon1"] = "Expert Twin Crossbow", ["Body Armour"] = "Some Vest" },
            new Dictionary<string, List<string>>(), new List<string>(), DateTime.UtcNow);
        var line = CombatIdentity.Describe(snap);
        Assert.Contains("Expert Twin Crossbow", line);
        Assert.Contains("Galvanic Shards", line);
        Assert.Contains("Witchhunter", line);
    }

    [Fact]
    public void CombatIdentity_Null_ForNullSnapshot() => Assert.Null(CombatIdentity.Describe(null));

    [Fact]
    public void SagaTimeline_WeavesWorldAndPlayer_SpoilerGated()
    {
        var beatsPath = Path.Combine(_dir, "story-beats.json");
        File.WriteAllText(beatsPath, """
        { "beats": [
          { "id": "a1", "ato": 1, "ordem": 1, "titulo": "Chegada", "texto": "O exilado chega." },
          { "id": "a2", "ato": 2, "ordem": 1, "titulo": "Deserto", "texto": "As dunas." },
          { "id": "eg", "ato": "endgame", "ordem": 1, "titulo": "Alem", "texto": "Reinos distantes." }
        ] }
        """);
        var beats = new StoryBeats(beatsPath);
        var ts = new DateTime(2026, 7, 18, 10, 0, 0);
        var timeline = new List<ChronicleEntry>
        {
            new("act", ts, "Ato 1 Normal", "Ato 1 Normal (área nível 5)"),
            new("beat", ts.AddMinutes(1), "Una: olá", "Ato 1 Normal (área nível 5)"),
            new("death", ts.AddMinutes(2), "Morreu", "Ato 1 Normal (área nível 6)"),
        };
        var items = SagaTimeline.Build(timeline, beats, null, detail: false);

        var world = items.Where(i => i.Kind == "world").ToList();
        Assert.Single(world);                                  // só o ato 1 (ato 2/endgame = spoiler)
        Assert.Equal("Chegada", world[0].Title);
        Assert.Equal("world", items[0].Kind);                  // beat do mundo antes do "Você chegou" (mesmo ts)
        Assert.Contains(items, i => i.Kind == "you" && i.Text.Contains("tombou"));
        Assert.DoesNotContain(items, i => i.Kind == "world" && i.Title == "Deserto");
    }

    [Fact]
    public void BossLore_NotesMatchByNameAndPrefix()
    {
        var path = Path.Combine(_dir, "bosses.json");
        File.WriteAllText(path, """
        { "Doryani": { "papel": "arconte Vaal", "ameaca": "canaliza relâmpagos" } }
        """);
        var boss = new BossLore(path);
        var notes = boss.Notes(new[] { "Doryani, o Arconte", "Alguém Qualquer" });
        Assert.Single(notes);
        Assert.Contains("arconte Vaal", notes[0]);
        Assert.Contains("relâmpagos", notes[0]);
    }

    [Fact]
    public void BossLore_MatchesLocalizedAlias_AndNormalizesToCanonical()
    {
        var path = Path.Combine(_dir, "bosses-alias.json");
        File.WriteAllText(path, """
        { "Count Geonor": { "papel": "o conde amaldiçoado", "ameaca": "gelo e traição", "aliases": ["Conde Geonor"] } }
        """);
        var boss = new BossLore(path);
        // O nome traduzido no log casa a lore chaveada em inglês…
        Assert.Contains("conde amaldiçoado", boss.Note("Conde Geonor")!);
        // …e o alias (mesmo com título após a vírgula) normaliza para o nome canônico inglês.
        Assert.Equal("Count Geonor", boss.MatchName("Conde Geonor, o Traidor"));
    }

    [Fact]
    public void NpcLore_MatchesLocalizedAlias()
    {
        var path = Path.Combine(_dir, "npcs-alias.json");
        File.WriteAllText(path, """
        { "The Hooded One": { "gender": "indefinido", "role": "um guia encapuzado", "aliases": ["O Encapuzado"] } }
        """);
        var npc = new NpcLore(path);
        var fact = npc.Fact("O Encapuzado");
        Assert.NotNull(fact);
        Assert.Contains("guia encapuzado", fact!);
    }
}
