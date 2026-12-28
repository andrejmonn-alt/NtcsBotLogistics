using Barotrauma;
using NtcsBotAi.Core;
using System.Reflection;

namespace NtcsBotAi;

/// <summary>
/// NT surgical kit tools (scalpel, forceps, retractors, drill, saw) triggered the way the NT server triggers a
/// health interface button (<c>NT.HUIButtonTreatment</c>): <c>Initialization.NTItemsLoader.Get(id)</c> with
/// <c>ItemUpdateFunctionInfos(null, NTHuman(surgeon), NTHuman(patient), limb)</c>, after the same checks it makes.
/// All by reflection over public types, without patching; any failure turns surgery off with the reason and never throws.
/// </summary>
internal sealed class NtSurgeryPort
{
    /// <summary>Reach and minimum interval between actions that the NT server requires of a button.</summary>
    private const float Reach = 200;
    private const double MinIntervalSeconds = 0.4;

    private const string KitId = "surgerykit";

    /// <summary>Refusal due to the minimum interval: try again next frame, not a failure.</summary>
    internal const string TooSoon = "too soon";

    /// <summary>Tool that proves the routines are registered: without it NT has not finished loading yet.</summary>
    private const string ProbeTool = "advscalpel";

    private const BindingFlags PublicStatic = BindingFlags.Public | BindingFlags.Static;

    private object? loader;
    private MethodInfo? get;
    private MethodInfo? humanOf;
    private ConstructorInfo? infos;
    private readonly Dictionary<ushort, double> lastUse = [];

    internal static NtSurgeryPort Create()
    {
        var port = new NtSurgeryPort();
        port.Discover();
        return port;
    }

    internal bool Available => infos is not null;

    internal string Status { get; private set; } = "has not looked for Neurotrauma yet";

    /// <summary>Looks again: NT's C# loads after this plugin and may be reloaded into a new assembly.</summary>
    internal void Discover()
    {
        loader = null;
        get = null;
        humanOf = null;
        infos = null;
        try
        {
            Assembly? nt = null;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                if (assembly.GetType("Neurotrauma.Initialization") is not null && assembly.GetType("Neurotrauma.NTHuman") is not null)
                    nt = assembly;
            if (nt is null)
            {
                Status = "Neurotrauma C# has not loaded yet";
                return;
            }

            var human = nt.GetType("Neurotrauma.NTHuman")!;
            var foundLoader = nt.GetType("Neurotrauma.Initialization")!.GetField("NTItemsLoader", PublicStatic)?.GetValue(null);
            var foundGet = foundLoader?.GetType().GetMethod("Get", [typeof(string)]);
            var foundHumanOf = human.GetMethod("getNTHumanFromCharacter", PublicStatic, [typeof(Character)]);
            // Constructor with the game's Item and Limb: proves NT uses the same types we do.
            var foundInfos = nt.GetType("Neurotrauma.NTItems+ItemUpdateFunctionInfos")?.GetConstructor([typeof(Item), human, human, typeof(Limb)]);
            if (foundLoader is null || foundGet is null || foundHumanOf is null || foundInfos is null)
            {
                Status = "NT button routine has an unexpected shape";
                return;
            }
            if (foundGet.Invoke(foundLoader, [ProbeTool]) is not Delegate)
            {
                Status = "NT surgery routines not registered yet";
                return;
            }

            (loader, get, humanOf, infos) = (foundLoader, foundGet, foundHumanOf, foundInfos);
            Status = "through the NT button routine";
        }
        catch (Exception ex)
        {
            Status = $"{ex.GetType().Name}: {ex.Message}";
            infos = null;
        }
    }

    internal void RetryIfUnavailable()
    {
        if (Available) return;
        Discover();
        if (Available) Log.Info("surgery", $"available {Status}");
    }

    /// <summary>One action of tool <paramref name="toolId"/> on the site; <c>false</c> with the reason if NT would refuse it.</summary>
    internal bool UseKitTool(Character surgeon, Character patient, BodySite site, string toolId, out string? refusal)
    {
        var now = Timing.TotalTime;
        var limb = LimbMap.FindLimb(patient, site);
        refusal = !Available ? $"surgery unavailable ({Status})"
            : surgeon.IsDead || surgeon.IsIncapacitated ? "surgeon incapacitated"
            : patient.Removed || patient.IsDead ? "patient absent"
            : limb is null ? "limb absent"
            // The kit, or the tool itself in hand or pockets (NT's routine is the same; a loose scalpel works like the kit's button).
            : surgeon.Inventory?.FindItemByIdentifier(KitId.ToIdentifier(), recursive: true) is null
              && surgeon.Inventory?.FindItemByIdentifier(toolId.ToIdentifier(), recursive: true) is null
              // The organ cuts are modes of the scalpel, not items of their own.
              && !(toolId.StartsWith("organscalpel", StringComparison.Ordinal) && surgeon.Inventory?.FindItemByIdentifier(ProbeTool.ToIdentifier(), recursive: true) is not null) ? "no surgical kit"
            : patient != surgeon && !surgeon.CanInteractWith(patient, Reach) ? "out of reach"
            : lastUse.TryGetValue(surgeon.ID, out var last) && now < last + MinIntervalSeconds ? TooSoon
            : null;
        if (refusal is not null) return false;
        try
        {
            if (get!.Invoke(loader, [toolId]) is not Delegate tool)
            {
                refusal = $"tool {toolId} has no routine in NT";
                return false;
            }
            var user = humanOf!.Invoke(null, [surgeon]);
            var target = humanOf.Invoke(null, [patient]);
            if (user is null || target is null)
            {
                refusal = "character not in the NT registry";
                return false;
            }
            lastUse[surgeon.ID] = now;
            tool.DynamicInvoke(infos!.Invoke([null, user, target, limb]));
            return true;
        }
        catch (Exception ex)
        {
            // Failure inside NT or a changed shape: turn surgery off instead of repeating the error at every step.
            var cause = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            Status = $"failed to use {toolId}: {cause.GetType().Name}: {cause.Message}";
            infos = null;
            refusal = $"surgery unavailable ({Status})";
            Log.Warn("surgery", Status);
            return false;
        }
    }
}
