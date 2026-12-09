using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Hangui
{
    /// <summary>
    /// An application launched through hangui. Its <see cref="Locator"/> only looks inside this application.
    /// Disposing closes it; an app from <see cref="LaunchAsync"/> also stops the server it started.
    /// </summary>
    public sealed class HanguiApp : IAsyncDisposable
    {
        private readonly object _lock = new object();
        private bool _ownsClient;
        private Task<CloseResult>? _close;

        internal HanguiApp(HanguiClient client, LaunchResponse launched)
        {
            Client = client;
            Pid = launched.Pid;
            Node = launched.App ?? new Node { Role = "application", Pid = launched.Pid };
            Sources = launched.Sources;
            Log = launched.Log;
        }

        /// <summary>
        /// Starts or connects to hangui (<see cref="HanguiClient.StartAsync"/>) and launches the application: a test or a
        /// script in three lines, where no runner fixture exists. Closing the app also stops the server it started
        /// (a server that was already running is left alone).
        /// </summary>
        public static async Task<HanguiApp> LaunchAsync(string command, IEnumerable<string>? args = null, HanguiOptions? options = null,
            Probe? probe = null, bool cdp = false, IDictionary<string, string>? env = null, string? cwd = null, TimeSpan? timeout = null,
            CancellationToken cancellationToken = default)
        {
            var client = await HanguiClient.StartAsync(options, cancellationToken).ConfigureAwait(false);
            try
            {
                var app = await client.LaunchAsync(command, args, probe, cdp, env, cwd, timeout, cancellationToken).ConfigureAwait(false);
                app._ownsClient = true;
                return app;
            }
            catch
            {
                await client.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>The client this application was launched through.</summary>
        public HanguiClient Client { get; }

        /// <summary>Process id.</summary>
        public int Pid { get; }

        /// <summary>The application node as hangui saw it at launch.</summary>
        public Node Node { get; }

        /// <summary>Application name.</summary>
        public string? Name => Node.Name;

        /// <summary>Sources hangui reads the application through (<c>a11y</c>, <c>probe</c>, …).</summary>
        public IReadOnlyList<string> Sources { get; }

        /// <summary>Path of the launch log (stdout and stderr of the application).</summary>
        public string? Log { get; }

        /// <summary>The selector of this application: <c>application[pid="N"]</c>.</summary>
        public string Selector => $"application[pid=\"{Pid.ToString(CultureInfo.InvariantCulture)}\"]";

        /// <summary>A lazy handle on <paramref name="selector"/> inside this application.</summary>
        public Locator Locator(string selector) => new Locator(Client, Selector + " >> " + (selector ?? throw new ArgumentNullException(nameof(selector))));

        /// <summary>The tree of this application.</summary>
        public async Task<Node> TreeAsync(int? depth = null, bool all = false, string? source = null, CancellationToken cancellationToken = default)
        {
            var roots = await Client.TreeAsync(Selector, depth, all, source, cancellationToken).ConfigureAwait(false);
            return roots[0];
        }

        /// <summary>The tree of this application as text (contracts.md §5).</summary>
        public Task<string> TreeTextAsync(int? depth = null, bool all = false, string? source = null, CancellationToken cancellationToken = default) =>
            Client.TreeTextAsync(Selector, depth, all, source, cancellationToken);

        /// <summary>PNG of the application: the application element if it has bounds, otherwise its first window.</summary>
        public async Task<byte[]> ScreenshotAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return await Client.ScreenshotAsync(Selector, timeout: timeout, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (UnsupportedException)
            {
                return await Client.ScreenshotAsync(Selector + " > window:nth(1)", timeout: timeout, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        /// <summary>Saves a PNG and the text tree of this application into <paramref name="directory"/> — for the
        /// artifacts of a failed test. Never throws for hangui errors. Returns the files written.</summary>
        public Task<IReadOnlyList<string>> SaveArtifactsAsync(string directory, string name, CancellationToken cancellationToken = default) =>
            Client.SaveArtifactsAsync(Selector, directory, name, cancellationToken);

        /// <summary>Closes the application: politely, then by force after <paramref name="timeout"/> (default 5 s).
        /// A second call returns the first result. An app from <see cref="LaunchAsync"/> also stops its server.</summary>
        public async Task<CloseResult> CloseAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        {
            try
            {
                return await CloseAppOnlyAsync(timeout, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (_ownsClient) await Client.DisposeAsync().ConfigureAwait(false);
            }
        }

        internal Task<CloseResult> CloseAppOnlyAsync(TimeSpan? timeout, CancellationToken ct)
        {
            lock (_lock)
            {
                return _close ??= Client.CloseAppAsync(this, timeout, ct);
            }
        }

        /// <summary>Same as <see cref="CloseAsync"/>; errors of an application that is already gone are ignored.</summary>
        public async ValueTask DisposeAsync()
        {
            try { await CloseAsync().ConfigureAwait(false); }
            catch (HanguiException) { /* already gone */ }
        }

        /// <inheritdoc />
        public override string ToString() => $"{Name ?? "application"} (pid {Pid.ToString(CultureInfo.InvariantCulture)})";
    }
}
