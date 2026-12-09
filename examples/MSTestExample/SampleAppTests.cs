using System.IO;
using System.Threading.Tasks;
using Hangui;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]

namespace Examples
{
    [TestClass]
    public sealed class SampleAppTests
    {
        private static HanguiClient _client = null!;

        public TestContext TestContext { get; set; } = null!;

        /// <summary>One hangui server for the whole run: started (or found) before the first test, stopped after the
        /// last one — only if this run started it.</summary>
        [AssemblyInitialize]
        public static async Task StartAsync(TestContext _) => _client = await HanguiClient.StartAsync(SampleApp.Options());

        [AssemblyCleanup]
        public static async Task StopAsync() => await _client.DisposeAsync();

        // In a real suite: App = await _client.LaunchAsync("/path/to/app"); and App.Locator(...) in the tests.
        [TestInitialize]
        public async Task ResetAsync() => await _client.ResetFixtureAsync();

        /// <summary>A failed test leaves a screenshot and the UI tree next to its result.</summary>
        [TestCleanup]
        public async Task CaptureOnFailureAsync()
        {
            if (TestContext.CurrentTestOutcome == UnitTestOutcome.Passed) return;
            var dir = Path.Combine(TestContext.TestRunResultsDirectory ?? Path.GetTempPath(), "hangui");
            var files = await _client.SaveArtifactsAsync("application:focused", dir, TestContext.TestName ?? "test");
            foreach (var file in files) TestContext.AddResultFile(file);
        }

        [TestMethod]
        public async Task ScanButtonCanBePressed()
        {
            var result = await _client.Locator("*[id=\"scanButton\"]").InvokeAsync();
            Assert.AreEqual("Scan", result.Target!.Name);
        }

        [TestMethod]
        public async Task ProxyCanBeEnabled()
        {
            var proxy = _client.Locator("check_box[name=\"Enable proxy\"]");
            await proxy.ToggleAsync();
            Assert.IsTrue((await proxy.WaitAsync("checked")).Has("checked"));
        }

        [TestMethod]
        public async Task ReportsIsDisabled()
        {
            await Assert.ThrowsExactlyAsync<DisabledException>(() => _client.Locator("button[name=\"Reports\"]").InvokeAsync(timeout: System.TimeSpan.Zero));
        }
    }
}
