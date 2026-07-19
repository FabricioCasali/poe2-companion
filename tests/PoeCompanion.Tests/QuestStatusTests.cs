using PoeCompanion.Service.Narration;

namespace PoeCompanion.Tests;

/// <summary>
/// QuestStatus porta a decomposição do PoB: transforma o quest_stats CUMULATIVO da API (recompensas
/// somadas, com markup [id|label], + o contador de chefes) de volta nas quests concluídas.
/// </summary>
public class QuestStatusTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(), "poe2-quests-tests", Guid.NewGuid().ToString("N") + ".json");

    public QuestStatusTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, """
        {
          "quests": [
            { "act": 1, "label": "Ato 1", "area": "Clearfell", "info": "Beira", "stat": "+10% to Cold Resistance" },
            { "act": 1, "label": "Ato 1", "area": "Freythorn", "info": "King In The Mists", "stat": "+30 to Spirit" },
            { "act": 3, "label": "Ato 3", "area": "Azak Bog", "info": "Ignagduk", "stat": "+30 to Spirit" },
            { "act": 5, "label": "Interlúdio 3", "area": "Kriar Village", "info": "Lythara", "stat": "+40 to Spirit" },
            { "act": 3, "label": "Ato 3", "area": "Venom Crypts", "info": "Venom Draught",
              "options": ["25% increased Stun Threshold", "25% increased Mana Regeneration Rate"] },
            { "act": 2, "label": "Ato 2", "area": "Valley of the Titans", "info": "Medallion",
              "options": ["30% increased Charm Charges Gained\n\t+1 Charm Slot"] }
          ]
        }
        """);
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch { }
    }

    private QuestStatus Q() => new(_path);

    [Fact]
    public void SpiritTotal100_ResolvesAllThreeSpiritQuests()
    {
        // A API dá o total cumulativo "+100 to Spirit" (30+30+40) — a desambiguação resolve as 3.
        var done = Q().Completed(new[] { "+100 to [Spirit|Spirit]" });
        var infos = done.Select(d => d.Info).ToHashSet();
        Assert.Contains("King In The Mists", infos);
        Assert.Contains("Ignagduk", infos);
        Assert.Contains("Lythara", infos);
    }

    [Fact]
    public void SpiritTotal30_ResolvesOnlyOne()
    {
        var done = Q().Completed(new[] { "+30 to [Spirit|Spirit]" });
        Assert.Single(done, d => d.Info == "King In The Mists");
        Assert.DoesNotContain(done, d => d.Info == "Lythara");
    }

    [Fact]
    public void DistinctiveOption_MatchesItsQuest()
    {
        var done = Q().Completed(new[] { "25% increased Mana Regeneration Rate" });
        Assert.Contains(done, d => d.Info == "Venom Draught");
    }

    [Fact]
    public void MultiLineOption_RequiresAllLines()
    {
        // A opção do Medallion pede as DUAS linhas; só o slot não basta.
        Assert.DoesNotContain(Q().Completed(new[] { "+1 Charm Slot" }), d => d.Info == "Medallion");
        var both = Q().Completed(new[] { "30% increased Charm Charges gained", "+1 Charm Slot" });
        Assert.Contains(both, d => d.Info == "Medallion");
    }

    [Fact]
    public void BossCounterAndMarkup_AreHandled()
    {
        // O contador de chefes é ignorado; o markup [id|label] é des-marcado antes de casar.
        var done = Q().Completed(new[] { "59 [BrokenFace|Broken Boss Faces]", "+10% to [Resistances|Cold Resistance]" });
        Assert.Contains(done, d => d.Info == "Beira");
    }

    [Fact]
    public void NothingCompleted_WhenNoMatchingStats()
    {
        Assert.Empty(Q().Completed(new[] { "+13% to Chaos Resistance" }));
        Assert.Empty(Q().Completed(Array.Empty<string>()));
    }
}
