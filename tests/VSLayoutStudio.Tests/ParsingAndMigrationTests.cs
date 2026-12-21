using System.Collections.Frozen;
using System.Collections.Immutable;
using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Parsing;
using Xunit;

namespace VSLayoutStudio.Tests;

public sealed class ParsingAndMigrationTests
{
    [Fact]
    public void BatchScriptParser_ParsesLegacyDownloadBatCorrectly()
    {
        var bat = """
            vs_enterprise.exe --layout D:\Download\Visual ^
              --add Microsoft.VisualStudio.Workload.NetWeb ^
              --add Microsoft.VisualStudio.Component.VC.14.44.17.14.x86.x64 ^
              --add Microsoft.VisualStudio.Component.Windows11SDK.26100 ^
              --includeRecommended --includeOptional --lang en-US de-DE
            """;

        var parsed = BatchScriptParser.ParseContent(bat);

        Assert.Equal(@"D:\Download\Visual", parsed.LayoutPath);
        Assert.Equal(VsEdition.Enterprise, parsed.DetectedEdition);
        Assert.Equal(3, parsed.ComponentIds.Length);
        Assert.True(parsed.IncludeRecommended);
        Assert.True(parsed.IncludeOptional);
        Assert.Equal<string>(["en-US", "de-DE"], parsed.Languages);
    }

    [Fact]
    public void BatchScriptParser_ParsesComponentsTxtWithCommentsAndRejectsBadIds()
    {
        var txt = """
            # Workloads
            Microsoft.VisualStudio.Workload.NetWeb
            Microsoft.VisualStudio.Component.VC.Tools.x86.x64 # evergreen
            
            # Duplicate ignored
            Microsoft.VisualStudio.Workload.NetWeb
            """;

        var parsed = BatchScriptParser.ParseComponentsTextContent(txt);
        Assert.Equal(2, parsed.ComponentIds.Length);
        Assert.Contains("Microsoft.VisualStudio.Workload.NetWeb", parsed.ComponentIds);
        Assert.Contains("Microsoft.VisualStudio.Component.VC.Tools.x86.x64", parsed.ComponentIds);

        Assert.Throws<FormatException>(() =>
            BatchScriptParser.ParseComponentsTextContent("Bad Component With Spaces!"));
    }

    [Fact]
    public void MigrationResolver_DetectsDriftedRedundantRemovedAndPinnedIds()
    {
        var catalog = CreateSampleCatalog();
        string[] requested =
        [
            "Microsoft.VisualStudio.Workload.NetWeb",
            "Microsoft.VisualStudio.Component.NuGet",                   // Redundant (pulled by NetWeb)
            "Microsoft.VisualStudio.Component.VC.14.44.17.14.x86.x64",  // Drifted -> VC.Tools.x86.x64
            "Microsoft.VisualStudio.Component.Windows11SDK.22621",      // Drifted -> Windows11SDK.26100
            "Microsoft.VisualStudio.Component.LegacyRetired"            // Removed
        ];

        var report = MigrationResolver.Analyze(requested, catalog, includeRecommended: true, includeOptional: false);

        Assert.Equal(1, report.ValidCount);
        Assert.Equal(1, report.RedundantCount);
        Assert.Equal(2, report.DriftedCount);
        Assert.Equal(1, report.RemovedCount);

        var vcDrift = report.Items.Single(i => i.OriginalId.Contains("VC.14.44"));
        Assert.Equal("Microsoft.VisualStudio.Component.VC.Tools.x86.x64", vcDrift.SuggestedReplacementId);

        var sdkDrift = report.Items.Single(i => i.OriginalId.Contains("22621"));
        Assert.Equal("Microsoft.VisualStudio.Component.Windows11SDK.26100", sdkDrift.SuggestedReplacementId);

        var migrated = MigrationResolver.ApplyAutoMigration(report, stripRedundant: true, removeOutOfSupport: true);
        Assert.Equal(3, migrated.Length);
        Assert.Contains("Microsoft.VisualStudio.Workload.NetWeb", migrated);
        Assert.Contains("Microsoft.VisualStudio.Component.VC.Tools.x86.x64", migrated);
        Assert.Contains("Microsoft.VisualStudio.Component.Windows11SDK.26100", migrated);
    }

    [Fact]
    public void BatchScriptParser_DeduplicatesRealDownloadBatPatternAndIgnoresCommentedPinnedIds()
    {
        var bat = "vs_enterprise.exe --layout D:\\Download\\Visual " +
                  "--add Microsoft.VisualStudio.Component.Web " +
                  "--add Microsoft.VisualStudio.Component.Web " +
                  "--add Microsoft.VisualStudio.Component.VC.14.44.17.14.x86.x64 " +
                  "--add Microsoft.VisualStudio.Component.Windows11SDK.26100 " +
                  "--includeRecommended --includeOptional --lang en-US";

        var parsedBat = BatchScriptParser.ParseContent(bat);
        Assert.Equal(3, parsedBat.ComponentIds.Length);
        Assert.Equal<string>(["en-US"], parsedBat.Languages);

        var txt = """
            # Workloads
            Microsoft.VisualStudio.Workload.NetWeb
            # Pinned toolset kept commented out:
            # Microsoft.VisualStudio.Component.VC.14.44.17.14.x86.x64
            Microsoft.VisualStudio.Component.VC.Tools.x86.x64
            """;

        var parsedTxt = BatchScriptParser.ParseComponentsTextContent(txt);
        Assert.Equal(2, parsedTxt.ComponentIds.Length);
        Assert.DoesNotContain("Microsoft.VisualStudio.Component.VC.14.44.17.14.x86.x64", parsedTxt.ComponentIds);
    }

    private static CatalogSnapshot CreateSampleCatalog()
    {
        var netWeb = new CatalogPackage(
            "Microsoft.VisualStudio.Workload.NetWeb", "18.0.0", "Workload", "ASP.NET and web development",
            "", "Web", null, null, null, null, false, 1000,
            [new CatalogDependency("Microsoft.VisualStudio.Component.NuGet", PackageDependencyType.Required)]);

        var nuget = new CatalogPackage(
            "Microsoft.VisualStudio.Component.NuGet", "18.0.0", "Component", "NuGet package manager",
            "", "Core", null, null, null, null, false, 500, []);

        var vcTools = new CatalogPackage(
            "Microsoft.VisualStudio.Component.VC.Tools.x86.x64", "18.0.0", "Component", "MSVC x64/x86 build tools",
            "", "C++", null, null, null, null, false, 2000, []);

        var win11Sdk = new CatalogPackage(
            "Microsoft.VisualStudio.Component.Windows11SDK.26100", "10.0.26100", "Component", "Windows 11 SDK (10.0.26100)",
            "", "SDK", null, null, null, null, false, 3000, []);

        ImmutableArray<CatalogPackage> all = [netWeb, nuget, vcTools, win11Sdk];
        var byId = all.ToFrozenDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var folders = all.Select(p => p.GetCanonicalFolderName()).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        return new CatalogSnapshot(
            new ChannelManifestInfo("VisualStudio.18.Stable", "18.0.1", "18.0.35000.1", "https://example/catalog.json", null, null),
            DateTimeOffset.UtcNow,
            all,
            [netWeb],
            [],
            [nuget, vcTools, win11Sdk],
            byId,
            folders);
    }
}
