using System;
using System.IO;
using System.Text.Json;
using Xunit;

namespace Hangui.Tests
{
    public sealed class ErrorTests
    {
        private static HanguiException Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return HanguiException.FromJson(doc.RootElement, 400);
        }

        [Theory]
        [InlineData("internal", typeof(InternalException))]
        [InlineData("usage", typeof(UsageException))]
        [InlineData("not_found", typeof(NotFoundException))]
        [InlineData("ambiguous", typeof(AmbiguousException))]
        [InlineData("unsupported", typeof(UnsupportedException))]
        [InlineData("permission_denied", typeof(PermissionDeniedException))]
        [InlineData("timeout", typeof(HanguiTimeoutException))]
        [InlineData("stale", typeof(StaleException))]
        [InlineData("disabled", typeof(DisabledException))]
        [InlineData("port_in_use", typeof(PortInUseException))]
        [InlineData("forbidden", typeof(ForbiddenException))]
        [InlineData("not_running", typeof(HanguiNotRunningException))]
        [InlineData("protocol_mismatch", typeof(HanguiProtocolMismatchException))]
        [InlineData("server_start_failed", typeof(ServerStartFailedException))]
        [InlineData("binary_not_found", typeof(BinaryNotFoundException))]
        [InlineData("download_failed", typeof(DownloadFailedException))]
        public void EveryCodeHasItsType(string code, Type type)
        {
            var e = Parse($"{{\"error\":\"{code}\",\"message\":\"m\"}}");
            Assert.IsType(type, e);
            Assert.Equal(code, e.Code);
            Assert.NotEqual(HanguiErrorCode.Unknown, e.ErrorCode);
        }

        [Fact]
        public void UnknownCode_IsTheBaseTypeWithThatCode()
        {
            var e = Parse("{\"error\":\"quota_exceeded\",\"message\":\"too many\",\"fix\":\"wait\"}");
            Assert.Equal(typeof(HanguiException), e.GetType());
            Assert.Equal("quota_exceeded", e.Code);
            Assert.Equal(HanguiErrorCode.Unknown, e.ErrorCode);
            Assert.Equal("quota_exceeded: too many\nfix: wait", e.Message);
        }

        [Fact]
        public void Message_CarriesFixCandidatesAndCause()
        {
            var e = Parse("{\"error\":\"timeout\",\"message\":\"no match in 300 ms\",\"cause\":{\"error\":\"ambiguous\",\"message\":\"3 matches\"," +
                          "\"candidates\":[\"window \\\"A\\\" > button \\\"x\\\"\",\"window \\\"A\\\" > button \\\"y\\\"\"]}}");
            var cause = Assert.IsType<AmbiguousException>(e.Cause);
            Assert.Equal(2, cause.Candidates.Count);
            Assert.Same(cause, e.InnerException);
            Assert.Equal("timeout: no match in 300 ms\ncause: ambiguous: 3 matches\n  candidates:\n    window \"A\" > button \"x\"\n    window \"A\" > button \"y\"",
                e.Message);
            Assert.Equal(400, e.HttpStatus);
            Assert.Equal("no match in 300 ms", e.Detail);
        }
    }

    [CollectionDefinition(nameof(EnvironmentCollection), DisableParallelization = true)]
    public sealed class EnvironmentCollection { }

    /// <summary>§11.1: explicit argument, then the environment, then the default. Changes process variables, so the
    /// collection runs alone.</summary>
    [Collection(nameof(EnvironmentCollection))]
    public sealed class SettingsTests : IDisposable
    {
        private static readonly string[] Names =
        {
            "HANGUI_URL", "HANGUI_PORT", "HANGUI_TOKEN", "HANGUI_TIMEOUT_MS", "HANGUI_START_TIMEOUT_MS", "HANGUI_CACHE_DIR",
            "XDG_CACHE_HOME", "HANGUI_DOWNLOAD_URL", "HTTPS_PROXY", "https_proxy", "NO_PROXY", "no_proxy",
        };

        private readonly string?[] _saved = Array.ConvertAll(Names, Environment.GetEnvironmentVariable);

        public SettingsTests()
        {
            foreach (var n in Names) Environment.SetEnvironmentVariable(n, null);
        }

        public void Dispose()
        {
            for (var i = 0; i < Names.Length; i++) Environment.SetEnvironmentVariable(Names[i], _saved[i]);
        }

        [Fact]
        public void Url_ExplicitThenEnvThenDefault()
        {
            Assert.Equal("http://127.0.0.1:7357/", Settings.ResolveUrl(new HanguiOptions(), out _).ToString());
            Environment.SetEnvironmentVariable("HANGUI_PORT", "7400");
            Assert.Equal("http://127.0.0.1:7400/", Settings.ResolveUrl(new HanguiOptions(), out _).ToString());
            Environment.SetEnvironmentVariable("HANGUI_URL", "http://localhost:7500/");
            Assert.Equal("http://localhost:7500/", Settings.ResolveUrl(new HanguiOptions(), out _).ToString());
            Assert.Equal("http://127.0.0.1:7600/", Settings.ResolveUrl(new HanguiOptions { Port = 7600 }, out _).ToString());
            Assert.Equal("http://10.0.0.5:7700/", Settings.ResolveUrl(new HanguiOptions { Url = "http://10.0.0.5:7700", Port = 1 }, out _).ToString());
            Settings.ResolveUrl(new HanguiOptions { Port = 0 }, out var free);
            Assert.True(free);
            Environment.SetEnvironmentVariable("HANGUI_URL", "ftp://x");
            Assert.Throws<UsageException>(() => Settings.ResolveUrl(new HanguiOptions(), out _));
        }

        [Fact]
        public void Token_ExplicitThenEnvThenStateFileOnLoopbackOnly()
        {
            var loopback = new Uri("http://127.0.0.1:1");
            Assert.Equal("a", Settings.ResolveToken(new HanguiOptions { Token = "a" }, loopback));
            Environment.SetEnvironmentVariable("HANGUI_TOKEN", "b");
            Assert.Equal("b", Settings.ResolveToken(new HanguiOptions(), loopback));
            Environment.SetEnvironmentVariable("HANGUI_TOKEN", null);
            Assert.Null(Settings.ResolveToken(new HanguiOptions(), new Uri("http://10.0.0.5:7357")));
            Assert.True(Settings.IsLoopback(new Uri("http://localhost:1")));
            Assert.True(Settings.IsLoopback(new Uri("http://[::1]:1")));
            Assert.False(Settings.IsLoopback(new Uri("http://example.com:1")));
        }

        [Fact]
        public void Timeouts_ExplicitThenEnvThenDefault()
        {
            Assert.Equal(TimeSpan.FromSeconds(5), Settings.ActionTimeout(new HanguiOptions()));
            Assert.Equal(TimeSpan.FromSeconds(10), Settings.StartTimeout(new HanguiOptions()));
            Environment.SetEnvironmentVariable("HANGUI_TIMEOUT_MS", "1234");
            Assert.Equal(TimeSpan.FromMilliseconds(1234), Settings.ActionTimeout(new HanguiOptions()));
            Assert.Equal(TimeSpan.FromSeconds(1), Settings.ActionTimeout(new HanguiOptions { Timeout = TimeSpan.FromSeconds(1) }));
            Environment.SetEnvironmentVariable("HANGUI_TIMEOUT_MS", "soon");
            Assert.Throws<UsageException>(() => Settings.ActionTimeout(new HanguiOptions()));
        }

        [Fact]
        public void CacheAndDownloadAddress()
        {
            var tmp = Path.Combine(Path.GetTempPath(), "hangui-cache-test");
            Environment.SetEnvironmentVariable("HANGUI_CACHE_DIR", tmp);
            Assert.Equal(Path.Combine(tmp, "hangui", TestEnv.Version), BinaryResolver.CacheDir());
            Assert.Equal($"https://github.com/insigmo/hangui/releases/download/v{TestEnv.Version}/hangui-{TestEnv.Version}-{BinaryResolver.Platform()}.gz",
                BinaryResolver.DownloadUrl());
            Environment.SetEnvironmentVariable("HANGUI_DOWNLOAD_URL", "http://127.0.0.1:9/rel/");
            Assert.StartsWith("http://127.0.0.1:9/rel/v", BinaryResolver.DownloadUrl());
            Assert.Matches("^(linux|windows|macos)-(x86_64|arm64)$", BinaryResolver.Platform());
        }

        [Fact]
        public void Proxy_FromEnvironment_NoProxyBypasses()
        {
            var url = new Uri("https://github.com/x");
            Assert.Null(EnvProxy.For(url));
            Environment.SetEnvironmentVariable("HTTPS_PROXY", "proxy.local:3128");
            Assert.Equal(new Uri("http://proxy.local:3128"), EnvProxy.For(url)!.GetProxy(url));
            Environment.SetEnvironmentVariable("NO_PROXY", "localhost,.github.com");
            Assert.Null(EnvProxy.For(url));
            Assert.NotNull(EnvProxy.For(new Uri("https://example.com")));
        }

        [Fact]
        public void ArgumentQuoting_MatchesCommandLineRules()
        {
            string Q(string s)
            {
                var sb = new System.Text.StringBuilder();
                Compat.Quote(sb, s);
                return sb.ToString();
            }
            Assert.Equal("plain", Q("plain"));
            Assert.Equal("\"\"", Q(""));
            Assert.Equal("\"a b\"", Q("a b"));
            Assert.Equal("\"say \\\"hi\\\"\"", Q("say \"hi\""));
            Assert.Equal("\"C:\\dir with space\\\\\"", Q("C:\\dir with space\\"));
        }
    }
}
