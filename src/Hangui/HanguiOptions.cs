using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Hangui
{
    /// <summary>
    /// Where hangui is and how to start it. Every property left <c>null</c> comes from the environment and
    /// then from the defaults of contracts.md §11.1: <c>HANGUI_URL</c>/<c>HANGUI_PORT</c> → 127.0.0.1:7357,
    /// <c>HANGUI_TOKEN</c> → the server's state file, <c>HANGUI_BIN</c> → <c>PATH</c> → cache → download,
    /// <c>HANGUI_TIMEOUT_MS</c> → 5000 ms.
    /// </summary>
    public sealed class HanguiOptions
    {
        /// <summary>Port of <c>hangui serve</c>. <c>0</c> with <see cref="HanguiClient.StartAsync"/>: always a server of
        /// one's own on a free port (parallel test workers).</summary>
        public int? Port { get; set; }

        /// <summary>Full address, e.g. <c>http://127.0.0.1:7357</c>; wins over <see cref="Port"/>.</summary>
        public string? Url { get; set; }

        /// <summary>Bearer token; by default <c>HANGUI_TOKEN</c>, then the server's state file (loopback only).</summary>
        public string? Token { get; set; }

        /// <summary>Path of the hangui binary; by default <c>HANGUI_BIN</c>, then <c>PATH</c>, the cache, a download.</summary>
        public string? Binary { get; set; }

        /// <summary>Recorded tree (<c>--fixture</c>) the started server answers from instead of the OS.</summary>
        public string? Fixture { get; set; }

        /// <summary>Extra arguments of <c>hangui serve</c> for a started server.</summary>
        public IList<string> Args { get; set; } = new List<string>();

        /// <summary>Default timeout of actions and waits; by default <c>HANGUI_TIMEOUT_MS</c>, then 5 s.</summary>
        public TimeSpan? Timeout { get; set; }

        /// <summary>How long to wait for a started server to listen; by default <c>HANGUI_START_TIMEOUT_MS</c>, then 10 s.</summary>
        public TimeSpan? StartTimeout { get; set; }

        /// <summary>Receives every stderr line of a started server (one line per request). By default the lines
        /// are kept in memory and shown in errors.</summary>
        public Action<string>? ServerLog { get; set; }

        internal HanguiOptions Clone() => (HanguiOptions)MemberwiseClone();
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
        internal static Uri ResolveUrl(HanguiOptions o, out bool freePort)
        {
            freePort = false;
            if (o.Url != null) return ParseUrl(o.Url, "Url");
            if (o.Port.HasValue)
            {
                if (o.Port.Value == 0) { freePort = true; return new Uri("http://127.0.0.1:0"); }
                return PortUrl(o.Port.Value, "Port");
            }
            var envUrl = Env("HANGUI_URL");
            if (envUrl != null) return ParseUrl(envUrl, "HANGUI_URL");
            var envPort = Env("HANGUI_PORT");
            if (envPort != null)
            {
                if (!int.TryParse(envPort, NumberStyles.None, CultureInfo.InvariantCulture, out var p))
                    throw new UsageException($"HANGUI_PORT={envPort} is not a port number");
                if (p == 0) { freePort = true; return new Uri("http://127.0.0.1:0"); }
                return PortUrl(p, "HANGUI_PORT");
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

        internal static TimeSpan ActionTimeout(HanguiOptions o) =>
            o.Timeout ?? Millis("HANGUI_TIMEOUT_MS") ?? TimeSpan.FromMilliseconds(5000);

        internal static TimeSpan StartTimeout(HanguiOptions o) =>
            o.StartTimeout ?? Millis("HANGUI_START_TIMEOUT_MS") ?? TimeSpan.FromSeconds(10);

        internal static TimeSpan? Millis(string name)
        {
            var v = Env(name);
            if (v == null) return null;
            if (!long.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var ms))
                throw new UsageException($"{name}={v} is not a number of milliseconds");
            return TimeSpan.FromMilliseconds(ms);
        }

        /// <summary>Token: explicit → HANGUI_TOKEN → state file of the port (loopback only).</summary>
        internal static string? ResolveToken(HanguiOptions o, Uri url)
        {
            if (o.Token != null) return o.Token;
            var env = Env("HANGUI_TOKEN");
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

        /// <summary>State file of <c>hangui serve</c> on <paramref name="port"/> (contracts.md §10.1).</summary>
        internal static string StateFile(int port)
        {
            var name = $"serve-{port.ToString(CultureInfo.InvariantCulture)}.json";
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "hangui", "run", name);
            }
            var runtime = Env("XDG_RUNTIME_DIR");
            if (runtime != null) return Path.Combine(runtime, "hangui", name);
            var tmp = (Env("TMPDIR") ?? "/tmp").TrimEnd('/');
            return Path.Combine(tmp, $"hangui-{Native.GetUid().ToString(CultureInfo.InvariantCulture)}", name);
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
