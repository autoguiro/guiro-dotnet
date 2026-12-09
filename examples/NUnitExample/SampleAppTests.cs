using System.IO;
using System.Threading.Tasks;
using Hangui;
using NUnit.Framework;
using NUnit.Framework.Interfaces;

namespace Examples
{
    /// <summary>One hangui server for the whole run: started (or found) before the first test, stopped after the
    /// last one — only if this run started it.</summary>
    [SetUpFixture]
    public sealed class HanguiServer
    {
        public static HanguiClient Client { get; private set; } = null!;

        [OneTimeSetUp]
        public async Task StartAsync() => Client = await HanguiClient.StartAsync(SampleApp.Options());

        [OneTimeTearDown]
        public async Task StopAsync() => await Client.DisposeAsync();
    }

    public sealed class SampleAppTests
    {
        private static HanguiClient Client => HanguiServer.Client;

        // In a real suite: App = await Client.LaunchAsync("/path/to/app"); and App.Locator(...) in the tests.
        [SetUp]
        public async Task ResetAsync() => await Client.ResetFixtureAsync();

        /// <summary>A failed test leaves a screenshot and the UI tree next to its result.</summary>
        [TearDown]
        public async Task CaptureOnFailureAsync()
        {
            if (TestContext.CurrentContext.Result.Outcome.Status != TestStatus.Failed) return;
            var dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "hangui");
            var files = await Client.SaveArtifactsAsync("application:focused", dir, TestContext.CurrentContext.Test.FullName);
            foreach (var file in files) TestContext.AddTestAttachment(file);
        }

        [Test]
        public async Task ScanButtonCanBePressed()
        {
            var result = await Client.Locator("*[id=\"scanButton\"]").InvokeAsync();
            Assert.That(result.Target!.Name, Is.EqualTo("Scan"));
        }

        [Test]
        public async Task ProxyCanBeEnabled()
        {
            var proxy = Client.Locator("check_box[name=\"Enable proxy\"]");
            await proxy.ToggleAsync();
            var node = await proxy.WaitAsync("checked");
            Assert.That(node.Has("checked"), Is.True);
        }

        [Test]
        public void ReportsIsDisabled()
        {
            Assert.ThrowsAsync<DisabledException>(() => Client.Locator("button[name=\"Reports\"]").InvokeAsync(timeout: System.TimeSpan.Zero));
        }
    }
}
