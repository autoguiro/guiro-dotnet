using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Xunit;

namespace Hangui.Tests
{
    /// <summary>§11.2: is_running, connect, start, close; errors of §11.4 that are the SDK's own.</summary>
    public sealed class LifecycleTests
    {
        [Fact]
        public async Task StartOwnServer_ConnectToIt_DisposeStopsOnlyTheOwnOne()
        {
            var own = await HanguiClient.StartAsync(TestEnv.FixtureOptions());
            var url = own.Url.ToString();
            try
            {
                Assert.True(own.OwnsServer);
                Assert.True(await HanguiClient.IsRunningAsync(url));

                // The token comes from the server's state file (loopback): no Token given.
                await using (var connected = await HanguiClient.ConnectAsync(new HanguiOptions { Url = url }))
                {
                    Assert.False(connected.OwnsServer);
                    Assert.Single(await connected.AppsAsync());
                }

                // StartAsync on a port where hangui runs connects to it and leaves it running.
                await using (var reused = await HanguiClient.StartAsync(new HanguiOptions { Port = own.Port }))
                {
                    Assert.False(reused.OwnsServer);
                    Assert.Equal(own.Health.Pid, reused.Health.Pid);
                }
                Assert.True(await HanguiClient.IsRunningAsync(url));
            }
            finally
            {
                await own.DisposeAsync();
            }
            Assert.False(await HanguiClient.IsRunningAsync(url));
        }

        [Fact]
        public async Task WrongToken_IsForbiddenWithAFix()
        {
            await using var own = await HanguiClient.StartAsync(TestEnv.FixtureOptions());
            await using var wrong = await HanguiClient.ConnectAsync(new HanguiOptions { Url = own.Url.ToString(), Token = "not-the-token" });
            var e = await Assert.ThrowsAsync<ForbiddenException>(() => wrong.AppsAsync());
            Assert.Equal(403, e.HttpStatus);
            Assert.NotNull(e.Fix);
        }

        [Fact]
        public async Task Connect_NothingThere_IsNotRunning()
        {
            var port = FreePort();
            Assert.False(await HanguiClient.IsRunningAsync($"http://127.0.0.1:{port}"));
            var e = await Assert.ThrowsAsync<HanguiNotRunningException>(() => HanguiClient.ConnectAsync(new HanguiOptions { Port = port }));
            Assert.Equal("not_running", e.Code);
            Assert.Contains("StartAsync", e.Fix);
        }

        [Fact]
        public async Task Connect_PortZero_IsUsage()
        {
            await Assert.ThrowsAsync<UsageException>(() => HanguiClient.ConnectAsync(new HanguiOptions { Port = 0 }));
        }

        [Fact]
        public async Task Start_PortTakenByAnotherProgram_IsPortInUse()
        {
            using var foreign = new FakeHttpServer(_ => FakeHttpServer.Response.Json("{\"hello\":\"world\"}"));
            Assert.False(await HanguiClient.IsRunningAsync(foreign.Url));
            var e = await Assert.ThrowsAsync<PortInUseException>(() =>
                HanguiClient.StartAsync(new HanguiOptions { Port = foreign.Port, Binary = TestEnv.Binary, Fixture = TestEnv.Fixture }));
            Assert.Contains("Port = 0", e.Fix);
        }

        [Fact]
        public async Task Connect_OtherProtocol_IsProtocolMismatch()
        {
            using var future = new FakeHttpServer(_ =>
                FakeHttpServer.Response.Json("{\"name\":\"hangui\",\"version\":\"9.0.0\",\"protocol\":99,\"pid\":1,\"fixture\":false}"));
            Assert.True(await HanguiClient.IsRunningAsync(future.Url));
            var e = await Assert.ThrowsAsync<HanguiProtocolMismatchException>(() =>
                HanguiClient.ConnectAsync(new HanguiOptions { Url = future.Url }));
            Assert.Contains("protocol 99", e.Message);
            Assert.Contains("9.0.0", e.Fix);
        }

        [Fact]
        public async Task Start_ServerRefusesItsArguments_IsServerStartFailedWithTheReason()
        {
            var o = TestEnv.FixtureOptions();
            o.Args.Add("--host");
            o.Args.Add("0.0.0.0");
            var e = await Assert.ThrowsAsync<ServerStartFailedException>(() => HanguiClient.StartAsync(o));
            Assert.Contains("usage", e.Message);
            Assert.IsType<UsageException>(e.InnerException);
        }

        [Fact]
        public async Task Start_ExplicitBinaryMissing_IsBinaryNotFound()
        {
            var o = TestEnv.FixtureOptions();
            o.Binary = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "no-such-hangui", TestEnv.Exe);
            var e = await Assert.ThrowsAsync<BinaryNotFoundException>(() => HanguiClient.StartAsync(o));
            Assert.Contains("HanguiOptions.Binary", e.Message);
        }

        [Fact]
        public async Task TopLevelLaunch_StopsTheServerItStartedWhenLaunchFails()
        {
            // A fixture server cannot launch: the error comes through and the started server is stopped.
            var port = FreePort();
            var o = TestEnv.FixtureOptions();
            o.Port = port;
            await Assert.ThrowsAsync<UnsupportedException>(() => HanguiApp.LaunchAsync("/bin/true", options: o));
            Assert.False(await HanguiClient.IsRunningAsync($"http://127.0.0.1:{port}"));
        }

        [Fact]
        public async Task ParallelStarts_OnOnePort_ShareOneServer()
        {
            var port = FreePort();
            var o = TestEnv.FixtureOptions();
            o.Port = port;
            var clients = await Task.WhenAll(HanguiClient.StartAsync(o), HanguiClient.StartAsync(o), HanguiClient.StartAsync(o));
            try
            {
                Assert.Single(Array.FindAll(clients, c => c.OwnsServer));
                Assert.Single(System.Linq.Enumerable.Distinct(System.Linq.Enumerable.Select(clients, c => c.Health.Pid)));
            }
            finally
            {
                // The owner last, so the others never lose their server first.
                foreach (var c in System.Linq.Enumerable.OrderBy(clients, c => c.OwnsServer)) await c.DisposeAsync();
            }
        }

        internal static int FreePort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }
    }
}
