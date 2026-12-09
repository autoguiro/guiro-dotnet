using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Hangui
{
    /// <summary>Finds or downloads the hangui binary (contracts.md §11.6, D19).</summary>
    internal static class BinaryResolver
    {
        internal const string DefaultDownloadBase = "https://github.com/insigmo/hangui/releases/download";

        /// <summary>Replaces the sha256 table compiled into the package; for tests only.</summary>
        internal static IReadOnlyDictionary<string, string>? ChecksumsOverride;

        /// <summary>Where the "hangui:" lines go; for tests only. Default: <see cref="Console.Error"/>.</summary>
        internal static TextWriter? MessagesOverride;

        private static int _announced;

        private static IReadOnlyDictionary<string, string> Table => ChecksumsOverride ?? Checksums.Table;

        private static string Exe => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "hangui.exe" : "hangui";

        private static readonly Lazy<TextWriter> Stderr = new Lazy<TextWriter>(() =>
            // Redirected (a test runner, CI log, a pipe): UTF-8, so "—" and paths survive whatever the console code
            // page is. A terminal keeps the console's own encoding.
            Console.IsErrorRedirected
                ? TextWriter.Synchronized(new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true })
                : Console.Error);

        internal static void Say(string line)
        {
            var w = MessagesOverride ?? Stderr.Value;
            w.WriteLine("hangui: " + line);
            w.Flush();
        }

        internal static string Platform()
        {
            string os;
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) os = "windows";
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) os = "macos";
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) os = "linux";
            else os = RuntimeInformation.OSDescription.Split(' ')[0].ToLowerInvariant();
            var arch = RuntimeInformation.OSArchitecture switch
            {
                Architecture.X64 => "x86_64",
                Architecture.Arm64 => "arm64",
                var other => other.ToString().ToLowerInvariant(),
            };
            return os + "-" + arch;
        }

        internal static string CacheDir()
        {
            var root = Settings.Env("HANGUI_CACHE_DIR");
            if (root == null)
            {
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
                    root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                    root = Path.Combine(Home(), "Library", "Caches");
                else
                    root = Settings.Env("XDG_CACHE_HOME") ?? Path.Combine(Home(), ".cache");
            }
            return Path.Combine(root, "hangui", Settings.Version);
        }

        private static string Home() =>
            Settings.Env("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        internal static string DownloadUrl()
        {
            var b = (Settings.Env("HANGUI_DOWNLOAD_URL") ?? DefaultDownloadBase).TrimEnd('/');
            var v = Settings.Version;
            return $"{b}/v{v}/hangui-{v}-{Platform()}.gz";
        }

        /// <summary>Steps 1–6 of §11.6. <paramref name="announce"/>: print "using …" for a binary found in PATH or
        /// the cache, once per process (the first server start).</summary>
        internal static async Task<string> EnsureAsync(string? explicitBinary, bool announce, CancellationToken ct)
        {
            // 1. Explicit: as is; never replaced by a download.
            var (explicitPath, from) = explicitBinary != null
                ? (explicitBinary, "HanguiOptions.Binary")
                : (Settings.Env("HANGUI_BIN"), "HANGUI_BIN");
            if (explicitPath != null)
            {
                if (File.Exists(explicitPath)) return Path.GetFullPath(explicitPath);
                throw new BinaryNotFoundException($"{from} names {explicitPath}, which does not exist",
                    $"point {from} at the hangui binary or unset it to let the SDK find or download hangui {Settings.Version}");
            }

            // 2. PATH, if it speaks our protocol.
            var onPath = FindOnPath();
            string? pathMismatch = null;
            if (onPath != null)
            {
                var (version, protocol) = await ProbeVersionAsync(onPath, ct).ConfigureAwait(false);
                if (protocol == Settings.Protocol)
                {
                    Announce(announce, onPath, version ?? "?");
                    return onPath;
                }
                pathMismatch = $"{onPath} is hangui {version ?? "?"} (protocol {protocol?.ToString(CultureInfo.InvariantCulture) ?? "?"}), " +
                               $"this SDK needs protocol {Settings.Protocol}";
            }

            // 3. Cache.
            var dir = CacheDir();
            var cached = Path.Combine(dir, Exe);
            if (File.Exists(cached))
            {
                Announce(announce, cached, Settings.Version);
                return cached;
            }

            // 4–6. Download.
            return await DownloadAsync(dir, cached, pathMismatch, ct).ConfigureAwait(false);
        }

        private static void Announce(bool announce, string path, string version)
        {
            if (announce && Interlocked.Exchange(ref _announced, 1) == 0) Say($"using {path} ({version})");
        }

        internal static string? FindOnPath()
        {
            var path = Settings.Env("PATH");
            if (path == null) return null;
            foreach (var d in path.Split(Path.PathSeparator))
            {
                if (d.Length == 0) continue;
                try
                {
                    var candidate = Path.Combine(d.Trim('"'), Exe);
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        private static async Task<(string? Version, int? Protocol)> ProbeVersionAsync(string binary, CancellationToken ct)
        {
            try
            {
                var psi = new ProcessStartInfo(binary)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    RedirectStandardInput = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList_Add("version");
                psi.ArgumentList_Add("--format");
                psi.ArgumentList_Add("json");
                using var p = Process.Start(psi);
                if (p == null) return (null, null);
                p.StandardInput.Close();
                var stderr = p.StandardError.ReadToEndAsync();
                var stdoutTask = p.StandardOutput.ReadToEndAsync();
                var done = await Task.WhenAny(stdoutTask, Task.Delay(TimeSpan.FromSeconds(10), ct)).ConfigureAwait(false);
                if (done != stdoutTask)
                {
                    try { p.Kill(); } catch (InvalidOperationException) { }
                    return (null, null);
                }
                await stderr.ConfigureAwait(false);
                using var doc = JsonDocument.Parse(await stdoutTask.ConfigureAwait(false));
                var r = doc.RootElement;
                var v = r.TryGetProperty("version", out var ve) && ve.ValueKind == JsonValueKind.String ? ve.GetString() : null;
                int? proto = r.TryGetProperty("protocol", out var pe) && pe.ValueKind == JsonValueKind.Number ? pe.GetInt32() : null;
                return (v, proto);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or JsonException or IOException or InvalidOperationException)
            {
                return (null, null);
            }
        }

        private static async Task<string> DownloadAsync(string dir, string target, string? pathMismatch, CancellationToken ct)
        {
            var platform = Platform();
            var url = DownloadUrl();
            var setting = Settings.Env("HANGUI_DOWNLOAD");
            if (setting != null && (setting == "0" || string.Equals(setting, "false", StringComparison.OrdinalIgnoreCase)))
            {
                throw new BinaryNotFoundException(
                    $"hangui {Settings.Version} not found (HANGUI_BIN, PATH, cache) and HANGUI_DOWNLOAD={setting} forbids downloading it" +
                    (pathMismatch != null ? $"; {pathMismatch}" : string.Empty),
                    $"download {url}, unpack it (gzip) and set HANGUI_BIN to the file, or put it at {target}");
            }
            if (!Table.TryGetValue(platform, out var expected))
            {
                var available = Table.Count == 0 ? "none (this build of the package has no checksums)" : string.Join(", ", Table.Keys.OrderBy(k => k, StringComparer.Ordinal));
                throw new BinaryNotFoundException(
                    $"hangui {Settings.Version} has no build for {platform}; available: {available}",
                    "build hangui for this platform and set HANGUI_BIN to it");
            }

            Directory.CreateDirectory(dir);
            using (await FileLock.AcquireAsync(Path.Combine(dir, ".lock"), DownloadTimeout(), ct).ConfigureAwait(false))
            {
                // Another process may have finished while this one waited for the lock.
                if (File.Exists(target))
                {
                    Announce(true, target, Settings.Version);
                    return target;
                }

                Say(pathMismatch != null
                    ? $"{pathMismatch} — downloading {Settings.Version} for {platform}"
                    : $"binary not found (HANGUI_BIN, PATH, cache) — downloading {Settings.Version} for {platform}");
                Say(url);
                Say($"  -> {target}");
                var watch = Stopwatch.StartNew();
                var tmp = Path.Combine(dir, $".hangui-{Guid.NewGuid():N}.tmp");
                try
                {
                    long size;
                    string actual;
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        timeout.CancelAfter(DownloadTimeout());
                        try
                        {
                            (size, actual) = await FetchAsync(url, tmp, timeout.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
                        {
                            throw Failed(url, $"no answer within {DownloadTimeout().TotalMilliseconds.ToString(CultureInfo.InvariantCulture)} ms (HANGUI_DOWNLOAD_TIMEOUT_MS)", e);
                        }
                        catch (HttpRequestException e)
                        {
                            throw Failed(url, e.Message, e);
                        }
                        catch (InvalidDataException e)
                        {
                            throw Failed(url, "not a gzip file: " + e.Message, e);
                        }
                        catch (IOException e)
                        {
                            throw Failed(url, e.Message, e);
                        }
                    }
                    if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                    {
                        throw Failed(url, $"sha256 of the unpacked binary is {actual}, the package expects {expected}", null);
                    }
                    MakeExecutable(tmp);
                    File.Move(tmp, target);
                    Say($"{(size / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture)} MB, sha256 ok, ready in " +
                        $"{watch.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s");
                    Interlocked.Exchange(ref _announced, 1);
                    return target;
                }
                finally
                {
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static DownloadFailedException Failed(string url, string cause, Exception? inner) =>
            new DownloadFailedException($"downloading {url} failed: {cause}",
                "check the network or HTTPS_PROXY, or download the file yourself, unpack it (gzip) and set HANGUI_BIN", inner);

        private static TimeSpan DownloadTimeout() => Settings.Millis("HANGUI_DOWNLOAD_TIMEOUT_MS") ?? TimeSpan.FromMilliseconds(120_000);

        private static async Task<(long Size, string Sha256)> FetchAsync(string url, string tmp, CancellationToken ct)
        {
            using var handler = new HttpClientHandler { AutomaticDecompression = DecompressionMethods.None };
            var proxy = EnvProxy.For(new Uri(url));
            if (proxy != null) { handler.Proxy = proxy; handler.UseProxy = true; }
            else handler.UseProxy = false;
            using var http = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            }
#if NET8_0_OR_GREATER
            using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
#else
            using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
#endif
            using var gzip = new GZipStream(body, CompressionMode.Decompress);
            using var sha = SHA256.Create();
            long size = 0;
            using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int n;
                while ((n = await gzip.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false)) > 0)
                {
                    sha.TransformBlock(buffer, 0, n, null, 0);
                    await file.WriteAsync(buffer, 0, n, ct).ConfigureAwait(false);
                    size += n;
                }
                await file.FlushAsync(ct).ConfigureAwait(false);
            }
            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            var hex = string.Concat(sha.Hash!.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
            return (size, hex);
        }

        private static void MakeExecutable(string path)
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
#if NET8_0_OR_GREATER
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            }
#else
            var psi = new ProcessStartInfo("chmod") { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList_Add("+x");
            psi.ArgumentList_Add(path);
            using var p = Process.Start(psi);
            p?.WaitForExit();
            if (p == null || p.ExitCode != 0) throw new IOException($"chmod +x {path} failed");
#endif
        }
    }

    /// <summary>HTTPS_PROXY / HTTP_PROXY / NO_PROXY, the same on every target framework.</summary>
    internal sealed class EnvProxy : IWebProxy
    {
        private readonly Uri _proxy;

        private EnvProxy(Uri proxy) { _proxy = proxy; }

        public ICredentials? Credentials { get; set; }

        public Uri GetProxy(Uri destination) => _proxy;

        public bool IsBypassed(Uri host) => false;

        internal static IWebProxy? For(Uri url)
        {
            var value = url.Scheme == "https"
                ? Settings.Env("HTTPS_PROXY") ?? Settings.Env("https_proxy")
                : Settings.Env("HTTP_PROXY") ?? Settings.Env("http_proxy");
            if (value == null || Bypassed(url)) return null;
            if (!value.Contains("://")) value = "http://" + value;
            return Uri.TryCreate(value, UriKind.Absolute, out var proxy) ? new EnvProxy(proxy) : null;
        }

        private static bool Bypassed(Uri url)
        {
            var noProxy = Settings.Env("NO_PROXY") ?? Settings.Env("no_proxy");
            if (noProxy == null) return false;
            var host = url.Host.ToLowerInvariant();
            foreach (var raw in noProxy.Split(','))
            {
                var entry = raw.Trim().ToLowerInvariant();
                if (entry.Length == 0) continue;
                if (entry == "*") return true;
                var colon = entry.LastIndexOf(':');
                if (colon > 0 && entry.IndexOf(']') < colon) entry = entry.Substring(0, colon);
                entry = entry.TrimStart('*').TrimStart('.');
                if (host == entry || host.EndsWith("." + entry, StringComparison.Ordinal)) return true;
            }
            return false;
        }
    }

    /// <summary>An exclusive lock file; parallel processes wait for it (§11.6 p. 4).</summary>
    internal sealed class FileLock : IDisposable
    {
        private readonly FileStream _stream;

        private FileLock(FileStream stream) { _stream = stream; }

        internal static async Task<FileLock> AcquireAsync(string path, TimeSpan timeout, CancellationToken ct)
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    return new FileLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
                }
                catch (IOException) when (watch.Elapsed < timeout)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
                catch (UnauthorizedAccessException) when (watch.Elapsed < timeout)
                {
                    await Task.Delay(100, ct).ConfigureAwait(false);
                }
            }
        }

        public void Dispose() => _stream.Dispose();
    }
}
