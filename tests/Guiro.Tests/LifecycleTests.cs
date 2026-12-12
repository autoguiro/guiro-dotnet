using System;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Xunit;

namespace Guiro.Tests
{
    /// <summary>§11.2: is_running, connect, start, close; errors of §11.4 that are the SDK's own.</summary>
    public sealed class LifecycleTests
    {
        [Fact]
        public async Task StartOwnServer_ConnectToIt_DisposeStopsOnlyTheOwnOne()
        {
            var own = await GuiroClient.StartAsync(TestEnv.FixtureOptions());
            var url = own.Url.ToString();
            try
            {
                Assert.True(own.OwnsServer);
                Assert.True(await GuiroClient.IsRunningAsync(url));

                // The token comes from the server's state file (loopback): no Token given.
                await using (var connected = await GuiroClient.ConnectAsync(new GuiroOptions { Url = url }))
                {
                    Assert.False(connected.OwnsServer);
                    Assert.Single(await connected.AppsAsync());
                }

                // StartAsync on a port where guiro runs connects to it and leaves it running.
                await using (var reused = await GuiroClient.StartAsync(new GuiroOptions { Port = own.Port }))
                {
                    Assert.False(reused.OwnsServer);
                    Assert.Equal(own.Health.Pid, reused.Health.Pid);
                }
                Assert.True(await GuiroClient.IsRunningAsync(url));
            }
            finally
            {
                await own.DisposeAsync();
            }
            Assert.False(await GuiroClient.IsRunningAsync(url));
        }

        /// <summary>
        /// Two fixtures of one test run on the same port (xUnit runs collections in parallel; on the stand the
        /// calculator and kesl-gui examples on 7357): the server stays until the last of them is disposed, whichever
        /// started it. It used to stop with the one that started it, and the other got "Connection refused".
        /// </summary>
        [Fact]
        public async Task TwoStartsOnOnePort_TheServerLivesUntilTheLastClientGoes()
        {
            var o = new GuiroOptions { Port = FreePort(), Binary = TestEnv.Binary, Fixture = TestEnv.Fixture };
            var both = await Task.WhenAll(GuiroClient.StartAsync(o), GuiroClient.StartAsync(o));
            var url = both[0].Url.ToString();
            Assert.Equal(both[0].Health.Pid, both[1].Health.Pid);
            var starter = Assert.Single(both, c => c.OwnsServer);
            var other = Assert.Single(both, c => !c.OwnsServer);

            await starter.DisposeAsync();
            Assert.Single(await other.AppsAsync());

            await other.DisposeAsync();
            Assert.False(await GuiroClient.IsRunningAsync(url));
        }

        [Fact]
        public async Task WrongToken_IsForbiddenWithAFix()
        {
            await using var own = await GuiroClient.StartAsync(TestEnv.FixtureOptions());
            await using var wrong = await GuiroClient.ConnectAsync(new GuiroOptions { Url = own.Url.ToString(), Token = "not-the-token" });
            var e = await Assert.ThrowsAsync<ForbiddenException>(() => wrong.AppsAsync());
            Assert.Equal(403, e.HttpStatus);
            Assert.NotNull(e.Fix);
        }

        [Fact]
        public async Task Connect_NothingThere_IsNotRunning()
        {
            var port = FreePort();
            Assert.False(await GuiroClient.IsRunningAsync($"http://127.0.0.1:{port}"));
            var e = await Assert.ThrowsAsync<GuiroNotRunningException>(() => GuiroClient.ConnectAsync(new GuiroOptions { Port = port }));
            Assert.Equal("not_running", e.Code);
            Assert.Contains("StartAsync", e.Fix);
        }

        [Fact]
        public async Task Connect_PortZero_IsUsage()
        {
            await Assert.ThrowsAsync<UsageException>(() => GuiroClient.ConnectAsync(new GuiroOptions { Port = 0 }));
        }

        [Fact]
        public async Task Start_PortTakenByAnotherProgram_IsPortInUse()
        {
            using var foreign = new FakeHttpServer(_ => FakeHttpServer.Response.Json("{\"hello\":\"world\"}"));
            Assert.False(await GuiroClient.IsRunningAsync(foreign.Url));
            var e = await Assert.ThrowsAsync<PortInUseException>(() =>
                GuiroClient.StartAsync(new GuiroOptions { Port = foreign.Port, Binary = TestEnv.Binary, Fixture = TestEnv.Fixture }));
            Assert.Contains("Port = 0", e.Fix);
        }

        [Fact]
        public async Task Connect_OtherProtocol_IsProtocolMismatch()
        {
            using var future = new FakeHttpServer(_ =>
                FakeHttpServer.Response.Json("{\"name\":\"guiro\",\"version\":\"9.0.0\",\"protocol\":99,\"pid\":1,\"fixture\":false}"));
            Assert.True(await GuiroClient.IsRunningAsync(future.Url));
            var e = await Assert.ThrowsAsync<GuiroProtocolMismatchException>(() =>
                GuiroClient.ConnectAsync(new GuiroOptions { Url = future.Url }));
            Assert.Contains("protocol 99", e.Message);
            Assert.Contains("9.0.0", e.Fix);
        }

        [Fact]
        public async Task Start_ServerRefusesItsArguments_IsServerStartFailedWithTheReason()
        {
            var o = TestEnv.FixtureOptions();
            o.Args.Add("--host");
            o.Args.Add("0.0.0.0");
            var e = await Assert.ThrowsAsync<ServerStartFailedException>(() => GuiroClient.StartAsync(o));
            Assert.Contains("usage", e.Message);
            Assert.IsType<UsageException>(e.InnerException);
        }

        [Fact]
        public async Task Start_ExplicitBinaryMissing_IsBinaryNotFound()
        {
            var o = TestEnv.FixtureOptions();
            o.Binary = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "no-such-guiro", TestEnv.Exe);
            var e = await Assert.ThrowsAsync<BinaryNotFoundException>(() => GuiroClient.StartAsync(o));
            Assert.Contains("GuiroOptions.Binary", e.Message);
        }

        [Fact]
        public async Task TopLevelLaunch_StopsTheServerItStartedWhenLaunchFails()
        {
            // A fixture server cannot launch: the error comes through and the started server is stopped.
            var port = FreePort();
            var o = TestEnv.FixtureOptions();
            o.Port = port;
            await Assert.ThrowsAsync<UnsupportedException>(() => GuiroApp.LaunchAsync("/bin/true", options: o));
            Assert.False(await GuiroClient.IsRunningAsync($"http://127.0.0.1:{port}"));
        }

        [Fact]
        public async Task ParallelStarts_OnOnePort_ShareOneServer()
        {
            var port = FreePort();
            var o = TestEnv.FixtureOptions();
            o.Port = port;
            var clients = await Task.WhenAll(GuiroClient.StartAsync(o), GuiroClient.StartAsync(o), GuiroClient.StartAsync(o));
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
