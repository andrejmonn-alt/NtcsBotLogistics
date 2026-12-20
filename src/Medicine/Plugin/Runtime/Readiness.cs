using Barotrauma;

namespace NtcsBotAi;

/// <summary>Profile readiness in the game: whether the medical mod's content package is enabled, and which version.</summary>
internal static class Readiness
{
    internal static bool PackageEnabled(string packageName, out string? version)
    {
        var package = ContentPackageManager.EnabledPackages.All.FirstOrDefault(p => p.Name == packageName);
        version = package?.ModVersion;
        return package is not null;
    }
}
