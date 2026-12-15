using System;
using System.Globalization;

namespace Guiro
{
    /// <summary>When a test runner records the video of a test.</summary>
    public enum VideoMode
    {
        /// <summary>No video (the default).</summary>
        Off,

        /// <summary>Every test leaves a video.</summary>
        On,

        /// <summary>Every test is recorded; the video is kept only if the test fails.</summary>
        RetainOnFailure,
    }

    /// <summary>The <c>video</c> setting of the test runners: <c>off</c>, <c>on</c> or <c>retain-on-failure</c>.</summary>
    public static class VideoSettings
    {
        /// <summary>The environment variable that sets the mode.</summary>
        public const string EnvironmentVariable = "GUIRO_VIDEO";

        /// <summary>The mode <c>GUIRO_VIDEO</c> names; <see cref="VideoMode.Off"/> when it is not set.</summary>
        public static VideoMode FromEnvironment() => Parse(Settings.Env(EnvironmentVariable), EnvironmentVariable);

        /// <summary>Reads <c>off</c>, <c>on</c> or <c>retain-on-failure</c> (any case); null or empty is <c>off</c>.
        /// Anything else is a <see cref="UsageException"/>.</summary>
        public static VideoMode Parse(string? value, string source = "video")
        {
            switch ((value ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "":
                case "off":
                    return VideoMode.Off;
                case "on":
                    return VideoMode.On;
                case "retain-on-failure":
                    return VideoMode.RetainOnFailure;
                default:
                    throw new UsageException($"{source}={value} is not a video mode", "use off, on or retain-on-failure");
            }
        }

        /// <summary>The setting's spelling: <c>off</c>, <c>on</c>, <c>retain-on-failure</c>.</summary>
        public static string Name(VideoMode mode) => mode switch
        {
            VideoMode.On => "on",
            VideoMode.RetainOnFailure => "retain-on-failure",
            _ => "off",
        };
    }
}
