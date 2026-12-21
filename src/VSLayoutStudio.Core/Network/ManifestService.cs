using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Network;

public sealed class ManifestService
{
    public async Task<ChannelManifestInfo> FetchChannelManifestAsync(
        HttpClient httpClient,
        VsChannelDefinition channel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(channel);

        await using var stream = await httpClient.GetStreamAsync(channel.ChannelUri, cancellationToken)
            .ConfigureAwait(false);
        return await ParseChannelManifestAsync(stream, channel.ChannelId, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<ChannelManifestInfo> ParseChannelManifestAsync(
        Stream jsonStream,
        string fallbackChannelId,
        CancellationToken cancellationToken = default)
    {
        using var doc = await JsonDocument.ParseAsync(jsonStream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var root = doc.RootElement;

        var info = root.TryGetProperty("info", out var infoEl) ? infoEl : default;
        var channelId = TryGetString(info, "id") ?? fallbackChannelId;
        var productDisplayVersion = TryGetString(info, "productDisplayVersion")
            ?? TryGetString(info, "buildVersion")
            ?? "Unknown";
        var buildVersion = TryGetString(info, "buildVersion") ?? productDisplayVersion;

        DateTimeOffset? releaseDate = null;
        if (TryGetString(info, "productReleaseDate") is string dateText &&
            DateTimeOffset.TryParse(dateText, out var parsedDate))
        {
            releaseDate = parsedDate;
        }

        string? catalogUrl = null;
        string? catalogSha256 = null;

        if (root.TryGetProperty("channelItems", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                var itemType = TryGetString(item, "type");
                var itemId = TryGetString(item, "id");
                if (!string.Equals(itemType, "Manifest", StringComparison.OrdinalIgnoreCase) &&
                    !(itemId?.Contains("Manifests.VisualStudio", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    continue;
                }

                if (item.TryGetProperty("payloads", out var payloads) && payloads.ValueKind == JsonValueKind.Array)
                {
                    foreach (var payload in payloads.EnumerateArray())
                    {
                        var fileName = TryGetString(payload, "fileName");
                        var url = TryGetString(payload, "url");
                        if (!string.IsNullOrWhiteSpace(url) &&
                            (string.IsNullOrWhiteSpace(fileName) ||
                             fileName.EndsWith("Catalog.json", StringComparison.OrdinalIgnoreCase) ||
                             fileName.EndsWith(".vsman", StringComparison.OrdinalIgnoreCase)))
                        {
                            catalogUrl = url;
                            catalogSha256 = TryGetString(payload, "sha256");
                            break;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(catalogUrl))
                {
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(catalogUrl))
        {
            throw new InvalidDataException(
                $"Unable to locate Catalog.json payload URL inside ChannelManifest for '{channelId}'.");
        }

        return new ChannelManifestInfo(
            ChannelId: channelId,
            ProductDisplayVersion: productDisplayVersion,
            BuildVersion: buildVersion,
            CatalogUrl: catalogUrl,
            CatalogSha256: catalogSha256,
            ReleaseDate: releaseDate);
    }

    public async Task<CatalogSnapshot> FetchLiveCatalogAsync(
        HttpClient httpClient,
        VsChannelDefinition channel,
        IProgress<string>? statusProgress = null,
        CancellationToken cancellationToken = default)
    {
        statusProgress?.Report($"Fetching channel manifest for {channel.DisplayName}...");
        var manifestInfo = await FetchChannelManifestAsync(httpClient, channel, cancellationToken)
            .ConfigureAwait(false);

        statusProgress?.Report($"Downloading live Catalog.json ({manifestInfo.ProductDisplayVersion})...");
        var catalogBytes = await httpClient.GetByteArrayAsync(manifestInfo.CatalogUrl, cancellationToken)
            .ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(manifestInfo.CatalogSha256))
        {
            var actualHash = Convert.ToHexString(SHA256.HashData(catalogBytes));
            if (!string.Equals(actualHash, manifestInfo.CatalogSha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Catalog.json SHA-256 verification failed. Expected {manifestInfo.CatalogSha256}, got {actualHash}.");
            }
        }

        statusProgress?.Report("Indexing workloads, components, and dependencies...");
        return await Task.Run(() => ParseCatalogBytes(catalogBytes, manifestInfo), cancellationToken)
            .ConfigureAwait(false);
    }

    public static CatalogSnapshot ParseCatalogFile(string catalogJsonPath, ChannelManifestInfo? channelInfo = null)
    {
        var bytes = File.ReadAllBytes(catalogJsonPath);
        var info = channelInfo ?? new ChannelManifestInfo(
            ChannelId: "Local",
            ProductDisplayVersion: "Local",
            BuildVersion: "Local",
            CatalogUrl: catalogJsonPath,
            CatalogSha256: null,
            ReleaseDate: null);
        return ParseCatalogBytes(bytes, info);
    }

    public static CatalogSnapshot ParseCatalogBytes(byte[] catalogBytes, ChannelManifestInfo channelInfo)
    {
        using var doc = JsonDocument.Parse(catalogBytes);
        var root = doc.RootElement;

        var allPackages = ImmutableArray.CreateBuilder<CatalogPackage>();
        var workloads = ImmutableArray.CreateBuilder<CatalogPackage>();
        var groups = ImmutableArray.CreateBuilder<CatalogPackage>();
        var components = ImmutableArray.CreateBuilder<CatalogPackage>();
        var selectableMap = new Dictionary<string, CatalogPackage>(StringComparer.OrdinalIgnoreCase);
        var validFolderKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (root.TryGetProperty("packages", out var packagesEl) && packagesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var pkgEl in packagesEl.EnumerateArray())
            {
                var id = TryGetString(pkgEl, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                var version = TryGetString(pkgEl, "version") ?? string.Empty;
                var type = TryGetString(pkgEl, "type") ?? "Unknown";
                var chip = TryGetString(pkgEl, "chip");
                var language = TryGetString(pkgEl, "language");
                var productArch = TryGetString(pkgEl, "productArch");
                var machineArch = TryGetString(pkgEl, "machineArch");
                var outOfSupport = pkgEl.TryGetProperty("outOfSupport", out var oosEl) &&
                                   oosEl.ValueKind == JsonValueKind.True;

                var (displayName, description, category) = ExtractLocalizedMetadata(pkgEl, id);
                var payloadBytes = ExtractPayloadSize(pkgEl);
                var dependencies = ExtractDependencies(pkgEl);

                var pkg = new CatalogPackage(
                    Id: id,
                    Version: version,
                    Type: type,
                    DisplayName: displayName,
                    Description: description,
                    Category: category,
                    Chip: chip,
                    Language: language,
                    ProductArch: productArch,
                    MachineArch: machineArch,
                    OutOfSupport: outOfSupport,
                    EstimatedPayloadBytes: payloadBytes,
                    Dependencies: dependencies);

                allPackages.Add(pkg);

                if (payloadBytes > 0 || (!pkg.IsSelectable && !string.IsNullOrWhiteSpace(version)))
                {
                    validFolderKeys.Add(pkg.GetCanonicalFolderName());
                }

                if (pkg.IsSelectable)
                {
                    // Prefer the non-language-specific or first definition per selectable ID
                    if (!selectableMap.ContainsKey(id))
                    {
                        selectableMap[id] = pkg;
                        if (pkg.IsWorkload) workloads.Add(pkg);
                        else if (pkg.IsComponentGroup) groups.Add(pkg);
                        else if (pkg.IsComponent) components.Add(pkg);
                    }
                }
            }
        }

        workloads.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        groups.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        components.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));

        return new CatalogSnapshot(
            ChannelInfo: channelInfo,
            FetchedAtUtc: DateTimeOffset.UtcNow,
            AllPackages: allPackages.ToImmutable(),
            Workloads: workloads.ToImmutable(),
            ComponentGroups: groups.ToImmutable(),
            Components: components.ToImmutable(),
            SelectableById: selectableMap.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            ValidPackageFolderKeys: validFolderKeys.ToFrozenSet(StringComparer.OrdinalIgnoreCase));
    }

    private static (string DisplayName, string Description, string Category) ExtractLocalizedMetadata(
        JsonElement pkgEl,
        string fallbackId)
    {
        if (!pkgEl.TryGetProperty("localizedResources", out var resEl) || resEl.ValueKind != JsonValueKind.Array)
        {
            return (fallbackId, string.Empty, "General");
        }

        JsonElement? english = null;
        JsonElement? first = null;

        foreach (var entry in resEl.EnumerateArray())
        {
            first ??= entry;
            var lang = TryGetString(entry, "language");
            if (string.Equals(lang, "en-us", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase))
            {
                english = entry;
                break;
            }
        }

        var chosen = english ?? first;
        if (chosen is null)
        {
            return (fallbackId, string.Empty, "General");
        }

        var title = TryGetString(chosen.Value, "title") ?? fallbackId;
        var description = TryGetString(chosen.Value, "description") ?? string.Empty;
        var category = TryGetString(chosen.Value, "category") ?? "General";
        return (title, description, category);
    }

    private static long ExtractPayloadSize(JsonElement pkgEl)
    {
        long total = 0;
        if (pkgEl.TryGetProperty("payloads", out var payloads) && payloads.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in payloads.EnumerateArray())
            {
                if (p.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var bytes))
                {
                    total += bytes;
                }
            }
        }
        return total;
    }

    private static ImmutableArray<CatalogDependency> ExtractDependencies(JsonElement pkgEl)
    {
        if (!pkgEl.TryGetProperty("dependencies", out var depsEl) || depsEl.ValueKind != JsonValueKind.Object)
        {
            return ImmutableArray<CatalogDependency>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<CatalogDependency>();
        foreach (var prop in depsEl.EnumerateObject())
        {
            var depType = PackageDependencyType.Required;
            if (prop.Value.ValueKind == JsonValueKind.Object &&
                TryGetString(prop.Value, "type") is string rawType)
            {
                depType = rawType.ToLowerInvariant() switch
                {
                    "recommended" => PackageDependencyType.Recommended,
                    "optional" => PackageDependencyType.Optional,
                    _ => PackageDependencyType.Required
                };
            }

            builder.Add(new CatalogDependency(prop.Name, depType));
        }

        return builder.ToImmutable();
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }
}
