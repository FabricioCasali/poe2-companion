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
    public void Ascension_Mastery_And_Weapon_AreClassified()
    {
        // Ascensão = o 1º ponto de especialização (0 → N), não crescer de 4 → 6.
        var a = Snap(passives: 40, spec: 0, equip: new() { ["Weapon"] = "Old Bow" });
        var b = Snap(passives: 43, spec: 6, equip: new() { ["Weapon"] = "Twin Crossbow" });
        var ch = BuildDiff.Summarize(a, b);
        Assert.Contains(ch.Cues, c => c.Contains("maestria"));
        Assert.Contains(ch.Cues, c => c.Contains("empunhou uma nova arma") && c.Contains("Twin Crossbow"));
        Assert.True(ch.Ascension);
    }

    [Fact]
    public void NewlyCompletedQuests_AreDiffed_AgainstPrevious()
    {
        // Resolver falso: "q1" presente → 1 quest concluída; "q1"+"q2" → 2.
        IReadOnlyList<CompletedQuest> Fake(IReadOnlyList<string> qs)
        {
            var list = new List<CompletedQuest>();
            if (qs.Contains("q1")) list.Add(new CompletedQuest(1, "Ato 1", "Clearfell", "Beira"));
            if (qs.Contains("q2")) list.Add(new CompletedQuest(3, "Ato 3", "Azak Bog", "Ignagduk"));
            return list;
        }
        var a = Snap(quests: new() { "q1" });
        var b = Snap(quests: new() { "q1", "q2" });
        var ch = BuildDiff.Summarize(a, b, Fake);
        // Só a NOVA (Ignagduk) — Beira já estava concluída antes.
        Assert.Single(ch.Quests);
        Assert.Equal("Ignagduk", ch.Quests[0].Info);
    }

    [Fact]
    public void ExtraAscendancyPoints_DoNotRefireAscension()
    {
        // Já ascendido (spec 4), aloca mais pontos (→ 6) sem trocar de classe: NÃO é um marco novo.
        var ch = BuildDiff.Summarize(Snap(spec: 4), Snap(spec: 6));
        Assert.False(ch.Ascension);
    }

    [Fact]
    public void AscendancyClassChange_IsAscension()
    {
        // Escolher a classe ascendente (ClassRaw muda) dispara o marco uma vez.
        var ch = BuildDiff.Summarize(Snap(cls: "Mercenary"), Snap(cls: "Witchhunter"));
        Assert.True(ch.Ascension);
    }

    [Fact]
    public void BrokenBossFacesCounter_CountsBossKills_NotRewards()
    {
        // O contador agregado sobe de 58 → 60: 2 quedas de chefe, e NÃO uma "recompensa" nova.
        var a = Snap(quests: new() { "58 [BrokenFace|Broken Boss Faces]" });
        var b = Snap(quests: new() { "60 [BrokenFace|Broken Boss Faces]" });
        var ch = BuildDiff.Summarize(a, b);
        Assert.Equal(2, ch.BossKills);
        Assert.Empty(ch.Quests); // o contador não vira quest (sem resolver, aliás)
    }

    [Fact]
    public void DeMark_StripsApiMarkup()
    {
        Assert.Equal("+100 to Spirit", BuildDiff.DeMark("+100 to [Spirit|Spirit]"));
        Assert.Equal("+5% to all Elemental Resistances", BuildDiff.DeMark("+5% to all [ElementalDamage|Elemental] [Resistances]"));
        Assert.Equal("5% increased maximum Life", BuildDiff.DeMark("5% increased maximum Life"));
    }

    [Fact]
    public void NoChange_NarratesNothing()
    {
        var a = Snap(skills: new() { ["Crossbow Shot"] = new() { "Fire Infusion" } });
        var b = Snap(skills: new() { ["Crossbow Shot"] = new() { "Fire Infusion" } });
        Assert.False(BuildDiff.Summarize(a, b).Any);
    }
}
