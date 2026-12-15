using System;
using System.Threading.Tasks;
using Guiro;
using Guiro.Xunit;
using Xunit;

namespace Examples
{
    /// <summary>
    /// Video of a failed test. Run with <c>GUIRO_VIDEO=retain-on-failure</c> (or <c>on</c>; the default is <c>off</c>):
    /// <see cref="GuiroTest{TFixture}"/> records every test, and a test that fails leaves, next to its screenshot,
    /// <c>TestResults/guiro/&lt;test&gt;.mp4</c> (H.264), <c>&lt;test&gt;.png</c> (with the marks of its actions) and
    /// <c>&lt;test&gt;.tree.txt</c>; a test that passes leaves nothing. Needs guiro 0.3.0 or newer: with an older one
    /// <c>client.StartRecordingAsync()</c> is <see cref="UnsupportedException"/>, and the helper only says so in the
    /// test output. The first recording downloads Cisco's OpenH264 codec (about 1 MB) into the guiro cache.
    /// </summary>
    [Collection(nameof(SampleCollection))]
    public sealed class VideoOnFailureTests : GuiroTest<SampleServer>
    {
        public VideoOnFailureTests(SampleServer server) : base(server) { }

        // The recorded fixture has no desktop, so there is no whole screen to record: record its application. A real
        // test launches its application (App) and gets it recorded without this override.
        protected override Task<Recording> OpenVideoAsync() => Client.StartRecordingAsync(app: "sample-app");

        public override async ValueTask InitializeAsync()
        {
            // A fixture reset ends a recording, so it goes first; a real application is launched per test instead.
            await Client.ResetFixtureAsync();
            await base.InitializeAsync();
        }

        [Fact]
        public async Task PassingTestLeavesNoVideo()
        {
            var result = await Client.Locator("*[id=\"scanButton\"]").InvokeAsync();
            Assert.Equal("Scan", result.Target!.Name);
        }

        [Fact]
        public async Task FailsOnPurpose()
        {
            Assert.SkipUnless(Environment.GetEnvironmentVariable("GUIRO_EXAMPLE_FAILS") == "1",
                "set GUIRO_EXAMPLE_FAILS=1 to see the artifacts of a failing test");
            await Client.Locator("*[id=\"scanButton\"]").InvokeAsync();
            Assert.Equal("Rescan", await Client.Locator("*[id=\"scanButton\"]").TextAsync());
        }
    }
}
