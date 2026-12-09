using System.Threading.Tasks;
using Hangui;
using Hangui.Xunit;
using Xunit;

namespace Examples
{
    /// <summary>One hangui server for every test class of the collection.</summary>
    public sealed class SampleServer : HanguiFixture
    {
        protected override HanguiOptions CreateOptions() => SampleApp.Options();
    }

    [CollectionDefinition(nameof(SampleCollection))]
    public sealed class SampleCollection : ICollectionFixture<SampleServer> { }

    /// <summary>
    /// <see cref="HanguiTest{TFixture}"/> gives <c>Client</c> and <c>App</c> and, when a test fails, saves a
    /// screenshot and the UI tree into TestResults/hangui/ and attaches them to the result.
    /// </summary>
    [Collection(nameof(SampleCollection))]
    public sealed class SampleAppTests : HanguiTest<SampleServer>
    {
        public SampleAppTests(SampleServer server) : base(server) { }

        // The fixture server keeps state between tests; a real application would be launched per test instead.
        public override async ValueTask InitializeAsync() => await Client.ResetFixtureAsync();

        [Fact]
        public async Task ScanButtonCanBePressed()
        {
            var result = await Client.Locator("*[id=\"scanButton\"]").InvokeAsync();
            Assert.Equal("Scan", result.Target!.Name);
        }

        [Fact]
        public async Task ProxyCanBeEnabled()
        {
            var proxy = Client.Locator("check_box[name=\"Enable proxy\"]");
            await proxy.ToggleAsync();
            await proxy.WaitAsync("checked");
        }

        [Fact]
        public async Task ReportsIsDisabled()
        {
            await Assert.ThrowsAsync<DisabledException>(() => Client.Locator("button[name=\"Reports\"]").InvokeAsync(timeout: System.TimeSpan.Zero));
        }

        [Fact]
        public async Task HostCanBeEdited()
        {
            var host = Client.Locator("*[id=\"hostInput\"]");
            await host.SetValueAsync("example.org");
            Assert.Equal("example.org", await host.TextAsync());
        }
    }
}
