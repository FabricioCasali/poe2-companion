using PoeCompanion.Service.Logging;

namespace PoeCompanion.Service;

/// <summary>The player's own character, detected from the log.</summary>
public sealed record DetectedCharacter(string Name, string Class, DateTime Ts);

/// <summary>
/// Detects which character the player is on, from the Client.txt event stream.
///
/// The log has no "current character" record (PoE2 keeps that server-side), but it
/// leaks the name through two events the parser already produces:
///   • <c>level_up</c> — carries <c>char</c> + <c>cls</c>. Only the player's OWN
///     character logs level-ups, so these are unambiguous "mine" signals.
///   • <c>death</c> — carries <c>char</c>, but party members' deaths log too. We only
///     trust a death whose name we've already seen level up (∈ <see cref="_knownMine"/>).
///
/// <see cref="Current"/> is the most recent such signal. It can go stale (a maxed
/// character that doesn't level or die emits nothing this session), so callers should
/// treat it as a best guess and allow an override. Not thread-safe on its own — guarded
/// by <see cref="GameState"/>, matching <see cref="LoreGate"/>/<see cref="Chronicle"/>.
/// </summary>
public sealed class CharacterTracker
{
    // char name -> class, learned from level-up lines (the player's own characters).
    private readonly Dictionary<string, string> _knownMine = new();

    /// <summary>The player's current character, or null if none seen yet.</summary>
    public DetectedCharacter? Current { get; private set; }

    public void Feed(LogEvent ev)
    {
        switch (ev.Kind)
        {
            case "level_up":
            {
                var name = ev.GetString("char");
                if (string.IsNullOrEmpty(name)) return;
                var cls = ev.GetString("cls") ?? _knownMine.GetValueOrDefault(name) ?? "";
                _knownMine[name] = cls;
                Current = new DetectedCharacter(name, cls, ev.Ts);
                break;
            }
            case "death":
            {
                var name = ev.GetString("char");
                // A death only identifies the player if we've seen this name level up —
                // otherwise it's likely a party member.
                if (!string.IsNullOrEmpty(name) && _knownMine.TryGetValue(name, out var cls))
                    Current = new DetectedCharacter(name, cls, ev.Ts);
                break;
            }
        }
    }
}
