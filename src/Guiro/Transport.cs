using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Guiro
{
    /// <summary>HTTP to <c>guiro serve</c> (contracts.md §10). Every non-2xx answer becomes a typed exception.</summary>
    internal sealed class Transport : IDisposable
    {
        /// <summary>Added to the server-side wait of a request: the server answers by then, or something is wrong.</summary>
        private static readonly TimeSpan Slack = TimeSpan.FromSeconds(30);

        private readonly HttpClient _http;

        internal Transport(Uri url, string? token)
        {
            Url = url;
            Token = token;
            // Never through a proxy: the server is local (or named explicitly), and §10.2 checks Host.
            var handler = new HttpClientHandler { UseProxy = false };
            _http = new HttpClient(handler) { BaseAddress = url, Timeout = Timeout.InfiniteTimeSpan };
        }

        internal Uri Url { get; }

        internal string? Token { get; }

        internal async Task<JsonElement> JsonAsync(HttpMethod method, string path, IDictionary<string, object?>? body,
            TimeSpan serverWait, CancellationToken ct)
        {
            var (status, type, bytes) = await SendAsync(method, path, body, serverWait, auth: true, ct).ConfigureAwait(false);
            return ParseOrThrow(status, type, bytes, path);
        }

        internal async Task<byte[]> BytesAsync(HttpMethod method, string path, IDictionary<string, object?>? body,
            TimeSpan serverWait, CancellationToken ct)
        {
            var (status, type, bytes) = await SendAsync(method, path, body, serverWait, auth: true, ct).ConfigureAwait(false);
            if (status >= 200 && status < 300 && type != null && type.StartsWith("image/", StringComparison.Ordinal)) return bytes;
            ParseOrThrow(status, type, bytes, path);
            throw new InternalException($"{path} answered {type ?? "no content type"} instead of an image");
        }

        /// <summary>A <c>video/*</c> answer with its response headers (<c>POST /v1/record/stop</c>).</summary>
        internal async Task<(byte[] Video, IReadOnlyDictionary<string, string> Headers)> VideoAsync(HttpMethod method, string path,
            IDictionary<string, object?>? body, TimeSpan serverWait, CancellationToken ct)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var (status, type, bytes) = await SendAsync(method, path, body, serverWait, auth: true, ct, responseHeaders: headers).ConfigureAwait(false);
            if (status >= 200 && status < 300 && type != null && type.StartsWith("video/", StringComparison.Ordinal)) return (bytes, headers);
            ParseOrThrow(status, type, bytes, path);
            throw new InternalException($"{path} answered {type ?? "no content type"} instead of a video");
        }

        /// <summary><c>GET /v1/health</c> without a token, at most <paramref name="timeout"/>; never throws.</summary>
        internal static async Task<HealthProbe> ProbeAsync(Uri url, TimeSpan timeout, CancellationToken ct)
        {
            // TCP first: "nobody listens" must not be mistaken for "something that does not answer HTTP". On Windows a
            // refused loopback connection takes about 2 s (SYN retries), so a short HTTP timeout alone cannot tell.
            if (!await CanConnectAsync(url, timeout, ct).ConfigureAwait(false))
            {
                return new HealthProbe(ProbeState.Nothing, null, $"nothing listens at {url}");
            }
            using var t = new Transport(url, null);
            try
            {
                var (status, type, bytes) = await t.SendAsync(HttpMethod.Get, "/v1/health", null, TimeSpan.Zero, auth: false, ct, timeout)
                    .ConfigureAwait(false);
                if (status == 200)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(bytes);
                        var info = Json.Read<HealthInfo>(doc.RootElement);
                        if (info.Name == "guiro") return new HealthProbe(ProbeState.Guiro, info, null);
                    }
                    catch (JsonException) { }
                    catch (GuiroException) { }
                }
                return new HealthProbe(ProbeState.Other, null, $"HTTP {status.ToString(CultureInfo.InvariantCulture)} {type}");
            }
            catch (GuiroNotRunningException e)
            {
                return new HealthProbe(IsConnectFailure(e.InnerException) ? ProbeState.Nothing : ProbeState.Other, null, e.Detail);
            }
        }

        private static async Task<bool> CanConnectAsync(Uri url, TimeSpan timeout, CancellationToken ct)
        {
            using var tcp = new TcpClient(url.HostNameType == UriHostNameType.IPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork);
            try
            {
                var connect = tcp.ConnectAsync(url.DnsSafeHost, url.Port);
                var done = await Task.WhenAny(connect, Task.Delay(timeout, ct)).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (done != connect)
                {
                    _ = connect.ContinueWith(c => _ = c.Exception, TaskScheduler.Default);
                    return false;
                }
                await connect.ConfigureAwait(false);
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
        }

        /// <summary>Nobody listens: connection refused (or reset before an answer) rather than a foreign answer.</summary>
        private static bool IsConnectFailure(Exception? e)
        {
            for (; e != null; e = e.InnerException)
            {
                if (e is SocketException s)
                {
                    return s.SocketErrorCode == SocketError.ConnectionRefused || s.SocketErrorCode == SocketError.ConnectionReset
                        || s.SocketErrorCode == SocketError.AddressNotAvailable;
                }
                if (e is System.Net.WebException w && w.Status == System.Net.WebExceptionStatus.ConnectFailure) return true;
            }
            return false;
        }

        internal enum ProbeState { Nothing, Guiro, Other }

        internal sealed class HealthProbe
        {
            internal HealthProbe(ProbeState state, HealthInfo? health, string? detail)
            {
                State = state;
                Health = health;
                Detail = detail;
            }

            internal ProbeState State { get; }
            internal HealthInfo? Health { get; }
            internal string? Detail { get; }
        }

        private async Task<(int Status, string? Type, byte[] Body)> SendAsync(HttpMethod method, string path,
            IDictionary<string, object?>? body, TimeSpan serverWait, bool auth, CancellationToken ct, TimeSpan? overall = null,
            IDictionary<string, string>? responseHeaders = null)
        {
            using var request = new HttpRequestMessage(method, path);
            if (auth && Token != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
            if (body != null)
            {
                var payload = new Dictionary<string, object?>();
                foreach (var kv in body)
                {
                    if (kv.Value != null) payload[kv.Key] = kv.Value;
                }
                var json = JsonSerializer.Serialize(payload, Json.Options);
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(overall ?? serverWait + Slack);
            try
            {
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cts.Token).ConfigureAwait(false);
                var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if (responseHeaders != null)
                {
                    foreach (var h in response.Headers) responseHeaders[h.Key] = string.Join(",", h.Value);
                }
                return ((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType, bytes);
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
            {
                throw new GuiroNotRunningException(
                    $"guiro at {Url} did not answer {method} {path} within {(overall ?? serverWait + Slack).TotalSeconds.ToString(CultureInfo.InvariantCulture)} s",
                    "check that guiro serve is alive (its stderr has one line per request)", e);
            }
            catch (HttpRequestException e)
            {
                throw new GuiroNotRunningException($"guiro at {Url} does not answer: {e.Message}",
                    "start `guiro serve` or use GuiroClient.StartAsync()", e);
            }
        }

        private static JsonElement ParseOrThrow(int status, string? type, byte[] bytes, string path)
        {
            JsonElement root;
            try
            {
                using var doc = JsonDocument.Parse(bytes.Length == 0 ? Encoding.UTF8.GetBytes("{}") : bytes);
                root = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                var text = Encoding.UTF8.GetString(bytes);
                if (text.Length > 300) text = text.Substring(0, 300) + "…";
                throw new InternalException($"{path} answered HTTP {status.ToString(CultureInfo.InvariantCulture)} ({type ?? "no content type"}) that is not JSON: {text}",
                    null, status);
            }
            if (status >= 200 && status < 300) return root;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out _)) throw GuiroException.FromJson(root, status);
            throw new InternalException($"{path} answered HTTP {status.ToString(CultureInfo.InvariantCulture)} without an error body", null, status);
        }

        public void Dispose() => _http.Dispose();
    }
}
