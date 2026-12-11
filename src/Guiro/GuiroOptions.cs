using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Guiro
{
    /// <summary>
    /// Where guiro is and how to start it. Every property left <c>null</c> comes from the environment and
    /// then from the defaults of contracts.md §11.1: <c>GUIRO_URL</c>/<c>GUIRO_PORT</c> → 127.0.0.1:7357,
    /// <c>GUIRO_TOKEN</c> → the server's state file, <c>GUIRO_BIN</c> → <c>PATH</c> → cache → download,
    /// <c>GUIRO_TIMEOUT_MS</c> → 5000 ms.
    /// </summary>
    public sealed class GuiroOptions
    {
        /// <summary>Port of <c>guiro serve</c>. <c>0</c> with <see cref="GuiroClient.StartAsync"/>: always a server of
        /// one's own on a free port (parallel test workers).</summary>
        public int? Port { get; set; }

        /// <summary>Full address, e.g. <c>http://127.0.0.1:7357</c>; wins over <see cref="Port"/>.</summary>
        public string? Url { get; set; }

        /// <summary>Bearer token; by default <c>GUIRO_TOKEN</c>, then the server's state file (loopback only).</summary>
        public string? Token { get; set; }

        /// <summary>Path of the guiro binary; by default <c>GUIRO_BIN</c>, then <c>PATH</c>, the cache, a download.</summary>
        public string? Binary { get; set; }

        /// <summary>Recorded tree (<c>--fixture</c>) the started server answers from instead of the OS.</summary>
        public string? Fixture { get; set; }

        /// <summary>Extra arguments of <c>guiro serve</c> for a started server.</summary>
        public IList<string> Args { get; set; } = new List<string>();

        /// <summary>Default timeout of actions and waits; by default <c>GUIRO_TIMEOUT_MS</c>, then 5 s.</summary>
        public TimeSpan? Timeout { get; set; }

        /// <summary>How long to wait for a started server to listen; by default <c>GUIRO_START_TIMEOUT_MS</c>, then 10 s.</summary>
        public TimeSpan? StartTimeout { get; set; }

        /// <summary>Receives every stderr line of a started server (one line per request). By default the lines
        /// are kept in memory and shown in errors.</summary>
        public Action<string>? ServerLog { get; set; }

        internal GuiroOptions Clone() => (GuiroOptions)MemberwiseClone();
    }

    internal static class Settings
    {
        internal const int DefaultPort = 7357;
        internal const int Protocol = 1;
        internal static string Version => Checksums.Version;

        internal static string? Env(string name)
        {
            var v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrEmpty(v) ? null : v;
        }

        /// <summary>Address and whether the port was given as 0 (own server on a free port).</summary>
        internal static Uri ResolveUrl(GuiroOptions o, out bool freePort)
        {
            freePort = false;
            if (o.Url != null) return ParseUrl(o.Url, "Url");
            if (o.Port.HasValue)
            {
                if (o.Port.Value == 0) { freePort = true; return new Uri("http://127.0.0.1:0"); }
                return PortUrl(o.Port.Value, "Port");
            }
            var envUrl = Env("GUIRO_URL");
            if (envUrl != null) return ParseUrl(envUrl, "GUIRO_URL");
            var envPort = Env("GUIRO_PORT");
            if (envPort != null)
            {
                if (!int.TryParse(envPort, NumberStyles.None, CultureInfo.InvariantCulture, out var p))
                    throw new UsageException($"GUIRO_PORT={envPort} is not a port number");
                if (p == 0) { freePort = true; return new Uri("http://127.0.0.1:0"); }
                return PortUrl(p, "GUIRO_PORT");
            }
            return PortUrl(DefaultPort, "default");
        }

        private static Uri PortUrl(int port, string from)
        {
            if (port < 0 || port > 65535) throw new UsageException($"{from}: {port} is not a port number");
            return new Uri($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}");
        }

        private static Uri ParseUrl(string url, string from)
        {
            if (!Uri.TryCreate(url.TrimEnd('/'), UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                throw new UsageException($"{from}: '{url}' is not an http:// address", "example: http://127.0.0.1:7357");
            return new Uri(uri.GetLeftPart(UriPartial.Authority));
        }

        internal static bool IsLoopback(Uri url)
        {
            var host = url.Host.Trim('[', ']');
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
            return IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
        }

        internal static TimeSpan ActionTimeout(GuiroOptions o) =>
            o.Timeout ?? Millis("GUIRO_TIMEOUT_MS") ?? TimeSpan.FromMilliseconds(5000);

        internal static TimeSpan StartTimeout(GuiroOptions o) =>
            o.StartTimeout ?? Millis("GUIRO_START_TIMEOUT_MS") ?? TimeSpan.FromSeconds(10);

        internal static TimeSpan? Millis(string name)
        {
            var v = Env(name);
            if (v == null) return null;
            if (!long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
                throw new UsageException($"{name}={v} is not a number of milliseconds");
            return TimeSpan.FromMilliseconds(ms);
        }

        /// <summary>Token: explicit → GUIRO_TOKEN → state file of the port (loopback only).</summary>
        internal static string? ResolveToken(GuiroOptions o, Uri url)
        {
            if (o.Token != null) return o.Token;
            var env = Env("GUIRO_TOKEN");
            if (env != null) return env;
            if (!IsLoopback(url)) return null;
            return ReadStateToken(StateFile(url.Port));
        }

        internal static string? ReadStateToken(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                return doc.RootElement.TryGetProperty("token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (JsonException) { return null; }
        }

        /// <summary>State file of <c>guiro serve</c> on <paramref name="port"/> (contracts.md §10.1).</summary>
        internal static string StateFile(int port)
        {
            var name = $"serve-{port.ToString(CultureInfo.InvariantCulture)}.json";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "guiro", "run", name);
            }
            var runtime = Env("XDG_RUNTIME_DIR");
            if (runtime != null) return Path.Combine(runtime, "guiro", name);
            var tmp = (Env("TMPDIR") ?? "/tmp").TrimEnd('/');
            return Path.Combine(tmp, $"guiro-{Native.GetUid().ToString(CultureInfo.InvariantCulture)}", name);
        }
    }

    internal static class Native
    {
        [DllImport("libc", EntryPoint = "getuid")]
        private static extern uint getuid();

        internal static uint GetUid()
        {
            try { return getuid(); }
            catch (DllNotFoundException) { return 0; }
            catch (EntryPointNotFoundException) { return 0; }
        }
    }
}
