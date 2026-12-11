using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Guiro.Xunit
{
    /// <summary>
    /// A guiro server for a test class (<c>IClassFixture&lt;GuiroFixture&gt;</c>) or a collection
    /// (<c>ICollectionFixture&lt;GuiroFixture&gt;</c>): connects to a running guiro or starts one
    /// (<see cref="GuiroClient.StartAsync"/>, which finds or downloads the binary), and at the end closes the
    /// applications launched through it and stops the server if it started it. Override <see cref="CreateOptions"/>
    /// to set the port, a fixture file or the binary.
    /// </summary>
    public class GuiroFixture : IAsyncLifetime
    {
        private GuiroClient? _client;

        /// <summary>The client; available from <see cref="InitializeAsync"/> on.</summary>
        public GuiroClient Client => _client ?? throw new InvalidOperationException("GuiroFixture is not initialized yet");

        /// <summary>Options for <see cref="GuiroClient.StartAsync"/>. Default: everything from the environment
        /// (<c>GUIRO_URL</c>, <c>GUIRO_PORT</c>, <c>GUIRO_BIN</c>, …).</summary>
        protected virtual GuiroOptions CreateOptions() => new GuiroOptions();

        /// <inheritdoc />
        public virtual async ValueTask InitializeAsync()
        {
            _client = await GuiroClient.StartAsync(CreateOptions()).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual async ValueTask DisposeAsync()
        {
            if (_client != null) await _client.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// A guiro server plus one application for the whole test class or collection: override <see cref="Command"/>
    /// (and <see cref="Args"/>, <see cref="Probe"/>). The application is launched once and closed at the end. For an
    /// application per test, use <see cref="GuiroTest{TFixture}.LaunchAppAsync"/> instead.
    /// </summary>
    public abstract class AppFixture : GuiroFixture
    {
        private GuiroApp? _app;

        /// <summary>The program to launch.</summary>
        protected abstract string Command { get; }

        /// <summary>Its arguments.</summary>
        protected virtual IEnumerable<string>? Args => null;

        /// <summary>In-process probe; <c>null</c>: guiro decides.</summary>
        protected virtual Probe? Probe => null;

        /// <summary>How long to wait for the application to appear; <c>null</c>: the server's 10 s.</summary>
        protected virtual TimeSpan? LaunchTimeout => null;

        /// <summary>The application; available from <see cref="InitializeAsync"/> on.</summary>
        public GuiroApp App => _app ?? throw new InvalidOperationException("AppFixture is not initialized yet");

        /// <summary>Launches the application. Override to launch it another way (environment, working directory,
        /// waiting for its first window).</summary>
        protected virtual Task<GuiroApp> LaunchAsync(GuiroClient client) =>
            client.LaunchAsync(Command, Args, Probe, timeout: LaunchTimeout);

        /// <inheritdoc />
        public override async ValueTask InitializeAsync()
        {
            await base.InitializeAsync().ConfigureAwait(false);
            _app = await LaunchAsync(Client).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public override async ValueTask DisposeAsync()
        {
            if (_app != null) await _app.DisposeAsync().ConfigureAwait(false);
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
