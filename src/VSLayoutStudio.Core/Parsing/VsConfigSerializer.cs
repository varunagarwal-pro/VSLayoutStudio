using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using VSLayoutStudio.Core.Concurrency;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Parsing;

public static class VsConfigSerializer
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static async Task WriteVsConfigAsync(
        string filePath,
        IEnumerable<string> componentIds,
        CancellationToken cancellationToken = default)
    {
        var distinct = componentIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var payload = new
        {
            version = "1.0",
            components = distinct
        };

        var json = JsonSerializer.Serialize(payload, PrettyOptions);
        await AtomicFileWriter.WriteAllTextAsync(filePath, json, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public static ImmutableArray<string> ReadVsConfigComponents(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return ImmutableArray<string>.Empty;
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(filePath));
        if (!doc.RootElement.TryGetProperty("components", out var compsEl) ||
            compsEl.ValueKind != JsonValueKind.Array)
        {
            return ImmutableArray<string>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var item in compsEl.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is string id && !string.IsNullOrWhiteSpace(id))
            {
                builder.Add(id);
            }
        }
        return builder.ToImmutable();
    }

    public static (ImmutableArray<string> Components, ImmutableArray<string> Languages, string? ChannelId, string? ProductId)
        ReadLayoutJson(string layoutJsonPath)
    {
        if (!File.Exists(layoutJsonPath))
        {
            return (ImmutableArray<string>.Empty, ImmutableArray<string>.Empty, null, null);
        }

        using var doc = JsonDocument.Parse(File.ReadAllText(layoutJsonPath));
        var root = doc.RootElement;

        var components = ReadStringArray(root, "add");
        var languages = ReadStringArray(root, "lang");
        var channelId = root.TryGetProperty("channelId", out var chEl) && chEl.ValueKind == JsonValueKind.String
            ? chEl.GetString()
            : null;
        var productId = root.TryGetProperty("productId", out var pEl) && pEl.ValueKind == JsonValueKind.String
            ? pEl.GetString()
            : null;

        return (components, languages, channelId, productId);
    }

    public static async Task SyncResponseJsonAsync(
        string responseJsonPath,
        string channelId,
        string productId,
        IEnumerable<string> languages,
        bool includeRecommended,
        bool removeOos,
        string? layoutVsConfigFileName,
        string? offlineChannelUri,
        CancellationToken cancellationToken = default)
    {
        JsonObject root;
        if (File.Exists(responseJsonPath))
        {
            var existing = await File.ReadAllTextAsync(responseJsonPath, cancellationToken).ConfigureAwait(false);
            root = JsonNode.Parse(existing)?.AsObject() ?? new JsonObject();
        }
        else
        {
            root = new JsonObject();
        }

        root["installChannelUri"] = ".\\ChannelManifest.json";
        root["installCatalogUri"] = ".\\Catalog.json";
        root["channelId"] = channelId;
        root["productId"] = productId;
        var resolvedChannelUri = !string.IsNullOrWhiteSpace(offlineChannelUri) &&
                                 Uri.TryCreate(offlineChannelUri, UriKind.Absolute, out _)
            ? offlineChannelUri
            : new Uri(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(responseJsonPath)) ?? ".", "ChannelManifest.json")).AbsoluteUri;
        root["channelUri"] = resolvedChannelUri;
        root["removeOos"] = removeOos;
        root["includeRecommended"] = includeRecommended;

        if (!string.IsNullOrWhiteSpace(layoutVsConfigFileName))
        {
            root["config"] = $".\\{layoutVsConfigFileName}";
        }

        var langArray = new JsonArray();
        foreach (var lang in languages.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            langArray.Add(lang);
        }
        root["addProductLang"] = langArray;

        var json = root.ToJsonString(PrettyOptions);
        await AtomicFileWriter.WriteAllTextAsync(responseJsonPath, json, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task SaveSettingsAsync(
        string settingsPath,
        AppSettings settings,
        CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(settings, PrettyOptions);
        await AtomicFileWriter.WriteAllTextAsync(settingsPath, json, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }

    public static AppSettings LoadSettings(string settingsPath)
    {
        if (!File.Exists(settingsPath))
        {
            return AppSettings.CreateDefault();
        }

        try
        {
            var json = File.ReadAllText(settingsPath);
            return JsonSerializer.Deserialize<AppSettings>(json, PrettyOptions) ?? AppSettings.CreateDefault();
        }
        catch
        {
            return AppSettings.CreateDefault();
        }
    }

    private static ImmutableArray<string> ReadStringArray(JsonElement root, string propName)
    {
        if (!root.TryGetProperty(propName, out var el) || el.ValueKind != JsonValueKind.Array)
        {
            return ImmutableArray<string>.Empty;
        }

        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is string val)
            {
                var cleanId = val.Split(';')[0].Trim();
                if (!string.IsNullOrWhiteSpace(cleanId))
                {
                    builder.Add(cleanId);
                }
            }
        }
        return builder.ToImmutable();
    }
}
