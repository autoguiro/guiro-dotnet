using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Guiro.Tests
{
    /// <summary>
    /// A minimal HTTP/1.1 server on 127.0.0.1 for tests: a foreign program on a port, a guiro of another protocol,
    /// a fake release for §11.6. Answers every request through <c>handler(path)</c>; counts requests per path.
    /// </summary>
    internal sealed class FakeHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<string, Response> _handler;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly Dictionary<string, int> _hits = new Dictionary<string, int>();
        private readonly Dictionary<string, string> _bodies = new Dictionary<string, string>();

        internal sealed class Response
        {
            internal int Status { get; set; } = 200;
            internal string ContentType { get; set; } = "application/json";
            internal byte[] Body { get; set; } = Array.Empty<byte>();
            internal TimeSpan Delay { get; set; }

            internal static Response Json(string json, int status = 200) =>
                new Response { Status = status, Body = Encoding.UTF8.GetBytes(json) };
        }

        internal FakeHttpServer(Func<string, Response> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoop);
        }

        internal int Port { get; }

        internal string Url => $"http://127.0.0.1:{Port}";

        /// <summary>The body of the last request to <paramref name="path"/>; empty if it had none.</summary>
        internal string LastBody(string path)
        {
            lock (_bodies) return _bodies.TryGetValue(path, out var body) ? body : string.Empty;
        }

        internal int Hits(string path)
        {
            lock (_hits) return _hits.TryGetValue(path, out var n) ? n : 0;
        }

        private async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (Exception) { return; }
                _ = Task.Run(() => Serve(client));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII);
                    var requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (requestLine == null) return;
                    string? line;
                    var length = 0;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync().ConfigureAwait(false)))
                    {
                        if (line!.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(line.Substring(15).Trim(), out length);
                    }
                    var buffer = new char[length];
                    for (var read = 0; read < length;)
                    {
                        var n = await reader.ReadAsync(buffer, read, length - read).ConfigureAwait(false);
                        if (n == 0) break;
                        read += n;
                    }
                    var path = requestLine.Split(' ')[1];
                    lock (_bodies) _bodies[path] = new string(buffer);
                    lock (_hits) _hits[path] = Hits(path) + 1;
                    var response = _handler(path);
                    if (response.Delay > TimeSpan.Zero) await Task.Delay(response.Delay).ConfigureAwait(false);
                    var head = $"HTTP/1.1 {response.Status} X\r\nContent-Type: {response.ContentType}\r\nContent-Length: {response.Body.Length}\r\nConnection: close\r\n\r\n";
                    var bytes = Encoding.ASCII.GetBytes(head);
                    await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    await stream.WriteAsync(response.Body, 0, response.Body.Length).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }

        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
            _stop.Cancel();
            _listener.Stop();
            _stop.Dispose();
        }
    }
}
