using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace Hangui.Xunit
{
    /// <summary>
    /// A hangui server for a test class (<c>IClassFixture&lt;HanguiFixture&gt;</c>) or a collection
    /// (<c>ICollectionFixture&lt;HanguiFixture&gt;</c>): connects to a running hangui or starts one
    /// (<see cref="HanguiClient.StartAsync"/>, which finds or downloads the binary), and at the end closes the
    /// applications launched through it and stops the server if it started it. Override <see cref="CreateOptions"/>
    /// to set the port, a fixture file or the binary.
    /// </summary>
    public class HanguiFixture : IAsyncLifetime
    {
        private HanguiClient? _client;

        /// <summary>The client; available from <see cref="InitializeAsync"/> on.</summary>
        public HanguiClient Client => _client ?? throw new InvalidOperationException("HanguiFixture is not initialized yet");

        /// <summary>Options for <see cref="HanguiClient.StartAsync"/>. Default: everything from the environment
        /// (<c>HANGUI_URL</c>, <c>HANGUI_PORT</c>, <c>HANGUI_BIN</c>, …).</summary>
        protected virtual HanguiOptions CreateOptions() => new HanguiOptions();

        /// <inheritdoc />
        public virtual async ValueTask InitializeAsync()
        {
            _client = await HanguiClient.StartAsync(CreateOptions()).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public virtual async ValueTask DisposeAsync()
        {
            if (_client != null) await _client.DisposeAsync().ConfigureAwait(false);
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// A hangui server plus one application for the whole test class or collection: override <see cref="Command"/>
    /// (and <see cref="Args"/>, <see cref="Probe"/>). The application is launched once and closed at the end. For an
    /// application per test, use <see cref="HanguiTest{TFixture}.LaunchAppAsync"/> instead.
    /// </summary>
    public abstract class AppFixture : HanguiFixture
    {
        private HanguiApp? _app;

        /// <summary>The program to launch.</summary>
        protected abstract string Command { get; }

        /// <summary>Its arguments.</summary>
        protected virtual IEnumerable<string>? Args => null;

        /// <summary>In-process probe; <c>null</c>: hangui decides.</summary>
        protected virtual Probe? Probe => null;

        /// <summary>How long to wait for the application to appear; <c>null</c>: the server's 10 s.</summary>
        protected virtual TimeSpan? LaunchTimeout => null;

        /// <summary>The application; available from <see cref="InitializeAsync"/> on.</summary>
        public HanguiApp App => _app ?? throw new InvalidOperationException("AppFixture is not initialized yet");

        /// <summary>Launches the application. Override to launch it another way (environment, working directory,
        /// waiting for its first window).</summary>
        protected virtual Task<HanguiApp> LaunchAsync(HanguiClient client) =>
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
