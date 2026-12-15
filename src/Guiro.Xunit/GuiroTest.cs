using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Xunit;

namespace Guiro.Xunit
{
    /// <summary>
    /// Base class of a test class that uses a <see cref="GuiroFixture"/> (or <see cref="AppFixture"/>). Per test it
    /// gives <see cref="Client"/> and <see cref="App"/>; when a test fails it saves a screenshot (with the marks of the
    /// actions) and the text tree (contracts.md §5) of the application into <see cref="Artifacts.DefaultDirectory"/>
    /// and attaches them to the test result; then it closes the application launched by this test.
    /// </summary>
    /// <remarks>
    /// <para>Video: <see cref="VideoMode"/> (the environment variable <c>GUIRO_VIDEO</c>: <c>off</c>, <c>on</c> or
    /// <c>retain-on-failure</c>; default <c>off</c>) records every test from <see cref="InitializeAsync"/> on. The video
    /// of a failed test (of every test with <c>on</c>) is saved next to the screenshot as <c>&lt;test&gt;.mp4</c>; any
    /// other is thrown away. A class that overrides <see cref="InitializeAsync"/> calls <c>base.InitializeAsync()</c>
    /// to be recorded; an application launched with <see cref="LaunchAppAsync"/> is recorded from its launch on.
    /// Recording needs guiro 0.3.0 or newer; with an older server (or a fixture server, which cannot record the
    /// screen) the test runs without video and says so in its output.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// public class SettingsTests : GuiroTest&lt;KeslGui&gt;, IClassFixture&lt;KeslGui&gt;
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
    public abstract class GuiroTest<TFixture> : IAsyncLifetime where TFixture : GuiroFixture
    {
        private GuiroApp? _ownApp;
        private Recording? _video;
        private string? _videoTarget;

        /// <summary>Keeps the fixture.</summary>
        protected GuiroTest(TFixture fixture)
        {
            Fixture = fixture ?? throw new ArgumentNullException(nameof(fixture));
        }

        /// <summary>The fixture.</summary>
        protected TFixture Fixture { get; }

        /// <summary>The fixture's client.</summary>
        protected GuiroClient Client => Fixture.Client;

        /// <summary>The application of this test: the one <see cref="LaunchAppAsync"/> started, otherwise the
        /// <see cref="AppFixture"/>'s; <c>null</c> when there is none.</summary>
        protected GuiroApp? App => _ownApp ?? (Fixture as AppFixture)?.App;

        /// <summary>Launches an application for this test only; it is closed after the test (after the failure
        /// artifacts are taken).</summary>
        protected async Task<GuiroApp> LaunchAppAsync(string command, IEnumerable<string>? args = null, Probe? probe = null,
            IDictionary<string, string>? env = null, string? cwd = null, TimeSpan? timeout = null)
        {
            await DiscardVideoAsync().ConfigureAwait(false);
            if (_ownApp != null) await _ownApp.DisposeAsync().ConfigureAwait(false);
            _ownApp = await Client.LaunchAsync(command, args, probe, false, env, cwd, timeout, TestContext.Current.CancellationToken)
                .ConfigureAwait(false);
            await StartVideoAsync().ConfigureAwait(false);
            return _ownApp;
        }

        /// <summary>What to photograph and dump when a test fails: the <see cref="App"/>, otherwise the focused
        /// application.</summary>
        protected virtual string ArtifactSelector => App?.Selector ?? "application:focused";

        /// <summary>When to keep the video of a test. Default: <c>GUIRO_VIDEO</c>, otherwise
        /// <see cref="Guiro.VideoMode.Off"/>.</summary>
        protected virtual VideoMode VideoMode => VideoSettings.FromEnvironment();

        /// <summary>Runs before each test: starts the video when <see cref="VideoMode"/> asks for one.</summary>
        public virtual async ValueTask InitializeAsync() => await StartVideoAsync().ConfigureAwait(false);

        /// <summary>Starts recording the <see cref="App"/> of this test (the whole screen if it has none) unless the mode
        /// is <see cref="Guiro.VideoMode.Off"/> or that is already recording. A recording that cannot start (an older
        /// guiro, no encoder, a fixture server) is noted in the test output and never fails the test.</summary>
        protected async Task StartVideoAsync()
        {
            if (VideoMode == VideoMode.Off) return;
            var app = App;
            var target = app?.Selector ?? "screen";
            if (_video != null && _videoTarget == target) return;
            await DiscardVideoAsync().ConfigureAwait(false);
            try
            {
                _video = await OpenVideoAsync().ConfigureAwait(false);
                _videoTarget = target;
            }
            catch (GuiroException e)
            {
                TestContext.Current.TestOutputHelper?.WriteLine("guiro: no video: " + e.Message.Split('\n')[0]);
            }
        }

        /// <summary>Starts the recording of this test: the <see cref="App"/>, otherwise the whole screen. Override it to
        /// record something else (<c>Client.StartRecordingAsync(app: "name")</c>, a window selector, another frame rate).</summary>
        protected virtual Task<Recording> OpenVideoAsync() =>
            App is { } app ? app.StartRecordingAsync() : Client.StartRecordingAsync();

        /// <summary>After each test: failure artifacts, the video, then closing the test's own application.</summary>
        public virtual async ValueTask DisposeAsync()
        {
            try
            {
                var context = TestContext.Current;
                var failed = context.TestState?.Result == TestResult.Failed;
                if (failed)
                {
                    await CaptureFailureAsync(Client, ArtifactSelector, context).ConfigureAwait(false);
                }
                await FinishVideoAsync(context, failed).ConfigureAwait(false);
            }
            finally
            {
                await DiscardVideoAsync().ConfigureAwait(false);
                if (_ownApp != null) await _ownApp.DisposeAsync().ConfigureAwait(false);
                GC.SuppressFinalize(this);
            }
        }

        private async Task FinishVideoAsync(ITestContext context, bool failed)
        {
            var video = _video;
            _video = null;
            _videoTarget = null;
            if (video == null) return;
            try
            {
                if (VideoMode == VideoMode.On || (VideoMode == VideoMode.RetainOnFailure && failed))
                {
                    var path = Artifacts.PathFor(Artifacts.DefaultDirectory, context.Test?.TestDisplayName ?? "test", ".mp4");
                    await video.StopAsync(path).ConfigureAwait(false);
                    context.TestOutputHelper?.WriteLine("guiro: saved " + path);
                }
                else
                {
                    await video.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch (GuiroException e)
            {
                context.TestOutputHelper?.WriteLine("guiro: no video: " + e.Message.Split('\n')[0]);
            }
        }

        private async Task DiscardVideoAsync()
        {
            var video = _video;
            _video = null;
            _videoTarget = null;
            if (video != null) await video.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>Saves the screenshot and the tree of <paramref name="selector"/> for the current test, attaches them
        /// to its result and prints their paths into its output. Never throws for guiro errors.</summary>
        public static async Task<IReadOnlyList<string>> CaptureFailureAsync(GuiroClient client, string selector, ITestContext? context = null)
        {
            context ??= TestContext.Current;
            var name = context.Test?.TestDisplayName ?? "test";
            IReadOnlyList<string> files;
            try
            {
                files = await client.SaveArtifactsAsync(selector, Artifacts.DefaultDirectory, name).ConfigureAwait(false);
            }
            catch (GuiroException e)
            {
                context.TestOutputHelper?.WriteLine("guiro: no failure artifacts: " + e.Message);
                return Array.Empty<string>();
            }
            foreach (var file in files)
            {
                context.TestOutputHelper?.WriteLine("guiro: saved " + file);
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
