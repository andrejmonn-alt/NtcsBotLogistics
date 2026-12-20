using System.Reflection;

namespace NtcsBotAi.Core;

/// <summary>Outcome of <see cref="LinkCheck.Run"/>: how many references resolved and what did not, one message each.</summary>
public sealed record LinkReport(int Resolved, IReadOnlyList<string> Unresolved);

/// <summary>
/// Resolves every type and member a module references from other assemblies, as the runtime does on the first call.
/// A game update that removes or changes the signature of something the plugin calls (Barotrauma 1.15.38 added a parameter
/// to <c>HumanAIController.IsFriendly</c>) would otherwise break the plugin one call at a time with
/// <see cref="MissingMethodException"/>; checked at load, it is found at once and named.
/// </summary>
public static class LinkCheck
{
    private const int TypeRefTable = 0x01000000;
    private const int MemberRefTable = 0x0A000000;
    private const int MaxRow = 0x00FFFFFF;

    public static LinkReport Run(Module module)
    {
        var resolved = 0;
        var unresolved = new List<string>();
        foreach (var table in new[] { TypeRefTable, MemberRefTable })
            for (var row = 1; row <= MaxRow; row++)
            {
                try
                {
                    if (table == TypeRefTable) module.ResolveType(table | row);
                    else module.ResolveMember(table | row);
                    resolved++;
                }
                catch (ArgumentOutOfRangeException)
                {
                    break; // past the last row of the table
                }
                catch (ArgumentException)
                {
                    // A member of a generic type instantiated over the caller's own type parameters: needs a context to resolve.
                }
                catch (Exception ex) when (ex is TypeLoadException or MissingMemberException or IOException or BadImageFormatException)
                {
                    if (!unresolved.Contains(ex.Message)) unresolved.Add(ex.Message);
                }
            }
        return new LinkReport(resolved, unresolved);
    }
}
