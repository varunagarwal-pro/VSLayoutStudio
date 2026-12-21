using System.Net;
using System.Net.Http.Headers;
using VSLayoutStudio.Core.Models;

namespace VSLayoutStudio.Core.Network;

public static class ResilientHttpClientFactory
{
    public static HttpClient Create(ProxySettings? proxySettings = null)
    {
        var settings = proxySettings ?? new ProxySettings();
        var socketsHandler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = Math.Max(8, Environment.ProcessorCount * 2),
            EnableMultipleHttp2Connections = true,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectTimeout = TimeSpan.FromSeconds(20)
        };

        if (!string.IsNullOrWhiteSpace(settings.CustomProxyUrl) &&
            TryBuildProxyUri(settings.CustomProxyUrl, out var proxyUri))
        {
            var webProxy = new WebProxy(proxyUri)
            {
                BypassProxyOnLocal = true
            };

            if (!string.IsNullOrWhiteSpace(settings.Username))
            {
                webProxy.Credentials = new NetworkCredential(settings.Username, settings.Password ?? string.Empty);
            }
            else
            {
                webProxy.UseDefaultCredentials = true;
            }

            socketsHandler.UseProxy = true;
            socketsHandler.Proxy = webProxy;
        }
        else if (settings.UseSystemProxy)
        {
            socketsHandler.UseProxy = true;
            socketsHandler.Proxy = WebRequest.DefaultWebProxy;
            if (socketsHandler.Proxy is not null)
            {
                socketsHandler.Proxy.Credentials = CredentialCache.DefaultCredentials;
            }
        }
        else
        {
            socketsHandler.UseProxy = false;
        }

        var retryHandler = new ExponentialBackoffRetryHandler(
            socketsHandler,
            Math.Clamp(settings.MaxRetries, 0, 10),
            TimeSpan.FromSeconds(Math.Clamp(settings.BaseRetryDelaySeconds, 1, 30)));

        var client = new HttpClient(retryHandler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };

        client.DefaultRequestHeaders.UserAgent.Clear();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("VSLayoutStudio", "0.14.1+20261221"));
        client.DefaultRequestVersion = HttpVersion.Version20;
        client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower;

        return client;
    }

    private static bool TryBuildProxyUri(string rawUrl, out Uri? uri)
    {
        var trimmed = rawUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out uri) &&
            (uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (Uri.TryCreate($"http://{trimmed}", UriKind.Absolute, out uri))
        {
            return true;
        }

        uri = null;
        return false;
    }

    private sealed class ExponentialBackoffRetryHandler(
        HttpMessageHandler innerHandler,
        int maxRetries,
        TimeSpan baseDelay) : DelegatingHandler(innerHandler)
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Exception? lastException = null;

            for (var attempt = 0; attempt <= maxRetries; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                using var attemptRequest = attempt == 0 ? null : CloneRequest(request);
                var effectiveRequest = attemptRequest ?? request;

                try
                {
                    var response = await base.SendAsync(effectiveRequest, cancellationToken).ConfigureAwait(false);
                    if (!IsTransientStatusCode(response.StatusCode) || attempt == maxRetries)
                    {
                        return response;
                    }

                    var delay = GetRetryDelay(response, attempt, baseDelay);
                    response.Dispose();
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (IsTransientException(ex, cancellationToken) && attempt < maxRetries)
                {
                    lastException = ex;
                    var delay = ComputeJitteredDelay(attempt, baseDelay);
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }

            throw lastException ?? new HttpRequestException($"HTTP request to '{request.RequestUri}' failed after {maxRetries} retries.");
        }

        private static HttpRequestMessage CloneRequest(HttpRequestMessage original)
        {
            var clone = new HttpRequestMessage(original.Method, original.RequestUri)
            {
                Version = original.Version,
                VersionPolicy = original.VersionPolicy
            };

            foreach (var header in original.Headers)
            {
                clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            return clone;
        }

        private static bool IsTransientStatusCode(HttpStatusCode code) =>
            code is HttpStatusCode.RequestTimeout
                or HttpStatusCode.TooManyRequests
                or HttpStatusCode.InternalServerError
                or HttpStatusCode.BadGateway
                or HttpStatusCode.ServiceUnavailable
                or HttpStatusCode.GatewayTimeout;

        private static bool IsTransientException(Exception ex, CancellationToken callerToken) =>
            ex is HttpRequestException ||
            (ex is TaskCanceledException && !callerToken.IsCancellationRequested);

        private static TimeSpan GetRetryDelay(HttpResponseMessage response, int attempt, TimeSpan baseDelay)
        {
            if (response.Headers.RetryAfter?.Delta is TimeSpan delta && delta > TimeSpan.Zero && delta < TimeSpan.FromMinutes(2))
            {
                return delta;
            }
            return ComputeJitteredDelay(attempt, baseDelay);
        }

        private static TimeSpan ComputeJitteredDelay(int attempt, TimeSpan baseDelay)
        {
            var exponentialMs = baseDelay.TotalMilliseconds * Math.Pow(2, attempt);
            var jitterMs = Random.Shared.Next(100, 600);
            return TimeSpan.FromMilliseconds(Math.Min(exponentialMs + jitterMs, 30_000));
        }
    }
}
