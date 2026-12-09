using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Hangui.Xunit
{
    /// <summary>
    /// Base class of a test class that uses a <see cref="HanguiFixture"/> (or <see cref="AppFixture"/>). Per test it
    /// gives <see cref="Client"/> and <see cref="App"/>; when a test fails it saves a screenshot and the text tree
    /// (contracts.md §5) of the application into <see cref="Artifacts.DefaultDirectory"/> and attaches them to the test
    /// result; then it closes the application launched by this test.
    /// </summary>
    /// <example>
    /// <code>
    /// public class SettingsTests : HanguiTest&lt;KeslGui&gt;, IClassFixture&lt;KeslGui&gt;
    /// {
    ///     public SettingsTests(KeslGui app) : base(app) { }
    ///
    ///     [Fact]
    ///     public async Task ViewOpensProtectionCenter()
    ///     {
    ///         await App.Locator("button[name=\"View\"]").InvokeAsync();
    ///         await App.Locator("*[name=\"Protection Center\"]").WaitAsync();
    ///     }
    /// }
    /// </code>
    /// </example>
    public abstract class HanguiTest<TFixture> : IAsyncLifetime where TFixture : HanguiFixture
    {
        private HanguiApp? _ownApp;

        /// <summary>Keeps the fixture.</summary>
        protected HanguiTest(TFixture fixture)
        {
            Fixture = fixture ?? throw new ArgumentNullException(nameof(fixture));
        }

        /// <summary>The fixture.</summary>
        protected TFixture Fixture { get; }

        /// <summary>The fixture's client.</summary>
        protected HanguiClient Client => Fixture.Client;

        /// <summary>The application of this test: the one <see cref="LaunchAppAsync"/> started, otherwise the
        /// <see cref="AppFixture"/>'s; <c>null</c> when there is none.</summary>
        protected HanguiApp? App => _ownApp ?? (Fixture as AppFixture)?.App;

        /// <summary>Launches an application for this test only; it is closed after the test (after the failure
        /// artifacts are taken).</summary>
        protected async Task<HanguiApp> LaunchAppAsync(string command, IEnumerable<string>? args = null, Probe? probe = null,
            IDictionary<string, string>? env = null, string? cwd = null, TimeSpan? timeout = null)
        {
            if (_ownApp != null) await _ownApp.DisposeAsync().ConfigureAwait(false);
            _ownApp = await Client.LaunchAsync(command, args, probe, false, env, cwd, timeout, TestContext.Current.CancellationToken)
                .ConfigureAwait(false);
            return _ownApp;
        }

        /// <summary>What to photograph and dump when a test fails: the <see cref="App"/>, otherwise the focused
        /// application.</summary>
        protected virtual string ArtifactSelector => App?.Selector ?? "application:focused";

        /// <summary>Runs before each test.</summary>
        public virtual ValueTask InitializeAsync() => default;

        /// <summary>After each test: failure artifacts, then closing the test's own application.</summary>
        public virtual async ValueTask DisposeAsync()
        {
            try
            {
                var context = TestContext.Current;
                if (context.TestState?.Result == TestResult.Failed)
                {
                    await CaptureFailureAsync(Client, ArtifactSelector, context).ConfigureAwait(false);
                }
            }
            finally
            {
                if (_ownApp != null) await _ownApp.DisposeAsync().ConfigureAwait(false);
                GC.SuppressFinalize(this);
            }
        }

        /// <summary>Saves the screenshot and the tree of <paramref name="selector"/> for the current test, attaches them
        /// to its result and prints their paths into its output. Never throws for hangui errors.</summary>
        public static async Task<IReadOnlyList<string>> CaptureFailureAsync(HanguiClient client, string selector, ITestContext? context = null)
        {
            context ??= TestContext.Current;
            var name = context.Test?.TestDisplayName ?? "test";
            IReadOnlyList<string> files;
            try
            {
                files = await client.SaveArtifactsAsync(selector, Artifacts.DefaultDirectory, name).ConfigureAwait(false);
            }
            catch (HanguiException e)
            {
                context.TestOutputHelper?.WriteLine("hangui: no failure artifacts: " + e.Message);
                return Array.Empty<string>();
            }
            foreach (var file in files)
            {
                context.TestOutputHelper?.WriteLine("hangui: saved " + file);
                try
                {
                    var attachment = Path.GetFileName(file);
                    if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                        context.AddAttachment(attachment, File.ReadAllBytes(file), "image/png");
                    else
                        context.AddAttachment(attachment, File.ReadAllText(file));
                }
                catch (InvalidOperationException)
                {
                    // Attachments are only accepted while the test runs or is cleaned up.
                }
            }
            return files;
        }
    }
}
