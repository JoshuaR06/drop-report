// Drop Report command line: analyze replays without the app (debugging, batch runs).
//   dropreport analyze <replay file or folder> [--out <dir>] [--names <itemnames.json>] [--max N]
using System.Diagnostics;
using System.Text.Json;
using DropReport;
using DropReport.Analysis;

var dataRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DropReport");
if (args.Length >= 1 && args[0] == "gamedata")
{
    // builds the real-name item table from the installed game (downloads the key/mappings/Oodle if not cached)
    var game = DropReport.GameData.GameInstall.Find();
    if (game == null) { Console.WriteLine("Fortnite install not found"); return 1; }
    Console.WriteLine($"game: {game.Folder} {game.Build}");
    var b = new DropReport.GameData.GameDataBuilder(Path.Combine(dataRoot, "gamedata"));
    var n = await b.BuildAsync(game, new Progress<string>(Console.WriteLine));
    Console.WriteLine($"{n} items -> {b.ItemTablePath}");
    return 0;
}
if (args.Length >= 2 && args[0] == "mapinfo")
{
    var rep = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).ReadReplay(args[1]);
    var md = rep.MapData;
    Console.WriteLine($"map info: {rep.GameData?.MapInfo}  playlist {rep.GameData?.CurrentPlaylist}");
    Console.WriteLine($"levels: {string.Join(", ", rep.GameData?.AdditionalPlaylistLevels ?? Array.Empty<string>())}");
    Console.WriteLine($"grid start {md?.WorldGridStart?.X},{md?.WorldGridStart?.Y}  end {md?.WorldGridEnd?.X},{md?.WorldGridEnd?.Y}  spacing {md?.WorldGridSpacing?.X},{md?.WorldGridSpacing?.Y}  total {md?.WorldGridTotalSize?.X},{md?.WorldGridTotalSize?.Y}");
    return 0;
}
if (args.Length >= 2 && args[0] == "players")
{
    // name fields per player (debugging names, bots, anonymous/streamer mode)
    var rep = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance).ReadReplay(args[1]);
    foreach (var p in rep.PlayerData.OrderBy(p => p.IsBot).ThenBy(p => p.TeamIndex))
        Console.WriteLine($"bot={p.IsBot,-5} team={p.TeamIndex,-3} name='{p.PlayerName}' anon={p.IsUsingAnonymousMode} streamer={p.IsUsingStreamerMode} " +
                          $"streamerName='{p.StreamerModeName}' override='{p.PlayerNameCustomOverride}' platform={p.Platform} botId={(p.BotId != null ? "yes" : "")} owner={p.IsReplayOwner}");
    return 0;
}
if (args.Length >= 3 && args[0] == "refills")
{
    // research: how long after a search a chest resets (refills): refills <folder> <since>
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    var all = new List<(string cls, float delay, float at)>();
    var gaps = new List<(string cls, float gap, bool reset)>();
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { CollectPaths = true };
        try { r.ReadReplay(f); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); continue; }
        all.AddRange(r.Resets.Select(x => (x.Class, x.ResetAt - x.SearchedAt, x.SearchedAt)));
        foreach (var g in r.Chests.Events.Where(e => e.Guid != null).GroupBy(e => e.Guid))
        {
            var ev = g.OrderBy(e => e.T).ToList();
            for (var i = 1; i < ev.Count; i++)
            {
                var gap = ev[i].T - ev[i - 1].T;
                // only count a re-search after a reset was seen in between (a real refill, not one search seen twice)
                var resetBetween = r.Resets.Any(x => x.Chest == g.Key && x.ResetAt > ev[i - 1].T && x.ResetAt <= ev[i].T);
                gaps.Add((DropReport.Rules.ChestLabel(ev[i].Chest), gap, resetBetween));
            }
        }
        Console.Error.Write(".");
    }
    Console.WriteLine($"\n{rs.Count} replays, {all.Count} chest resets seen (finished search -> searcher cleared)");
    Console.WriteLine("--- search -> next search of the same chest (a refill opened), shortest first:");
    foreach (var g2 in gaps.Where(x => x.reset).GroupBy(x => x.cls).OrderByDescending(g2 => g2.Count()))
    {
        var d = g2.Select(x => x.gap).OrderBy(x => x).ToList();
        Console.WriteLine($"{g2.Key,-22} n={d.Count,4}  shortest: {string.Join(", ", d.Take(12).Select(x => x.ToString("0")))}s   median {d[d.Count / 2]:0}s");
    }
    Console.WriteLine($"re-searches with no reset seen between: {gaps.Count(x => !x.reset)} (gaps: {string.Join(", ", gaps.Where(x => !x.reset).Select(x => x.gap).OrderBy(x => x).Take(10).Select(x => x.ToString("0.0")))}...)");
    Console.WriteLine("--- reset delays (search finished -> chest reset; upper bounds):");
    foreach (var g in all.GroupBy(x => x.cls).OrderByDescending(g => g.Count()))
    {
        var d = g.Select(x => x.delay).OrderBy(x => x).ToList();
        float P(double q) => d[(int)Math.Min(d.Count - 1, Math.Floor(q * d.Count))];
        Console.WriteLine($"{g.Key,-24} n={d.Count,5}  min {d[0],6:0.0}s  p10 {P(0.10),6:0.0}  p25 {P(0.25),6:0.0}  median {P(0.5),6:0.0}  p75 {P(0.75),6:0.0}  max {d[^1],7:0.0}");
        // histogram in 15 s buckets up to 5 minutes
        var hist = d.Where(x => x < 300).GroupBy(x => (int)(x / 15) * 15).OrderBy(b => b.Key).Select(b => $"{b.Key}-{b.Key + 15}s:{b.Count()}");
        Console.WriteLine("     " + string.Join("  ", hist));
    }
    return 0;
}
if (args.Length >= 3 && args[0] == "chest-looks")
{
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    var dist = new Dictionary<string, Dictionary<string, int>>();
    var flagged = new List<string>();
    var tierRows = new List<string>(); int tierBefore = 0, tierAfter = 0, tierNever = 0, ownTier = 0; var ownRows = new List<string>();
    int chests = 0;
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { CollectPaths = true };
        try { r.ReadReplay(f); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); continue; }
        foreach (var (g, look) in r.ChestLooks)
        {
            chests++;
            foreach (var k in new[] { "mesh", "searchedMesh", "altMesh", "lootTier", "upgrade" })
            {
                var key = $"{look["class"]}.{k}";
                var v = look.GetValueOrDefault(k) ?? "(never sent)";
                v = v.Contains('/') ? v[(v.LastIndexOf('/') + 1)..] : v;
                (dist.TryGetValue(key, out var dd) ? dd : dist[key] = new())[v] = dd?.GetValueOrDefault(v) + 1 ?? 1;
            }
        }
        foreach (var (g, look) in r.ChestLooks.Where(x => x.Value.GetValueOrDefault("lootTier") == "2" && x.Value["class"] is "TrackedChest" or "AlwaysSpawnNormalChest" or "BuriedChest"))
        {
            var at = float.Parse(look["lootTierAt"]);
            var first = r.Chests.Events.Where(e => e.Guid == g && e.Kind != "carried").OrderBy(e => e.T).FirstOrDefault();
            var mineP = r.PawnGuidToState.Where(kv => kv.Value == r.RecorderState).Select(kv => kv.Key).ToHashSet();
            r.StateTeam.TryGetValue(r.RecorderState ?? 0, out var myT);
            string WhoP(uint pw) => mineP.Contains(pw) ? "me" : r.PawnGuidToState.TryGetValue(pw, out var st) && st is uint s2 && r.StateTeam.TryGetValue(s2, out var tm) && tm == myT ? "teammate" : "other";
            if (first != null && WhoP(first.Pawn) != "other")
            {
                ownTier++;
                var revealNear = r.PrizeUpdates.Any(x => Math.Abs(x.T - first.T) <= 3);
                ownRows.Add($"{Path.GetFileNameWithoutExtension(f)[14..]} chest {g}: {WhoP(first.Pawn)} {first.Kind} at {first.T:0.0}s (tier known {at:0.0}s) -> reveal: {(revealNear ? "YES" : "no")}");
            }
            if (first == null) tierNever++; else if (at < first.T - 0.5f) tierBefore++; else tierAfter++;
            tierRows.Add($"{Path.GetFileNameWithoutExtension(f)[14..]} chest {g} seen {look["firstSeen"]}s tier@{at:0.0}s first search {(first == null ? "none" : $"{first.T:0.0}s ({first.Kind})")}");
        }
        // the chest searched/broken closest to each treasure reveal
        foreach (var rv in r.PrizeUpdates.GroupBy(x => x.Actor))
        {
            var t0 = rv.Min(x => x.T);
            var near = r.Chests.Events.Where(e => e.Guid != null && Math.Abs(e.T - t0) <= 2).OrderBy(e => Math.Abs(e.T - t0)).FirstOrDefault();
            if (near?.Guid is uint ng && r.ChestLooks.TryGetValue(ng, out var lk))
                flagged.Add($"{Path.GetFileNameWithoutExtension(f)} reveal {t0:0.0}s <- chest {ng} {near.Kind}: " + string.Join("  ", lk.Select(kv => $"{kv.Key}={(kv.Value.Contains('/') ? kv.Value[(kv.Value.LastIndexOf('/') + 1)..] : kv.Value)}")));
        }
        Console.Error.Write(".");
    }
    Console.WriteLine($"\n{rs.Count} replays, {chests} chests seen");
    foreach (var kv in dist.OrderBy(k => k.Key))
    {
        Console.WriteLine($"{kv.Key}:");
        foreach (var v in kv.Value.OrderByDescending(x => x.Value).Take(12)) Console.WriteLine($"   {v.Value,6}  {v.Key}");
    }
    Console.WriteLine("--- loot tier 2 on regular chests: when it arrived vs the first search");
    foreach (var s in tierRows.Take(40)) Console.WriteLine("  " + s);
    Console.WriteLine($"  summary: {tierRows.Count} chests; tier known before any search: {tierBefore}; at/after a search: {tierAfter}; never searched: {tierNever}");
    Console.WriteLine($"--- tier-2 chests opened or broken by you or your team: {ownTier}");
    foreach (var s in ownRows) Console.WriteLine("  " + s);
    Console.WriteLine("--- the chest at each treasure reveal:");
    foreach (var s in flagged) Console.WriteLine("  " + s);
    return 0;
}
if (args.Length >= 1 && args[0] == "base-container")
{
    foreach (var pr in typeof(FortniteReplayReader.Models.NetFieldExports.Items.BaseContainer).GetProperties())
    {
        var at = pr.GetCustomAttributes(true).FirstOrDefault(a => a.GetType().Name == "NetFieldExportAttribute");
        Console.WriteLine($"{pr.Name,-32} {pr.PropertyType.Name,-20} {(at == null ? "" : string.Join(" ", at.GetType().GetProperties().Select(x => $"{x.Name}={x.GetValue(at)}")))}");
    }
    return 0;
}
if (args.Length >= 4 && args[0] == "fields")
{
    // research: the replicated fields of every networked class matching a regex: fields <folder> <since> <regex>
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).Take(5).ToList();
    var all = new Dictionary<string, HashSet<string>>();
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance)
            { CollectPaths = true, GroupFilter = new System.Text.RegularExpressions.Regex(args[3], System.Text.RegularExpressions.RegexOptions.IgnoreCase) };
        try { r.ReadReplay(f); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); continue; }
        foreach (var g in r.GroupFields) { var s = all.TryGetValue(g.Key, out var x) ? x : all[g.Key] = new(); s.UnionWith(g.Value); }
    }
    foreach (var kv in all.OrderBy(k => k.Key)) Console.WriteLine($"{kv.Key}\n    {string.Join(", ", kv.Value.OrderBy(x => x))}");
    return 0;
}
if (args.Length >= 3 && args[0] == "gizmos")
{
    // research: every gizmo the replay owner held (granted gizmos never show as pickups), where it came from,
    // and the owner's chest searches just before: gizmos <folder> <since>
    var gz = new System.Text.RegularExpressions.Regex(@"(?i)gizmo|SmugglerExtractionKey|RelicExtractor|RelicFinder|LuckyLocator|FlameCeleb|ExtractionSiteBooster");
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    int found = 0;
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { CollectPaths = true };
        try { r.ReadReplay(f); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); continue; }
        var mine = r.PawnGuidToState.Where(kv => kv.Value == r.RecorderState).Select(kv => kv.Key).ToHashSet();
        r.StateTeam.TryGetValue(r.RecorderState ?? 0, out var myTeam);
        string Team(uint pawn) => mine.Contains(pawn) ? "me" : r.PawnGuidToState.TryGetValue(pawn, out var st) && st is uint s && r.StateTeam.TryGetValue(s, out var tm) && tm == myTeam ? "teammate" : null;
        var held = r.PawnWeapons.Where(kv => mine.Contains(kv.Key)).SelectMany(kv => kv.Value)
            .Select(w => (w.t, w.weapon, cls: r.ActorClass.GetValueOrDefault(w.weapon) ?? r.AllPaths.GetValueOrDefault(w.weapon) ?? "?"))
            .Where(w => gz.IsMatch(w.cls)).GroupBy(w => w.weapon).Select(g => g.OrderBy(x => x.t).First()).OrderBy(w => w.t).ToList();
        var picked = r.AllPickups.Where(pk => pk.PickupTarget is uint pt && mine.Contains(pt) && pk.Item != null && gz.IsMatch(pk.Item)).ToList();
        if (held.Count == 0 && picked.Count == 0) continue;
        found++;
        Console.WriteLine($"\n## {Path.GetFileNameWithoutExtension(f)}");
        foreach (var pk in picked) Console.WriteLine($"   picked up {pk.Item} at {pk.PickedAt:0.0}s{(pk.Tossed ? " (tossed)" : "")}");
        foreach (var h in held)
        {
            var fromPickup = picked.Any(pk => pk.PickedAt <= h.t + 1);
            Console.WriteLine($"   held {h.cls.Split('/').Last()} first at {h.t:0.0}s  -> {(fromPickup ? "after a pickup" : "NOT picked up: granted")}");
            foreach (var e in r.Chests.Events.Where(e => Team(e.Pawn) != null && e.Kind != "carried" && e.T <= h.t && e.T >= h.t - 240).OrderByDescending(e => e.T).Take(8))
                Console.WriteLine($"        {Team(e.Pawn),-8} {DropReport.Rules.ChestLabel(e.Chest),-22} {e.Kind,-7} at {e.T,6:0.0}s ({h.t - e.T,5:0.0}s earlier)");
        }
        var rev = r.PrizeUpdates.Select(x => x.Actor).Distinct().Count();
        if (rev > 0) Console.WriteLine($"   treasure reveals in this match: {rev}");
    }
    Console.WriteLine($"\n{found} of {rs.Count} matches with a gizmo");
    return 0;
}
if (args.Length >= 4 && args[0] == "paths-near")
{
    // research: every asset path first referenced within a window around a moment: paths-near <replay> <seconds> <window> [regex]
    var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { CollectPaths = true };
    r.ReadReplay(args[1]);
    var at = double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture); var w = double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture);
    var rxn = args.Length >= 5 ? new System.Text.RegularExpressions.Regex(args[4], System.Text.RegularExpressions.RegexOptions.IgnoreCase) : null;
    foreach (var kv in r.PathFirstSeen.Where(kv => Math.Abs(kv.Value - at) <= w && (rxn == null || rxn.IsMatch(kv.Key))).OrderBy(kv => kv.Value))
        Console.WriteLine($"{kv.Value,7:0.0}s  {kv.Key}");
    return 0;
}
if (args.Length >= 3 && args[0] == "prize-moments")
{
    // research: when the replay owner earned a treasure (Fortnite references its prize handler ability,
    // GA_TreasureHandler_*, when a prize is granted), and every chest search or break in the 30 s before: prize-moments <folder> <since>
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { CollectPaths = true };
        try { r.ReadReplay(f); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); continue; }
        var handlers = r.PathFirstSeen.Where(kv => kv.Key.Contains("/PrizeHandlers/", StringComparison.OrdinalIgnoreCase)).ToList();
        if (handlers.Count == 0) continue;
        var mine = r.PawnGuidToState.Where(kv => kv.Value == r.RecorderState).Select(kv => kv.Key).ToHashSet();
        r.StateTeam.TryGetValue(r.RecorderState ?? 0, out var myTeam);
        string Who(uint pawn) => mine.Contains(pawn) ? "me" : r.PawnGuidToState.TryGetValue(pawn, out var st) && st is uint s && r.StateTeam.TryGetValue(s, out var tm) && tm == myTeam ? "teammate" : "other";
        var reveals = r.PrizeUpdates.GroupBy(x => x.Actor).Select(g => g.Min(x => x.T)).ToList();
        foreach (var (path, t) in handlers)
        {
            Console.WriteLine($"\n## {Path.GetFileNameWithoutExtension(f)}  {path.Split('/').Last()} first at {t:0.0}s{(reveals.Count > 0 ? $"  (gold chest at {string.Join(", ", reveals.Select(x => $"{x:0.0}s"))})" : "")}");
            var near = r.Chests.Events.Where(e => e.Kind != "carried" && e.T <= t + 1 && e.T >= t - 30).OrderByDescending(e => e.T).ToList();
            if (near.Count == 0) Console.WriteLine("     no chest searched or broken in the 30 s before (in view of the replay)");
            foreach (var e in near.Take(10))
                Console.WriteLine($"     {Who(e.Pawn),-8} {DropReport.Rules.ChestLabel(e.Chest),-24} {e.Kind,-7} at {e.T,6:0.0}s ({t - e.T,5:0.0}s before)");
        }
    }
    return 0;
}
if (args.Length >= 3 && args[0] == "recount")
{
    // research: count searches per CHEST (its permanent name; the replay id changes when a chest comes back into view):
    // one credit when a chest becomes searched/destroyed with X as searcher, again only after the chest was reset (refill).
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    var T = new Dictionary<string, int>(); void Add(string k, int n) => T[k] = T.GetValueOrDefault(k) + n;
    Console.WriteLine("replay                 me old->new  team old->new | me: late-new refill dropped-unfinished dbl-old | team: late-new");
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { AuditChests = true };
        try { r.ReadReplay(f); } catch { continue; }
        var myPawns = r.PawnGuidToState.Where(kv => kv.Value == r.RecorderState).Select(kv => kv.Key).ToHashSet();
        r.StateTeam.TryGetValue(r.RecorderState ?? 0, out var myTeam);
        int Role(uint pawn) => myPawns.Contains(pawn) ? 0
            : r.PawnGuidToState.TryGetValue(pawn, out var st) && st != null && r.StateTeam.TryGetValue(st.Value, out var tm) && tm == myTeam ? 1 : 2;
        var bus = myPawns.Select(p => r.BusJumpAt.TryGetValue(p, out var bt) ? bt : (float?)null).Where(x => x != null).Min() ?? 0f;
        string Key(uint? g) => g is uint x ? (r.ActorOwnPath.TryGetValue(x, out var p) ? p : $"#{x}") : null;
        var old = r.Chests.Events.Where(e => e.Kind != "carried" && Role(e.Pawn) <= 1 && e.T >= bus).ToList();
        int oldMe = old.Count(e => Role(e.Pawn) == 0), oldTeam = old.Count - oldMe;
        var dblOld = old.Where(e => Role(e.Pawn) == 0).GroupBy(e => Key(e.Guid)).Sum(g => { var ts = g.Select(e => e.T).OrderBy(t => t).ToList(); return ts.Zip(ts.Skip(1)).Count(z => z.Second - z.First < 60); });
        // new rule over the raw log, per chest name
        var state = new Dictionary<string, (uint searcher, bool done, bool credited, bool reset, uint anim)>();
        int newMe = 0, newTeam = 0, lateMe = 0, lateTeam = 0, refillMe = 0;
        foreach (var u in r.ChestLog.Where(x => x.Guid != null && x.Class != "AmmoBox" && x.Class != "FishingBarrel").OrderBy(x => x.T))
        {
            var k = Key(u.Guid); state.TryGetValue(k, out var s); var seenBefore = state.ContainsKey(k);
            var resent = false;
            if (u.Pawn is uint p) { if (p != s.searcher) { s.credited = false; s.reset = false; } if (p != 0) resent = true; s.searcher = p; }
            var doneNow = u.Searched || u.Destroyed;
            if (!doneNow && s.done) { s.done = false; s.credited = false; s.reset = true; }        // reset / refill
            // after a reset, the same searcher is credited again only with evidence of a new search: its id re-sent or the
            // search-animation counter going up (a refilled chest destroyed later by an unknown hand is not theirs)
            var evidence = !s.reset || resent || u.Anim > s.anim;
            if (doneNow && !s.credited && s.searcher != 0 && u.T >= bus && evidence)
            {
                var role = Role(s.searcher);
                if (role <= 1)
                {
                    var hadOld = old.Any(e => Key(e.Guid) == k && e.Pawn == s.searcher && Math.Abs(e.T - u.T) < 6);
                    if (role == 0) { newMe++; if (!hadOld) { if (!seenBefore || !old.Any(e => Key(e.Guid) == k && e.Pawn == s.searcher)) lateMe++; else refillMe++; } }
                    else { newTeam++; if (!hadOld && !old.Any(e => Key(e.Guid) == k && e.Pawn == s.searcher)) lateTeam++; }
                }
                s.credited = true; s.reset = false;
            }
            s.done = doneNow; s.anim = u.Anim;
            state[k] = s;
        }
        var unfinishedMe = oldMe - (newMe - lateMe - refillMe);
        Console.WriteLine($"{Path.GetFileNameWithoutExtension(f)[14..],-22} {oldMe,3} -> {newMe,-3}  {oldTeam,3} -> {newTeam,-3} | {lateMe,3} {refillMe,3} {unfinishedMe,3} {dblOld,3} | {lateTeam,3}");
        Add("me old", oldMe); Add("me new", newMe); Add("team old", oldTeam); Add("team new", newTeam); Add("me late-new", lateMe); Add("me refill re-open", refillMe);
        Add("me old not in new (unfinished/dupe)", unfinishedMe); Add("me old counted twice <60 s same chest", dblOld); Add("team late-new", lateTeam);
    }
    Console.WriteLine($"\n{rs.Count} replays"); foreach (var kv in T) Console.WriteLine($"{kv.Value,7}  {kv.Key}");
    return 0;
}
if (args.Length >= 3 && args[0] == "loot-bursts")
{
    // research: chest-loot bursts (pickups tossed from a container in one packet) within 7 m of ME that no counted search of mine
    // claims, vs chests that first appear already searched by me: loot-bursts <folder> <since>
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    int tCounted = 0, tMatched = 0, tFree = 0, tLate = 0, tDup = 0;
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { AuditChests = true };
        try { r.ReadReplay(f); } catch { continue; }
        var myPawns = r.PawnGuidToState.Where(kv => kv.Value == r.RecorderState).Select(kv => kv.Key).ToHashSet();
        var bus = myPawns.Select(p => r.BusJumpAt.TryGetValue(p, out var bt) ? bt : (float?)null).Where(x => x != null).Min() ?? 0f;
        var all = r.AllPickups.ToList(); var used = new HashSet<DropReport.Replay.PickupState>();
        var mine = r.Chests.Events.Where(e => e.Kind != "carried" && myPawns.Contains(e.Pawn) && e.T >= bus).OrderBy(e => e.T).ToList();
        var matched = 0;
        foreach (var e in mine) if (r.PositionAt(new[] { e.Pawn }, e.T) is { } pos && DropReport.Analysis.LootMatcher.For(e.T, pos.x, pos.y, all, used).Items.Count > 0) matched++;
        // free bursts: tossed pickups not claimed, clustered by first-seen (< 0.03 s), with an item within 7 m of me at that moment
        var free = all.Where(p => p.Tossed && !used.Contains(p) && p.FirstSeen >= bus).OrderBy(p => p.FirstSeen).ToList();
        var bursts = new List<List<DropReport.Replay.PickupState>>();
        foreach (var p in free) { if (bursts.Count > 0 && p.FirstSeen - bursts[^1][^1].FirstSeen < 0.03) bursts[^1].Add(p); else bursts.Add(new() { p }); }
        var nearMe = bursts.Where(b => r.PositionAt(myPawns, b[0].FirstSeen, 1.5) is { } m && b.SelectMany(p => new[] { p.InitPos, p.FirstPos, p.RestPos, p.FinalPos, p.LastPos })
            .Where(v => v != null && !(v.X == 0 && v.Y == 0)).Any(v => new[] { 1f, 10f }.Any(k => Math.Sqrt(Math.Pow(v.X * k - m.x, 2) + Math.Pow(v.Y * k - m.y, 2)) < 700))).ToList();
        // double-count check: each level-placed chest has its own permanent name; is a late-assigned chest one we already counted?
        string PathOf(uint? g) => g is uint x && r.ActorOwnPath.TryGetValue(x, out var pth) ? pth : null;
        var countedPaths = mine.Select(e => PathOf(e.Guid)).Where(p => p != null).ToHashSet();
        var lateList = r.ChestLog.Where(x => x.Guid != null).GroupBy(x => x.Guid.Value).Where(g =>
        {
            var u0 = g.OrderBy(x => x.T).First();
            return u0.Pawn is uint p && myPawns.Contains(p) && (u0.Searched || u0.Destroyed) && u0.T >= bus
                && !r.Chests.Events.Any(e => e.Guid == g.Key && e.Kind != "carried" && myPawns.Contains(e.Pawn));
        }).Select(g => g.Key).ToList();
        var late = lateList.Count;
        var lateDup = lateList.Count(g => PathOf(g) is string pth && countedPaths.Contains(pth));
        var lateNoName = lateList.Count(g => PathOf(g) == null);
        var lateRepeat = lateList.Select(g => PathOf(g)).Where(p => p != null).GroupBy(p => p).Sum(gp => gp.Count() - 1);
        var guidsPerName = r.ActorOwnPath.Where(kv => kv.Value.Contains("Chest")).GroupBy(kv => kv.Value).Count(gp => gp.Count() > 1);
        Console.WriteLine($"{Path.GetFileNameWithoutExtension(f)[14..],-22} my counted {mine.Count,3} (loot {matched,3}) | late-assigned to me {late,3}: same chest as a counted one {lateDup}, repeats among late {lateRepeat}, no name {lateNoName} | chest names with 2+ ids {guidsPerName}");
        tCounted += mine.Count; tMatched += matched; tFree += nearMe.Count; tLate += late; tDup += lateDup + lateRepeat;
    }
    Console.WriteLine($"\n{rs.Count} replays: my counted {tCounted} (with loot {tMatched}); late-assigned to me {tLate}, of which duplicates {tDup}");
    return 0;
}
if (args.Length >= 3 && args[0] == "chest-raw")
{
    // research: every raw update of the chests that changed within 3 s of <t>: chest-raw <replay> <t>
    var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { AuditChests = true };
    r.ReadReplay(args[1]); var t0 = float.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);
    var myPawns = r.PawnGuidToState.Where(kv => kv.Value == r.RecorderState).Select(kv => kv.Key).ToHashSet();
    var guids = r.ChestLog.Where(x => Math.Abs(x.T - t0) < 3 && x.Guid != null).Select(x => x.Guid.Value).Distinct().ToList();
    foreach (var g in guids)
    {
        var loc = r.ActorSpawnLoc.TryGetValue(g, out var cl) ? cl : null;
        string near = "";
        if (loc != null)
        {
            var track = r.PawnTracks.Where(kv => myPawns.Contains(kv.Key)).SelectMany(kv => kv.Value).OrderBy(p => p.t).ToList();
            var close = track.Select(p => (p.t, d: Math.Sqrt(Math.Pow(p.x - loc.X, 2) + Math.Pow(p.y - loc.Y, 2)) / 100)).ToList();
            var first = close.FirstOrDefault(p => p.d < 6);
            near = $" at ({loc.X:0},{loc.Y:0}); me within 6 m first at {(first.t > 0 ? $"{first.t:0.0}s" : "never")}, closest {close.Min(p => p.d):0} m";
        }
        Console.WriteLine($"chest {g}:{near} path={r.ActorOwnPath.GetValueOrDefault(g) ?? "-"}");
        foreach (var u in r.ChestLog.Where(x => x.Guid == g)) Console.WriteLine($"   {u.T,7:0.00}s ch{u.Channel} {u.Class} pawn={(u.Pawn == null ? "-" : u.Pawn == 0 ? "0" : myPawns.Contains(u.Pawn.Value) ? $"ME({u.Pawn})" : u.Pawn.ToString())} anim={u.Anim} destroyed={u.Destroyed} searched={u.Searched}  SENT: searched={u.SearchedSent?.ToString() ?? "-"} destroyed={u.DestroyedSent?.ToString() ?? "-"} anim={u.AnimSent?.ToString() ?? "-"}");
        foreach (var e in r.Chests.Events.Where(e => e.Guid == g)) Console.WriteLine($"   event {e.T:0.00}s {e.Kind} by {(myPawns.Contains(e.Pawn) ? "ME" : e.Pawn.ToString())}");
    }
    var mp = r.PositionAt(myPawns, t0); Console.WriteLine($"me at {mp}");
    r.StateTeam.TryGetValue(r.RecorderState ?? 0, out var myTeam);
    foreach (var p in r.ChestLog.Where(x => Math.Abs(x.T - t0) < 3 && x.Pawn is > 0).Select(x => x.Pawn.Value).Distinct())
    {
        var st = r.PawnGuidToState.GetValueOrDefault(p); var team = st != null && r.StateTeam.TryGetValue(st.Value, out var tm) ? tm : -1;
        Console.WriteLine($"pawn {p}: {(myPawns.Contains(p) ? "ME" : team == myTeam ? "teammate" : $"team {team}")}, state {st}");
    }
    Console.WriteLine("my pawns: " + string.Join(",", myPawns));
    if (mp is { } mm)
    {
        var lm = DropReport.Analysis.LootMatcher.For(t0, mm.x, mm.y, r.AllPickups.ToList(), new());
        Console.WriteLine($"loot matcher at {t0}s: {lm.Items.Count} items [{string.Join(", ", lm.Items.Select(p => p.Item))}] at ({lm.Cx},{lm.Cy})");
    }
    if (mp is { } m0)
        foreach (var pk in r.AllPickups.Where(p => p.FirstSeen > t0 - 20 && p.FirstSeen < t0 + 10 && p.FirstPos != null
                                                   && Math.Sqrt(Math.Pow(p.FirstPos.X - m0.x, 2) + Math.Pow(p.FirstPos.Y - m0.y, 2)) < 2500).OrderBy(p => p.FirstSeen))
            Console.WriteLine($"   pickup {pk.Item} first {pk.FirstSeen:0.0}s at {Math.Sqrt(Math.Pow(pk.FirstPos.X - m0.x, 2) + Math.Pow(pk.FirstPos.Y - m0.y, 2)) / 100:0} m, picked {(pk.PickedAt is float pa ? $"{pa:0.0}s by {(pk.PickupTarget is uint pt && myPawns.Contains(pt) ? "ME" : pk.PickupTarget?.ToString())}" : "no")}, tossed={pk.Tossed}");
    var raw = r.PawnTracks.Where(kv => myPawns.Contains(kv.Key)).SelectMany(kv => kv.Value).Where(p => p.t > t0 - 15 && p.t < t0 + 5).OrderBy(p => p.t).ToList();
    Console.WriteLine("raw track: " + string.Join(" ", raw.Select(p => $"{p.t:0.0}")));
    var gaps = r.PawnTracks.Where(kv => myPawns.Contains(kv.Key)).SelectMany(kv => kv.Value).OrderBy(p => p.t).ToList();
    Console.WriteLine("track gaps > 3 s: " + string.Join(" ", gaps.Zip(gaps.Skip(1)).Where(z => z.Second.t - z.First.t > 3).Select(z => $"{z.First.t:0}-{z.Second.t:0}({Math.Sqrt(Math.Pow(z.Second.x - z.First.x, 2) + Math.Pow(z.Second.y - z.First.y, 2)) / 100:0}m)")));
    for (var t = t0 - 130; t <= t0 + 5; t += 5) Console.Write($"{t:0}:{r.PositionAt(myPawns, t, 3)?.ToString() ?? "?"}  ");
    Console.WriteLine();
    return 0;
}
if (args.Length >= 3 && args[0] == "chest-audit")
{
    // research: every chest state change the counter did NOT turn into a counted search, per replay: chest-audit <folder> <since> [--detail]
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    var detail = args.Contains("--detail");
    var tot = new Dictionary<string, int>();
    void Add(string k, int n) => tot[k] = tot.GetValueOrDefault(k) + n;
    Console.WriteLine("replay                 counted(me/team) | carriedTeam(noPrior) carriedTeam(prior) | destroyedNoSearcher | sameSearcherAgain | searchedNoEvent | classes");
    foreach (var f in rs)
    {
        var r = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { AuditChests = true };
        try { r.ReadReplay(f); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); continue; }
        var myPawns = r.PawnGuidToState.Where(kv => kv.Value == r.RecorderState).Select(kv => kv.Key).ToHashSet();
        r.StateTeam.TryGetValue(r.RecorderState ?? 0, out var myTeam);
        int Role(uint pawn) => myPawns.Contains(pawn) ? 0
            : r.PawnGuidToState.TryGetValue(pawn, out var st) && st != null && r.StateTeam.TryGetValue(st.Value, out var tm) && tm == myTeam ? 1 : 2;
        var bus = myPawns.Select(p => r.BusJumpAt.TryGetValue(p, out var bt) ? bt : (float?)null).Where(x => x != null).Min() ?? 0f;
        var counted = r.Chests.Events.Where(e => e.Kind != "carried" && Role(e.Pawn) <= 1 && e.T >= bus).ToList();
        int cMe = counted.Count(e => Role(e.Pawn) == 0), cTeam = counted.Count - cMe;
        int carriedNoPrior = 0, carriedPrior = 0, destroyedNoPawn = 0, sameAgain = 0, searchedNoEvent = 0;
        var notes = new List<string>();
        // completed = the chest shows searched or destroyed within 5 s of the counted event; mass = same pawn stamped 3+ chests within 0.5 s
        bool Completed(DropReport.Replay.SearchEvent e) => r.ChestLog.Any(x => x.Guid == e.Guid && x.T >= e.T - 0.05f && x.T <= e.T + 5 && (x.Searched || x.Destroyed));
        bool Mass(DropReport.Replay.SearchEvent e) => r.Chests.Events.Count(o => o.Pawn == e.Pawn && Math.Abs(o.T - e.T) <= 0.5f) >= 3;
        foreach (var e in counted)
        {
            var who = Role(e.Pawn) == 0 ? "me" : "team";
            if (!Completed(e)) Add($"counted {who} but chest never showed searched/destroyed", 1);
            if (Mass(e)) Add($"counted {who} in a mass stamp (3+ chests in 0.5 s)", 1);
        }
        var carriedMeDone = 0; var carriedMateDone = 0;
        foreach (var grp in r.ChestLog.Where(x => x.Guid != null).GroupBy(x => x.Guid.Value))
        {
            var ups = grp.OrderBy(x => x.T).ToList();
            uint lastPawn = 0; bool sawZero = false, everPawn = false, wasDestroyed = false, wasSearched = false; uint? lastChannel = null;
            foreach (var u in ups)
            {
                var first = u.Channel != lastChannel; lastChannel = u.Channel;
                var who = u.Pawn is uint p && p != 0 ? p : 0u;
                bool EventNear(float t) => r.Chests.Events.Any(e => e.Guid == grp.Key && Math.Abs(e.T - t) < 1.0f && e.Kind != "carried");
                if (first && who != 0 && Role(who) <= 1 && u.T >= bus)
                {
                    var prior = r.Chests.Events.Any(e => e.Guid == grp.Key && e.Pawn == who && e.T < u.T && e.Kind != "carried");
                    var later = r.Chests.Events.Any(e => e.Guid == grp.Key && e.Pawn == who && e.T >= u.T && e.T < u.T + 15 && e.Kind != "carried");
                    if (prior || later) carriedPrior++;
                    else
                    {
                        carriedNoPrior++;
                        if (u.Searched || u.Destroyed) { if (Role(who) == 0) carriedMeDone++; else carriedMateDone++; }
                        var mp = r.PositionAt(myPawns, u.T); var wp = r.PositionAt(new[] { who }, u.T);
                        var dist = mp != null && wp != null ? Math.Sqrt(Math.Pow(mp.Value.x - wp.Value.x, 2) + Math.Pow(mp.Value.y - wp.Value.y, 2)) / 100 : double.NaN;
                        notes.Add($"  {u.T,6:0.0}s carried-by-{(Role(who) == 0 ? "me" : "mate")} {u.Class} destroyed={u.Destroyed} searched={u.Searched} anim={u.Anim} searcher {dist:0} m from me");
                    }
                }
                if (u.Pawn == 0) sawZero = true;
                if (who != 0)
                {
                    if (!first && who == lastPawn && sawZero && !EventNear(u.T)) { sameAgain++; notes.Add($"  {u.T,6:0.0}s same-searcher-again {(Role(who) <= 1 ? (Role(who) == 0 ? "me" : "mate") : "other")} {u.Class}"); }
                    lastPawn = who; sawZero = false; everPawn = true;
                }
                if (u.Destroyed && !wasDestroyed && !everPawn && u.T >= bus && u.Class != "AmmoBox")
                {
                    destroyedNoPawn++;
                    var hitters = r.Hits.Where(h => (h.HitActor == grp.Key || h.NonPlayerHitActor == grp.Key) && h.T <= u.T + 0.5f && h.T >= u.T - 20)
                                        .Select(h => h.ChannelActor is uint ca ? (Role(ca) switch { 0 => "me", 1 => "mate", _ => "other" }) : "?").Distinct();
                    notes.Add($"  {u.T,6:0.0}s destroyed-no-searcher {u.Class} first={first} hit by [{string.Join(",", hitters)}]");
                }
                if (u.Searched && !wasSearched && !first && !EventNear(u.T) && u.T >= bus && u.Class != "AmmoBox") { searchedNoEvent++; notes.Add($"  {u.T,6:0.0}s searched-flag-no-event {u.Class} pawn={(lastPawn == 0 ? "none" : Role(lastPawn) switch { 0 => "me", 1 => "mate", _ => "other" })}"); }
                wasDestroyed |= u.Destroyed; wasSearched = u.Searched;
            }
        }
        var classes = string.Join(",", r.ChestLog.GroupBy(x => x.Class).Select(g => $"{g.Key}:{g.Select(x => x.Guid).Distinct().Count()}"));
        Console.WriteLine($"{Path.GetFileNameWithoutExtension(f)[14..],-22} {cMe,3}/{cTeam,-3} | {carriedNoPrior,4} {carriedPrior,4} | {destroyedNoPawn,4} | {sameAgain,4} | {searchedNoEvent,4} | {classes}");
        if (detail) foreach (var n in notes.Where(n => !n.Contains("other"))) Console.WriteLine(n);
        Add("counted me", cMe); Add("counted team", cTeam); Add("carried by team, no earlier count", carriedNoPrior); Add("carried by team, counted earlier", carriedPrior);
        Add("carried, already searched, by ME (uncounted)", carriedMeDone); Add("carried, already searched, by a teammate (uncounted)", carriedMateDone);
        Add("destroyed with no searcher", destroyedNoPawn); Add("same searcher again after reset, no event", sameAgain); Add("searched flag without event", searchedNoEvent);
    }
    Console.WriteLine($"\n{rs.Count} replays"); foreach (var kv in tot) Console.WriteLine($"{kv.Value,7}  {kv.Key}");
    return 0;
}
if (args.Length >= 4 && args[0] == "scan-paths")
{
    // research: which replays reference asset paths matching a regex (e.g. chest classes): scan-paths <folder> <since> <regex>
    var rxp = new System.Text.RegularExpressions.Regex(args[3], System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    var hitsByPath = new Dictionary<string, int>();
    var rs = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= DateTime.Parse(args[2])).OrderBy(f => f).ToList();
    foreach (var f in rs)
    {
        var reader = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { CollectPaths = true };
        try { reader.ReadReplay(f); } catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}: {e.Message}"); continue; }
        foreach (var path in reader.AllPaths.Values.Where(v => v.StartsWith("/") && rxp.IsMatch(v)).Distinct())
        {
            hitsByPath[path] = hitsByPath.GetValueOrDefault(path) + 1;
            if (args.Contains("--list")) Console.WriteLine($"{Path.GetFileNameWithoutExtension(f)}  first at {(reader.PathFirstSeen.TryGetValue(path, out var at) ? $"{at:0}s" : "?")} of {reader.LastTime:0}s  {path}");
        }
        Console.Error.Write(".");
    }
    Console.WriteLine($"\n{rs.Count} replays");
    foreach (var kv in hitsByPath.OrderBy(k => k.Key)) Console.WriteLine($"{kv.Value,4} of {rs.Count}  {kv.Key}");
    return 0;
}
if (args.Length >= 2 && args[0] == "scan-rewards")
{
    // research: does anything reward-like (Gizmo items, token, cosmetics, treasure) ever appear in replays?
    var rx = new System.Text.RegularExpressions.Regex(@"(?i)gizmo|pirate|plunder|shopaccess|treasure|reward|bounty|cosmetic|collectib|lootdrop|bonus|jackpot|token|loadingscreen|jamtrack|musicpack");
    var groupFields = new Dictionary<string, HashSet<string>>();
    var paths = new Dictionary<string, int>(); var picks = new Dictionary<string, int>(); var seenIn = new Dictionary<string, HashSet<string>>();
    var since = args.Length >= 3 ? DateTime.Parse(args[2]) : DateTime.MinValue;
    var replays = Directory.GetFiles(args[1], "*.replay").Where(f => File.GetLastWriteTime(f) >= since).OrderBy(f => f).ToList();
    var gtable = ItemTable.Load(Path.Combine(dataRoot, "gamedata", "itemnames.json"));
    foreach (var f in replays)
    {
        try
        {
            var reader = new DropReport.Replay.MatchReader(Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance) { CollectPaths = true, GroupFilter = new System.Text.RegularExpressions.Regex(@"(?i)treasurehunt|prize|treasurekey|playtimereward|pirateshop|booty|reward|award|grant|unlock|celebrat|toast|notif|jackpot|gizmo") };
            reader.ReadReplay(f);
            foreach (var p in reader.AllPaths.Values.Distinct().Where(p => rx.IsMatch(p))) { paths[p] = paths.GetValueOrDefault(p) + 1; }
            if (reader.PrizeUpdates.Count > 0)
            {
                var mine = reader.PawnGuidToState.Where(kv => kv.Value == reader.RecorderState).Select(kv => kv.Key).ToHashSet();
                string D(Unreal.Core.Models.DebuggingObject o) => o == null ? "-" :
                    $"bits={o.TotalBits} fstr=\"{Safe(() => o.FString)}\" name=\"{Safe(() => o.StaticName)}\" int={Safe(() => o.IntValue)} packed={Safe(() => o.IntPacked)} byte={Safe(() => o.ByteValue)} hex={Convert.ToHexString(o.Bytes ?? Array.Empty<byte>())}";
                static string Safe(Func<object> f) { try { return f()?.ToString(); } catch { return "!"; } }
                Console.WriteLine($"\n## {Path.GetFileNameWithoutExtension(f)}: {reader.PrizeUpdates.Count(x => x.Update is DropReport.Replay.TreasureHuntPrizeChest)} prize-chest updates on {reader.PrizeUpdates.Where(x => x.Update is DropReport.Replay.TreasureHuntPrizeChest).Select(x => x.Actor).Distinct().Count()} chests");
                foreach (var (t, actor, upd) in reader.PrizeUpdates.Where(x => x.Update is DropReport.Replay.TreasureHuntPrizeChest).Take(60))
                {
                    if (upd is DropReport.Replay.TreasureHuntPrizeChest c)
                        Console.WriteLine($"  {t,7:0.0} chest#{actor} opener={(c.OpeningPawn is uint op ? (mine.Contains(op) ? "ME" : op.ToString()) : "-")} source={c.SourceContainer?.ToString() ?? "-"} success={c.bSuccess?.ToString() ?? "-"} destroyed={c.bDestroyed?.ToString() ?? "-"}" +
                                          $"\n          prize: {D(c.PrizeTemplateId)}\n          tier: {D(c.Tier)}  tierData: {D(c.TierData)}  owner: {D(c.OwnerPersistentID)}");
                }
            }
            foreach (var g in reader.GroupFields) { var s = groupFields.TryGetValue(g.Key, out var x) ? x : groupFields[g.Key] = new(); s.UnionWith(g.Value); }
            foreach (var pk in reader.AllPickups.Where(p => p.Item != null))
            {
                var tags = gtable.ById.TryGetValue(pk.Item, out var def) ? string.Join(",", def.Tags ?? new()) : "";
                if (!rx.IsMatch(pk.Item + " " + tags)) continue;
                var key = $"{pk.Item}  [{tags}]";
                picks[key] = picks.GetValueOrDefault(key) + 1;
                (seenIn.TryGetValue(key, out var s) ? s : seenIn[key] = new()).Add(Path.GetFileNameWithoutExtension(f));
            }
            Console.Error.Write(".");
        }
        catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)} failed: {e.Message}"); }
    }
    Console.WriteLine($"\n{replays.Count} replays");
    Console.WriteLine("--- reward-like pickups (items on the ground: chests, floor loot, drops):");
    foreach (var kv in picks.OrderByDescending(k => k.Value)) Console.WriteLine($"{kv.Value,5}  {kv.Key}  in {seenIn[kv.Key].Count} matches");
    Console.WriteLine("--- reward-like asset paths (not cosmetics):");
    foreach (var kv in paths.Where(k => !k.Key.Contains("Cosmetic", StringComparison.OrdinalIgnoreCase) && !k.Key.Contains("/BRCosmetics/")).OrderByDescending(k => k.Value)) Console.WriteLine($"{kv.Value,5}  {kv.Key}");
    Console.WriteLine("--- networked classes and the fields they replicate:");
    foreach (var kv in groupFields.OrderBy(k => k.Key)) Console.WriteLine($"  {kv.Key}\n      {string.Join(", ", kv.Value.OrderBy(x => x))}");
    return 0;
}
if (args.Length >= 2 && args[0] == "treasure-json")
{
    // the odds file the app downloads (data/treasure.json): start it from the built-in values, then edit dates/odds
    File.WriteAllText(args[1], JsonSerializer.Serialize(Treasure.BuiltIn(), new JsonSerializerOptions(Json.Options) { WriteIndented = true }));
    Console.WriteLine($"wrote {args[1]}");
    return 0;
}
if (args.Length >= 1 && args[0] == "insights")
{
    // what the Treasure Hunt / Weapons / Drop spots pages will say, from the app's saved match summaries
    var season = args.Length >= 2 ? int.Parse(args[1]) : 43;
    var dir = args.Length >= 3 ? args[2] : Path.Combine(dataRoot, "matches");   // optional: another folder of summaries
    var ms = Directory.GetFiles(dir, "*.summary.json")
        .Select(f => JsonSerializer.Deserialize<MatchSummary>(File.ReadAllText(f), Json.Options)).Where(m => m?.Season == season).ToList();
    var t = Treasure.Build(ms, CountRule.Default, DateTime.UtcNow);
    Console.WriteLine($"season {season}: {ms.Count} matches");
    Console.WriteLine($"token: {t.Chests} rolling chests ({t.BoostedChests} boosted), chance {t.TokenChance:P3}; pace {t.ChestsPerDay:0.#}/day, {t.DaysLeft} days left -> {t.ProjectedChests:0} chests, {t.ProjectedChance:P3}");
    Console.WriteLine($"  refills {t.Refills}, broken {t.Broken}, team chests {t.TeamChests}");
    foreach (var o in t.Others) Console.WriteLine($"  {o.Reward.Name,-22} {o.Chance,8:P1}  over {o.Rolls:0} chests{(o.Reward.Weekly ? " this week" : " this season")}");
    var ws = Insights.Weapons(ms);
    foreach (var p in Insights.BestWeapons(ws)) Console.WriteLine($"weapon  {p.Title,-22} {p.Name,-28} {p.Value,6}  {p.Detail}");
    foreach (var c in Insights.Classes(ms)) Console.WriteLine($"class   {c.Class,-10} elims {c.Elims,3} knocks {c.Knocks,3} share {c.Share:P0} median {c.MedianDist:0} m");
    foreach (var s in Insights.Spots(ms)) Console.WriteLine($"spot    {s.Spot,-20} n={s.Matches,2} place {s.AvgPlace,5:0.0} wins {s.Wins} top10 {s.Top10Rate:P0} elims {s.ElimsPerMatch:0.0} chests {s.ChestsPerMatch:0.0} early {s.EarlyDeaths}");
    foreach (var p in Insights.BestSpots(Insights.Spots(ms))) Console.WriteLine($"drop    {p.Title,-22} {p.Name,-20} {p.Value,6}  {p.Detail}");
    foreach (var n in Insights.Notes(ms)) Console.WriteLine($"note    [{n.Kind}] {n.Headline}: {n.Detail}");
    return 0;
}
if (args.Length < 2 || args[0] != "analyze")
{
    Console.WriteLine("usage: dropreport analyze <replay file or folder> [--out <dir>] [--names <itemnames.json>] [--max N]\n       dropreport gamedata");
    return 1;
}
string Opt(string name, string def) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }
var target = args[1];
var outDir = Opt("--out", Path.Combine(Environment.CurrentDirectory, "out"));
var names = ItemTable.Load(Opt("--names", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DropReport", "gamedata", "itemnames.json")));
var max = int.Parse(Opt("--max", "100000"));
var geo = MapGeo.Load(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Opt("--names", Path.Combine(dataRoot, "gamedata", "itemnames.json")))), "mapinfo.json"));
Directory.CreateDirectory(outDir);
Console.WriteLine($"item names: {names.ById.Count} ({names.Build ?? "none: items keep code names"})");

var files = Directory.Exists(target)
    ? Directory.GetFiles(target, "*.replay").OrderByDescending(File.GetLastWriteTime).Take(max).ToArray()
    : new[] { target };
int ok = 0, failed = 0;
foreach (var f in files)
{
    var sw = Stopwatch.StartNew();
    try
    {
        var res = MatchAnalyzer.Analyze(f, names, geo: geo);
        var b = Path.GetFileNameWithoutExtension(f);
        File.WriteAllText(Path.Combine(outDir, b + ".summary.json"), JsonSerializer.Serialize(res.Summary, Json.Options));
        File.WriteAllText(Path.Combine(outDir, b + ".map.json"), JsonSerializer.Serialize(res.Map, Json.Options));
        var s = res.Summary;
        Console.WriteLine($"{b}  v{s.Season} {s.Mode,-5} #{s.Placement,-3} chests me {s.Chests.Opened}+{s.Chests.Broken} team {s.Chests.Team.Sum(t => t.Opened)}" +
                          $"  loot {s.Chests.Items}  knocks {s.Fights.Knocks} elims {s.Fights.Elims} (Epic {s.Fights.EpicElims})  dmg {s.Damage.Recorded} hits {s.Damage.Hits} HS {s.Damage.Headshots}  {sw.Elapsed.TotalSeconds:F1}s  | {Headlines.For(s).Headline}");
        ok++;
    }
    catch (Exception e) { Console.WriteLine($"{Path.GetFileName(f)}  FAILED {e.GetType().Name}: {e.Message}"); failed++; }
}
Console.WriteLine($"done: {ok} ok, {failed} failed -> {outDir}");
return failed > 0 && ok == 0 ? 2 : 0;
