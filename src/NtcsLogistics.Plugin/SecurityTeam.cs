using System.Collections.Immutable;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>What a security officer does on this watch (<see cref="SecurityTeam"/>).</summary>
internal enum SbRole { None, All, Gunner, Hydro, Guard }

/// <summary>
/// The security watch bill, dealt the way the medical team is (<c>MedicTeam</c>): each officer on duty takes a duty once and keeps
/// it; the duties are dealt again only when the number of officers on duty changes (one falls, one comes to, one is hired, one
/// is arrested) or a gun post appears or goes.
/// <list type="bullet">
/// <item><b>Posts</b> are the periscopes of the guns, not the guns: the Legat's torpedo tube and chaingun hang on one periscope,
/// and two officers sent to «two guns» crowded the same chair. Periscopes in the surgery, the reanimation, the trauma room, the
/// navigation room or at the helm are no posts (<see cref="Security.ForbiddenPost"/>), nor are searchlights, empty hardpoints and
/// depth-charge tubes (those the mod drops itself, <see cref="DepthCharges"/>).</item>
/// <item>One officer — all of it, as before.</item>
/// <item>Two and more: as many <b>gunners</b> as there are posts, the best shots first. Each owns his post (or, when there are fewer
/// gunners than posts, a sector of neighbouring posts on one side of the sub) and goes only there — no running from gun to gun.</item>
/// <item>Where the sub has a hydrophone post (the Legat), from three officers one is the <b>hydrophone operator</b>.</item>
/// <item>The rest are the <b>guard</b>: arrests, disarming, the escort outside, rescue from outside, the supercapacitors in a fight.
/// With no guard, gunners do that work while no alarm is on.</item>
/// </list>
/// </summary>
internal static class SecurityTeam
{
    private static readonly Dictionary<ushort, SbRole> roles = new();
    private static readonly Dictionary<ushort, List<Post>> sectors = new();
    private static string signature = "";
    private static List<Post> posts = new();
    private static Submarine? postsSub;
    private static double postsAt = double.MinValue;

    /// <summary>A gun post: the periscope and the turrets it works (one or more).</summary>
    internal sealed class Post
    {
        internal readonly Item Controller;
        internal readonly List<(Item Item, Turret Turret)> Guns = new();
        internal Post(Item controller) => Controller = controller;
        internal string Name => string.Join(" / ", Guns.Select(g => g.Item.Name).Distinct());
    }

    internal static void Reset()
    {
        roles.Clear();
        sectors.Clear();
        signature = "";
        posts = new();
        postsSub = null;
        postsAt = double.MinValue;
    }

    internal static SbRole Of(Character c) => roles.TryGetValue(c.ID, out var r) ? r : SbRole.All;

    /// <summary>Takes a gun post: a gunner, or the only officer.</summary>
    internal static bool Shoots(Character c) => Of(c) is SbRole.Gunner or SbRole.All;

    /// <summary>Does the guard's work (arrests, escort, rescue, capacitors): a guard, the only officer, or anyone while there is no guard and no alarm.</summary>
    internal static bool Guards(Character c, bool alarm) => Of(c) switch
    {
        SbRole.Guard or SbRole.All => true,
        SbRole.Hydro => !alarm && !HasGuard(),
        _ => !alarm || !HasGuard(),
    };

    /// <summary>Duties are dealt (two officers or more).</summary>
    internal static bool Dealt => roles.Count > 1;

    internal static bool HasGuard() => roles.Values.Any(r => r == SbRole.Guard);

    /// <summary>Sorting key for picking an officer for the guard's work: guards first, the hydrophone operator last.</summary>
    internal static int GuardRank(Character c) => Of(c) switch { SbRole.Guard or SbRole.All => 0, SbRole.Gunner => 1, _ => 2 };

    internal static Character? HydroOperator() => roles.Where(r => r.Value == SbRole.Hydro)
        .Select(r => Entity.FindEntityByID(r.Key) as Character).FirstOrDefault(c => c is { IsDead: false, Removed: false });

    /// <summary>His posts: his own (gunner), every post (only officer), none (the others).</summary>
    internal static IReadOnlyList<Post> SectorOf(Character c) => Of(c) switch
    {
        SbRole.All => posts,
        SbRole.Gunner => sectors.TryGetValue(c.ID, out var s) ? s : (IReadOnlyList<Post>)Array.Empty<Post>(),
        _ => Array.Empty<Post>(),
    };

    internal static IReadOnlyList<Post> Posts(Submarine sub)
    {
        if (postsSub != sub || Timing.TotalTime - postsAt > 30) Build(sub);
        return posts;
    }

    /// <summary>The post a turret belongs to.</summary>
    internal static Post? PostOf(Item turret) => posts.FirstOrDefault(p => p.Guns.Any(g => g.Item == turret));

    private static readonly ImmutableArray<Identifier> ControllerTags = ImmutableArray.Create("periscope".ToIdentifier(), "nonswappableperiscope".ToIdentifier());

    private static void Build(Submarine sub)
    {
        postsSub = sub;
        postsAt = Timing.TotalTime;
        var list = new List<Post>();
        var turrets = SubCache.GetTurrets(sub);
        for (int i = 0; i < turrets.Count; i++)
        {
            var (item, turret) = turrets[i];
            if (item.Removed) continue;
            var id = item.Prefab.Identifier.Value;
            if (id.Contains("hardpoint", StringComparison.OrdinalIgnoreCase) || id.Contains("searchlight", StringComparison.OrdinalIgnoreCase)
                || id.Contains("depthcharge", StringComparison.OrdinalIgnoreCase)) continue;
            if (Security.ForbiddenPost(item)) continue;
            Controller? controller;
            try { controller = item.FindController(ControllerTags); }
            catch { controller = null; }
            if (controller is null) continue;   // no periscope: the operate order cannot be given for it
            var post = list.FirstOrDefault(p => p.Controller == controller.Item);
            if (post is null) list.Add(post = new Post(controller.Item));
            post.Guns.Add((item, turret));
        }
        // Around the sub, clockwise from straight up: neighbours in the list are neighbours on the hull, so a sector is one side.
        posts = list.OrderBy(p => Angle(p, sub)).ThenBy(p => p.Controller.ID).ToList();
        // The sectors follow the new list: they kept the posts of the first one, «whose post is it» compared the two and found every gun
        // free, and a gunner without work sat down at another's periscope and pushed its owner off.
        foreach (var id in sectors.Keys.ToList())
            sectors[id] = sectors[id].Select(old => posts.FirstOrDefault(p => p.Controller == old.Controller)).OfType<Post>().ToList();
    }

    private static float Angle(Post p, Submarine sub)
    {
        var at = p.Guns.Aggregate(Vector2.Zero, (s, g) => s + g.Item.WorldPosition) / p.Guns.Count - sub.WorldPosition;
        var a = MathF.Atan2(at.X, at.Y);
        return a < 0 ? a + MathF.Tau : a;
    }

    /// <summary>Every 2 s from <see cref="Security.Update"/>: deals the duties again when the officers on duty or the posts changed.</summary>
    internal static void Refresh(List<Character> bots, Submarine sub, Action<string, Color?> print)
    {
        var list = Posts(sub);
        var aboard = bots.Where(b => b.Submarine == sub || b.Submarine is { } s && sub.IsConnectedTo(s)).ToList();
        var hydro = Hydrophone.IsLegat(sub) && Hydrophone.Station(sub) is not null;
        var sig = $"{string.Join(",", aboard.Select(b => b.ID).OrderBy(i => i))}|{string.Join(",", list.Select(p => p.Controller.ID))}|{hydro}";
        if (sig == signature) return;
        var oldIds = signature.Split('|')[0].Split(',', StringSplitOptions.RemoveEmptyEntries);
        var first = signature.Length == 0;
        signature = sig;

        // The same number with one replaced: the newcomer takes the duty of the one who went, the others keep theirs.
        Dictionary<ushort, SbRole>? kept = null;
        Dictionary<ushort, List<Post>>? keptSectors = null;
        if (!first && oldIds.Length == aboard.Count && aboard.Count > 1)
        {
            kept = aboard.Where(b => roles.ContainsKey(b.ID)).ToDictionary(b => b.ID, b => roles[b.ID]);
            keptSectors = aboard.Where(b => sectors.ContainsKey(b.ID)).ToDictionary(b => b.ID, b => sectors[b.ID]);
        }
        var goneRoles = roles.Where(r => !aboard.Any(b => b.ID == r.Key)).Select(r => (r.Value, Sector: sectors.GetValueOrDefault(r.Key))).ToList();
        roles.Clear();
        sectors.Clear();

        if (kept is not null && keptSectors is not null && goneRoles.Count > 0 && keptSectors.Values.All(s => s.All(list.Contains)))
        {
            foreach (var (id, r) in kept) roles[id] = r;
            foreach (var (id, s) in keptSectors) sectors[id] = s;
            var free = goneRoles.ToList();
            foreach (var b in aboard.Where(b => !roles.ContainsKey(b.ID)))
            {
                if (free.Count == 0) { roles[b.ID] = SbRole.Guard; continue; }
                roles[b.ID] = free[0].Value;
                if (free[0].Sector is { } s) sectors[b.ID] = s;
                free.RemoveAt(0);
            }
        }
        else Deal(aboard, list, hydro);

        Announce(aboard, list, sub, print);
    }

    private static void Deal(List<Character> aboard, IReadOnlyList<Post> list, bool hydroPost)
    {
        if (aboard.Count == 0) return;
        if (aboard.Count == 1) { roles[aboard[0].ID] = SbRole.All; return; }
        var ordered = aboard.OrderByDescending(b => b.GetSkillLevel("weapons".ToIdentifier())).ThenBy(b => b.ID).ToList();
        var hydro = hydroPost && aboard.Count >= 3 ? 1 : 0;
        var gunners = Math.Min(list.Count, aboard.Count - hydro);
        for (var i = 0; i < ordered.Count; i++)
            roles[ordered[i].ID] = i < gunners ? SbRole.Gunner : i < gunners + hydro ? SbRole.Hydro : SbRole.Guard;
        // Sectors: the posts split into as many runs of neighbours as there are gunners (5 posts, 2 gunners: 3 and 2).
        for (var g = 0; g < gunners; g++)
        {
            var from = g * list.Count / gunners;
            var to = (g + 1) * list.Count / gunners;
            sectors[ordered[g].ID] = list.Skip(from).Take(to - from).ToList();
        }
    }

    private static string Short(Character c) => Ranks.Bare(c).Split(' ').LastOrDefault() is { Length: > 0 } s ? s : c.Name;

    private static void Announce(List<Character> aboard, IReadOnlyList<Post> list, Submarine sub, Action<string, Color?> print)
    {
        if (aboard.Count == 0) return;
        string Duty(Character b) => Of(b) switch
        {
            SbRole.All => "всё (один на борту)",
            SbRole.Gunner => "наводчик — " + string.Join(", ", SectorOf(b).Select(p => $"«{p.Name}»")),
            SbRole.Hydro => "гидроакустик",
            SbRole.Guard => "караул (задержания, сопровождение, спасение, конденсаторы)",
            _ => "—",
        };
        var lines = aboard.OrderBy(b => Of(b)).ThenBy(b => b.ID).Select(b => $"{b.Name} — {Duty(b)}").ToList();
        Rkkf.Log($"СБ, расчёт ({aboard.Count} чел., постов у орудий {list.Count}): {string.Join("; ", lines)}", null);
        print($"СБ: расчёт — {aboard.Count} чел., постов {list.Count}", Color.LightBlue);
        if (aboard.Count < 2) return;
        var head = aboard.OrderByDescending(Ranks.Of).ThenBy(b => b.ID).First();
        var gunners = aboard.Where(b => Of(b) == SbRole.Gunner).Select(Short).ToList();
        var guard = aboard.Where(b => Of(b) == SbRole.Guard).Select(Short).ToList();
        var hydro = aboard.Where(b => Of(b) == SbRole.Hydro).Select(Short).ToList();
        var text = $"СБ, боевой расчёт. К орудиям: {(gunners.Count > 0 ? string.Join(", ", gunners) : "—")}"
                   + (hydro.Count > 0 ? $". Гидроакустик: {hydro[0]}" : "")
                   + (guard.Count > 0 ? $". Караул: {string.Join(", ", guard)}" : "") + ".";
        Ustav.Report(head, text, Channel.Guard, identifier: "ntcslogistics.sbroles".ToIdentifier(), minDurationBetweenSimilar: 90);
    }

    internal static IEnumerable<string> Describe() => roles.Select(r => $"{(Entity.FindEntityByID(r.Key) as Character)?.Name ?? r.Key.ToString()}: {r.Value}");
}
