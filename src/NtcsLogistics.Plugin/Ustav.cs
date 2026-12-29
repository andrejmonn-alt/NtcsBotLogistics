using Barotrauma;
using Barotrauma.Items.Components;
using Barotrauma.Networking;

namespace NtcsLogistics;

/// <summary>Radio channels of the RKKF charter (art. 31).</summary>
internal enum Channel { Emergency = 0, Command = 1, Guard = 2, Medic = 3, Engineer = 4, Mechanic = 5 }

/// <summary>
/// Communication by the RKKF charter (Устав РККФ, sections III, VI, VII): every report goes out on its block's channel with the
/// speaker's position — Командарм, КомКор/Гвардеец, Главный медик/Медик, Инженер, Механик, Навигатор — briefly and to the point
/// (art. 32). Emergencies, readiness levels and plans go on channel 0 (art. 31, 33, 39).
/// </summary>
internal static class Ustav
{
    /// <summary>The speaker's position under the charter. The first officer of a block heads it (КомКор, Главный медик).</summary>
    internal static string Title(Character c)
    {
        var job = c.Info?.Job?.Prefab.Identifier.Value ?? "";
        bool Head() => Character.CharacterList.Where(o => !o.IsDead && o.IsOurCrew() && o.HasJob(job)).OrderBy(o => o.ID).FirstOrDefault() == c;
        return job switch
        {
            "captain" => "Командарм",
            "securityofficer" => Head() ? "КомКор" : "Гвардеец",
            "medicaldoctor" => Head() ? "Главный медик" : "Медик",
            "engineer" => "Инженер",
            "mechanic" => "Механик",
            "assistant" => "Навигатор",
            _ => "Краснофлотец",
        };
    }

    internal static Channel ChannelOf(Character c) => (c.Info?.Job?.Prefab.Identifier.Value ?? "") switch
    {
        "captain" or "assistant" => Channel.Command,
        "securityofficer" => Channel.Guard,
        "medicaldoctor" => Channel.Medic,
        "engineer" => Channel.Engineer,
        "mechanic" => Channel.Mechanic,
        _ => Channel.Command,
    };

    /// <summary>
    /// Our crew: the players' team (Team1). The game's own "player team" also includes Team2, which events use for pirates and
    /// other hostile NPCs — so pirates counted as crew: killing them was punished, and officers tried to arrest them instead of
    /// shooting. Outpost people (FriendlyNPC) are not crew either.
    /// </summary>
    internal static bool IsOurCrew(this Character c) => c.TeamID == CharacterTeamType.Team1;

    /// <summary>
    /// An enemy: a monster (not a pet, not one on our side), or a hostile human — pirates and other event NPCs (Team2 or no team),
    /// or outpost people who turned hostile. Used for contact reports, turrets, readiness, and "danger near" for divers.
    /// </summary>
    internal static bool IsHostile(this Character c)
    {
        return !c.IsDead && !c.Removed && c.WasHostile();
    }

    /// <summary>The same for the dead: whether he was an enemy.</summary>
    internal static bool WasHostile(this Character c)
    {
        if (c.IsOurCrew()) return false;
        if (c.AIController is EnemyAIController enemy) return enemy.PetBehavior is null;
        return c.IsHuman && (c.TeamID is CharacterTeamType.Team2 or CharacterTeamType.None || c.IsFriendlyNPCTurnedHostile);
    }

    /// <summary>How an enemy is named in a report: monsters by species, people as "враждебный экипаж (имя)".</summary>
    internal static string ContactName(Character c) => c.IsHuman ? $"враждебный экипаж ({c.Name})" : c.DisplayName;

    /// <summary>A report on the radio by the charter: «[К2] КомКор Иванов: …».</summary>
    internal static bool Report(this Character c, string text, Channel? channel = null, float delay = 0, Identifier identifier = default,
        float minDurationBetweenSimilar = 0)
    {
        var ch = channel ?? ChannelOf(c);
        // Someone not of our crew (an RKKF sub's mechanic on a mining trip): marked with whose he is, so nobody takes him for one of ours.
        var who = c.IsOurCrew() ? $"{Title(c)} {c.Name}" : $"{Whose(c)}, {Title(c).ToLowerInvariant()} {c.Name}";
        return Radio(c, $"[К{(int)ch}] {who}: {text}", (int)ch, delay, identifier, minDurationBetweenSimilar);
    }

    /// <summary>Whose man a stranger is: the visiting sub's side, the RKKF by his own type, the station, or simply another crew.</summary>
    private static string Whose(Character c) =>
        Rkkf.VisitOf(c) is { } visit ? visit is PatrolVisit p ? $"патруль {p.Of}" : visit is PasserVisit ? $"«{visit.Name}»" : "РККФ"
        : (c.Info?.HumanPrefabIds.NpcIdentifier.Value ?? "").Contains("rkkf", StringComparison.OrdinalIgnoreCase) ? "РККФ"
        : c.TeamID == CharacterTeamType.FriendlyNPC ? "станция" : "чужой экипаж";

    private static readonly Dictionary<(ushort, Identifier), double> lastSaid = new();

    /// <summary>
    /// A line on the radio channel <paramref name="channel"/>: a player hears it when his headset is set to that channel, or to 0
    /// (channel 0 hears everything). In multiplayer it goes to each such player by name; in single player the local player's headset
    /// decides. Repeats of the same line within <paramref name="minDurationBetweenSimilar"/> seconds are dropped.
    /// </summary>
    internal static bool Radio(Character speaker, string text, int channel, float delay = 0, Identifier identifier = default, float minDurationBetweenSimilar = 0)
    {
        if (!identifier.IsEmpty)
        {
            var key = (speaker.ID, identifier);
            if (lastSaid.TryGetValue(key, out var at) && Timing.TotalTime - at < minDurationBetweenSimilar) return false;
            lastSaid[key] = Timing.TotalTime;
        }
        if (delay > 0) Later.Invoke(() => Enqueue(speaker, text, channel), delay);
        else Enqueue(speaker, text, channel);
        return true;
    }

    // ---------------------------------------------------------------- the radio's pace

    /// <summary>
    /// The radio speaks one line at a time, one every 2.5 s: in a fight a dozen reports at once covered the screen with boxes.
    /// Channel 0 (commands, alarms) goes first; when more than five wait, the oldest routine report is dropped.
    /// </summary>
    private static readonly List<(Character Who, string Text, int Channel)> outbox = new();
    private static double nextOut;
    private const float RadioGap = 2.5f;
    private const int MaxWaiting = 5;

    private static void Enqueue(Character who, string text, int channel)
    {
        outbox.Add((who, text, channel));
        while (outbox.Count > MaxWaiting)
        {
            var i = outbox.FindIndex(o => o.Channel != 0);
            outbox.RemoveAt(i < 0 ? 0 : i);
        }
    }

    /// <summary>Called every frame on the server: collected reports are sent as one line, and the next waiting line goes out.</summary>
    internal static void Pump()
    {
        var now = Timing.TotalTime;
        if (digests.Count > 0)
        foreach (var (key, d) in digests.ToList())
        {
            if (now - d.At < DigestWait) continue;
            digests.Remove(key);
            // At most one such summary of a kind in 20 s, with at most six entries — the radio is not a roll call.
            var items = d.Items.Count > 6 ? d.Items.Take(6).Append($"ещё {d.Items.Count - 6}") : d.Items;
            if (!d.Who.IsDead && !d.Who.Removed && d.Items.Count > 0)
                d.Who.Report(d.Head + string.Join(", ", items) + ".", d.Channel, identifier: $"ntcslogistics.digest.{key}".ToIdentifier(), minDurationBetweenSimilar: 20);
        }
        if (outbox.Count == 0 || now < nextOut) return;
        var first = outbox.FindIndex(o => o.Channel == 0);
        var (who, text, channel) = outbox[first < 0 ? 0 : first];
        outbox.RemoveAt(first < 0 ? 0 : first);
        Deliver(who, text, channel);
        nextOut = now + RadioGap;
    }

    private sealed class Digest
    {
        public Character Who = null!;
        public string Head = "";
        public Channel Channel;
        public double At;
        public readonly List<string> Items = new();
    }

    private static readonly Dictionary<string, Digest> digests = new();
    private const float DigestWait = 3;

    /// <summary>
    /// A report that comes in a burst (every gunner taking his post, every contact on the sonar): collected for 3 s and said once by
    /// the first speaker — «Цель снизу. Посты: Прожектор — Flowers; Магнитная пушка — Carroll.»
    /// </summary>
    internal static void Collect(string key, Character who, Channel channel, string head, string item)
    {
        if (!digests.TryGetValue(key, out var d)) digests[key] = d = new Digest { Who = who, Head = head, Channel = channel, At = Timing.TotalTime };
        if (!d.Items.Contains(item)) d.Items.Add(item);
    }

    /// <summary>
    /// A notice that slides in on every player's screen like the game's own mission and event notices (the in-game message box), on
    /// any headset channel. The game's server-message parser treats '/', '=' and '~' as markup, so they are replaced.
    /// </summary>
    /// <summary>
    /// Was anyone hurt by this attack? Only wounds count — damage, bleeding, burns, poison — never a medicine. Treatment is no attack:
    /// the health interface, the surgery tools and an item applied to a patient do not go through the game's attacks at all; and a
    /// blow struck with a medical item in hand (a syringe stuck into a patient) is not counted either.
    /// </summary>
    internal static bool Hurt(Character attacker, AttackResult result)
    {
        // The game's own amputation (a bone saw in the health window) is treatment, though the game deals it as wounds.
        if (Amputation.By(attacker)) return false;
        // A medical item in hand excuses only when no weapon is held: a knife in one hand and a bandage in the other is still a knife.
        static bool Medical(Item i) => i.Prefab.Category.HasFlag(MapEntityCategory.Medical) || i.HasTag("medical".ToIdentifier());
        var weapon = attacker.HeldItems.Any(i => !Medical(i) && (i.Prefab.Category.HasFlag(MapEntityCategory.Weapon)
            || i.Components.Any(c => c.GetType().Name is "MeleeWeapon" or "RangedWeapon")));
        // A poison given by hand is an attack, medical item or not: a player put cyanide into the captain (16:28) and it was "not
        // counted". Treatment never comes through here (see above), so a poison that does is meant.
        if (result.Afflictions?.Any(a => a.Strength >= 1 && !a.Prefab.IsBuff && (a.Prefab.AfflictionType == "poison"
                || a.Prefab.Identifier.Value is var pid && (pid.Contains("poison") || pid.Contains("cyanide")))) == true) return true;
        if (!weapon && attacker.HeldItems.Any(Medical)) return false;
        // Fire from the sub's guns while monsters are close (a torpedo bursting by the hull, a laser bolt): the splash that reaches a
        // crewmate is friendly fire in battle. The captain was reported to security for "beating" the navigator with a torpedo at raptors.
        if (!weapon && (attacker.SelectedItem is not null || result.Afflictions?.Any(a => a.Prefab.Identifier == "explosiondamage") == true)
            && Character.CharacterList.Any(m => m.IsHostile() && m.IsHuman == false && Microsoft.Xna.Framework.Vector2.Distance(m.WorldPosition, attacker.WorldPosition) < 4000))
            return false;
        // A welder's sparks are an accident (the security office already said so), not a blow: they were being counted as "the last who
        // hurt him", and a crewmate who had brushed someone with the torch was named his killer.
        if (!weapon && attacker.HeldItems.Any(i => i.Prefab.Identifier.Value.Contains("weld"))) return false;
        // A syringe gun is a weapon, but its dart carries a medicine: the needle's scratch is treatment, not an attack.
        if (attacker.HeldItems.Any(i => i.Prefab.Identifier.Value.Contains("syringegun")) && result.Damage < 5) return false;
        // A scratch below half a point is not a blow (the log was full of "урон 0").
        return result.Damage >= 0.5f || result.Afflictions?.Any(a => a.Strength >= 0.5f && !a.Prefab.IsBuff
            && (a.Prefab.AfflictionType == "damage" || a.Prefab.AfflictionType == "bleeding" || a.Prefab.AfflictionType == "burn"
                || a.Prefab.AfflictionType == "poison")) == true;
    }

    /// <summary>A notice on one player's screen only (a warning to him), whatever his headset channel. A bot gets nothing.</summary>
    internal static void Notice(Character player, string text, string icon = "")
    {
        if (player.IsBot) return;
        text = text.Replace('/', '∕').Replace('=', '-').Replace('~', '-');
#if SERVER
        if (GameMain.Server is { } server)
        {
            if (server.ConnectedClients.FirstOrDefault(c => c.Character == player) is { } client)
            {
                var msg = ChatMessage.Create("", text, ChatMessageType.ServerMessageBoxInGame, null);
                msg.IconStyle = icon;
                server.SendDirectChatMessage(msg, client);
            }
            return;
        }
#endif
#if CLIENT
        if (GameMain.NetworkMember is null && Character.Controlled == player)
            _ = new GUIMessageBox("", text, Array.Empty<LocalizedString>(), type: GUIMessageBox.Type.InGame, iconStyle: icon);
#endif
    }

#if SERVER
    /// <summary>A notice to one client, with or without a living character (a spectator).</summary>
    internal static void Notice(Client client, string text)
    {
        var msg = ChatMessage.Create("", text.Replace('/', '∕').Replace('=', '-').Replace('~', '-'), ChatMessageType.ServerMessageBoxInGame, null);
        msg.IconStyle = "";
        GameMain.Server?.SendDirectChatMessage(msg, client);
    }
#endif

    internal static void Banner(string text, string icon = "")
    {
        text = text.Replace('/', '∕').Replace('=', '-').Replace('~', '-');
#if SERVER
        if (GameMain.Server is { } server)
        {
            foreach (var client in server.ConnectedClients)
            {
                var msg = ChatMessage.Create("", text, ChatMessageType.ServerMessageBoxInGame, null);
                msg.IconStyle = icon;
                server.SendDirectChatMessage(msg, client);
            }
            return;
        }
#endif
#if CLIENT
        if (GameMain.NetworkMember is null)
            _ = new GUIMessageBox("", text, Array.Empty<LocalizedString>(), type: GUIMessageBox.Type.InGame, iconStyle: icon);
#endif
    }

    /// <summary>
    /// A line in the chat for those who watch (spectators, the dead): the radio reaches only a living man with a headset, and the owner who
    /// left the campaign to the bots saw no countdown and thought the captain was not going to cast off.
    /// </summary>
    internal static void ToWatchers(string text)
    {
#if SERVER
        if (GameMain.Server is not { } server) return;
        foreach (var client in server.ConnectedClients)
            if (client.Character is null or { IsDead: true }) server.SendDirectChatMessage(text, client, ChatMessageType.Server);
#endif
    }

    /// <summary>The channel of a character's headset; null without one.</summary>
    internal static int? HeadsetChannel(Character c) =>
        c.Inventory?.GetItemInLimbSlot(InvSlotType.Headset)?.GetComponent<WifiComponent>()?.Channel;

    /// <summary>
    /// The alert horn (content/Sounds/alert.ogg, one blast) when the readiness level goes up. Every player's own game plays it: the
    /// server's notice reaches each client as an in-game message box, and this watches for a new one that declares a level.
    /// </summary>
    /// <summary>
    /// The mod's own folder among the enabled packages. Found by its files, not its name: on the Workshop it is called «РККФ», and the
    /// old lookup by "NTCS Bot Logistics" found nothing there — so the horn never loaded.
    /// </summary>
    private static string? cachedModDir;

    /// <summary>The mod's folder (found once and kept; tester's fix).</summary>
    internal static string? ModDir()
    {
        if (cachedModDir != null) return cachedModDir;
        foreach (var p in ContentPackageManager.EnabledPackages.All)
        {
            var dir = p.Dir;
            if (string.IsNullOrEmpty(dir)) continue;
            if (System.IO.File.Exists(System.IO.Path.Combine(dir, "Rkkf", "missions.xml")) && System.IO.Directory.Exists(System.IO.Path.Combine(dir, "Sounds")))
            {
                cachedModDir = System.IO.Path.GetFullPath(dir);
                return cachedModDir;
            }
        }
        return null;
    }

    internal static class Alarm
    {
        internal const string Marker = "Объявляю «";
        /// <summary>The undocking countdown's notice (1 min, 30 s, 10 s): the horn sounds for it too.</summary>
        internal const string DepartMarker = "До отстыковки";
        /// <summary>A plan of art. 39 («ПЛАН «Щит»» …): its own alarm (content/Sounds/plan.ogg), played to the end.</summary>
        internal const string PlanMarker = "ПЛАН «";
        /// <summary>An abyss creature within 200 m with a captain aboard (<see cref="AbyssWatch"/>): content/Sounds/abyss.ogg.</summary>
        internal const string AbyssMarker = AbyssWatch.Marker;

        /// <summary>The plugin's console output (set by the plugin).</summary>
        internal static Action<string, Microsoft.Xna.Framework.Color?>? Print;
#if !CLIENT
        internal static string Test() => "гудок играет только в игре у игроков, не на сервере";
#endif
#if CLIENT
        private static readonly HashSet<GUIComponent> seen = new();
        private static Barotrauma.Sounds.Sound? sound;
        /// <summary>The plan alarm: a local file (kept out of the public repository); without it the horn sounds instead.</summary>
        private static Barotrauma.Sounds.Sound? planSound;
        private static bool planLoaded;
        /// <summary>The abyss alarm: a local file too; without it the horn.</summary>
        private static Barotrauma.Sounds.Sound? abyssSound;
        private static bool abyssLoaded;

        private static string status = "звук ещё не загружался";

        // The game loads an .ogg in the background (Sound.Loading): played at once after loading, it stayed silent. So the horn is loaded
        // ahead, at the first update of the game, and a horn asked for while it still loads waits for it (up to 5 s).
        private static double pendingUntil;
        // The message boxes are looked through 4 times a second, not every frame (tester's fix).
        private static double nextBoxScan;

        internal static void Update()
        {
            if (sound is null && status == "звук ещё не загружался") Load();
            if (!planLoaded) PlanSound();
            if (!abyssLoaded) AbyssSound();
            var now = Timing.TotalTime;
            if (pendingUntil > 0)
            {
                if (sound is { Loading: false }) { pendingUntil = 0; Start(); }
                else if (now > pendingUntil) { pendingUntil = 0; status = "звук не успел загрузиться за 5 с"; }
            }
            if (now < nextBoxScan) return;
            nextBoxScan = now + 0.25;
            if (GUIMessageBox.MessageBoxes.Count == 0)
            {
                if (seen.Count > 0) seen.Clear();
                return;
            }
            foreach (var box in GUIMessageBox.MessageBoxes)
            {
                if (!seen.Add(box) || box is not GUIMessageBox mb) continue;
                var text = $"{mb.Header?.Text.SanitizedValue} {mb.Text?.Text.SanitizedValue}";
                if (text.Contains(AbyssMarker) && AbyssSound() is { } abs)
                {
                    StartPlan(abs);
                    Print?.Invoke($"тревога, бездна: {status}", Microsoft.Xna.Framework.Color.Orange);
                }
                else if (text.Contains(PlanMarker) && PlanSound() is { } ps)
                {
                    StartPlan(ps);
                    Print?.Invoke($"тревога, план: {status}", Microsoft.Xna.Framework.Color.Orange);
                }
                else if (text.Contains(Marker) || text.Contains(DepartMarker) || text.Contains(PlanMarker) || text.Contains(AbyssMarker))
                {
                    Play();
                    Print?.Invoke($"тревога: {status}", Microsoft.Xna.Framework.Color.Orange);
                }
            }
            if (seen.Count > GUIMessageBox.MessageBoxes.Count) seen.RemoveWhere(b => !GUIMessageBox.MessageBoxes.Contains(b));
        }

        /// <summary>Frees the loaded sounds and the alarm's state on unload (tester's leak fix: the OpenAL sounds stayed).</summary>
        internal static void Dispose()
        {
            try { sound?.Dispose(); } catch { /* closing */ }
            try { planSound?.Dispose(); } catch { /* closing */ }
            try { abyssSound?.Dispose(); } catch { /* closing */ }
            sound = null;
            planSound = null;
            planLoaded = false;
            abyssSound = null;
            abyssLoaded = false;
            pendingUntil = 0.0;
            nextBoxScan = 0.0;
            seen.Clear();
            Print = null;
            lastSaid.Clear();
            outbox.Clear();
            digests.Clear();
            cachedModDir = null;
        }

        /// <summary>«ntcslog alarm»: plays the horn here and says what happened (for checking the sound on a player's own game).</summary>
        internal static string Test()
        {
            Play();
            return $"тревога, проверка: {status}";
        }

        private static Barotrauma.Sounds.Sound? PlanSound()
        {
            if (planLoaded) return planSound is { Loading: false } ? planSound : null;
            planLoaded = true;
            try
            {
                var path = ModDir() is { } dir ? System.IO.Path.Combine(dir, "Sounds", "plan.ogg") : null;
                if (path is not null && System.IO.File.Exists(path) && GameMain.SoundManager is { Disabled: false } manager)
                    planSound = manager.LoadSound(path);
            }
            catch (Exception ex)
            {
                status = $"ошибка загрузки звука плана: {ex.GetType().Name}: {ex.Message}";
            }
            return null;   // loads in the background: ready from the next plan on (loaded ahead in Update)
        }

        private static Barotrauma.Sounds.Sound? AbyssSound()
        {
            if (abyssLoaded) return abyssSound is { Loading: false } ? abyssSound : null;
            abyssLoaded = true;
            try
            {
                var path = ModDir() is { } dir ? System.IO.Path.Combine(dir, "Sounds", "abyss.ogg") : null;
                if (path is not null && System.IO.File.Exists(path) && GameMain.SoundManager is { Disabled: false } manager)
                    abyssSound = manager.LoadSound(path);
            }
            catch (Exception ex)
            {
                status = $"ошибка загрузки звука бездны: {ex.GetType().Name}: {ex.Message}";
            }
            return null;   // loaded ahead in Update
        }

        private static void StartPlan(Barotrauma.Sounds.Sound s)
        {
            try
            {
                // All the channels of the game's sounds taken (a battle around a spectator's camera): through those of the interface.
                var channel = s.Play(1f, Barotrauma.Sounds.SoundManager.SoundCategoryDefault) ?? s.Play(1f, Barotrauma.Sounds.SoundManager.SoundCategoryUi);
                status = channel is null ? "игра не дала звуковой канал" : "сигнал плана играет";
            }
            catch (Exception ex)
            {
                status = $"ошибка звука: {ex.GetType().Name}: {ex.Message}";
            }
        }

        private static void Load()
        {
            try
            {
                var dir = ModDir();
                var path = dir is null ? null : System.IO.Path.Combine(dir, "Sounds", "alert.ogg");
                if (path is null) { status = "папка мода не найдена среди включённых пакетов"; return; }
                if (!System.IO.File.Exists(path)) { status = $"нет файла {path} — переустанови мод (deploy.ps1)"; return; }
                if (GameMain.SoundManager is not { Disabled: false } manager) { status = "звук в игре выключен"; return; }
                sound = manager.LoadSound(path);
                status = "звук загружен";
            }
            catch (Exception ex)
            {
                status = $"ошибка загрузки звука: {ex.GetType().Name}: {ex.Message}";
            }
        }

        private static void Play()
        {
            if (sound is null) Load();
            if (sound is null) return;
            if (sound.Loading) { pendingUntil = Timing.TotalTime + 5; status = "звук догружается, гудок через миг"; return; }
            Start();
        }

        private static void Start()
        {
            try
            {
                var channel = sound!.Play(1f, Barotrauma.Sounds.SoundManager.SoundCategoryDefault) ?? sound!.Play(1f, Barotrauma.Sounds.SoundManager.SoundCategoryUi);
                status = channel is null ? "игра не дала звуковой канал (громкость звука 0 или все каналы заняты)" : "гудок играет";
            }
            catch (Exception ex)
            {
                status = $"ошибка звука: {ex.GetType().Name}: {ex.Message}";
            }
        }
#endif
    }

    private static void Deliver(Character speaker, string text, int channel)
    {
        if (speaker.Removed || speaker.IsDead) return;
#if SERVER
        if (GameMain.Server is { } server)
        {
            foreach (var client in server.ConnectedClients)
                if (client.Character is { IsDead: false } listener && HeadsetChannel(listener) is { } ch && (ch == 0 || ch == channel))
                    server.SendDirectChatMessage(ChatMessage.Create(speaker.Name, text, ChatMessageType.Radio, speaker), client);
            return;
        }
#endif
        // Single player: the local player's headset decides (without one he hears it as before).
        if (Character.Controlled is { } me && HeadsetChannel(me) is { } mine && mine != 0 && mine != channel) return;
        speaker.Speak(text);
    }

    /// <summary>The sub's identification code for the radio exchange before docking (art. 26): stable for a sub's name.</summary>
    internal static string Code(Submarine sub)
    {
        var name = sub.Info?.Name ?? "подлодка";
        var hash = name.Aggregate(17, (h, ch) => unchecked(h * 31 + ch));
        return $"РККФ-{Math.Abs(hash % 9000) + 1000}";
    }

    internal static string CallSign(Submarine sub) => sub.Info?.DisplayName.Value is { Length: > 0 } n ? n : sub.Info?.Name ?? "подлодка";
}
