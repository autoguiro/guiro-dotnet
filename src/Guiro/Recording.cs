using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Guiro
{
    /// <summary>The answer of <c>POST /v1/record/start</c>.</summary>
    internal sealed class RecordStarted
    {
        [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
        [JsonPropertyName("width")] public int Width { get; set; }
        [JsonPropertyName("height")] public int Height { get; set; }
        [JsonPropertyName("fps")] public int Fps { get; set; }
    }

    /// <summary>
    /// A running recording, started by <see cref="GuiroClient.StartRecordingAsync"/>. One recording runs per server.
    /// End it with <see cref="StopAsync"/> or <see cref="StopBytesAsync"/>; disposing a recording that is still running
    /// ends it without keeping the video, so <c>await using</c> frees the server's one recording slot even when the test
    /// fails early.
    /// </summary>
    /// <example>
    /// <code>
    /// await using var recording = await app.StartRecordingAsync();
    /// await app.Locator("button[name=\"Scan\"]").InvokeAsync();
    /// var path = await recording.StopAsync("TestResults/scan.mp4");
    /// </code>
    /// </example>
    public sealed class Recording : IAsyncDisposable
    {
        /// <summary>How long a stop waits for the server to end the encoder and send the file.</summary>
        internal static readonly TimeSpan StopWait = TimeSpan.FromSeconds(60);

        private readonly GuiroClient _client;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private bool _stopped;
        private string? _path;

        internal Recording(GuiroClient client, RecordStarted started)
        {
            _client = client;
            Id = started.Id;
            Width = started.Width;
            Height = started.Height;
            Fps = started.Fps;
        }

        /// <summary>The server's id of the recording (<c>r1</c>, <c>r2</c>, …).</summary>
        public string Id { get; }

        /// <summary>Width of the video in pixels.</summary>
        public int Width { get; }

        /// <summary>Height of the video in pixels.</summary>
        public int Height { get; }

        /// <summary>Frame rate of the video.</summary>
        public int Fps { get; }

        /// <summary>Whether the recording has ended (stopped, or discarded by <see cref="DisposeAsync"/>).</summary>
        public bool Stopped => _stopped;

        /// <summary>After the stop: frames written.</summary>
        public int Frames { get; private set; }

        /// <summary>After the stop: frames the encoder dropped because it was too slow.</summary>
        public int Dropped { get; private set; }

        /// <summary>After the stop: the length of the video.</summary>
        public TimeSpan Duration { get; private set; }

        /// <summary>After the stop: whether <c>maxDuration</c> ended the recording by itself.</summary>
        public bool Truncated { get; private set; }

        /// <summary>
        /// Ends the recording and writes the MP4 to <paramref name="path"/> on this machine, creating its directories;
        /// without a path the file is <c>guiro-&lt;id&gt;.mp4</c> in the temporary directory. Returns the full path.
        /// Calling it again on a recording that was stopped to a file returns that path, so it can be both called and
        /// deferred.
        /// </summary>
        public async Task<string> StopAsync(string? path = null, CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_stopped)
                {
                    return _path ?? throw new UsageException($"recording {Id} is already over and its video was not kept",
                        "call StopAsync once, before StopBytesAsync or DisposeAsync");
                }
                var video = await FinishAsync(cancellationToken).ConfigureAwait(false);
                var full = Path.GetFullPath(path ?? Path.Combine(Path.GetTempPath(), "guiro-" + Id + ".mp4"));
                try
                {
                    var dir = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(full, video);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    throw new InternalException($"cannot write the video to {full}: {e.Message}", null, null, e);
                }
                _path = full;
                return full;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Ends the recording and returns the MP4.</summary>
        public async Task<byte[]> StopBytesAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_stopped) throw new UsageException($"recording {Id} is already over", "call StopAsync or StopBytesAsync once");
                return await FinishAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>Ends the recording without keeping the video; nothing happens once it is over. Errors of a
        /// server that is already gone are ignored.</summary>
        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_stopped) return;
                await FinishAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (GuiroException)
            {
                // the server (or the recording) is gone; there is nothing left to free
                _stopped = true;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<byte[]> FinishAsync(CancellationToken ct)
        {
            var (video, headers) = await _client.StopRecordingAsync(Id, ct).ConfigureAwait(false);
            _stopped = true;
            Frames = HeaderInt(headers, "X-Guiro-Frames");
            Dropped = HeaderInt(headers, "X-Guiro-Dropped");
            Duration = TimeSpan.FromMilliseconds(HeaderInt(headers, "X-Guiro-Duration-Ms"));
            Truncated = headers.TryGetValue("X-Guiro-Truncated", out var t) && t == "true";
            return video;
        }

        private static int HeaderInt(IReadOnlyDictionary<string, string> headers, string name) =>
            headers.TryGetValue(name, out var v) && int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

        /// <inheritdoc />
        public override string ToString() =>
            $"recording {Id} ({Width.ToString(CultureInfo.InvariantCulture)}x{Height.ToString(CultureInfo.InvariantCulture)} at {Fps.ToString(CultureInfo.InvariantCulture)} fps"
            + (_stopped ? ", over)" : ")");
    }
}
