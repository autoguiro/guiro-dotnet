using System;
using System.Threading.Tasks;
using Guiro;
using Guiro.Xunit;
using Xunit;

namespace Examples
{
    /// <summary>
    /// The acceptance test of the stand (Linux with kesl-gui): start or find guiro, launch kesl-gui with the Qt probe,
    /// press "View", wait for "Protection Center", close. Runs only when GUIRO_KESL_GUI names the kesl-gui binary,
    /// e.g. /opt/kaspersky/kesl/libexec/kesl-gui.
    /// </summary>
    public sealed class KeslGui : AppFixture
    {
        protected override string Command =>
            Environment.GetEnvironmentVariable("GUIRO_KESL_GUI") ?? "/opt/kaspersky/kesl/libexec/kesl-gui";

        protected override Probe? Probe => Guiro.Probe.Qt5;

        public override async ValueTask InitializeAsync()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GUIRO_KESL_GUI"))) return;
            await base.InitializeAsync();
        }

        public override async ValueTask DisposeAsync()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GUIRO_KESL_GUI"))) return;
            await base.DisposeAsync();
        }
    }

    public sealed class KeslGuiTests : GuiroTest<KeslGui>, IClassFixture<KeslGui>
    {
        public KeslGuiTests(KeslGui app) : base(app) { }

        [Fact]
        public async Task ViewOpensProtectionCenter()
        {
            Assert.SkipWhen(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GUIRO_KESL_GUI")),
                "set GUIRO_KESL_GUI to the kesl-gui binary to run the stand test");

            await App!.Locator("*[name=\"View\"]").InvokeAsync();
            await App.Locator("pane[name=\"Protection Center\"]").WaitAsync(timeout: TimeSpan.FromSeconds(10));
        }
    }
}
