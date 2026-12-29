using Barotrauma;
using Barotrauma.Networking;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;

namespace NtcsLogistics;

/// <summary>
/// The mod's settings in the game menu (the plugin settings of «РККФ»). One settings service for the whole mod: the medical engine
/// registers its own settings in the same one (two services of one package would save over each other's file). The server's value
/// applies (<see cref="SettingSyncMode.ServerAuthority"/>); clients allowed to manage the server's settings can change them.
/// </summary>
internal static class ModSettings
{
    internal static ISettingsService? Service { get; private set; }

    private static FloatSetting? visitChance;
    private static FloatSetting? botMode;
    private static FloatSetting? rankMode;
    private static FloatSetting? swearing;

    /// <summary>Takes the mod's settings service (before the medical engine starts, so it uses the same one).</summary>
    internal static void Take() => Service ??= PluginServiceProvider.GetService<ISettingsService>();

    internal static void Register()
    {
        if (Service is null) return;
        Service.RegisterSetting(visitChance = new FloatSetting("ntcslog.visitchance".ToIdentifier(), 10f, "РККФ: шанс корабля на миссию")
        {
            ToolTip = "Режим миссий: с каким шансом на уровне вообще появится чужая подлодка — РККФ, патруль Коалиции или сепаратистов, «Профсоюз», обычная ванильная. 0% — никогда, 100% — всегда.",
            Range = new Vector2(0f, 100f),
            // No step: the game's slider resets the bar to the stored value every frame and rounds each small mouse move to the step,
            // so a stepped slider barely moved (and one with two positions did not move at all). The label shows whole percents.
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => $"{MathF.Round(x)}%",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
        Service.RegisterSetting(emptyChance = new FloatSetting("ntcslog.emptychance".ToIdentifier(), 30f, "РККФ: пустые переходы в кампании")
        {
            ToolTip = "Кампания: с каким шансом на переходе не будет ни одной чужой подлодки. Арестный челнок приходит независимо от этого.",
            Range = new Vector2(0f, 100f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => $"{MathF.Round(x)}%",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
        Service.RegisterSetting(passerChance = new FloatSetting("ntcslog.passerchance".ToIdentifier(), 25f, "РККФ: обычные подлодки")
        {
            ToolTip = "Кампания: на какой доле переходов идёт обычная ванильная подлодка без фракции — плывёт от станции к станции и никого не трогает. "
                + "Вместе с пустыми переходами не больше 100%; всё, что осталось, — РККФ, патрули и остальные. "
                + "В режиме миссий — доля от тех раундов, где чужая подлодка вообще есть.",
            Range = new Vector2(0f, 100f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => $"{MathF.Round(x)}%",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
        Service.RegisterSetting(botMode = new FloatSetting("ntcslog.botmode".ToIdentifier(), 0f, "РККФ: боты экипажа")
        {
            ToolTip = "Без ботов (по умолчанию) — мод не добавляет ботов (останутся только те, что задал сервер). "
                + "Набор — в начале раунда мод добирает ботов по ролям: капитан, ассистент-штурман, инженер, два механика, два СБ, медик. "
                + "Легат — полный штат линкора «Легат» (20): капитан, штурман, 3 инженера, 4 механика, 8 СБ (по орудиям), 3 медика "
                + "(реаниматолог, хирург, травматолог); капитан на стоянках нанимает недостающих до этого штата. Работает и в режиме миссий.",
            Range = new Vector2(0f, 2f),
            StepValue = 0f,   // a stepped slider could not be moved; the value is read in thirds
            UseSlider = true,
            LabelFunc = x => x < 0.5f ? "без ботов" : x < 1.5f ? "набор (8 по ролям)" : "Легат (полный штат, 20)",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
        RegisterLife();
        RegisterMonitor();
        Service.RegisterSetting(botWipe = new FloatSetting("ntcslog.botwipe".ToIdentifier(), 1f, "РККФ: конец раунда, если погибли все боты")
        {
            ToolTip = "Погиб весь наш экипаж — и боты, и игроки (кроме случаев на аванпосте) — через 20 с раунд завершается сам, как при гибели всего экипажа: кампания возвращается к последнему сохранению. Пока жив хоть один игрок, раунд не прерывается. Выключено — раунд идёт дальше.",
            Range = new Vector2(0f, 1f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => x < 0.5f ? "выключено" : "включено",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
        Service.RegisterSetting(selfRunning = new FloatSetting("ntcslog.selfrunning".ToIdentifier(), 0f, "РККФ: кампания идёт сама")
        {
            ToolTip = "Кампания без участия игроков: зайди на свой сервер наблюдателем и оставь игру открытой. Боты сами выбирают путь и задания, "
                + "ходят от станции к станции, а после провала кампания загружается с последнего сохранения и продолжается (6 провалов подряд — стоп). "
                + "Пока жив хоть один игрок, не действует. Дневник — NtcsLogistics_Campaign.log в папке игры.",
            Range = new Vector2(0f, 1f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => x < 0.5f ? "выключено" : "включено",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
        Service.RegisterSetting(botsFinish = new FloatSetting("ntcslog.botsfinish".ToIdentifier(), 1f, "РККФ: боты доводят рейс без игроков")
        {
            ToolTip = "Все игроки погибли, без тела или в свободной камере, а боты пристыковали лодку к станции назначения — через 10 с рейс завершается как обычный: прогресс сохраняется. Так же с отходом от стоянки. Выключено — как в игре: без живого игрока рейс не засчитывается.",
            Range = new Vector2(0f, 1f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => x < 0.5f ? "выключено" : "включено",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
    }

    private static FloatSetting? botWipe, botsFinish, selfRunning;

    /// <summary>The campaign runs without any living player (<see cref="Autonomy"/>).</summary>
    internal static bool SelfRunning => (selfRunning?.Value ?? 0f) >= 0.5f;

    /// <summary>A sub brought to its destination by bots alone completes the round.</summary>
    internal static bool BotsFinish => (botsFinish?.Value ?? 1f) >= 0.5f;

    /// <summary>End the round by itself once every bot of our crew is dead.</summary>
    internal static bool EndRoundOnBotWipe => (botWipe?.Value ?? 1f) >= 0.5f;

    private static FloatSetting? monitor;

    /// <summary>Volume of the heart monitors at the operating tables and hospital beds (0 — off).</summary>
    internal static float MonitorVolume => Math.Clamp((monitor?.Value ?? 100f) / 100f, 0f, 1f);

    private static void RegisterMonitor()
    {
        Service!.RegisterSetting(monitor = new FloatSetting("ntcslog.monitor".ToIdentifier(), 100f, "РККФ: кардиомонитор у коек")
        {
            ToolTip = "Писк монитора у операционного стола и больничной койки Neurotrauma на каждый удар сердца лежащего пациента (тот же звук, что в окне здоровья), сплошной тон при асистолии. Громкость у каждого игрока своя; 0% — выключен.",
            Range = new Vector2(0f, 100f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => x < 0.5f ? "выключен" : $"{MathF.Round(x)}%",
            ShowInUI = true,
            SyncMode = SettingSyncMode.NoSync,
        });
    }

    private static void RegisterLife()
    {
        Service!.RegisterSetting(rankMode = new FloatSetting("ntcslog.ranks".ToIdentifier(), 1f, "РККФ: звания перед именем")
        {
            ToolTip = "Звания Устава РККФ перед именем (Краснофлотец, Мичман…): выключены, только у ботов, или у ботов и игроков. У игрока новое имя видно со следующего раунда.",
            Range = new Vector2(0f, 1f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => x < 0.33f ? "выключены" : x < 0.67f ? "только боты" : "боты и игроки",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
        Service.RegisterSetting(swearing = new FloatSetting("ntcslog.swearing".ToIdentifier(), 1f, "РККФ: мат в репликах")
        {
            ToolTip = "Матросы ругаются матом, когда пугаются, злятся, видят тварь бездны. Выключено — те же реакции без мата.",
            Range = new Vector2(0f, 1f),
            StepValue = 0f,
            UseSlider = true,
            LabelFunc = x => x < 0.5f ? "без мата" : "по-матросски",
            ShowInUI = true,
            SyncMode = SettingSyncMode.ServerAuthority,
            IsAllowedToSet = Allowed,
        });
    }

    /// <summary>0 — no ranks in names, 1 — bots only, 2 — bots and players.</summary>
    internal static int RankMode => (rankMode?.Value ?? 1f) switch { < 0.33f => 0, < 0.67f => 1, _ => 2 };

    /// <summary>The crew may swear.</summary>
    internal static bool Swearing => (swearing?.Value ?? 1f) >= 0.5f;

    private static bool Allowed(ISetting _, Client? client) => client is null || client.HasPermission(ClientPermissions.ManageSettings);

    /// <summary>The chance (0–1) that a mission-mode level gets a visiting sub at all.</summary>
    private static FloatSetting? emptyChance, passerChance;
    /// <summary>Campaign: the share of crossings with an ordinary vanilla sub of no faction.</summary>
    internal static double PasserChance => Math.Clamp((passerChance?.Value ?? 25f) / 100f, 0f, 1f);
    /// <summary>Campaign: the share of crossings with nobody else on them.</summary>
    internal static double EmptyChance => Math.Clamp((emptyChance?.Value ?? 30f) / 100f, 0f, 1f);
    internal static double VisitChance => Math.Clamp((visitChance?.Value ?? 10f) / 100f, 0f, 1f);

    /// <summary>The mod fills the campaign crew up to its roster of bots.</summary>
    internal static bool BotRoster => (botMode?.Value ?? 0f) >= 0.5f;

    /// <summary>The Legat's full complement (the right end of «боты экипажа»).</summary>
    internal static bool LegatRoster => (botMode?.Value ?? 0f) >= 1.5f;

    internal static void Detach()
    {
        Scrub(visitChance);
        Scrub(emptyChance);
        Scrub(passerChance);
        Scrub(botMode);
        Scrub(rankMode);
        Scrub(swearing);
        Scrub(monitor);
        Scrub(botWipe);
        Scrub(botsFinish);
        Scrub(selfRunning);
        visitChance = emptyChance = passerChance = botMode = rankMode = swearing = monitor = botWipe = botsFinish = selfRunning = null;
        Service = null;
    }

    private static SettingIsAllowedToSetDelegate? gameAllowed;

    /// <summary>
    /// On unload: puts the game's own functions back into a setting in place of the mod's (the label and the permission check). The
    /// game's settings menu can keep a setting after the mod is gone, and a function of the mod inside it holds the mod in memory.
    /// </summary>
    internal static void Scrub(ISetting? setting)
    {
        if (setting is null) return;
        try
        {
            gameAllowed ??= new BooleanSetting("ntcslog.scrub".ToIdentifier(), false, "").IsAllowedToSet;
            if (setting is FloatSetting f)
            {
                f.LabelFunc = Convert.ToString;
                f.IsAllowedToSet = gameAllowed;
            }
            else if (setting is BooleanSetting b) b.IsAllowedToSet = gameAllowed;
        }
        catch { /* closing */ }
    }
}
