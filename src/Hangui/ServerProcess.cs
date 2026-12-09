using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Hangui
{
    /// <summary>A <c>hangui serve</c> this SDK started (contracts.md §10.1, §11.2).</summary>
    internal sealed class ServerProcess : IDisposable
    {
        private const int TailLines = 50;
        private readonly Process _process;
        private readonly Queue<string> _tail = new Queue<string>();
        private readonly Action<string>? _log;

        private ServerProcess(Process process, Action<string>? log)
        {
            _process = process;
            _log = log;
        }

        internal int Pid => _process.Id;

        internal string Tail
        {
            get { lock (_tail) return string.Join("\n", _tail); }
        }

        internal sealed class Ready
        {
            internal Ready(Uri url, int port, string? token)
            {
                Url = url;
                Port = port;
                Token = token;
            }

            internal Uri Url { get; }
            internal int Port { get; }
            internal string? Token { get; }
        }

        internal static async Task<(ServerProcess Server, Ready Ready)> StartAsync(string binary, int port, HanguiOptions o,
            CancellationToken ct)
        {
            var psi = new ProcessStartInfo(binary)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList_Add("serve");
            psi.ArgumentList_Add("--port");
            psi.ArgumentList_Add(port.ToString(CultureInfo.InvariantCulture));
            psi.ArgumentList_Add("--exit-with");
            psi.ArgumentList_Add(Compat.CurrentPid().ToString(CultureInfo.InvariantCulture));
            if (o.Fixture != null)
            {
                psi.ArgumentList_Add("--fixture");
                psi.ArgumentList_Add(Path.GetFullPath(o.Fixture));
            }
            foreach (var a in o.Args) psi.ArgumentList_Add(a);

            Process process;
            try
            {
                process = Process.Start(psi) ?? throw new ServerStartFailedException($"{binary} did not start");
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                throw new ServerStartFailedException($"cannot run {binary}: {e.Message}",
                    "check that the file is a hangui binary for this OS and is executable", e);
            }
            var server = new ServerProcess(process, o.ServerLog);
            try
            {
                process.StandardInput.Close();
                process.ErrorDataReceived += (_, e) => { if (e.Data != null) server.OnStderr(e.Data); };
                process.BeginErrorReadLine();
                var ready = await server.WaitReadyAsync(Settings.StartTimeout(o), ct).ConfigureAwait(false);
                return (server, ready);
            }
            catch
            {
                server.Kill();
                server.Dispose();
                throw;
            }
        }

        private void OnStderr(string line)
        {
            lock (_tail)
            {
                _tail.Enqueue(line);
                while (_tail.Count > TailLines) _tail.Dequeue();
            }
            try { _log?.Invoke(line); } catch (Exception) { /* a broken log sink must not stop the server */ }
        }

        private async Task<Ready> WaitReadyAsync(TimeSpan timeout, CancellationToken ct)
        {
            var lineTask = _process.StandardOutput.ReadLineAsync();
            var delay = Task.Delay(timeout, ct);
            var done = await Task.WhenAny(lineTask, delay).ConfigureAwait(false);
            if (done == delay)
            {
                ct.ThrowIfCancellationRequested();
                throw new ServerStartFailedException(
                    $"hangui serve printed no ready line within {timeout.TotalMilliseconds.ToString(CultureInfo.InvariantCulture)} ms" + TailText(),
                    "raise HANGUI_START_TIMEOUT_MS, or run `hangui serve --port 0` by hand to see what it does");
            }
            var line = await lineTask.ConfigureAwait(false);
            if (line == null)
            {
                // stdout closed: the server exited. Its last stderr line is a §6 error in JSON.
                if (!_process.WaitForExit(5000)) Kill();
                _process.WaitForExit();
                throw ExitError();
            }
            // Drain stdout from now on (nothing more is expected there).
            _ = Task.Run(async () =>
            {
                try { while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false) != null) { } }
                catch (Exception) { /* process gone */ }
            });
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                var url = r.GetProperty("url").GetString()!;
                var port = r.GetProperty("port").GetInt32();
                string? token = null;
                if (r.TryGetProperty("state_file", out var sf) && sf.ValueKind == JsonValueKind.String)
                {
                    token = Settings.ReadStateToken(sf.GetString()!);
                }
                return new Ready(new Uri(url), port, token);
            }
            catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException)
            {
                throw new ServerStartFailedException($"hangui serve printed an unexpected ready line: {line}", null, e);
            }
        }

        private HanguiException ExitError()
        {
            var code = _process.ExitCode;
            string? last;
            lock (_tail) last = _tail.LastOrDefault(l => l.Trim().Length > 0);
            if (last != null && last.TrimStart().StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    using var doc = JsonDocument.Parse(last);
                    var err = HanguiException.FromJson(doc.RootElement);
                    if (err is PortInUseException) return err;
                    return new ServerStartFailedException(
                        $"hangui serve exited with code {code.ToString(CultureInfo.InvariantCulture)}: {err.Code}: {err.Detail}", err.Fix, err);
                }
                catch (JsonException) { }
            }
            return new ServerStartFailedException(
                $"hangui serve exited with code {code.ToString(CultureInfo.InvariantCulture)} before listening" + TailText(),
                "run the same `hangui serve` by hand to see the error");
        }

        private string TailText()
        {
            var t = Tail;
            return t.Length == 0 ? string.Empty : "\nserver stderr:\n  " + t.Replace("\n", "\n  ");
        }

        /// <summary><c>POST /v1/shutdown</c>, then kill if the process is still there after 5 s.</summary>
        internal async Task StopAsync(Transport transport)
        {
            if (HasExited()) return;
            try
            {
                await transport.JsonAsync(HttpMethod.Post, "/v1/shutdown", null, TimeSpan.FromSeconds(5), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (HanguiException) { /* kill below */ }
            var exited = await Task.Run(() => _process.WaitForExit(5000)).ConfigureAwait(false);
            if (!exited) Kill();
        }

        private bool HasExited()
        {
            try { return _process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }

        internal void Kill()
        {
            try
            {
                if (!_process.HasExited) _process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }

        public void Dispose() => _process.Dispose();
    }
}
