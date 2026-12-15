using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Guiro.Tests
{
    /// <summary>
    /// The conformance suite of the guiro release (contracts.md §11.5, <c>conformance/README.md</c> in the archive):
    /// one theory row per case and per process check, against <c>guiro serve --port 0 --fixture</c> started by this
    /// SDK.
    /// </summary>
    public sealed class ConformanceTests : IClassFixture<SampleServer>
    {
        private static readonly Lazy<JsonElement> Suite = new Lazy<JsonElement>(() =>
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestEnv.ConformanceDir, "cases.json")));
            return doc.RootElement.Clone();
        });

        private readonly GuiroClient _client;

        public ConformanceTests(SampleServer server)
        {
            _client = server.Client;
        }

        public static IEnumerable<object[]> Cases() => Suite.Value.GetProperty("cases").EnumerateArray().Select(c => new object[] { c.GetProperty("name").GetString()! });

        public static IEnumerable<object[]> Processes() => Suite.Value.GetProperty("processes").EnumerateArray().Select(c => new object[] { c.GetProperty("name").GetString()! });

        [Fact]
        public void SuiteMatchesThisSdk()
        {
            Assert.Equal(1, Suite.Value.GetProperty("format").GetInt32());
            Assert.Equal(GuiroClient.Protocol, Suite.Value.GetProperty("protocol").GetInt32());
            Assert.Equal(Suite.Value.GetProperty("protocol").GetInt32(), _client.Health.Protocol);
            Assert.Equal(Path.GetFullPath(TestEnv.Fixture),
                Path.GetFullPath(Path.Combine(TestEnv.ConformanceDir, Suite.Value.GetProperty("fixture").GetString()!)));
        }

        [Theory]
        [MemberData(nameof(Cases))]
        public async Task Case(string name)
        {
            var testCase = Suite.Value.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
            if (testCase.TryGetProperty("needs", out var needs))
            {
                foreach (var need in needs.EnumerateArray())
                {
                    var wanted = need.GetString()!;
                    Assert.SkipUnless(await HasNeedAsync(wanted), $"this server does not have {wanted}");
                }
            }
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(60) };

            var reset = await SendAsync(http, JsonDocument.Parse("{\"method\":\"POST\",\"path\":\"/v1/fixture/reset\"}").RootElement);
            Assert.True(reset.Status == 200, $"fixture/reset answered {reset.Status}");

            var i = 0;
            foreach (var step in testCase.GetProperty("steps").EnumerateArray())
            {
                i++;
                var request = step.GetProperty("request");
                var answer = await SendAsync(http, request);
                var problem = Check(step.GetProperty("expect"), answer);
                Assert.True(problem == null,
                    $"step {i}: {request.GetRawText()}\n  {problem}\n  got {answer.Status} {answer.ContentType}: {Preview(answer)}");
            }
        }

        [Theory]
        [MemberData(nameof(Processes))]
        public async Task Process(string name)
        {
            var check = Suite.Value.GetProperty("processes").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);
            var psi = new ProcessStartInfo(TestEnv.Binary)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var args = new StringBuilder();
            foreach (var a in check.GetProperty("args").EnumerateArray())
            {
                var value = a.GetString()!
                    .Replace("{port}", _client.Port.ToString(CultureInfo.InvariantCulture))
                    .Replace("{fixture}", Path.GetFullPath(TestEnv.Fixture));
                if (args.Length > 0) args.Append(' ');
                Compat.Quote(args, value);
            }
            psi.Arguments = args.ToString();
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            var exited = await Task.Run(() => p.WaitForExit(10_000));
            if (!exited) p.Kill();
            Assert.True(exited, "did not exit within 10 s");
            await stdout;
            var expect = check.GetProperty("expect");
            if (expect.TryGetProperty("exit", out var exit)) Assert.Equal(exit.GetInt32(), p.ExitCode);
            if (expect.TryGetProperty("stderr_json", out var json))
            {
                var last = (await stderr).Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
                Assert.NotNull(last);
                using var doc = JsonDocument.Parse(last!);
                var problem = Match(json, doc.RootElement, "$");
                Assert.True(problem == null, problem + "\nstderr: " + last);
            }
        }

        /// <summary>"Starting the server" and "Finishing" of the suite, by the letter: the server is a child of this
        /// test (for its exit code), the token comes from the state file, shutdown answers 200, the process exits with
        /// 0 within 10 s, the state file is gone.</summary>
        [Fact]
        public async Task StartAndShutdown()
        {
            var psi = new ProcessStartInfo(TestEnv.Binary)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var args = new StringBuilder("serve --port 0 --fixture ");
            Compat.Quote(args, Path.GetFullPath(TestEnv.Fixture));
            psi.Arguments = args.ToString();
            using var server = System.Diagnostics.Process.Start(psi)!;
            server.StandardInput.Close();
            server.ErrorDataReceived += (_, _) => { };
            server.BeginErrorReadLine();
            try
            {
                var line = server.StandardOutput.ReadLineAsync();
                Assert.True(await Task.WhenAny(line, Task.Delay(10_000)) == line, "no ready line within 10 s");
                using var ready = JsonDocument.Parse((await line)!);
                Assert.Equal("listening", ready.RootElement.GetProperty("event").GetString());
                var url = new Uri(ready.RootElement.GetProperty("url").GetString()!);
                Assert.Equal(url.Port, ready.RootElement.GetProperty("port").GetInt32());
                var stateFile = ready.RootElement.GetProperty("state_file").GetString()!;
                Assert.Equal(Path.GetFullPath(Settings.StateFile(url.Port)), Path.GetFullPath(stateFile));
                var token = Settings.ReadStateToken(stateFile);
                Assert.NotNull(token);

                using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
                using var health = await http.GetAsync(new Uri(url, "/v1/health"));
                using var healthBody = JsonDocument.Parse(await health.Content.ReadAsStringAsync());
                Assert.Equal(Suite.Value.GetProperty("protocol").GetInt32(), healthBody.RootElement.GetProperty("protocol").GetInt32());

                using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(url, "/v1/shutdown"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Content = new ByteArrayContent(Array.Empty<byte>());
                using var response = await http.SendAsync(request);
                Assert.Equal(200, (int)response.StatusCode);
                Assert.True(await Task.Run(() => server.WaitForExit(10_000)), "server did not exit within 10 s");
                Assert.Equal(0, server.ExitCode);
                Assert.False(File.Exists(stateFile), stateFile + " is still there");
            }
            finally
            {
                if (!server.HasExited) server.Kill();
            }
        }

        // ---- the runner rules of conformance/README.md ----

        private sealed class Answer
        {
            internal int Status { get; set; }
            internal string? ContentType { get; set; }
            internal byte[] Body { get; set; } = Array.Empty<byte>();
            internal Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private async Task<Answer> SendAsync(HttpClient http, JsonElement r)
        {
            var method = new HttpMethod(r.GetProperty("method").GetString()!);
            using var request = new HttpRequestMessage(method, new Uri(_client.Url, r.GetProperty("path").GetString()));
            request.Headers.Host = $"127.0.0.1:{_client.Port.ToString(CultureInfo.InvariantCulture)}";
            var auth = !(r.TryGetProperty("auth", out var a) && a.ValueKind == JsonValueKind.False);
            if (auth)
            {
                var token = r.TryGetProperty("token", out var t) ? t.GetString() : _client.Token;
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            if (r.TryGetProperty("body", out var body))
            {
                request.Content = new StringContent(body.GetRawText(), Encoding.UTF8, "application/json");
            }
            else if (r.TryGetProperty("raw_body", out var raw))
            {
                request.Content = new StringContent(raw.GetString()!, Encoding.UTF8, "application/json");
            }
            else if (method == HttpMethod.Post)
            {
                request.Content = new ByteArrayContent(Array.Empty<byte>());
            }
            if (r.TryGetProperty("headers", out var headers))
            {
                foreach (var h in headers.EnumerateObject())
                {
                    var value = h.Value.GetString()!.Replace("{port}", _client.Port.ToString(CultureInfo.InvariantCulture));
                    if (string.Equals(h.Name, "Host", StringComparison.OrdinalIgnoreCase)) request.Headers.Host = value;
                    else if (string.Equals(h.Name, "Authorization", StringComparison.OrdinalIgnoreCase))
                        request.Headers.Authorization = AuthenticationHeaderValue.Parse(value);
                    else
                    {
                        request.Headers.Remove(h.Name);
                        request.Headers.TryAddWithoutValidation(h.Name, value);
                    }
                }
            }
            using var response = await http.SendAsync(request, CancellationToken.None);
            var answer = new Answer
            {
                Status = (int)response.StatusCode,
                ContentType = response.Content.Headers.ContentType?.ToString(),
                Body = await response.Content.ReadAsByteArrayAsync(),
            };
            foreach (var h in response.Headers) answer.Headers[h.Key] = string.Join(",", h.Value);
            foreach (var h in response.Content.Headers) answer.Headers[h.Key] = string.Join(",", h.Value);
            return answer;
        }

        private static string? Check(JsonElement expect, Answer answer)
        {
            if (expect.TryGetProperty("status", out var status) && status.GetInt32() != answer.Status)
                return $"status {answer.Status}, expected {status.GetInt32()}";
            if (expect.TryGetProperty("content_type", out var ct) && !(answer.ContentType ?? string.Empty).StartsWith(ct.GetString()!, StringComparison.Ordinal))
                return $"content type {answer.ContentType}, expected {ct.GetString()}";
            if (expect.TryGetProperty("prefix_hex", out var prefix) && !PrefixMatches(prefix.GetString()!, answer.Body))
                return $"body starts with {BitConverter.ToString(answer.Body, 0, Math.Min(answer.Body.Length, 12))}, expected {prefix.GetString()}";
            if (expect.TryGetProperty("headers", out var headers))
            {
                var headerProblem = HeaderProblem(headers, answer.Headers);
                if (headerProblem != null) return headerProblem;
            }
            if (expect.TryGetProperty("json", out var json))
            {
                JsonDocument doc;
                try { doc = JsonDocument.Parse(answer.Body); }
                catch (JsonException e) { return "body is not JSON: " + e.Message; }
                using (doc) return Match(json, doc.RootElement, "$");
            }
            if (expect.TryGetProperty("png", out var png))
            {
                var b = answer.Body;
                if (b.Length < 24 || b[0] != 0x89 || b[1] != (byte)'P' || b[2] != (byte)'N' || b[3] != (byte)'G') return "body is not a PNG";
                int U32(int o) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
                using var doc = JsonDocument.Parse($"{{\"width\":{U32(16)},\"height\":{U32(20)}}}");
                return Match(png, doc.RootElement, "$png");
            }
            return null;
        }

        /// <summary>Objects: every expected key matches, extra keys allowed; arrays: same length, item by item;
        /// "$any": any value, key present; "$absent": key not present; else equal (numbers as numbers).</summary>
        internal static string? Match(JsonElement expected, JsonElement actual, string path)
        {
            switch (expected.ValueKind)
            {
                case JsonValueKind.String when expected.GetString() == "$any":
                    return null;
                case JsonValueKind.Object:
                    if (actual.ValueKind != JsonValueKind.Object) return $"{path}: expected an object, got {actual.GetRawText()}";
                    foreach (var p in expected.EnumerateObject())
                    {
                        var present = actual.TryGetProperty(p.Name, out var value);
                        if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == "$absent")
                        {
                            if (present) return $"{path}.{p.Name}: must be absent, got {value.GetRawText()}";
                            continue;
                        }
                        if (!present) return $"{path}.{p.Name}: missing";
                        var problem = Match(p.Value, value, $"{path}.{p.Name}");
                        if (problem != null) return problem;
                    }
                    return null;
                case JsonValueKind.Array:
                    if (actual.ValueKind != JsonValueKind.Array) return $"{path}: expected an array, got {actual.GetRawText()}";
                    var e = expected.EnumerateArray().ToList();
                    var a = actual.EnumerateArray().ToList();
                    if (e.Count != a.Count) return $"{path}: {a.Count} items, expected {e.Count}";
                    for (var i = 0; i < e.Count; i++)
                    {
                        var problem = Match(e[i], a[i], $"{path}[{i}]");
                        if (problem != null) return problem;
                    }
                    return null;
                case JsonValueKind.Number:
                    return actual.ValueKind == JsonValueKind.Number && actual.GetDouble() == expected.GetDouble()
                        ? null
                        : $"{path}: {actual.GetRawText()}, expected {expected.GetRawText()}";
                case JsonValueKind.String:
                    return actual.ValueKind == JsonValueKind.String && actual.GetString() == expected.GetString()
                        ? null
                        : $"{path}: {actual.GetRawText()}, expected {expected.GetRawText()}";
                default:
                    return actual.ValueKind == expected.ValueKind && actual.GetRawText() == expected.GetRawText()
                        ? null
                        : $"{path}: {actual.GetRawText()}, expected {expected.GetRawText()}";
            }
        }

        /// <summary>Whether the server has what a case's <c>needs</c> names (<c>conformance/README.md</c>).</summary>
        internal static async Task<bool> HasNeedAsync(string need)
        {
            if (need != "video_encoder") return false;
            // The server downloads Cisco's OpenH264 at the first recording unless that is switched off.
            var download = (Environment.GetEnvironmentVariable("GUIRO_DOWNLOAD") ?? string.Empty).Trim().ToLowerInvariant();
            if (download != "0" && download != "false") return true;
            var psi = new ProcessStartInfo(TestEnv.Binary, "doctor --format json")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!await Task.Run(() => p.WaitForExit(30_000)))
            {
                p.Kill();
                return false;
            }
            await stderr;
            try
            {
                using var doc = JsonDocument.Parse(await stdout);
                return doc.RootElement.TryGetProperty("checks", out var checks)
                    && checks.EnumerateArray().Any(c => c.TryGetProperty("name", out var n) && n.GetString() == "video_encoder"
                        && c.TryGetProperty("status", out var s) && s.GetString() == "ok");
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary><c>prefix_hex</c>: two hex digits per byte, <c>??</c> is any byte.</summary>
        internal static bool PrefixMatches(string pattern, byte[] body)
        {
            var count = pattern.Length / 2;
            if (body.Length < count) return false;
            for (var i = 0; i < count; i++)
            {
                var digits = pattern.Substring(i * 2, 2);
                if (digits == "??") continue;
                if (body[i] != Convert.ToByte(digits, 16)) return false;
            }
            return true;
        }

        /// <summary><c>headers</c>: each is present and equals the string, is <c>"$any"</c>, or is a number at least <c>min</c>.</summary>
        internal static string? HeaderProblem(JsonElement expected, IReadOnlyDictionary<string, string> headers)
        {
            foreach (var rule in expected.EnumerateObject())
            {
                if (!headers.TryGetValue(rule.Name, out var value)) return $"header {rule.Name} is missing";
                if (rule.Value.ValueKind == JsonValueKind.Object)
                {
                    var min = rule.Value.GetProperty("min").GetDouble();
                    if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return $"header {rule.Name}: {value} is not a number";
                    if (number < min) return $"header {rule.Name}: {value} is below {min.ToString(CultureInfo.InvariantCulture)}";
                }
                else if (rule.Value.GetString() != "$any" && value != rule.Value.GetString())
                {
                    return $"header {rule.Name}: {value}, expected {rule.Value.GetString()}";
                }
            }
            return null;
        }

        private static string Preview(Answer a)
        {
            if (a.ContentType != null && (a.ContentType.StartsWith("image/", StringComparison.Ordinal) || a.ContentType.StartsWith("video/", StringComparison.Ordinal)))
                return $"{a.Body.Length} bytes";
            var s = Encoding.UTF8.GetString(a.Body);
            return s.Length > 400 ? s.Substring(0, 400) + "…" : s;
        }
    }
}
