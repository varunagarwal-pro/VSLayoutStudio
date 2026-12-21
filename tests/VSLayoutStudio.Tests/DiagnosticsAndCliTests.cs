using VSLayoutStudio.Core.Models;
using VSLayoutStudio.Core.Operations;
using Xunit;

namespace VSLayoutStudio.Tests;

public sealed class DiagnosticsAndCliTests
{
    [Theory]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(740, false)]
    [InlineData(5003, false)]
    [InlineData(5005, false)]
    [InlineData(8004, false)]
    [InlineData(-1073720687, false)]
    public void DiagnosticsService_DecodesOfficialMicrosoftExitCodes(int code, bool expectedSuccess)
    {
        var info = DiagnosticsService.DecodeExitCode(code);
        Assert.Equal(code, info.Code);
        Assert.Equal(expectedSuccess, info.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(info.Remediation));
    }

    [Fact]
    public void CliArgumentParser_ParsesScheduledPatchTuesdayFlags()
    {
        string[] args =
        [
            "--layout", @"D:\Download\Visual",
            "--channel", "vs2026-stable",
            "--edition", "Enterprise",
            "--auto-update", "--clean", "--verify", "--fix", "--generate-kit", "--silent"
        ];

        var cli = CliArgumentParser.Parse(args);
        Assert.True(cli.IsCliMode);
        Assert.Equal(@"D:\Download\Visual", cli.LayoutPath);
        Assert.Equal("vs2026-stable", cli.ChannelKey);
        Assert.Equal(VsEdition.Enterprise, cli.Edition);
        Assert.True(cli.AutoUpdate);
        Assert.True(cli.Clean);
        Assert.True(cli.Verify);
        Assert.True(cli.Fix);
        Assert.True(cli.GenerateOfflineKit);
        Assert.True(cli.Silent);
    }

    [Fact]
    public async Task ConfigSnapshotService_BacksUpAndRestoresConfigAndCatalog()
    {
        var tempLayout = Path.Combine(Path.GetTempPath(), $"vslm_snap_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempLayout);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(tempLayout, "layout.json"), "{\"channelId\":\"VisualStudio.18.Stable\"}");
            await File.WriteAllTextAsync(Path.Combine(tempLayout, "Catalog.json"), "{\"info\":{\"productDisplayVersion\":\"18.0.1\"}}");

            var service = new ConfigSnapshotService();
            var snap = await service.CreateSnapshotAsync(tempLayout);
            var savedCat = await service.BackupCatalogForCleanAsync(tempLayout);

            Assert.NotNull(snap);
            Assert.NotNull(savedCat);
            Assert.Equal("18.0.1", ConfigSnapshotService.ReadFastCatalogVersion(savedCat!));

            await File.WriteAllTextAsync(Path.Combine(tempLayout, "layout.json"), "{\"corrupted\":true}");
            var restored = await service.RestoreSnapshotAsync(tempLayout, snap!);
            Assert.Equal(1, restored);

            var content = await File.ReadAllTextAsync(Path.Combine(tempLayout, "layout.json"));
            Assert.Contains("VisualStudio.18.Stable", content);
        }
        finally
        {
            Directory.Delete(tempLayout, recursive: true);
        }
    }

    [Fact]
    public async Task OfflineDeploymentKitService_GeneratesScriptsAndResponseJson()
    {
        var tempLayout = Path.Combine(Path.GetTempPath(), $"vslm_kit_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempLayout);

        try
        {
            var svc = new OfflineDeploymentKitService();
            var channel = OfficialVsChannels.FindByChannelIdOrDefault("vs2026-stable");
            var kit = await svc.GenerateAsync(tempLayout, channel, VsEdition.Enterprise, ["en-US"], includeRecommended: true);

            Assert.True(File.Exists(kit.OfflineInstallScriptPath));
            Assert.True(File.Exists(kit.CertInstallScriptPath));
            Assert.True(File.Exists(kit.ResponseJsonPath));

            var cmdText = await File.ReadAllTextAsync(kit.OfflineInstallScriptPath);
            Assert.Contains("--noWeb --noUpdateInstaller", cmdText);
            Assert.Contains("vs_enterprise.exe", cmdText);

            var respText = await File.ReadAllTextAsync(kit.ResponseJsonPath);
            Assert.Contains("\"removeOos\": true", respText);
            Assert.DoesNotContain("\"channelUri\": \".\\\\ChannelManifest.json\"", respText);
            Assert.Contains("\"channelUri\": \"https://", respText);
        }
        finally
        {
            Directory.Delete(tempLayout, recursive: true);
        }
    }

    [Fact]
    public void VsLogLineParser_StripsRedundantPrefixAndMarksBeginVerbose()
    {
        var fallback = DateTimeOffset.UtcNow;

        var endEntry = VsLogLineParser.ParseTempLogLine(
            "dd_setup_20261221140427.log",
            "[5140:000c][2026-12-21T14:05:07] END: Downloading \"https://download.visualstudio.microsoft.com/download/pr/abc/Microsoft.Net.4.8.SDK.vsix\"",
            fallback);

        Assert.NotNull(endEntry);
        Assert.False(endEntry!.IsVerbose);
        Assert.Equal("setup", endEntry.Source);
        Assert.DoesNotContain("[5140:000c]", endEntry.Message);
        Assert.DoesNotContain("dd_setup_", endEntry.Source);
        Assert.Contains("Microsoft.Net.4.8.SDK.vsix", endEntry.Message);

        var beginEntry = VsLogLineParser.ParseTempLogLine(
            "dd_setup_20261221140427.log",
            "[5140:0016][2026-12-21T14:05:07] BEGIN: Downloading package \"Microsoft.Net.4.8.SDK,version=4.8.0\"",
            fallback);

        Assert.NotNull(beginEntry);
        Assert.True(beginEntry!.IsVerbose);
        Assert.NotNull(beginEntry.RawMessage);
    }

    [Fact]
    public void DiagnosticsService_RedactsProxyCredentialsAndTokens()
    {
        var input = "Proxy http://admin:supersecret@proxy.corp:8080 failed with password=myPass123 token=\"abcXYZ\"";
        var redacted = DiagnosticsService.RedactSensitiveText(input);

        Assert.DoesNotContain("supersecret", redacted);
        Assert.DoesNotContain("myPass123", redacted);
        Assert.DoesNotContain("abcXYZ", redacted);
        Assert.Contains("<REDACTED>", redacted);
    }

    [Fact]
    public async Task ManifestService_ParsesVs2026VisualStudioVsmanPayload()
    {
        const string json = """
            {
              "info": {
                "id": "VisualStudio.18.Release/18.13.2+12514.329",
                "productDisplayVersion": "18.13.2",
                "buildVersion": "18.13.12514.329"
              },
              "channelItems": [
                {
                  "id": "Microsoft.VisualStudio.Manifests.VisualStudio",
                  "type": "Manifest",
                  "payloads": [
                    {
                      "fileName": "VisualStudio.vsman",
                      "sha256": "ABCDEF",
                      "url": "https://download.visualstudio.microsoft.com/download/pr/test/VisualStudio.vsman"
                    }
                  ]
                }
              ]
            }
            """;

        using var ms = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(json));
        var info = await VSLayoutStudio.Core.Network.ManifestService.ParseChannelManifestAsync(ms, "VisualStudio.18.Release");

        Assert.Equal("18.13.2", info.ProductDisplayVersion);
        Assert.EndsWith("VisualStudio.vsman", info.CatalogUrl);
        Assert.Equal("ABCDEF", info.CatalogSha256);
    }

    [Fact]
    public void CrashLogger_WritesStructuredCrashReportWithInnerException()
    {
        var inner = new InvalidOperationException("Simulated inner failure");
        var outer = new Exception("Simulated startup failure", inner);

        var logPath = CrashLogger.WriteCrashLog("UnitTest", outer, ["--silent"]);
        Assert.True(File.Exists(logPath));

        var content = File.ReadAllText(logPath);
        Assert.Contains("VSLayout Studio — Crash Diagnostic Report", content);
        Assert.Contains("Simulated startup failure", content);
        Assert.Contains("Simulated inner failure", content);
        Assert.Contains("--silent", content);
    }
}
