using PoeCompanion.Service;
using PoeCompanion.Service.Logging;

namespace PoeCompanion.Tests;

/// <summary>
/// The tracker turns the log's level-up / death events into "who is the player on".
/// Level-ups are trusted outright (only your own char logs them); deaths only count
/// when the name has been seen leveling (else it's likely a party member).
/// </summary>
public class CharacterTrackerTests
{
    private static readonly DateTime T0 = new(2026, 1, 1, 10, 0, 0);

    private static LogEvent LevelUp(string ch, string cls, int lvl, int minute) =>
        new("level_up", T0.AddMinutes(minute), "",
            new Dictionary<string, object?> { ["char"] = ch, ["cls"] = cls, ["level"] = lvl }, "s");

    private static LogEvent Death(string ch, int minute) =>
        new("death", T0.AddMinutes(minute), "", new Dictionary<string, object?> { ["char"] = ch }, "s");

    [Fact]
    public void LevelUp_SetsCurrentWithNameAndClass()
    {
        var t = new CharacterTracker();
        t.Feed(LevelUp("Pocavoia", "Witchhunter", 17, 0));

        Assert.NotNull(t.Current);
        Assert.Equal("Pocavoia", t.Current!.Name);
        Assert.Equal("Witchhunter", t.Current.Class);
    }

    [Fact]
    public void Death_OfUnknownName_IsIgnored()
    {
        var t = new CharacterTracker();
        // SkaraLee never leveled up here → a death for it is a party member, not the player.
        t.Feed(Death("SkaraLee", 0));

        Assert.Null(t.Current);
    }

    [Fact]
    public void Death_OfKnownChar_UpdatesCurrent()
    {
        var t = new CharacterTracker();
        t.Feed(LevelUp("Pocavoia", "Witchhunter", 17, 0));
        t.Feed(Death("Pocavoia", 5));

        Assert.Equal("Pocavoia", t.Current!.Name);
        Assert.Equal("Witchhunter", t.Current.Class);        // class carried from the level-up
        Assert.Equal(T0.AddMinutes(5), t.Current.Ts);        // timestamp advanced to the death
    }

    [Fact]
    public void PartyDeath_DoesNotStealCurrentFromRealChar()
    {
        var t = new CharacterTracker();
        t.Feed(LevelUp("Pocavoia", "Witchhunter", 17, 0));
        t.Feed(Death("SkaraLee", 3));   // a party member dies

        Assert.Equal("Pocavoia", t.Current!.Name);   // still the player's char
    }

    [Fact]
    public void MostRecentSignal_Wins_AcrossAltCharacters()
    {
        var t = new CharacterTracker();
        t.Feed(LevelUp("Pocavoia", "Witchhunter", 17, 0));
        t.Feed(LevelUp("Bahiue", "Monk", 8, 10));   // switched to an alt later

        Assert.Equal("Bahiue", t.Current!.Name);
        Assert.Equal("Monk", t.Current.Class);
    }
}
