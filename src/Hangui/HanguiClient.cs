using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Hangui
{
    /// <summary>
    /// A connection to <c>hangui serve</c> (contracts.md Â§10, Â§11). Get one with <see cref="StartAsync"/> (connect, or
    /// start a server of one's own) or <see cref="ConnectAsync"/> (only connect). Disposing closes the applications
    /// launched through this client and stops the server only if this client started it.
    /// </summary>
    public sealed class HanguiClient : IAsyncDisposable
    {
        private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(1);

        /// <summary>Connect and start probe: long enough for a refused loopback connection on Windows (~2 s).</summary>
        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

        private readonly Transport _transport;
        private readonly ServerProcess? _server;
        private readonly List<HanguiApp> _apps = new List<HanguiApp>();
        private int _disposed;

        private HanguiClient(Transport transport, HealthInfo health, ServerProcess? server, TimeSpan timeout)
        {
            _transport = transport;
            Health = health;
            _server = server;
            Timeout = timeout;
        }

        /// <summary>The SDK version; equal to the hangui version it is made for.</summary>
        public static string SdkVersion => Settings.Version;

        /// <summary>The HTTP API protocol this SDK speaks.</summary>
        public static int Protocol => Settings.Protocol;

        /// <summary>Address of the server.</summary>
        public Uri Url => _transport.Url;

        /// <summary>Port of the server.</summary>
        public int Port => _transport.Url.Port;

        /// <summary>What the server said about itself when the client connected.</summary>
        public HealthInfo Health { get; }

        /// <summary>Whether this client started the server (and stops it when disposed).</summary>
        public bool OwnsServer => _server != null;

        /// <summary>Default timeout of actions and waits (<see cref="HanguiOptions.Timeout"/>).</summary>
        public TimeSpan Timeout { get; }

        internal string? Token => _transport.Token;

        /// <summary>The last stderr lines of a server this client started; empty otherwise.</summary>
        public string ServerLogTail => _server?.Tail ?? string.Empty;

        /// <summary>Whether hangui answers <c>GET /v1/health</c> at <paramref name="url"/> (default: Â§11.1) within 1 s.
        /// Never throws.</summary>
        public static async Task<bool> IsRunningAsync(string? url = null, CancellationToken cancellationToken = default)
        {
            try
            {
                var u = Settings.ResolveUrl(new HanguiOptions { Url = url }, out var free);
                if (free) return false;
                var probe = await Transport.ProbeAsync(u, HealthTimeout, cancellationToken).ConfigureAwait(false);
                return probe.State == Transport.ProbeState.Hangui;
            }
            catch (HanguiException)
            {
                return false;
            }
        }

        /// <summary>Connects to a running hangui; throws <see cref="HanguiNotRunningException"/> when there is none and
        /// <see cref="HanguiProtocolMismatchException"/> when it speaks another protocol.</summary>
        public static async Task<HanguiClient> ConnectAsync(HanguiOptions? options = null, CancellationToken cancellationToken = default)
        {
            var o = options?.Clone() ?? new HanguiOptions();
            var url = Settings.ResolveUrl(o, out var free);
            if (free)
            {
                throw new UsageException("port 0 means a server of one's own on a free port; ConnectAsync only connects",
                    "use HanguiClient.StartAsync(new HanguiOptions { Port = 0 })");
            }
            var probe = await Transport.ProbeAsync(url, ProbeTimeout, cancellationToken).ConfigureAwait(false);
            if (probe.State != Transport.ProbeState.Hangui)
            {
                throw new HanguiNotRunningException(
                    probe.State == Transport.ProbeState.Nothing
                        ? $"hangui is not running at {url}"
                        : $"something that is not hangui answers at {url} ({probe.Detail})",
                    "start `hangui serve` or use HanguiClient.StartAsync()");
            }
            return Connected(url, o, probe.Health!, null, Settings.ResolveToken(o, url));
        }

        /// <summary>
        /// Connects to hangui on the port if it runs there (a server that is not ours, never stopped), otherwise finds or
        /// downloads the binary (contracts.md Â§11.6) and starts <c>hangui serve</c>. <see cref="HanguiOptions.Port"/> = 0
        /// always starts a server of one's own on a free port.
        /// </summary>
        public static async Task<HanguiClient> StartAsync(HanguiOptions? options = null, CancellationToken cancellationToken = default)
        {
            var o = options?.Clone() ?? new HanguiOptions();
            var url = Settings.ResolveUrl(o, out var free);
            if (!free)
            {
                var existing = await ConnectIfRunningAsync(url, o, cancellationToken).ConfigureAwait(false);
                if (existing != null) return existing;
                if (!Settings.IsLoopback(url))
                {
                    throw new HanguiNotRunningException($"hangui is not running at {url}, and the SDK starts servers only on this machine",
                        "start `hangui serve --host â€¦ --token â€¦` on that machine, or use a 127.0.0.1 address");
                }
            }

            var binary = await BinaryResolver.EnsureAsync(o.Binary, announce: true, cancellationToken).ConfigureAwait(false);
            ServerProcess server;
            ServerProcess.Ready ready;
            try
            {
                (server, ready) = await ServerProcess.StartAsync(binary, free ? 0 : url.Port, o, cancellationToken).ConfigureAwait(false);
            }
            catch (PortInUseException) when (!free)
            {
                // Another worker may have started hangui on this port a moment ago: use it.
                var raced = await ConnectIfRunningAsync(url, o, cancellationToken).ConfigureAwait(false);
                if (raced != null) return raced;
                throw;
            }

            try
            {
                var token = o.Token ?? ready.Token;
                using var t = new Transport(ready.Url, token);
                var health = Json.Read<HealthInfo>(await t.JsonAsync(HttpMethod.Get, "/v1/health", null, TimeSpan.FromSeconds(5), cancellationToken)
                    .ConfigureAwait(false));
                return Connected(ready.Url, o, health, server, token);
            }
            catch
            {
                server.Kill();
                server.Dispose();
                throw;
            }
        }

        /// <summary>Finds or downloads the hangui binary (contracts.md Â§11.6) without starting a server â€” to fill the
        /// cache of a CI image ahead of time. Returns its path.</summary>
        public static Task<string> EnsureBinaryAsync(HanguiOptions? options = null, CancellationToken cancellationToken = default) =>
            BinaryResolver.EnsureAsync(options?.Binary, announce: false, cancellationToken);

        private static async Task<HanguiClient?> ConnectIfRunningAsync(Uri url, HanguiOptions o, CancellationToken ct)
        {
            var probe = await Transport.ProbeAsync(url, ProbeTimeout, ct).ConfigureAwait(false);
            switch (probe.State)
            {
                case Transport.ProbeState.Hangui:
                    return Connected(url, o, probe.Health!, null, Settings.ResolveToken(o, url));
                case Transport.ProbeState.Other:
                    throw new PortInUseException($"port {url.Port.ToString(CultureInfo.InvariantCulture)} is taken by a program that is not hangui ({probe.Detail})",
                        "free the port, pick another one (HanguiOptions.Port, HANGUI_PORT), or use Port = 0 for a free one");
                default:
                    return null;
            }
        }

        private static HanguiClient Connected(Uri url, HanguiOptions o, HealthInfo health, ServerProcess? server, string? token)
        {
            if (health.Protocol != Settings.Protocol)
            {
                if (server != null) { server.Kill(); server.Dispose(); }
                throw new HanguiProtocolMismatchException(
                    $"hangui {health.Version} at {url} speaks protocol {health.Protocol.ToString(CultureInfo.InvariantCulture)}, " +
                    $"this SDK ({Settings.Version}) speaks protocol {Settings.Protocol.ToString(CultureInfo.InvariantCulture)}",
                    $"run hangui {Settings.Version} (HANGUI_BIN, or let the SDK download it with HanguiClient.StartAsync on a free port), " +
                    $"or install the Hangui package of version {health.Version}");
            }
            return new HanguiClient(new Transport(url, token), health, server, Settings.ActionTimeout(o));
        }

        // ---- Â§11.3: the client surface ----

        /// <summary>Running applications, each with its <see cref="Node.Sources"/>.</summary>
        public async Task<IReadOnlyList<Node>> AppsAsync(CancellationToken cancellationToken = default)
        {
            var r = await GetAsync("/v1/apps", cancellationToken).ConfigureAwait(false);
            return Json.Read<List<Node>>(r.GetProperty("apps"));
        }

        /// <summary>
        /// Launches an application and waits until it is in the tree. The returned <see cref="HanguiApp"/> is closed when
        /// this client is disposed, if not before.
        /// </summary>
        /// <param name="command">Program to run.</param>
        /// <param name="args">Its arguments.</param>
        /// <param name="probe">In-process probe; by default hangui decides (<see cref="Hangui.Probe.Auto"/>).</param>
        /// <param name="cdp">Start with the Chrome DevTools Protocol (Electron, Chromium).</param>
        /// <param name="env">Variables added to the environment of the application.</param>
        /// <param name="cwd">Working directory.</param>
        /// <param name="timeout">How long to wait for the application to appear; by default the server's 10 s.</param>
        /// <param name="cancellationToken">Cancels the request.</param>
        public async Task<HanguiApp> LaunchAsync(string command, IEnumerable<string>? args = null, Probe? probe = null, bool cdp = false,
            IDictionary<string, string>? env = null, string? cwd = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            var body = new Dictionary<string, object?>
            {
                ["command"] = command,
                ["args"] = args?.ToList(),
                ["probe"] = probe?.ToString().ToLowerInvariant(),
                ["cdp"] = cdp ? (object)true : null,
                ["env"] = env,
                ["cwd"] = cwd,
                ["timeout_ms"] = Ms(timeout),
            };
            var wait = timeout ?? TimeSpan.FromSeconds(10);
            var r = await _transport.JsonAsync(HttpMethod.Post, "/v1/launch", body, wait, cancellationToken).ConfigureAwait(false);
            var launched = Json.Read<LaunchResponse>(r);
            var app = new HanguiApp(this, launched);
            lock (_apps) _apps.Add(app);
            return app;
        }

        /// <summary>The tree under <paramref name="selector"/> (all applications without one) as nodes with
        /// <see cref="Node.Children"/>. One root per matched element.</summary>
        public async Task<IReadOnlyList<Node>> TreeAsync(string? selector = null, int? depth = null, bool all = false, string? source = null,
            CancellationToken cancellationToken = default)
        {
            var r = await PostAsync("/v1/tree", TreeBody(selector, depth, all, source, null), Timeout, cancellationToken).ConfigureAwait(false);
            return r.ValueKind == JsonValueKind.Array ? Json.Read<List<Node>>(r) : new[] { Json.Read<Node>(r) };
        }

        /// <summary>The tree as text (contracts.md Â§5): one line per element â€” the map to read when writing a selector.</summary>
        public async Task<string> TreeTextAsync(string? selector = null, int? depth = null, bool all = false, string? source = null,
            CancellationToken cancellationToken = default)
        {
            var r = await PostAsync("/v1/tree", TreeBody(selector, depth, all, source, "text"), Timeout, cancellationToken).ConfigureAwait(false);
            return r.GetProperty("text").GetString() ?? string.Empty;
        }

        private static Dictionary<string, object?> TreeBody(string? selector, int? depth, bool all, string? source, string? format) =>
            new Dictionary<string, object?>
            {
                ["selector"] = selector,
                ["depth"] = depth,
                ["all"] = all ? (object)true : null,
                ["source"] = source,
                ["format"] = format,
            };

        /// <summary>Every element matching <paramref name="selector"/>, in document order. Nothing matching is
        /// <see cref="NotFoundException"/>; with <paramref name="timeout"/> it waits for at least one match.</summary>
        public async Task<IReadOnlyList<Node>> FindAsync(string selector, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            var r = await PostAsync("/v1/find", new Dictionary<string, object?> { ["selector"] = selector, ["timeout_ms"] = Ms(timeout ?? TimeSpan.Zero) },
                timeout ?? TimeSpan.Zero, cancellationToken).ConfigureAwait(false);
            return Json.Read<List<Node>>(r.GetProperty("nodes"));
        }

        /// <summary>The one element matching <paramref name="selector"/>, waiting up to <paramref name="timeout"/> for
        /// exactly one match.</summary>
        public Task<Node> InspectAsync(string selector, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            InspectBodyAsync(new Dictionary<string, object?> { ["selector"] = selector }, timeout, cancellationToken);

        /// <summary>The element at screen point (<paramref name="x"/>, <paramref name="y"/>).</summary>
        public Task<Node> InspectAtAsync(int x, int y, CancellationToken cancellationToken = default) =>
            InspectBodyAsync(new Dictionary<string, object?> { ["at"] = Point(x, y) }, null, cancellationToken);

        /// <summary>The element that has the keyboard focus.</summary>
        public Task<Node> InspectFocusedAsync(CancellationToken cancellationToken = default) =>
            InspectBodyAsync(new Dictionary<string, object?> { ["focused"] = true }, null, cancellationToken);

        private async Task<Node> InspectBodyAsync(Dictionary<string, object?> body, TimeSpan? timeout, CancellationToken ct)
        {
            var t = timeout ?? Timeout;
            body["timeout_ms"] = Ms(t);
            return Json.Read<Node>(await PostAsync("/v1/inspect", body, t, ct).ConfigureAwait(false));
        }

        /// <summary>Waits until <paramref name="selector"/> matches (and the element has <paramref name="state"/>, if
        /// given); returns the element.</summary>
        public async Task<Node> WaitAsync(string selector, string? state = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            var t = timeout ?? Timeout;
            var r = await PostAsync("/v1/wait", new Dictionary<string, object?> { ["selector"] = selector, ["state"] = state, ["timeout_ms"] = Ms(t) },
                t, cancellationToken).ConfigureAwait(false);
            return Json.Read<Node>(r);
        }

        /// <summary>Waits until <paramref name="selector"/> matches nothing.</summary>
        public async Task WaitGoneAsync(string selector, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            var t = timeout ?? Timeout;
            await PostAsync("/v1/wait", new Dictionary<string, object?> { ["selector"] = selector, ["gone"] = true, ["timeout_ms"] = Ms(t) },
                t, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>PNG of the element matching <paramref name="selector"/>, of the application named
        /// <paramref name="app"/>, or of the whole screen.</summary>
        public Task<byte[]> ScreenshotAsync(string? selector = null, string? app = null, bool screen = false, TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            var t = timeout ?? Timeout;
            var body = new Dictionary<string, object?>
            {
                ["selector"] = selector,
                ["app"] = app,
                ["screen"] = screen ? (object)true : null,
                ["timeout_ms"] = Ms(t),
            };
            return _transport.BytesAsync(HttpMethod.Post, "/v1/screenshot", body, t, cancellationToken);
        }

        /// <summary>What works in this environment, and for <paramref name="app"/> which sources reach it.</summary>
        public async Task<IReadOnlyList<DoctorCheck>> DoctorAsync(string? app = null, CancellationToken cancellationToken = default)
        {
            var path = app == null ? "/v1/doctor" : "/v1/doctor?app=" + Uri.EscapeDataString(app);
            var r = await GetAsync(path, cancellationToken).ConfigureAwait(false);
            return Json.Read<List<DoctorCheck>>(r.GetProperty("checks"));
        }

        /// <summary>A stable selector for the element matching <paramref name="selector"/>: by id, then name, then
        /// position â€” to put into a test.</summary>
        public Task<SelectorSuggestion> SelectorForAsync(string selector, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
            SelectorBodyAsync(new Dictionary<string, object?> { ["selector"] = selector, ["timeout_ms"] = Ms(timeout ?? TimeSpan.Zero) },
                timeout ?? TimeSpan.Zero, cancellationToken);

        /// <summary>A stable selector for the element at screen point (<paramref name="x"/>, <paramref name="y"/>).</summary>
        public Task<SelectorSuggestion> SelectorForAtAsync(int x, int y, CancellationToken cancellationToken = default) =>
            SelectorBodyAsync(new Dictionary<string, object?> { ["at"] = Point(x, y) }, TimeSpan.Zero, cancellationToken);

        /// <summary>A stable selector for the focused element.</summary>
        public Task<SelectorSuggestion> SelectorForFocusedAsync(CancellationToken cancellationToken = default) =>
            SelectorBodyAsync(new Dictionary<string, object?> { ["focused"] = true }, TimeSpan.Zero, cancellationToken);

        private async Task<SelectorSuggestion> SelectorBodyAsync(Dictionary<string, object?> body, TimeSpan wait, CancellationToken ct) =>
            Json.Read<SelectorSuggestion>(await PostAsync("/v1/selector", body, wait, ct).ConfigureAwait(false));

        /// <summary>A lazy handle on <paramref name="selector"/>: it is resolved anew on every call.</summary>
        public Locator Locator(string selector) => new Locator(this, selector ?? throw new ArgumentNullException(nameof(selector)));

        /// <summary>Types <paramref name="text"/> into whatever has the focus.</summary>
        public Task<ActionResult> TypeAsync(string text, CancellationToken cancellationToken = default) =>
            ActAsync("type", null, new Dictionary<string, object?> { ["text"] = text }, null, false, cancellationToken);

        /// <summary>Presses a key chord (<c>ctrl+s</c>, <c>alt+f4</c>, <c>enter</c>) into whatever has the focus.</summary>
        public Task<ActionResult> PressAsync(string chord, CancellationToken cancellationToken = default) =>
            ActAsync("key", null, new Dictionary<string, object?> { ["chord"] = chord }, null, false, cancellationToken);

        /// <summary>Clicks at screen point (<paramref name="x"/>, <paramref name="y"/>).</summary>
        public Task<ActionResult> ClickAtAsync(int x, int y, MouseButton button = MouseButton.Left, int count = 1,
            CancellationToken cancellationToken = default) =>
            ActAsync("click", null, new Dictionary<string, object?>
            {
                ["at"] = Point(x, y),
                ["button"] = button.ToString().ToLowerInvariant(),
                ["count"] = count,
            }, null, false, cancellationToken);

        /// <summary>Fixture server only: brings the recorded tree back.</summary>
        public async Task ResetFixtureAsync(CancellationToken cancellationToken = default) =>
            await PostAsync("/v1/fixture/reset", null, TimeSpan.Zero, cancellationToken).ConfigureAwait(false);

        /// <summary>Saves a PNG and the text tree (contracts.md Â§5) of <paramref name="selector"/> into
        /// <paramref name="directory"/> as <c>&lt;name&gt;.png</c> and <c>&lt;name&gt;.tree.txt</c> â€” for the artifacts
        /// of a failed test. Never throws for hangui errors: what could not be taken is written into the text file.
        /// Returns the files written.</summary>
        public Task<IReadOnlyList<string>> SaveArtifactsAsync(string selector, string directory, string name,
            CancellationToken cancellationToken = default) =>
            Artifacts.SaveAsync(this, selector, directory, name, cancellationToken);

        // ---- plumbing ----

        internal async Task<ActionResult> ActAsync(string action, string? selector, IDictionary<string, object?>? fields, TimeSpan? timeout,
            bool noFallback, CancellationToken ct)
        {
            var t = timeout ?? Timeout;
            var body = new Dictionary<string, object?>
            {
                ["action"] = action,
                ["selector"] = selector,
                ["no_fallback"] = noFallback ? (object)true : null,
                ["timeout_ms"] = Ms(t),
            };
            if (fields != null)
            {
                foreach (var kv in fields) body[kv.Key] = kv.Value;
            }
            return Json.Read<ActionResult>(await PostAsync("/v1/act", body, t, ct).ConfigureAwait(false));
        }

        internal async Task<CloseResult> CloseAppAsync(HanguiApp app, TimeSpan? timeout, CancellationToken ct)
        {
            lock (_apps) _apps.Remove(app);
            var t = timeout ?? TimeSpan.FromSeconds(5);
            var r = await PostAsync("/v1/close", new Dictionary<string, object?> { ["pid"] = app.Pid, ["timeout_ms"] = Ms(t) }, t, ct)
                .ConfigureAwait(false);
            return Json.Read<CloseResult>(r);
        }

        internal Task<JsonElement> PostAsync(string path, IDictionary<string, object?>? body, TimeSpan wait, CancellationToken ct) =>
            _transport.JsonAsync(HttpMethod.Post, path, body, wait, ct);

        private Task<JsonElement> GetAsync(string path, CancellationToken ct) =>
            _transport.JsonAsync(HttpMethod.Get, path, null, Timeout, ct);

        internal static long? Ms(TimeSpan? t) => t.HasValue ? (long)Math.Max(0, t.Value.TotalMilliseconds) : (long?)null;

        private static Dictionary<string, int> Point(int x, int y) => new Dictionary<string, int> { ["x"] = x, ["y"] = y };

        /// <summary>Closes the applications launched through this client, then stops the server if this client
        /// started it. A server that was already running is left alone.</summary>
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            HanguiApp[] apps;
            lock (_apps) apps = _apps.ToArray();
            foreach (var app in apps)
            {
                try { await app.CloseAppOnlyAsync(null, CancellationToken.None).ConfigureAwait(false); }
                catch (HanguiException) { /* already gone, or the server is */ }
            }
            if (_server != null)
            {
                await _server.StopAsync(_transport).ConfigureAwait(false);
                _server.Dispose();
            }
            _transport.Dispose();
        }

        /// <summary>Same as <see cref="DisposeAsync"/>.</summary>
        public Task CloseAsync() => DisposeAsync().AsTask();

        /// <inheritdoc />
        public override string ToString() => $"hangui {Health.Version} at {Url}{(OwnsServer ? " (own server)" : string.Empty)}";
    }
}
