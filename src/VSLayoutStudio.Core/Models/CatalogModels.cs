using System.Collections.Frozen;
using System.Collections.Immutable;

namespace VSLayoutStudio.Core.Models;

public enum PackageDependencyType
{
    Required,
    Recommended,
    Optional
}

public sealed record CatalogDependency(
    string TargetId,
    PackageDependencyType DependencyType);

public sealed record CatalogPackage(
    string Id,
    string Version,
    string Type,
    string DisplayName,
    string Description,
    string Category,
    string? Chip,
    string? Language,
    string? ProductArch,
    string? MachineArch,
    bool OutOfSupport,
    long EstimatedPayloadBytes,
    ImmutableArray<CatalogDependency> Dependencies)
{
    public bool IsWorkload =>
        string.Equals(Type, "Workload", StringComparison.OrdinalIgnoreCase);

    public bool IsComponentGroup =>
        string.Equals(Type, "Group", StringComparison.OrdinalIgnoreCase);

    public bool IsComponent =>
        string.Equals(Type, "Component", StringComparison.OrdinalIgnoreCase);

    public bool IsSelectable => IsWorkload || IsComponentGroup || IsComponent;

    /// <summary>
    /// Computes the canonical Visual Studio layout folder name for a payload package.
    /// </summary>
    public string GetCanonicalFolderName()
    {
        var parts = new List<string>(5) { Id, $"version={Version}" };
        if (!string.IsNullOrWhiteSpace(Chip))
        {
            parts.Add($"chip={Chip}");
        }
        if (!string.IsNullOrWhiteSpace(Language))
        {
            parts.Add($"language={Language}");
        }
        if (!string.IsNullOrWhiteSpace(ProductArch))
        {
            parts.Add($"productarch={ProductArch}");
        }
        if (!string.IsNullOrWhiteSpace(MachineArch))
        {
            parts.Add($"machinearch={MachineArch}");
        }
        return string.Join(',', parts);
    }
}

public sealed record ChannelManifestInfo(
    string ChannelId,
    string ProductDisplayVersion,
    string BuildVersion,
    string CatalogUrl,
    string? CatalogSha256,
    DateTimeOffset? ReleaseDate);

public sealed record CatalogSnapshot(
    ChannelManifestInfo ChannelInfo,
    DateTimeOffset FetchedAtUtc,
    ImmutableArray<CatalogPackage> AllPackages,
    ImmutableArray<CatalogPackage> Workloads,
    ImmutableArray<CatalogPackage> ComponentGroups,
    ImmutableArray<CatalogPackage> Components,
    FrozenDictionary<string, CatalogPackage> SelectableById,
    FrozenSet<string> ValidPackageFolderKeys)
{
    public bool ContainsSelectableId(string id) => SelectableById.ContainsKey(id);

    /// <summary>
    /// Resolves all transitive dependencies of the specified root IDs according to
    /// includeRecommended / includeOptional flags. Thread-safe (operates on immutable snapshot).
    /// </summary>
    public HashSet<string> ExpandDependencies(
        IEnumerable<string> rootIds,
        bool includeRecommended,
        bool includeOptional)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        foreach (var id in rootIds)
        {
            if (SelectableById.ContainsKey(id) && visited.Add(id))
            {
                queue.Enqueue(id);
            }
        }

        while (queue.Count > 0)
        {
            var currentId = queue.Dequeue();
            if (!SelectableById.TryGetValue(currentId, out var pkg))
            {
                continue;
            }

            foreach (var dep in pkg.Dependencies)
            {
                var shouldFollow = dep.DependencyType switch
                {
                    PackageDependencyType.Required => true,
                    PackageDependencyType.Recommended => includeRecommended,
                    PackageDependencyType.Optional => includeOptional,
                    _ => false
                };

                if (shouldFollow && SelectableById.ContainsKey(dep.TargetId) && visited.Add(dep.TargetId))
                {
                    queue.Enqueue(dep.TargetId);
                }
            }
        }

        return visited;
    }
}
