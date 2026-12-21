using System.Collections.Immutable;

namespace VSLayoutStudio.Core.Models;

public enum VsEdition
{
    Enterprise,
    Professional,
    Community,
    BuildTools
}

public enum LayoutArchitecture
{
    X64,
    Arm64,
    All
}

public sealed record VsChannelDefinition(
    string Key,
    string DisplayName,
    string MajorVersion,
    string ChannelId,
    string ChannelUri,
    string BootstrapperBaseUrl,
    bool IsLtsc = false,
    bool IsPreview = false)
{
    public override string ToString() => DisplayName;

    public string GetBootstrapperFileName(VsEdition edition) => edition switch
    {
        VsEdition.Enterprise => "vs_enterprise.exe",
        VsEdition.Professional => "vs_professional.exe",
        VsEdition.Community => "vs_community.exe",
        VsEdition.BuildTools => "vs_buildtools.exe",
        _ => "vs_enterprise.exe"
    };

    public string GetProductId(VsEdition edition) => edition switch
    {
        VsEdition.Enterprise => "Microsoft.VisualStudio.Product.Enterprise",
        VsEdition.Professional => "Microsoft.VisualStudio.Product.Professional",
        VsEdition.Community => "Microsoft.VisualStudio.Product.Community",
        VsEdition.BuildTools => "Microsoft.VisualStudio.Product.BuildTools",
        _ => "Microsoft.VisualStudio.Product.Enterprise"
    };

    public string GetBootstrapperUrl(VsEdition edition) =>
        $"{BootstrapperBaseUrl.TrimEnd('/')}/{GetBootstrapperFileName(edition)}";
}

public static class OfficialVsChannels
{
    public static readonly ImmutableArray<VsChannelDefinition> All =
    [
        new VsChannelDefinition(
            Key: "vs2026-stable",
            DisplayName: "Visual Studio 2026 (18) — Stable",
            MajorVersion: "18",
            ChannelId: "VisualStudio.18.Stable",
            ChannelUri: "https://aka.ms/vs/stable/channel",
            BootstrapperBaseUrl: "https://aka.ms/vs/18/stable"),

        new VsChannelDefinition(
            Key: "vs2026-insiders",
            DisplayName: "Visual Studio 2026 (18) — Insiders",
            MajorVersion: "18",
            ChannelId: "VisualStudio.18.Insiders",
            ChannelUri: "https://aka.ms/vs/insiders/channel",
            BootstrapperBaseUrl: "https://aka.ms/vs/18/insiders",
            IsPreview: true),

        new VsChannelDefinition(
            Key: "vs2022-release",
            DisplayName: "Visual Studio 2022 (17) — Current",
            MajorVersion: "17",
            ChannelId: "VisualStudio.17.Release",
            ChannelUri: "https://aka.ms/vs/17/release/channel",
            BootstrapperBaseUrl: "https://aka.ms/vs/17/release"),

        new VsChannelDefinition(
            Key: "vs2022-ltsc-17.14",
            DisplayName: "Visual Studio 2022 (17.14) — LTSC",
            MajorVersion: "17",
            ChannelId: "VisualStudio.17.Release.LTSC.17.14",
            ChannelUri: "https://aka.ms/vs/17/release.LTSC.17.14/channel",
            BootstrapperBaseUrl: "https://aka.ms/vs/17/release.LTSC.17.14",
            IsLtsc: true),

        new VsChannelDefinition(
            Key: "vs2022-ltsc-17.12",
            DisplayName: "Visual Studio 2022 (17.12) — LTSC",
            MajorVersion: "17",
            ChannelId: "VisualStudio.17.Release.LTSC.17.12",
            ChannelUri: "https://aka.ms/vs/17/release.LTSC.17.12/channel",
            BootstrapperBaseUrl: "https://aka.ms/vs/17/release.LTSC.17.12",
            IsLtsc: true)
    ];

    public static readonly ImmutableArray<(string Code, string Name)> SupportedLanguages =
    [
        ("en-US", "English (United States)"),
        ("cs-CZ", "Czech"),
        ("de-DE", "German"),
        ("es-ES", "Spanish"),
        ("fr-FR", "French"),
        ("it-IT", "Italian"),
        ("ja-JP", "Japanese"),
        ("ko-KR", "Korean"),
        ("pl-PL", "Polish"),
        ("pt-BR", "Portuguese (Brazil)"),
        ("ru-RU", "Russian"),
        ("tr-TR", "Turkish"),
        ("zh-CN", "Chinese (Simplified)"),
        ("zh-TW", "Chinese (Traditional)")
    ];

    public static VsChannelDefinition FindByChannelIdOrDefault(string? channelId)
    {
        if (!string.IsNullOrWhiteSpace(channelId))
        {
            var exact = All.FirstOrDefault(c =>
                string.Equals(c.ChannelId, channelId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Key, channelId, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                return exact;
            }

            if (channelId.Contains("17", StringComparison.OrdinalIgnoreCase))
            {
                return All.First(c => c.Key == "vs2022-release");
            }
        }

        return All.First(c => c.Key == "vs2026-stable");
    }
}
