using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Barotrauma;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// Marks a static class whose records are keyed by a person's original name (<see cref="Life.Key"/>), not by the name shown: a
/// rank put before the name does not touch them, so <see cref="Life.MigrateName"/> skips them.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
internal sealed class KeepNamesAttribute : Attribute;

/// <summary>
/// The living crew: ranks (<see cref="Ranks"/>), characters (<see cref="Nature"/>), bonds between two (<see cref="Bonds"/>), help
/// without an order (<see cref="Aid"/>), apprentices (<see cref="Apprentice"/>), kin at the stations (<see cref="Kin"/>) and the
/// crew's reactions to what goes on around them (<see cref="Reactions"/>). Runs where the game is decided.
/// </summary>
internal static class Life
{
    /// <summary>The person's stable key: the name he was created with (a rank before the name, a nickname do not change it).</summary>
    internal static string Key(Character c) => c.Info?.OriginalName is { Length: > 0 } o ? o : c.Name;

    internal static IEnumerable<Character> Bots() =>
        Character.CharacterList.Where(c => c.IsBot && c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew());

    internal static IEnumerable<Character> Crew() =>
        Character.CharacterList.Where(c => c.IsHuman && !c.IsDead && !c.Removed && c.IsOurCrew());

    internal static bool Able(Character c) => !c.IsDead && !c.IsIncapacitated && !c.IsHandcuffed && !c.Removed;

    /// <summary>No monster about, readiness at most «combat»: time for talk.</summary>
    internal static bool Calm(Submarine sub) => Outpost.Docked() || Readiness.Current <= Readiness.Grade.Боевая
        && !Character.CharacterList.Any(m => !m.IsDead && m.IsHostile() && Vector2.Distance(m.WorldPosition, sub.WorldPosition) < 8000);

    internal static bool SameRoom(Character a, Character b, float d = 700) => a.CurrentHull is not null && a.CurrentHull == b.CurrentHull
        && Vector2.Distance(a.WorldPosition, b.WorldPosition) < d;

    private static float fast, slow;

    internal static void Reset()
    {
        Reactions.Reset();
        Aid.Reset();
        Bonds.Reset();
        Nature.Reset();
        Apprentice.Reset();
        Kin.Reset();
        Ranks.Reset();
        Awards.Reset();
        Pastime.Reset();
        Convicts.Reset();
        Passengers.Reset();
        Addict.Reset();
        Flora.Reset();
        Guests.Reset();
        Encounters.Reset();
        Checkup.Reset();
    }

    internal static void Update(float deltaTime, Submarine sub, Action<string, Color?> print)
    {
        Flora.Restore();
        Ranks.SendNames();
        fast -= deltaTime;
        slow -= deltaTime;
        Guard("разговоры на станции", Dialogs.Update, print);
        if ((checkup -= deltaTime) <= 0) { checkup = 0.5f; Guard("медосмотр", () => Checkup.Update(0.5f, sub, print), print); }
        Guard("награды", () => Awards.Update(deltaTime, sub, print), print);
        Guard("реакции", () => Reactions.Update(deltaTime, sub, print), print);
        if (fast <= 0)
        {
            fast = 2;
            Guard("помощь", () => Aid.Update(sub, print), print);
            Guard("просьбы", Favours.Watch, print);
            Guard("последние слова", () => Kin.LastWords(print), print);
        }
        const float step = 5;
        // One part a frame, not all five in one: at the round's start (ranks for twenty, characters dealt, kin made) the five together
        // took 100 ms in a single frame — a freeze everyone saw.
        if (slow <= 0) { slow = step; phase = 0; }
        switch (phase)
        {
            case 0: Guard("звания", () => { Ranks.Update(step, sub, print); Life.FlushRenames(); }, print); break;
            case 1: Guard("характеры", () => Nature.Update(step, sub, print), print); break;
            case 2: Guard("связи", () => Bonds.Update(step, sub, print), print); break;
            case 3: Guard("ученики", () => Apprentice.Update(step, sub, print), print); break;
            case 4: Guard("родня", () => Kin.Update(step, sub, print), print); break;
            case 5: Guard("прозвища", () => Nicknames.Update(sub, print), print); break;
            case 6: Pastime.Tick(step); Guard("просьбы", () => Favours.Update(step, sub, print), print); break;
            case 7: Guard("игры", () => Games.Update(step, sub, print), print); break;
            case 8: Guard("праздники", () => Feasts.Update(step, sub, print), print); break;
            case 9: Guard("пленные: речь", () => Convicts.Update(sub, print), print); break;
            case 10: Guard("пассажиры", () => Passengers.Update(sub, print), print); break;
            case 11: Guard("зависимый", () => Addict.Update(sub, print), print); break;
            case 12: Guard("просители", () => Guests.Update(step, sub, print), print); break;
            case 13: Guard("встречи на станции", () => Encounters.Update(step, sub, print), print); break;
            default: break;
        }
        if (phase <= 13) phase++;
    }

    private static int phase = 99;
    private static float checkup;

    private static readonly Dictionary<string, double> erredAt = new();

    private static void Guard(string what, Action a, Action<string, Color?> print)
    {
        try { a(); }
        catch (Exception ex)
        {
            // One line a minute per part, not one a frame.
            if (erredAt.TryGetValue(what, out var at) && Timing.TotalTime - at < 60) return;
            erredAt[what] = Timing.TotalTime;
            print($"{what}: ошибка — {ex.GetType().Name}: {ex.Message}", Color.Red);
        }
    }

    internal static void Save(XElement root)
    {
        var e = new XElement("life");
        Ranks.Save(e);
        Awards.Save(e);
        Nature.Save(e);
        Bonds.Save(e);
        Apprentice.Save(e);
        Kin.Save(e);
        Guests.Save(e);
        Encounters.Save(e);
        Nicknames.Save(e);
        Favours.Save(e);
        Feasts.Save(e);
        Addict.Save(e);
        root.Add(e);
    }

    internal static void Load(XElement? root)
    {
        var e = root?.Element("life");
        // Nothing saved (the mission mode, a campaign from before) and the crew already here: keep the ranks and characters just given —
        // otherwise each would be dealt twice in one round.
        if (e is null && Crew().Any()) return;
        Ranks.Load(e);
        Awards.Load(e);
        Nature.Load(e);
        Bonds.Load(e);
        Apprentice.Load(e);
        Kin.Load(e);
        Guests.Load(e);
        Encounters.Load(e);
        Nicknames.Load(e);
        Favours.Load(e);
        Feasts.Load(e);
        Addict.Load(e);
    }

    internal static IEnumerable<string> Describe()
    {
        yield return "медслужба:";
        foreach (var l in NtcsBotAi.MedicTeam.Describe()) yield return "  " + l;
        foreach (var l in Ranks.Describe()) yield return l;
        foreach (var l in Nature.Describe()) yield return l;
        foreach (var l in Bonds.Describe()) yield return l;
        foreach (var l in Apprentice.Describe()) yield return l;
        foreach (var l in Kin.Describe()) yield return l;
        foreach (var l in Nicknames.Describe().Concat(Favours.Describe()).Concat(Games.Describe()).Concat(Feasts.Describe())) yield return l;
    }

    // ---------------------------------------------------------------- moving records to a new name

    /// <summary>
    /// A person's shown name changed (a rank put before it): every record of the mod kept under the old name — opinions, fears,
    /// quarrels, rumours, fines, the wanted list — moves to the new one. Goes through the static state of the mod's own classes
    /// (but those marked <see cref="KeepNamesAttribute"/>) and replaces each string equal to the old name: dictionary keys and
    /// values, set members, list items, tuple parts, fields of the mod's own records. Only whole-string matches: a line that
    /// mentions the name inside it is left as it was said.
    /// </summary>
    internal static int MigrateName(string old, string now) =>
        old == now || string.IsNullOrEmpty(old) ? 0 : MigrateNames(new Dictionary<string, string> { [old] = now });

    /// <summary>
    /// Renames waiting to be carried through the mod's memory: collected while the ranks are handed out and done in one pass. One pass
    /// per crewman (twenty at the start of a round) walked every static field of the mod twenty times — a 100 ms stall in one frame.
    /// </summary>
    private static readonly Dictionary<string, string> pendingRenames = new();

    internal static void QueueRename(string old, string now)
    {
        if (old == now || string.IsNullOrEmpty(old)) return;
        // A name renamed again before the pass: the first old name goes straight to the last new one.
        foreach (var k in pendingRenames.Where(p => p.Value == old).Select(p => p.Key).ToList()) pendingRenames[k] = now;
        if (!pendingRenames.ContainsKey(old)) pendingRenames[old] = now;
    }

    internal static int FlushRenames()
    {
        if (pendingRenames.Count == 0) return 0;
        var n = MigrateNames(new Dictionary<string, string>(pendingRenames));
        pendingRenames.Clear();
        return n;
    }

    internal static int MigrateNames(IReadOnlyDictionary<string, string> map)
    {
        if (map.Count == 0) return 0;
        var m = new Migration(map, typeof(Life).Assembly);
        foreach (var type in m.Asm.GetTypes())
        {
            if (type.IsGenericTypeDefinition || type.GetCustomAttribute<KeepNamesAttribute>() is not null) continue;
            if (type.Namespace?.StartsWith("NtcsLogistics") != true) continue;
            foreach (var f in type.GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (f.IsLiteral || typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                object? value;
                try { value = f.GetValue(null); } catch { continue; }
                if (value is null) continue;
                var (r, changed) = m.Replace(value);
                // Collections are changed in place; a plain field (a string, a tuple) is set anew.
                if (changed && (r is string || r?.GetType().IsValueType == true) && !f.IsInitOnly)
                {
                    try { f.SetValue(null, r); } catch { /* left as it was */ }
                }
            }
        }
        return m.Count;
    }

    private sealed class Migration(IReadOnlyDictionary<string, string> map, Assembly asm)
    {
        private readonly int shortest = map.Keys.Min(k => k.Length);
        internal readonly Assembly Asm = asm;
        internal int Count;
        private readonly HashSet<object> seen = new(ReferenceEqualityComparer.Instance);

        /// <summary>The value with the name replaced, and whether anything changed (a value type comes back as a new box).</summary>
        internal (object? Value, bool Changed) Replace(object? o)
        {
            switch (o)
            {
                case null: return (null, false);
                case string s:
                    if (map.TryGetValue(s, out var whole)) { Count++; return (whole, true); }
                    // Composite keys: «r:Иван Петров», «Иван Петров|Пётр Сидоров».
                    if (s.Length <= shortest + 1 || (s.IndexOf('|') < 0 && s.IndexOf(':') < 0)) return (s, false);
                    var r = s;
                    var bar = r.IndexOf('|');
                    if (bar > 0 && map.TryGetValue(r[..bar], out var head)) r = head + r[bar..];
                    var cut = Math.Max(r.LastIndexOf('|'), r.LastIndexOf(':'));
                    if (cut >= 0 && cut < r.Length - 1 && map.TryGetValue(r[(cut + 1)..], out var tail)) r = r[..(cut + 1)] + tail;
                    if (r == s) return (s, false);
                    Count++;
                    return (r, true);
                case Delegate or Random or Type: return (o, false);
            }
            var type = o.GetType();
            if (type.IsPrimitive || type.IsEnum || o is decimal or DateTime) return (o, false);
            if (!type.IsValueType && !seen.Add(o)) return (o, false);

            if (type.IsValueType)
            {
                // A tuple, or one of the mod's own structs: its fields, in a fresh box.
                if (!(o is ITuple || type.Assembly == Asm)) return (o, false);
                var box = o;
                var changed = false;
                foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    var (r, c) = Replace(f.GetValue(box));
                    if (!c) continue;
                    try { f.SetValue(box, r); changed = true; } catch { /* readonly: left */ }
                }
                return (box, changed);
            }
            if (o is IDictionary dict)
            {
                var rebuilt = new List<(object Key, object? Value)>();
                var any = false;
                foreach (DictionaryEntry e in dict)
                {
                    var (k, ck) = Replace(e.Key);
                    var (v, cv) = Replace(e.Value);
                    any |= ck || cv;
                    rebuilt.Add((k!, v));
                }
                if (!any) return (o, false);
                dict.Clear();
                foreach (var (k, v) in rebuilt) dict[k] = v;   // a key that collides with one already there: the later wins
                return (o, true);
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(HashSet<>))
            {
                var rebuilt = new List<object?>();
                var any = false;
                foreach (var i in (IEnumerable)o)
                {
                    var (r, c) = Replace(i);
                    any |= c;
                    rebuilt.Add(r);
                }
                if (!any) return (o, false);
                type.GetMethod("Clear")!.Invoke(o, null);
                var add = type.GetMethod("Add")!;
                foreach (var i in rebuilt) add.Invoke(o, [i]);
                return (o, true);
            }
            if (o is IList list)
            {
                var any = false;
                for (var i = 0; i < list.Count; i++)
                {
                    var (r, c) = Replace(list[i]);
                    if (!c) continue;
                    list[i] = r;
                    any = true;
                }
                return (o, any);
            }
            if (type.Assembly != Asm) return (o, false);   // the game's objects and collections: not ours

            // One of the mod's own records: its fields.
            var anyField = false;
            foreach (var f in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                var (r, c) = Replace(f.GetValue(o));
                if (!c) continue;
                anyField = true;
                if (r is string || r?.GetType().IsValueType == true)
                {
                    try { f.SetValue(o, r); } catch { /* readonly: left */ }
                }
            }
            return (o, anyField);
        }
    }
}
