using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Xunit;

namespace Hangui.Tests
{
    /// <summary>
    /// §11.6 against a local fake release (contracts.md §11.5): an empty PATH, a temporary HANGUI_CACHE_DIR,
    /// HANGUI_DOWNLOAD_URL pointing here. Each case runs Hangui.DownloadProbe as a process of its own; the sha256 table
    /// is replaced inside that process (BinaryResolver.ChecksumsOverride), not through the environment.
    /// </summary>
    public sealed class DownloadTests : IDisposable
    {
        private static readonly Lazy<(byte[] Gz, string Sha)> Release = new Lazy<(byte[], string)>(() =>
        {
            var bytes = File.ReadAllBytes(TestEnv.Binary);
            using var output = new MemoryStream();
            using (var gz = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true)) gz.Write(bytes, 0, bytes.Length);
            using var sha = SHA256.Create();
            return (output.ToArray(), string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2"))));
        });

        private readonly string _cache = Path.Combine(Path.GetTempPath(), "hangui-dl-" + Guid.NewGuid().ToString("N"));
        private readonly FakeHttpServer _release;
        private readonly string _asset = $"/v{TestEnv.Version}/hangui-{TestEnv.Version}-{BinaryResolver.Platform()}.gz";
        private TimeSpan _delay;

        public DownloadTests()
        {
            _release = new FakeHttpServer(path => path == _asset
                ? new FakeHttpServer.Response { ContentType = "application/gzip", Body = Release.Value.Gz, Delay = _delay }
                : new FakeHttpServer.Response { Status = 404, ContentType = "text/plain" });
        }

        public void Dispose()
        {
            _release.Dispose();
            if (Directory.Exists(_cache)) Directory.Delete(_cache, true);
        }

        private string CachedBinary => Path.Combine(_cache, "hangui", TestEnv.Version, TestEnv.Exe);

        [Fact]
        public async Task DownloadsUnpacksRunsAndSaysSo_SecondRunUsesTheCacheWithoutNetwork()
        {
            var first = await RunProbe("start", Release.Value.Sha);
            Assert.True(first.Exit == 0, first.ToString());
            Assert.Equal(TestEnv.Version, first.Stdout.Trim());
            var lines = first.HanguiLines;
            Assert.Equal(4, lines.Length);
            Assert.Equal($"hangui: binary not found (HANGUI_BIN, PATH, cache) — downloading {TestEnv.Version} for {BinaryResolver.Platform()}", lines[0]);
            Assert.Equal($"hangui: {_release.Url}{_asset}", lines[1]);
            Assert.Equal($"hangui:   -> {CachedBinary}", lines[2]);
            Assert.Matches(@"^hangui: \d+\.\d MB, sha256 ok, ready in \d+\.\d s$", lines[3]);
            Assert.True(File.Exists(CachedBinary));
            Assert.Equal(1, _release.Hits(_asset));

            _release.Dispose(); // no network from here on
            var second = await RunProbe("start", Release.Value.Sha);
            Assert.True(second.Exit == 0, second.ToString());
            Assert.Equal(new[] { $"hangui: using {CachedBinary} ({TestEnv.Version})" }, second.HanguiLines);
        }

        [Fact]
        public async Task WrongChecksum_IsDownloadFailed_AndLeavesNothingInTheCache()
        {
            var run = await RunProbe("ensure", new string('0', 64));
            Assert.Equal(3, run.Exit);
            Assert.Equal("error: download_failed", run.Stdout.Trim());
            Assert.Contains("sha256", run.Stderr);
            Assert.DoesNotContain(Directory.GetFiles(Path.GetDirectoryName(CachedBinary)!), f => !f.EndsWith(".lock", StringComparison.Ordinal));
        }

        [Fact]
        public async Task HttpError_IsDownloadFailedWithTheStatus()
        {
            var run = await RunProbe("ensure", Release.Value.Sha, env: new Dictionary<string, string?> { ["HANGUI_DOWNLOAD_URL"] = _release.Url + "/missing" });
            Assert.Equal("error: download_failed", run.Stdout.Trim());
            Assert.Contains("HTTP 404", run.Stderr);
            Assert.False(File.Exists(CachedBinary));
        }

        [Fact]
        public async Task DownloadOff_IsBinaryNotFound()
        {
            var run = await RunProbe("ensure", Release.Value.Sha, env: new Dictionary<string, string?> { ["HANGUI_DOWNLOAD"] = "0" });
            Assert.Equal("error: binary_not_found", run.Stdout.Trim());
            Assert.Contains("HANGUI_BIN", run.Stderr);
            Assert.Contains(_asset, run.Stderr);
            Assert.Equal(0, _release.Hits(_asset));
        }

        [Fact]
        public async Task ExplicitBinaryMissing_IsBinaryNotFound_NeverADownload()
        {
            var run = await RunProbe("ensure", Release.Value.Sha,
                env: new Dictionary<string, string?> { ["HANGUI_BIN"] = Path.Combine(_cache, "nowhere", TestEnv.Exe) });
            Assert.Equal("error: binary_not_found", run.Stdout.Trim());
            Assert.Equal(0, _release.Hits(_asset));
        }

        [Fact]
        public async Task BinaryOnPath_WithOurProtocol_IsUsed()
        {
            var run = await RunProbe("start", Release.Value.Sha,
                env: new Dictionary<string, string?> { ["PATH"] = Path.GetDirectoryName(Path.GetFullPath(TestEnv.Binary)) });
            Assert.True(run.Exit == 0, run.ToString());
            Assert.Equal(new[] { $"hangui: using {Path.GetFullPath(Path.Combine(Path.GetDirectoryName(TestEnv.Binary)!, TestEnv.Exe))} ({TestEnv.Version})" },
                run.HanguiLines);
            Assert.Equal(0, _release.Hits(_asset));
        }

        [Fact]
        public async Task TwoProcessesAtOnce_DownloadOnce()
        {
            _delay = TimeSpan.FromSeconds(1);
            var runs = await Task.WhenAll(RunProbe("ensure", Release.Value.Sha), RunProbe("ensure", Release.Value.Sha));
            foreach (var r in runs) Assert.True(r.Exit == 0, r.ToString());
            Assert.All(runs, r => Assert.Equal(CachedBinary, r.Stdout.Trim()));
            Assert.Equal(1, _release.Hits(_asset));
        }

        // ---- running the probe ----

        internal sealed class ProbeRun
        {
            internal int Exit { get; set; }
            internal string Stdout { get; set; } = string.Empty;
            internal string Stderr { get; set; } = string.Empty;

            internal string[] HanguiLines =>
                Stderr.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("hangui: ", StringComparison.Ordinal)).ToArray();

            public override string ToString() => $"exit {Exit}\nstdout:\n{Stdout}\nstderr:\n{Stderr}";
        }

        private async Task<ProbeRun> RunProbe(string mode, string sha, IDictionary<string, string?>? env = null)
        {
            var psi = ProbeStartInfo();
            psi.Arguments += $" {mode} --sha {sha} --fixture \"{TestEnv.Fixture}\"";
            psi.UseShellExecute = false;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardErrorEncoding = System.Text.Encoding.UTF8;
            psi.CreateNoWindow = true;
            foreach (var name in psi.Environment.Keys.Where(k => k.StartsWith("HANGUI_", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                psi.Environment.Remove(name);
            }
            psi.Environment["PATH"] = string.Empty;
            psi.Environment["HANGUI_CACHE_DIR"] = _cache;
            psi.Environment["HANGUI_DOWNLOAD_URL"] = _release.Url;
            psi.Environment["HANGUI_DOWNLOAD_TIMEOUT_MS"] = "30000";
            if (env != null)
            {
                foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
            }
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            await Task.Run(() => p.WaitForExit(120_000));
            return new ProbeRun { Exit = p.ExitCode, Stdout = await stdout, Stderr = await stderr };
        }

        /// <summary>The probe built for the same framework as this test run (bin/&lt;config&gt;/&lt;tfm&gt;/ of its project).</summary>
        private static ProcessStartInfo ProbeStartInfo()
        {
            var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            var tfm = here.Name;
            var config = here.Parent!.Name;
            var dir = Path.Combine(TestEnv.RepoRoot, "tests", "Hangui.DownloadProbe", "bin", config, tfm);
#if NETFRAMEWORK
            return new ProcessStartInfo(Path.Combine(dir, "Hangui.DownloadProbe.exe"));
#else
            var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            if (string.IsNullOrEmpty(dotnet) || !File.Exists(dotnet))
            {
                // <root>/shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll
                var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, "..", "..", ".."));
                dotnet = Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
            }
            return new ProcessStartInfo(dotnet!) { Arguments = $"\"{Path.Combine(dir, "Hangui.DownloadProbe.dll")}\"" };
#endif
        }
    }
}
