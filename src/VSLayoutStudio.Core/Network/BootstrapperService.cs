using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using VSLayoutStudio.Core.Concurrency;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Network;

public sealed record BootstrapperDownloadResult(
    string FilePath,
    string? FileVersion,
    bool DownloadedNew,
    bool SignatureVerified,
    string Message);

public sealed class BootstrapperService
{
    /// <summary>
    /// Minimum plausible size for a legitimate Visual Studio bootstrapper executable (500 KB).
    /// Guards against proxy HTML error pages or truncated downloads before Authenticode verification.
    /// </summary>
    public const long MinBootstrapperSizeBytes = 500 * 1024;

    public async Task<BootstrapperDownloadResult> EnsureLatestBootstrapperAsync(
        HttpClient httpClient,
        string layoutPath,
        VsChannelDefinition channel,
        VsEdition edition,
        bool forceRedownload = false,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentException.ThrowIfNullOrWhiteSpace(layoutPath);
        ArgumentNullException.ThrowIfNull(channel);

        Directory.CreateDirectory(layoutPath);
        var fileName = channel.GetBootstrapperFileName(edition);
        var targetPath = Path.Combine(layoutPath, fileName);
        var downloadUrl = channel.GetBootstrapperUrl(edition);
        var etagCachePath = Path.Combine(layoutPath, $".{fileName}.etag");

        string? remoteEtag = null;
        if (!forceRedownload && File.Exists(targetPath))
        {
            try
            {
                using var headReq = new HttpRequestMessage(HttpMethod.Head, downloadUrl);
                using var headResp = await httpClient.SendAsync(
                    headReq,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);

                if (headResp.IsSuccessStatusCode)
                {
                    remoteEtag = headResp.Headers.ETag?.Tag
                        ?? headResp.Content.Headers.LastModified?.ToUnixTimeSeconds().ToString();

                    if (!string.IsNullOrWhiteSpace(remoteEtag) && File.Exists(etagCachePath))
                    {
                        var cachedEtag = (await File.ReadAllTextAsync(etagCachePath, cancellationToken)
                            .ConfigureAwait(false)).Trim();

                        if (string.Equals(cachedEtag, remoteEtag, StringComparison.Ordinal) &&
                            new FileInfo(targetPath).Length >= MinBootstrapperSizeBytes &&
                            VerifyAuthenticodeSignature(targetPath))
                        {
                            var localVer = ReadFileVersion(targetPath);
                            return new BootstrapperDownloadResult(
                                FilePath: targetPath,
                                FileVersion: localVer,
                                DownloadedNew: false,
                                SignatureVerified: true,
                                Message: $"Bootstrapper '{fileName}' (v{localVer ?? "unknown"}) is already up to date.");
                        }
                    }
                }
            }
            catch (HttpRequestException)
            {
                // Fall through to full GET download attempt.
            }
        }

        progress?.Report($"Downloading evergreen bootstrapper from {downloadUrl}...");

        await AtomicFileWriter.WriteStreamAsync(
            targetPath,
            writeAction: async (destinationStream, ct) =>
            {
                using var response = await httpClient.GetAsync(
                    downloadUrl,
                    HttpCompletionOption.ResponseHeadersRead,
                    ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                remoteEtag ??= response.Headers.ETag?.Tag
                    ?? response.Content.Headers.LastModified?.ToUnixTimeSeconds().ToString();

                await using var netStream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await netStream.CopyToAsync(destinationStream, 131072, ct).ConfigureAwait(false);
            },
            postWriteValidator: (tempPath, _) =>
            {
                var length = new FileInfo(tempPath).Length;
                if (length < MinBootstrapperSizeBytes)
                {
                    throw new InvalidDataException(
                        $"Downloaded bootstrapper '{fileName}' is unexpectedly small ({length:N0} bytes; expected >= {MinBootstrapperSizeBytes:N0} bytes). Possible proxy/captive-portal block.");
                }

                if (!VerifyAuthenticodeSignature(tempPath))
                {
                    throw new InvalidOperationException(
                        $"Authenticode signature verification failed for downloaded '{fileName}'. Expected a valid Microsoft Corporation signature.");
                }
                return Task.CompletedTask;
            },
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(remoteEtag))
        {
            await AtomicFileWriter.WriteAllTextAsync(etagCachePath, remoteEtag, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }

        var version = ReadFileVersion(targetPath);
        return new BootstrapperDownloadResult(
            FilePath: targetPath,
            FileVersion: version,
            DownloadedNew: true,
            SignatureVerified: true,
            Message: $"Downloaded and verified '{fileName}' (v{version ?? "latest"}).");
    }

    public static string? ReadFileVersion(string exePath)
    {
        if (!File.Exists(exePath))
        {
            return null;
        }
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            return !string.IsNullOrWhiteSpace(info.ProductVersion)
                ? info.ProductVersion
                : info.FileVersion;
        }
        catch
        {
            return null;
        }
    }

    public static bool VerifyAuthenticodeSignature(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows())
        {
            return new FileInfo(filePath).Length > 0;
        }

        try
        {
            if (!WinTrustNative.VerifyEmbeddedSignature(filePath))
            {
                return false;
            }

            return WinTrustNative.HasSignerSubject(filePath, "Microsoft Corporation");
        }
        catch
        {
            return false;
        }
    }

    private static partial class WinTrustNative
    {
        private static readonly Guid WinTrustActionGenericVerifyV2 =
            new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private const uint WtdUiNone = 2;
        private const uint WtdRevokeNone = 0;
        private const uint WtdChoiceFile = 1;
        private const uint WtdStateActionVerify = 1;
        private const uint WtdStateActionClose = 2;

        private const int CertQueryObjectFile = 1;
        private const int CertQueryContentFlagPkcs7SignedEmbedded = 1 << 10;
        private const int CertQueryFormatFlagBinary = 1 << 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustFileInfo
        {
            public uint cbStruct;
            public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WinTrustData
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
        private static extern uint WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WinTrustData pWVTData);

        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CryptQueryObject(
            int dwObjectType,
            [MarshalAs(UnmanagedType.LPWStr)] string pvObject,
            int dwExpectedContentTypeFlags,
            int dwExpectedFormatTypeFlags,
            int dwFlags,
            out int pdwMsgAndCertEncodingType,
            out int pdwContentType,
            out int pdwFormatType,
            out IntPtr phCertStore,
            out IntPtr phMsg,
            out IntPtr ppvContext);

        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern IntPtr CertEnumCertificatesInStore(IntPtr hCertStore, IntPtr pPrevCertContext);

        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CertCloseStore(IntPtr hCertStore, int dwFlags);

        [DllImport("crypt32.dll", SetLastError = true)]
        private static extern bool CryptMsgClose(IntPtr hCryptMsg);

        public static bool VerifyEmbeddedSignature(string filePath)
        {
            var fileInfo = new WinTrustFileInfo
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
                pcwszFilePath = filePath,
                hFile = IntPtr.Zero,
                pgKnownSubject = IntPtr.Zero
            };

            var fileInfoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
            try
            {
                Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

                var trustData = new WinTrustData
                {
                    cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                    dwUIChoice = WtdUiNone,
                    fdwRevocationChecks = WtdRevokeNone,
                    dwUnionChoice = WtdChoiceFile,
                    pFile = fileInfoPtr,
                    dwStateAction = WtdStateActionVerify
                };

                var actionGuid = WinTrustActionGenericVerifyV2;
                var result = WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref trustData);

                trustData.dwStateAction = WtdStateActionClose;
                _ = WinVerifyTrust(IntPtr.Zero, ref actionGuid, ref trustData);

                return result == 0;
            }
            finally
            {
                Marshal.FreeHGlobal(fileInfoPtr);
            }
        }

        /// <summary>
        /// Extracts embedded PKCS#7 Authenticode certificates from a signed Windows PE binary
        /// via CryptQueryObject (unlike X509CertificateLoader.LoadCertificateFromFile which only
        /// accepts standalone .cer/.pem files and fails on PE executables).
        /// </summary>
        public static bool HasSignerSubject(string filePath, string expectedSubjectSubstring)
        {
            IntPtr hStore = IntPtr.Zero;
            IntPtr hMsg = IntPtr.Zero;

            try
            {
                var ok = CryptQueryObject(
                    CertQueryObjectFile,
                    filePath,
                    CertQueryContentFlagPkcs7SignedEmbedded,
                    CertQueryFormatFlagBinary,
                    0,
                    out _,
                    out _,
                    out _,
                    out hStore,
                    out hMsg,
                    out _);

                if (!ok || hStore == IntPtr.Zero)
                {
                    return false;
                }

                var certPtr = IntPtr.Zero;
                while ((certPtr = CertEnumCertificatesInStore(hStore, certPtr)) != IntPtr.Zero)
                {
                    using var cert = new X509Certificate2(certPtr);
                    if (cert.Subject.Contains(expectedSubjectSubstring, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }
            finally
            {
                if (hStore != IntPtr.Zero) CertCloseStore(hStore, 0);
                if (hMsg != IntPtr.Zero) CryptMsgClose(hMsg);
            }
        }
    }
}
