using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Guiro;
using Guiro.Xunit;
using Xunit;

namespace Examples
{
    /// <summary>
    /// The accessibility scenario of guiro's docs/testing.md, the same in every SDK: 17 × 23 in gnome-calculator, then
    /// a wait for 391 on the display. Runs in a graphical session where gnome-calculator is on PATH.
    /// </summary>
    public sealed class Calculator : AppFixture
    {
        internal static bool Installed =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Any(dir => dir.Length > 0 && File.Exists(Path.Combine(dir, "gnome-calculator")));

        protected override string Command => "gnome-calculator";

        public override async ValueTask InitializeAsync()
        {
            if (!Installed) return;
            await base.InitializeAsync();
        }

        public override async ValueTask DisposeAsync()
        {
            if (!Installed) return;
            await base.DisposeAsync();
        }
    }

    public sealed class CalculatorTests : GuiroTest<Calculator>, IClassFixture<Calculator>
    {
        public CalculatorTests(Calculator app) : base(app) { }

        [Fact]
        public async Task Multiplies()
        {
            Assert.SkipUnless(Calculator.Installed, "gnome-calculator is not installed");

            foreach (var key in new[] { "1", "7", "×", "2", "3", "=" })
                await App!.Locator($"button[name=\"{key}\"]").InvokeAsync();
            await App!.Locator("edit[value~=\"391\"]").WaitAsync();
        }
    }
}
