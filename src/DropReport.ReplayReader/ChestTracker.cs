namespace DropReport.Replay;

/// <summary>One chest search (or break) by a pawn. Kind: opened or broken. Late: the chest was already searched the first
/// time the replay showed it (searched out of view, e.g. a teammate far away), so T is when it came into view.</summary>
public sealed record SearchEvent(float T, uint Pawn, uint? Guid, string Chest, string Kind, bool Late = false, string ChestId = null);

/// <summary>
/// Turns chest replication updates into search EVENTS, per chest (audit 28 Nov 2026, 156 season-43 replays):
/// <list type="bullet">
/// <item>A chest is keyed by its own permanent name (level actors have one), not by the replay's object id: a chest that
/// leaves view and comes back gets a NEW id, and keying by id made re-sighted chests look "already searched" (they were
/// skipped as carried, which happened to be right) and hid real re-opens.</item>
/// <item>A search is credited when the chest shows searched or destroyed with X as its searcher, once; the searcher is
/// stamped when a search STARTS, so a started-then-cancelled search (or a mass stamp with no search) is no longer counted.</item>
/// <item>After the chest resets (refill), the same searcher is credited again only with evidence of a new search: its id
/// re-sent, or the search-animation counter going up. (A refilled chest destroyed later by an unknown hand is not theirs.)</item>
/// <item>A chest first seen already searched, never credited before, is credited once as Late.</item>
/// <item>Broken = destroyed without being searched (at the credit, or within 1 s after it).</item>
/// </list>
/// </summary>
public sealed class ChestTracker
{
    private sealed class State { public uint Searcher; public bool Done, Credited, Reset, Searched, Destroyed; public uint Anim; public int LastEvent = -1; }
    private readonly Dictionary<string, State> _chests = new();
    private readonly HashSet<uint> _seenChannel = new();
    public List<SearchEvent> Events { get; } = new();

    /// <summary>A channel index was reused for a different actor (or reopened): its next update is a first sighting.</summary>
    public void Reset(uint channel) => _seenChannel.Remove(channel);

    /// <param name="pawn">SearchingPawn as sent in this update: null = not in this update (unchanged), 0 = cleared.</param>
    /// <param name="searchedSent">bAlreadySearched / bDestroyed / SearchAnimationCount as sent: null = not in this update (unchanged).</param>
    public void Update(uint channel, uint? guid, string chestId, string chestType, uint? pawn, uint? animSent, bool? destroyedSent, bool? searchedSent, float t)
    {
        var key = chestId ?? (guid is uint g ? $"#{g}" : $"ch{channel}");
        var firstOfChannel = _seenChannel.Add(channel);
        var known = _chests.TryGetValue(key, out var s);
        if (!known) _chests[key] = s = new State();
        if (firstOfChannel)
        {
            // a (re)opened channel starts from the actor's defaults: whatever isn't sent is false/0
            searchedSent ??= false; destroyedSent ??= false;
        }
        var alreadySearched = s.Searched = searchedSent ?? s.Searched;
        var destroyed = s.Destroyed = destroyedSent ?? s.Destroyed;
        var animCount = animSent ?? s.Anim;

        var resent = false;
        if (pawn is uint p)
        {
            if (p != s.Searcher) { s.Credited = false; s.Reset = false; }
            if (p != 0) resent = true;
            s.Searcher = p;
        }
        var doneNow = alreadySearched || destroyed;
        if (!doneNow && s.Done) { s.Done = false; s.Credited = false; s.Reset = true; }

        var evidence = !s.Reset || resent || animCount > s.Anim;
        if (doneNow && !s.Credited && s.Searcher != 0 && evidence)
        {
            var late = firstOfChannel && !known;
            Events.Add(new SearchEvent(t, s.Searcher, guid, chestType, destroyed && !alreadySearched ? "broken" : "opened", late, chestId));
            s.LastEvent = Events.Count - 1; s.Credited = true; s.Reset = false;
        }
        else if (destroyed && !alreadySearched && s.LastEvent >= 0 && Events[s.LastEvent].Kind == "opened" && t - Events[s.LastEvent].T < 1.0f
                 && Events[s.LastEvent].Pawn == s.Searcher)
            Events[s.LastEvent] = Events[s.LastEvent] with { Kind = "broken" };

        s.Done = doneNow; s.Anim = animCount;
    }
}
