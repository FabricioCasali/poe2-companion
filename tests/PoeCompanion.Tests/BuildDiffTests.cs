using PoeCompanion.Service.Account;
using PoeCompanion.Service.Narration;

namespace PoeCompanion.Tests;

/// <summary>
/// The build diff turns two snapshots into diegetic "learning arts" cues — and stays silent on the
/// very first snapshot so a restart never narrates the whole build as newly learned.
/// </summary>
public class BuildDiffTests
{
    private static BuildSnapshot Snap(
        int level = 50, string cls = "Mercenary2", int passives = 40, int spec = 4,
        Dictionary<string, List<string>>? skills = null,
        Dictionary<string, string>? equip = null,
        List<string>? quests = null) =>
        new(level, cls, passives, spec,
            skills ?? new Dictionary<string, List<string>>(),
            equip ?? new Dictionary<string, string>(),
            new Dictionary<string, List<string>>(),
            quests ?? new List<string>(),
            DateTime.UtcNow);

    [Fact]
    public void FirstSnapshot_NarratesNothing()
    {
        Assert.False(BuildDiff.Summarize(null, Snap()).Any);
    }

    [Fact]
    public void NewActiveSkill_IsLearnedArt()
    {
        var a = Snap(skills: new() { ["Crossbow Shot"] = new() });
        var b = Snap(skills: new() { ["Crossbow Shot"] = new(), ["Flash Grenade"] = new() });
        var cues = BuildDiff.Summarize(a, b).Cues;
        Assert.Contains(cues, c => c.Contains("aprendeu a arte de Flash Grenade"));
    }

    [Fact]
    public void NewSupportOnSkill_IsRefinedTechnique()
    {
        var a = Snap(skills: new() { ["Crossbow Shot"] = new() });
        var b = Snap(skills: new() { ["Crossbow Shot"] = new() { "Fire Infusion" } });
        var cues = BuildDiff.Summarize(a, b).Cues;
        Assert.Contains(cues, c => c.Contains("refinou") && c.Contains("Crossbow Shot") && c.Contains("Fire Infusion"));
    }

    [Fact]
    public void Ascension_And_Quest_AreFeats_Mastery_And_Weapon_AreCues()
    {
        // Ascensão = o 1º ponto de especialização (0 → N), não crescer de 4 → 6.
        var a = Snap(passives: 40, spec: 0, equip: new() { ["Weapon"] = "Old Bow" }, quests: new() { "q1" });
        var b = Snap(passives: 43, spec: 6, equip: new() { ["Weapon"] = "Twin Crossbow" }, quests: new() { "q1", "q2" });
        var ch = BuildDiff.Summarize(a, b);
        Assert.Contains(ch.Cues, c => c.Contains("maestria"));
        Assert.Contains(ch.Cues, c => c.Contains("empunhou uma nova arma") && c.Contains("Twin Crossbow"));
        Assert.Contains(ch.Feats, f => f.Contains("chamado"));       // ascensão = feat
        Assert.Contains(ch.Feats, f => f.Contains("provação"));      // quest genérica = feat
    }

    [Fact]
    public void ExtraAscendancyPoints_DoNotRefireTheFeat()
    {
        // Já ascendido (spec 4), aloca mais pontos (→ 6) sem trocar de classe: NÃO é um marco novo.
        var a = Snap(spec: 4);
        var b = Snap(spec: 6);
        var ch = BuildDiff.Summarize(a, b);
        Assert.DoesNotContain(ch.Feats, f => f.Contains("chamado"));
    }

    [Fact]
    public void AscendancyClassChange_IsFeat()
    {
        // Escolher a classe ascendente (ClassRaw muda) dispara o marco uma vez.
        var a = Snap(cls: "Mercenary");
        var b = Snap(cls: "Witchhunter");
        var ch = BuildDiff.Summarize(a, b);
        Assert.Contains(ch.Feats, f => f.Contains("chamado"));
    }

    [Fact]
    public void NewQuest_IsNamed_WhenResolverMaps()
    {
        var a = Snap(quests: new() { "q1" });
        var b = Snap(quests: new() { "q1", "q_geonor" });
        var ch = BuildDiff.Summarize(a, b, q => q == "q_geonor" ? "derrotou Count Geonor" : null);
        Assert.Contains(ch.Feats, f => f.Contains("derrotou Count Geonor"));
    }

    [Fact]
    public void NoChange_NarratesNothing()
    {
        var a = Snap(skills: new() { ["Crossbow Shot"] = new() { "Fire Infusion" } });
        var b = Snap(skills: new() { ["Crossbow Shot"] = new() { "Fire Infusion" } });
        Assert.False(BuildDiff.Summarize(a, b).Any);
    }
}
