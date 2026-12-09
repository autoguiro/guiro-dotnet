using System;
using System.Linq;
using System.Threading.Tasks;
using Hangui.Xunit;
using Xunit;

namespace Hangui.Tests
{
    /// <summary>The surface of §11.3 against <c>hangui serve --fixture sample-app.json</c>.</summary>
    public sealed class ClientTests : HanguiTest<SampleServer>, IClassFixture<SampleServer>
    {
        private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(300);

        public ClientTests(SampleServer server) : base(server) { }

        public override async ValueTask InitializeAsync() => await Client.ResetFixtureAsync();

        [Fact]
        public void Health_IsTheFixtureServerThisClientStarted()
        {
            Assert.True(Client.OwnsServer);
            Assert.True(Client.Health.Fixture);
            Assert.Equal(HanguiClient.Protocol, Client.Health.Protocol);
            Assert.Equal("hangui", Client.Health.Name);
            Assert.NotEqual(0, Client.Port);
        }

        [Fact]
        public async Task Apps_ListTheApplicationWithItsSources()
        {
            var apps = await Client.AppsAsync();
            var app = Assert.Single(apps);
            Assert.Equal("application", app.Role);
            Assert.Equal("sample-app", app.Name);
            Assert.Equal(4242, app.Pid);
            Assert.Equal(new[] { "a11y" }, app.Sources);
            Assert.Null(app.Children);
        }

        [Fact]
        public async Task Tree_OneRootPerMatch_DepthCuts()
        {
            var roots = await Client.TreeAsync("tab_list", depth: 1);
            var tabs = Assert.Single(roots);
            Assert.Equal("tab_list", tabs.Role);
            Assert.Equal(new[] { "General", "Network", "About" }, tabs.Children!.Select(c => c.Name));

            var all = await Client.TreeAsync(depth: 1);
            Assert.Equal("sample-app", Assert.Single(all).Name);
        }

        [Fact]
        public async Task TreeText_IsTheSection5Map()
        {
            var text = await Client.TreeTextAsync("tab_list");
            Assert.Equal("tab_list #tabs\n  tab \"General\" [focused,selected] (select,focus)\n  tab \"Network\" (select,focus)\n  tab \"About\" (select,focus)\n", text);
        }

        [Fact]
        public async Task Find_ReturnsEveryMatch_NothingIsNotFound_TimeoutCarriesTheCause()
        {
            var nodes = await Client.FindAsync("button[name~=\"scan\"]");
            Assert.Equal(new[] { "Scan", "Scan now" }, nodes.Select(n => n.Name));

            await Assert.ThrowsAsync<NotFoundException>(() => Client.FindAsync("button[name=\"Nope\"]"));
            var timeout = await Assert.ThrowsAsync<HanguiTimeoutException>(() => Client.FindAsync("button[name=\"Nope\"]", Short));
            Assert.IsType<NotFoundException>(timeout.Cause);
            Assert.Equal(HanguiErrorCode.Timeout, timeout.ErrorCode);
        }

        [Fact]
        public async Task Inspect_OneElement_AmbiguousListsCandidates()
        {
            var scan = await Client.InspectAsync("button[name=\"Scan\"]");
            Assert.Equal("scanButton", scan.NativeId);
            Assert.True(scan.Has("default"));
            Assert.Equal(80, scan.Bounds!.W);

            var ambiguous = await Assert.ThrowsAsync<AmbiguousException>(() => Client.InspectAsync("button", TimeSpan.Zero));
            Assert.Equal(3, ambiguous.Candidates.Count);
            Assert.Contains("candidates:", ambiguous.Message);
            Assert.Contains(ambiguous.Candidates[0], ambiguous.Message);

            var timeout = await Assert.ThrowsAsync<HanguiTimeoutException>(() => Client.InspectAsync("button", Short));
            var cause = Assert.IsType<AmbiguousException>(timeout.Cause);
            Assert.Equal(3, cause.Candidates.Count);
        }

        [Fact]
        public async Task Inspect_FocusAndPoint()
        {
            var focused = await Client.InspectFocusedAsync();
            Assert.Equal("sample-app", focused.Name);
            await Assert.ThrowsAsync<UnsupportedException>(() => Client.InspectAtAsync(150, 490));
        }

        [Fact]
        public async Task Invoke_ReturnsTheSection4Result()
        {
            var result = await Client.Locator("button[name=\"Scan\"]").InvokeAsync();
            Assert.True(result.Ok);
            Assert.Equal("invoke", result.Action);
            Assert.Equal("semantic", result.Via);
            Assert.Equal("Scan", result.Target!.Name);
        }

        [Fact]
        public async Task Toggle_ChangesTheElement_ResetBringsItBack()
        {
            var proxy = Client.Locator("*[id=\"proxyCheck\"]");
            var result = await proxy.ToggleAsync();
            Assert.True(result.Target!.Has("checked"));
            Assert.True((await proxy.InspectAsync()).Has("checked"));
            Assert.Equal("Enable proxy", (await proxy.WaitAsync("checked")).Name);

            await Client.ResetFixtureAsync();
            Assert.False((await proxy.InspectAsync()).Has("checked"));
        }

        [Fact]
        public async Task SetValueAndType_TextIsTheValue()
        {
            var host = Client.Locator("*[id=\"hostInput\"]");
            Assert.Equal("localhost", await host.TextAsync());
            await host.SetValueAsync("example.org");
            var typed = await host.TypeAsync(":8080");
            Assert.Equal("input", typed.Via);
            Assert.Equal("example.org:8080", await host.TextAsync());
            Assert.Equal("Scan", await Client.Locator("button[name=\"Scan\"]").TextAsync());
        }

        [Fact]
        public async Task Disabled_AtOnceAndAfterAutoWait()
        {
            var reports = Client.Locator("button[name=\"Reports\"]");
            await Assert.ThrowsAsync<DisabledException>(() => reports.InvokeAsync(TimeSpan.Zero));
            var timeout = await Assert.ThrowsAsync<HanguiTimeoutException>(() => reports.InvokeAsync(Short));
            Assert.IsType<DisabledException>(timeout.Cause);
        }

        [Fact]
        public async Task Unsupported_ActionTheElementLacks_InputWithoutDesktop()
        {
            var e = await Assert.ThrowsAsync<UnsupportedException>(() => Client.Locator("button[name=\"Scan\"]").ExpandAsync());
            Assert.NotNull(e.Fix);
            Assert.Equal(501, e.HttpStatus);
            await Assert.ThrowsAsync<UnsupportedException>(() => Client.PressAsync("enter"));
            await Assert.ThrowsAsync<UnsupportedException>(() => Client.TypeAsync("x"));
            await Assert.ThrowsAsync<UnsupportedException>(() => Client.ClickAtAsync(150, 490));
            await Assert.ThrowsAsync<UnsupportedException>(() => Client.LaunchAsync("/bin/true"));
        }

        [Fact]
        public async Task Usage_SelectorSyntaxAndBadChord()
        {
            await Assert.ThrowsAsync<UsageException>(() => Client.Locator("button[").InvokeAsync());
            await Assert.ThrowsAsync<UsageException>(() => Client.Locator("button[name=\"Scan\"]").PressAsync("ctrl+nosuchkey"));
            await Assert.ThrowsAsync<UsageException>(() => Client.WaitAsync("button[name=\"Scan\"]", state: "shiny"));
        }

        [Fact]
        public async Task Wait_PresentGoneState()
        {
            Assert.Equal("Scan", (await Client.Locator("button[name=\"Scan\"]").WaitAsync()).Name);
            await Client.Locator("dialog").WaitGoneAsync();
            var timeout = await Assert.ThrowsAsync<HanguiTimeoutException>(() => Client.Locator("*[id=\"proxyCheck\"]").WaitAsync("checked", Short));
            Assert.IsType<NotFoundException>(timeout.Cause);
        }

        [Fact]
        public async Task CountExistsAll_DoNotWait()
        {
            Assert.Equal(3, await Client.Locator("button").CountAsync());
            Assert.Equal(0, await Client.Locator("button[name=\"Nope\"]").CountAsync());
            Assert.True(await Client.Locator("*[id=\"scanButton\"]").ExistsAsync());
            Assert.False(await Client.Locator("dialog").ExistsAsync());
            Assert.Equal(3, (await Client.Locator("tab").AllAsync()).Count);
            var nested = Client.Locator("tab_list").Descendant("tab:nth(2)");
            Assert.Equal("tab_list >> tab:nth(2)", nested.Selector);
            Assert.Equal("Network", await nested.TextAsync());
        }

        [Fact]
        public async Task Screenshot_PngOfElementAndApplication()
        {
            var png = await Client.Locator("button[name=\"Scan\"]").ScreenshotAsync();
            Assert.Equal((80, 24), PngSize(png));
            Assert.Equal((800, 600), PngSize(await Client.ScreenshotAsync(app: "sample-app")));
            await Assert.ThrowsAsync<UnsupportedException>(() => Client.ScreenshotAsync(screen: true));
            await Assert.ThrowsAsync<NotFoundException>(() => Client.ScreenshotAsync("button[name=\"Nope\"]", timeout: TimeSpan.Zero));
        }

        [Fact]
        public async Task SelectorFor_IdFirstThenNameThenPath()
        {
            var s = await Client.Locator("button[name=\"Scan\"]").SelectorForAsync();
            Assert.Equal("application[name=\"sample-app\"] >> *[id=\"scanButton\"]", s.Selector);
            Assert.True(s.Unique);
            Assert.Equal(2, s.Alternatives.Count);
            Assert.Equal("application[name=\"sample-app\"]", (await Client.SelectorForFocusedAsync()).Selector);
            await Assert.ThrowsAsync<UnsupportedException>(() => Client.SelectorForAtAsync(150, 490));
        }

        [Fact]
        public async Task Doctor_ReportsTheFixture()
        {
            var checks = await Client.DoctorAsync("sample-app");
            Assert.Contains(checks, c => c.Name == "fixture" && c.Status == "ok");
        }

        [Fact]
        public async Task SaveArtifacts_WritesPngAndTree()
        {
            var dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hangui-artifacts-" + Guid.NewGuid().ToString("N"));
            try
            {
                var files = await Client.SaveArtifactsAsync("application[name=\"sample-app\"]", dir, "Some test (case 1)");
                Assert.Equal(2, files.Count);
                Assert.EndsWith("Some_test__case_1.png", files[0]);
                Assert.Equal((800, 600), PngSize(System.IO.File.ReadAllBytes(files[0])));
                Assert.Contains("button \"Scan\" #scanButton", System.IO.File.ReadAllText(files[1]));

                var missing = await Client.SaveArtifactsAsync("dialog", dir, "missing");
                var text = System.IO.File.ReadAllText(Assert.Single(missing));
                Assert.Contains("# no screenshot of dialog: ", text);
                Assert.Contains("application \"sample-app\"", text);
            }
            finally
            {
                if (System.IO.Directory.Exists(dir)) System.IO.Directory.Delete(dir, true);
            }
        }

        internal static (int, int) PngSize(byte[] png)
        {
            Assert.True(png.Length > 24);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png.Take(8).ToArray());
            int U32(int o) => (png[o] << 24) | (png[o + 1] << 16) | (png[o + 2] << 8) | png[o + 3];
            return (U32(16), U32(20));
        }
    }
}
