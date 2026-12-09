using System;
using System.IO;
using System.Runtime.InteropServices;
using Hangui.Xunit;

namespace Hangui.Tests
{
    /// <summary>
    /// Where the hangui binary and the conformance suite of the release named by HANGUI_VERSION are
    /// (contracts.md §11.5): HANGUI_BIN and HANGUI_CONFORMANCE_DIR, otherwise <c>.hangui/</c> in the repository, as
    /// <c>scripts/fetch-hangui.sh</c> leaves them.
    /// </summary>
    internal static class TestEnv
    {
        internal static readonly string RepoRoot = FindRoot();

        internal static string Version => File.ReadAllText(Path.Combine(RepoRoot, "HANGUI_VERSION")).Trim();

        internal static string Exe => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "hangui.exe" : "hangui";

        internal static string Binary
        {
            get
            {
                var path = Environment.GetEnvironmentVariable("HANGUI_BIN");
                if (string.IsNullOrEmpty(path)) path = Path.Combine(RepoRoot, ".hangui", Exe);
                if (!File.Exists(path))
                {
                    throw new InvalidOperationException(
                        $"no hangui binary at {path}: run scripts/fetch-hangui.sh (or .ps1), or set HANGUI_BIN");
                }
                return path!;
            }
        }

        internal static string ConformanceDir
        {
            get
            {
                var dir = Environment.GetEnvironmentVariable("HANGUI_CONFORMANCE_DIR");
                if (string.IsNullOrEmpty(dir)) dir = Path.Combine(RepoRoot, ".hangui", $"hangui-conformance-{Version}");
                if (!File.Exists(Path.Combine(dir, "cases.json")))
                {
                    throw new InvalidOperationException(
                        $"no conformance suite at {dir}: run scripts/fetch-hangui.sh (or .ps1), or set HANGUI_CONFORMANCE_DIR");
                }
                return dir!;
            }
        }

        internal static string Fixture => Path.Combine(ConformanceDir, "fixtures", "sample-app.json");

        internal static HanguiOptions FixtureOptions() => new HanguiOptions { Port = 0, Binary = Binary, Fixture = Fixture };

        private static string FindRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "HANGUI_VERSION"))) return dir.FullName;
            }
            throw new InvalidOperationException("HANGUI_VERSION not found above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>A server of its own on a free port, answering from the conformance fixture.</summary>
    public sealed class SampleServer : HanguiFixture
    {
        /// <inheritdoc />
        protected override HanguiOptions CreateOptions() => TestEnv.FixtureOptions();
    }
}
