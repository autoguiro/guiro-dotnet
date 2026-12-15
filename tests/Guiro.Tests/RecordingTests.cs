using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Guiro.Xunit;
using Xunit;

namespace Guiro.Tests
{
    /// <summary>
    /// Recording and screenshot marks (contracts.md §10, batch 28) against <c>guiro serve --fixture</c>. The fixture
    /// server records the application or an element, not the whole screen. They need a guiro with <c>record</c> in
    /// <c>health.features</c> (0.3.0) and a video encoder, else they are skipped.
    /// </summary>
    public sealed class RecordingTests : GuiroTest<SampleServer>, IClassFixture<SampleServer>
    {
        public RecordingTests(SampleServer server) : base(server) { }

        // A reset ends a running recording.
        public override async ValueTask InitializeAsync() => await Client.ResetFixtureAsync();

        private async Task NeedRecordingAsync()
        {
            Assert.SkipUnless(Client.Supports("record"), "this guiro does not list \"record\" in health.features (< 0.3.0)");
            Assert.SkipUnless(await ConformanceTests.HasNeedAsync("video_encoder"), "no video encoder");
        }

        private static string TempMp4() => Path.Combine(Path.GetTempPath(), "guiro-dotnet-test-" + Guid.NewGuid().ToString("N"), "scan.mp4");

        private static bool IsMp4(byte[] video) =>
            video.Length > 8 && Encoding.ASCII.GetString(video, 4, 4) == "ftyp";

        [Fact]
        public async Task RecordApp_Stop_WritesAnMp4AndStopIsIdempotent()
        {
            await NeedRecordingAsync();
            var path = TempMp4();
            try
            {
                await using var recording = await Client.StartRecordingAsync(app: "sample-app", fps: 10);
                Assert.Matches("^r[0-9]+$", recording.Id);
                Assert.True(recording.Width > 0 && recording.Height > 0);
                Assert.Equal(10, recording.Fps);
                Assert.False(recording.Stopped);

                await Client.Locator("*[id=\"scanButton\"]").InvokeAsync();
                Assert.Equal(path, await recording.StopAsync(path));
                Assert.Equal(path, await recording.StopAsync());
                Assert.True(recording.Stopped);
                Assert.True(IsMp4(File.ReadAllBytes(path)), "not an MP4");
                Assert.True(recording.Frames >= 1);
                Assert.False(recording.Truncated);
                Assert.True(recording.Duration > TimeSpan.Zero);
            }
            finally
            {
                var dir = Path.GetDirectoryName(path)!;
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task StopBytes_ReturnsTheVideo_AndASecondStopIsUsage()
        {
            await NeedRecordingAsync();
            await using var recording = await Client.StartRecordingAsync(app: "sample-app");
            var video = await recording.StopBytesAsync();
            Assert.True(IsMp4(video));
            await Assert.ThrowsAsync<UsageException>(() => recording.StopBytesAsync());
            await Assert.ThrowsAsync<UsageException>(() => recording.StopAsync());
        }

        [Fact]
        public async Task LocatorRecords_AndDisposeFreesTheSlot()
        {
            await NeedRecordingAsync();

            // The element: the Scan button. Disposing without Stop ends the recording and keeps nothing.
            await using (await Client.Locator("*[id=\"scanButton\"]").StartRecordingAsync()) { }

            // One recording per server: the slot is free again, so this one starts.
            await using var again = await Client.StartRecordingAsync(app: "sample-app");
            Assert.True(IsMp4(await again.StopBytesAsync()));
        }

        [Fact]
        public async Task MaxDuration_EndsTheRecordingByItself()
        {
            await NeedRecordingAsync();
            await using var recording = await Client.StartRecordingAsync(app: "sample-app", maxDuration: TimeSpan.FromSeconds(1));
            await Task.Delay(TimeSpan.FromSeconds(2));
            Assert.True(IsMp4(await recording.StopBytesAsync()));
            Assert.True(recording.Truncated);
        }

        [Fact]
        public async Task Screenshot_WithMarks_IsAPng()
        {
            Assert.SkipUnless(Client.Supports("marks"), "this guiro does not list \"marks\" in health.features (< 0.3.0)");
            await Client.Locator("*[id=\"scanButton\"]").InvokeAsync();
            var png = await Client.ScreenshotAsync("*[id=\"scanButton\"]", marks: true);
            Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, png.Take(4).ToArray());
        }

        [Fact]
        public async Task StartRecording_SelectorAndAppTogether_IsUsage()
        {
            await Assert.ThrowsAsync<UsageException>(() => Client.StartRecordingAsync(selector: "button", app: "sample-app"));
        }

        [Fact]
        public void VideoSettings_ReadOffOnAndRetainOnFailure()
        {
            Assert.Equal(VideoMode.Off, VideoSettings.Parse(null));
            Assert.Equal(VideoMode.Off, VideoSettings.Parse(""));
            Assert.Equal(VideoMode.Off, VideoSettings.Parse("off"));
            Assert.Equal(VideoMode.On, VideoSettings.Parse("ON"));
            Assert.Equal(VideoMode.RetainOnFailure, VideoSettings.Parse("retain-on-failure"));
            Assert.Equal("retain-on-failure", VideoSettings.Name(VideoMode.RetainOnFailure));
            var e = Assert.Throws<UsageException>(() => VideoSettings.Parse("always", "GUIRO_VIDEO"));
            Assert.Contains("GUIRO_VIDEO=always", e.Message);
            Assert.Contains("retain-on-failure", e.Fix);
        }
    }

    /// <summary>A test class of the runner helper with a chosen video mode, driven by hand inside another test.</summary>
    internal sealed class VideoProbe : GuiroTest<SampleServer>
    {
        private readonly VideoMode _mode;

        internal VideoProbe(SampleServer server, VideoMode mode) : base(server) { _mode = mode; }

        protected override VideoMode VideoMode => _mode;

        // The fixture server cannot record the whole screen.
        protected override Task<Recording> OpenVideoAsync() => Client.StartRecordingAsync(app: "sample-app");

        public override async ValueTask InitializeAsync()
        {
            await Client.ResetFixtureAsync();
            await base.InitializeAsync();
        }
    }

    /// <summary>What <see cref="GuiroTest{TFixture}"/> does with the video, by <see cref="VideoMode"/>.</summary>
    public sealed class VideoRunnerTests : IClassFixture<SampleServer>
    {
        private readonly SampleServer _server;

        public VideoRunnerTests(SampleServer server) { _server = server; }

        private static string VideoPath() =>
            Artifacts.PathFor(Artifacts.DefaultDirectory, TestContext.Current.Test!.TestDisplayName, ".mp4");

        private async Task NeedRecordingAsync()
        {
            Assert.SkipUnless(_server.Client.Supports("record"), "this guiro does not list \"record\" in health.features (< 0.3.0)");
            Assert.SkipUnless(await ConformanceTests.HasNeedAsync("video_encoder"), "no video encoder");
        }

        [Fact]
        public async Task ModeOn_SavesTheVideoOfAPassingTest()
        {
            await NeedRecordingAsync();
            var path = VideoPath();
            if (File.Exists(path)) File.Delete(path);
            var probe = new VideoProbe(_server, VideoMode.On);
            await probe.InitializeAsync();
            await _server.Client.Locator("*[id=\"scanButton\"]").InvokeAsync();
            await probe.DisposeAsync();
            try
            {
                Assert.True(File.Exists(path), path + " was not written");
                Assert.Equal("ftyp", Encoding.ASCII.GetString(File.ReadAllBytes(path), 4, 4));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public async Task ModeRetainOnFailure_LeavesNothingForAPassingTest_AndFreesTheSlot()
        {
            await NeedRecordingAsync();
            var path = VideoPath();
            if (File.Exists(path)) File.Delete(path);
            var probe = new VideoProbe(_server, VideoMode.RetainOnFailure);
            await probe.InitializeAsync();
            await probe.DisposeAsync();
            Assert.False(File.Exists(path), path + " should not exist");
            await using var next = await _server.Client.StartRecordingAsync(app: "sample-app");
            await next.StopBytesAsync();
        }

        [Fact]
        public async Task ModeOff_RecordsNothing()
        {
            var probe = new VideoProbe(_server, VideoMode.Off);
            await probe.InitializeAsync();
            await probe.DisposeAsync();
            Assert.False(File.Exists(VideoPath()));
        }
    }

    /// <summary>A guiro older than 0.3.0 lists no features: recording and marks are <c>unsupported</c> before any request.</summary>
    public sealed class OldServerTests
    {
        private const string Old = "{\"name\":\"guiro\",\"version\":\"0.2.2\",\"protocol\":1,\"pid\":1,\"fixture\":false}";
        private const string New = "{\"name\":\"guiro\",\"version\":\"0.3.0\",\"protocol\":1,\"pid\":1,\"fixture\":false,\"features\":[\"marks\",\"record\"]}";

        [Fact]
        public async Task StartRecording_OnAServerWithoutRecord_IsUnsupportedWithTheFix_AndSendsNothing()
        {
            using var old = new FakeHttpServer(_ => FakeHttpServer.Response.Json(Old));
            await using var client = await GuiroClient.ConnectAsync(new GuiroOptions { Url = old.Url, Token = "t" });
            Assert.False(client.Supports("record"));
            Assert.Empty(client.Health.Features);

            var e = await Assert.ThrowsAsync<UnsupportedException>(() => client.StartRecordingAsync());
            Assert.Contains("0.2.2", e.Message);
            Assert.Contains("install guiro >= 0.3.0", e.Fix);
            Assert.Equal(0, old.Hits("/v1/record/start"));

            var marks = await Assert.ThrowsAsync<UnsupportedException>(() => client.ScreenshotAsync(screen: true, marks: true));
            Assert.Contains("install guiro >= 0.3.0", marks.Fix);
            Assert.Equal(0, old.Hits("/v1/screenshot"));
        }

        [Fact]
        public async Task StartRecording_OnANewServer_SendsTheRequest_AndDisposeStopsIt()
        {
            using var server = new FakeHttpServer(path => path switch
            {
                "/v1/record/start" => FakeHttpServer.Response.Json("{\"id\":\"r7\",\"width\":640,\"height\":480,\"fps\":15}"),
                "/v1/record/stop" => FakeHttpServer.Response.Json("{\"error\":{\"code\":\"not_found\",\"message\":\"gone\"}}", 404),
                _ => FakeHttpServer.Response.Json(New),
            });
            await using var client = await GuiroClient.ConnectAsync(new GuiroOptions { Url = server.Url, Token = "t" });
            Assert.True(client.Supports("record"));
            Assert.True(client.Supports("marks"));

            var recording = await client.StartRecordingAsync(app: "calc", fps: 15, marks: false, maxDuration: TimeSpan.FromSeconds(2.5));
            Assert.Equal("r7", recording.Id);
            Assert.Equal(640, recording.Width);
            Assert.Equal(480, recording.Height);
            Assert.Equal(15, recording.Fps);
            var body = server.LastBody("/v1/record/start");
            Assert.Contains("\"app\":\"calc\"", body);
            Assert.Contains("\"fps\":15", body);
            Assert.Contains("\"marks\":false", body);
            Assert.Contains("\"max_seconds\":2.5", body);
            Assert.DoesNotContain("\"screen\"", body);

            // The server forgot the recording: disposing is still quiet.
            await recording.DisposeAsync();
            Assert.Equal(1, server.Hits("/v1/record/stop"));
            Assert.Contains("\"id\":\"r7\"", server.LastBody("/v1/record/stop"));
            Assert.True(recording.Stopped);
        }
    }
}
