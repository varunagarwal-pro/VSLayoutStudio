using System.Collections.Immutable;
using System.Text.RegularExpressions;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Parsing;

/// <summary>
/// Diffs imported component/workload IDs against a live Microsoft CatalogSnapshot.
/// Detects valid IDs, proactively flags version-pinned IDs (VC.14.xx / SDK.26xxx) that
/// will not roll forward automatically, identifies redundant sub-components, resolves
/// version-drifted IDs to their latest active successor, and flags out-of-support/removed IDs.
/// </summary>
public static partial class MigrationResolver
{
    public static bool IsVersionPinnedId(string id) =>
        PinnedMsvcRegex().IsMatch(id) || PinnedSdkRegex().IsMatch(id);

    public static MigrationReport Analyze(
        IEnumerable<string> requestedIds,
        CatalogSnapshot liveCatalog,
        bool includeRecommended,
        bool includeOptional)
    {
        ArgumentNullException.ThrowIfNull(requestedIds);
        ArgumentNullException.ThrowIfNull(liveCatalog);

        var distinctIds = requestedIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var selectedWorkloads = distinctIds
            .Where(id => liveCatalog.SelectableById.TryGetValue(id, out var p) && p.IsWorkload)
            .ToArray();

        var coveredByWorkloads = liveCatalog.ExpandDependencies(
            selectedWorkloads,
            includeRecommended,
            includeOptional);

        var items = ImmutableArray.CreateBuilder<ComponentMigrationItem>(distinctIds.Length);

        foreach (var id in distinctIds)
        {
            if (liveCatalog.SelectableById.TryGetValue(id, out var exactPkg))
            {
                if (exactPkg.OutOfSupport)
                {
                    var replacement = FindBestReplacement(id, liveCatalog, excludeOutOfSupport: true);
                    items.Add(new ComponentMigrationItem(
                        OriginalId: id,
                        Status: MigrationStatus.OutOfSupport,
                        SuggestedReplacementId: replacement?.Id,
                        DisplayName: exactPkg.DisplayName,
                        Reason: replacement is not null
                            ? $"Marked Out-of-Support by Microsoft. Newer supported equivalent available: {replacement.Id}."
                            : "Marked Out-of-Support by Microsoft. Consider removing to keep the layout secure."));
                }
                else if (IsVersionPinnedId(id))
                {
                    var evergreen = FindBestReplacement(id, liveCatalog, excludeOutOfSupport: true);
                    items.Add(new ComponentMigrationItem(
                        OriginalId: id,
                        Status: MigrationStatus.Valid,
                        SuggestedReplacementId: evergreen?.Id,
                        DisplayName: exactPkg.DisplayName,
                        Reason: evergreen is not null
                            ? $"Present in catalog, but version-pinned (will not roll forward automatically). Evergreen/newer alternative: {evergreen.Id}."
                            : "Present in catalog, but version-pinned to one specific release and will not roll forward automatically."));
                }
                else if (!exactPkg.IsWorkload && coveredByWorkloads.Contains(id))
                {
                    items.Add(new ComponentMigrationItem(
                        OriginalId: id,
                        Status: MigrationStatus.Redundant,
                        SuggestedReplacementId: null,
                        DisplayName: exactPkg.DisplayName,
                        Reason: "Already included automatically via your selected Workloads and Recommended/Optional flags."));
                }
                else
                {
                    items.Add(new ComponentMigrationItem(
                        OriginalId: id,
                        Status: MigrationStatus.Valid,
                        SuggestedReplacementId: null,
                        DisplayName: exactPkg.DisplayName,
                        Reason: "Verified present and supported in live Microsoft catalog."));
                }
                continue;
            }

            var successor = FindBestReplacement(id, liveCatalog, excludeOutOfSupport: true);
            if (successor is not null)
            {
                items.Add(new ComponentMigrationItem(
                    OriginalId: id,
                    Status: MigrationStatus.VersionDrifted,
                    SuggestedReplacementId: successor.Id,
                    DisplayName: successor.DisplayName,
                    Reason: $"ID not found in live catalog (likely version-bumped or renamed). Closest active match: {successor.Id}."));
            }
            else
            {
                items.Add(new ComponentMigrationItem(
                    OriginalId: id,
                    Status: MigrationStatus.Removed,
                    SuggestedReplacementId: null,
                    DisplayName: null,
                    Reason: "No longer exists in the live Microsoft catalog. Passing this ID will cause bootstrapper errors."));
            }
        }

        return new MigrationReport(DateTimeOffset.UtcNow, items.ToImmutable());
    }

    public static ImmutableArray<string> ApplyAutoMigration(
        MigrationReport report,
        bool stripRedundant = true,
        bool removeOutOfSupport = true)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in report.Items)
        {
            switch (item.Status)
            {
                case MigrationStatus.Valid:
                    if (seen.Add(item.OriginalId)) result.Add(item.OriginalId);
                    break;

                case MigrationStatus.Redundant:
                    if (!stripRedundant && seen.Add(item.OriginalId)) result.Add(item.OriginalId);
                    break;

                case MigrationStatus.VersionDrifted:
                    if (!string.IsNullOrWhiteSpace(item.SuggestedReplacementId) &&
                        seen.Add(item.SuggestedReplacementId))
                    {
                        result.Add(item.SuggestedReplacementId);
                    }
                    break;

                case MigrationStatus.OutOfSupport:
                    if (!string.IsNullOrWhiteSpace(item.SuggestedReplacementId) &&
                        seen.Add(item.SuggestedReplacementId))
                    {
                        result.Add(item.SuggestedReplacementId);
                    }
                    else if (!removeOutOfSupport && seen.Add(item.OriginalId))
                    {
                        result.Add(item.OriginalId);
                    }
                    break;

                case MigrationStatus.Removed:
                    break;
            }
        }

        return [.. result];
    }

    private static CatalogPackage? FindBestReplacement(
        string originalId,
        CatalogSnapshot catalog,
        bool excludeOutOfSupport)
    {
        var msvcMatch = PinnedMsvcRegex().Match(originalId);
        if (msvcMatch.Success)
        {
            var archSuffix = msvcMatch.Groups["arch"].Value;
            var evergreenId = $"Microsoft.VisualStudio.Component.VC.Tools.{archSuffix}";
            if (catalog.SelectableById.TryGetValue(evergreenId, out var evergreenPkg) &&
                (!excludeOutOfSupport || !evergreenPkg.OutOfSupport))
            {
                return evergreenPkg;
            }
        }

        var skeleton = VersionSegmentRegex().Replace(originalId, "{VER}");
        if (!skeleton.Contains("{VER}", StringComparison.Ordinal))
        {
            return null;
        }

        CatalogPackage? best = null;
        Version? bestVersion = null;

        foreach (var candidate in catalog.SelectableById.Values)
        {
            if (excludeOutOfSupport && candidate.OutOfSupport) continue;
            if (string.Equals(candidate.Id, originalId, StringComparison.OrdinalIgnoreCase)) continue;

            var candidateSkeleton = VersionSegmentRegex().Replace(candidate.Id, "{VER}");
            if (!string.Equals(skeleton, candidateSkeleton, StringComparison.OrdinalIgnoreCase)) continue;

            var candidateVer = ExtractComparableVersion(candidate.Id);
            if (best is null || candidateVer > bestVersion)
            {
                best = candidate;
                bestVersion = candidateVer;
            }
        }

        return best;
    }

    private static Version ExtractComparableVersion(string id)
    {
        var matches = NumericTokenRegex().Matches(id);
        var nums = new int[4];
        for (var i = 0; i < Math.Min(matches.Count, 4); i++)
        {
            _ = int.TryParse(matches[i].Value, out nums[i]);
        }
        return new Version(nums[0], nums[1], nums[2], nums[3]);
    }

    [GeneratedRegex(@"^Microsoft\.VisualStudio\.Component\.VC\.\d+\.\d+(?:\.\d+\.\d+)?\.(?<arch>x86\.x64|ARM64|ARM)$", RegexOptions.IgnoreCase)]
    private static partial Regex PinnedMsvcRegex();

    [GeneratedRegex(@"SDK\.\d{4,}", RegexOptions.IgnoreCase)]
    private static partial Regex PinnedSdkRegex();

    [GeneratedRegex(@"(?<=\.)\d+(?:\.\d+)*(?=\.|$)")]
    private static partial Regex VersionSegmentRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumericTokenRegex();
}
