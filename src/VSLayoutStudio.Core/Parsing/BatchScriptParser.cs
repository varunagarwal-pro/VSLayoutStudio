using System.Collections.Immutable;
using System.Text;
using System.Text.RegularExpressions;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Parsing;

/// <summary>
/// Parses legacy Visual Studio offline layout batch scripts (.bat / .cmd) AND
/// plain-text component lists (VS_Components.txt with # comments and ID validation).
/// </summary>
public static partial class BatchScriptParser
{
    public static ParsedBatchScript ParseFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var text = File.ReadAllText(filePath);
        if (filePath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
        {
            return ParseComponentsTextContent(text);
        }
        return ParseContent(text);
    }

    public static ParsedBatchScript ParseComponentsTextContent(string textContent)
    {
        var components = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(textContent))
        {
            using var reader = new StringReader(textContent);
            string? rawLine;
            while ((rawLine = reader.ReadLine()) is not null)
            {
                var hashIdx = rawLine.IndexOf('#');
                var cleaned = (hashIdx >= 0 ? rawLine[..hashIdx] : rawLine).Trim();
                if (cleaned.Length == 0) continue;

                if (!ValidComponentIdRegex().IsMatch(cleaned))
                {
                    throw new FormatException($"Invalid component ID syntax in text list: '{cleaned}'.");
                }

                var bare = cleaned.Split(';')[0].Trim();
                if (bare.Length > 0 && seen.Add(bare))
                {
                    components.Add(bare);
                }
            }
        }

        return new ParsedBatchScript(
            LayoutPath: null,
            DetectedEdition: VsEdition.Enterprise,
            ComponentIds: [.. components],
            Languages: ["en-US"],
            IncludeRecommended: true,
            IncludeOptional: true,
            Architecture: LayoutArchitecture.X64,
            ConfigFilePath: null,
            UseLatestInstaller: false);
    }

    public static ParsedBatchScript ParseContent(string scriptContent)
    {
        if (string.IsNullOrWhiteSpace(scriptContent))
        {
            return new ParsedBatchScript(
                LayoutPath: null,
                DetectedEdition: VsEdition.Enterprise,
                ComponentIds: ImmutableArray<string>.Empty,
                Languages: ImmutableArray<string>.Empty,
                IncludeRecommended: false,
                IncludeOptional: false,
                Architecture: LayoutArchitecture.X64,
                ConfigFilePath: null,
                UseLatestInstaller: false);
        }

        var normalized = NormalizeBatchLines(scriptContent);
        var tokens = TokenizeCommandLine(normalized);

        string? layoutPath = null;
        var edition = VsEdition.Enterprise;
        var components = new List<string>();
        var seenComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var languages = new List<string>();
        var seenLanguages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var includeRecommended = false;
        var includeOptional = false;
        var arch = LayoutArchitecture.X64;
        string? configFilePath = null;
        var useLatestInstaller = false;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];

            if (token.Contains("vs_enterprise.exe", StringComparison.OrdinalIgnoreCase))
            {
                edition = VsEdition.Enterprise;
                continue;
            }
            if (token.Contains("vs_professional.exe", StringComparison.OrdinalIgnoreCase))
            {
                edition = VsEdition.Professional;
                continue;
            }
            if (token.Contains("vs_community.exe", StringComparison.OrdinalIgnoreCase))
            {
                edition = VsEdition.Community;
                continue;
            }
            if (token.Contains("vs_buildtools.exe", StringComparison.OrdinalIgnoreCase))
            {
                edition = VsEdition.BuildTools;
                continue;
            }

            switch (token.ToLowerInvariant())
            {
                case "--layout" when i + 1 < tokens.Count:
                    layoutPath = tokens[++i];
                    break;

                case "--add" when i + 1 < tokens.Count:
                    var rawAdd = tokens[++i];
                    var parts = rawAdd.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (parts.Length > 0 && seenComponents.Add(parts[0]))
                    {
                        components.Add(parts[0]);
                    }
                    foreach (var modifier in parts.Skip(1))
                    {
                        if (modifier.Equals("includeRecommended", StringComparison.OrdinalIgnoreCase))
                            includeRecommended = true;
                        else if (modifier.Equals("includeOptional", StringComparison.OrdinalIgnoreCase))
                            includeOptional = true;
                    }
                    break;

                case "--lang":
                    while (i + 1 < tokens.Count && !tokens[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        var lang = tokens[++i];
                        if (seenLanguages.Add(lang))
                        {
                            languages.Add(lang);
                        }
                    }
                    break;

                case "--includerecommended":
                    includeRecommended = true;
                    break;

                case "--includeoptional":
                    includeOptional = true;
                    break;

                case "--config" when i + 1 < tokens.Count:
                    configFilePath = tokens[++i];
                    break;

                case "--uselatestinstaller":
                    useLatestInstaller = true;
                    break;

                case "--arch" when i + 1 < tokens.Count:
                    var archVal = tokens[++i].ToLowerInvariant();
                    arch = archVal switch
                    {
                        "arm64" => LayoutArchitecture.Arm64,
                        "all" or "*" => LayoutArchitecture.All,
                        _ => LayoutArchitecture.X64
                    };
                    break;
            }
        }

        if (languages.Count == 0)
        {
            languages.Add("en-US");
        }

        return new ParsedBatchScript(
            LayoutPath: layoutPath,
            DetectedEdition: edition,
            ComponentIds: [.. components],
            Languages: [.. languages],
            IncludeRecommended: includeRecommended,
            IncludeOptional: includeOptional,
            Architecture: arch,
            ConfigFilePath: configFilePath,
            UseLatestInstaller: useLatestInstaller);
    }

    private static string NormalizeBatchLines(string content)
    {
        var sb = new StringBuilder(content.Length);
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 ||
                trimmed.StartsWith("REM ", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("::", StringComparison.Ordinal) ||
                trimmed.StartsWith("@echo", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (trimmed.EndsWith('^'))
            {
                sb.Append(trimmed[..^1]).Append(' ');
            }
            else
            {
                sb.Append(trimmed).Append(' ');
            }
        }
        return sb.ToString();
    }

    private static List<string> TokenizeCommandLine(string input)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        foreach (var ch in input)
        {
            if (ch == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inQuotes)
            {
                if (current.Length > 0)
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(ch);
            }
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }

    [GeneratedRegex(@"^[A-Za-z0-9\.\-_;]+$")]
    private static partial Regex ValidComponentIdRegex();
}
