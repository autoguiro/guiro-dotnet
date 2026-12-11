using System;
using System.IO;
using System.Runtime.InteropServices;
using Guiro.Xunit;

namespace Guiro.Tests
{
    /// <summary>
    /// Where the guiro binary and the conformance suite of the release named by GUIRO_VERSION are
    /// (contracts.md §11.5): GUIRO_BIN and GUIRO_CONFORMANCE_DIR, otherwise <c>.guiro/</c> in the repository, as
    /// <c>scripts/fetch-guiro.sh</c> leaves them.
    /// </summary>
    internal static class TestEnv
    {
        internal static readonly string RepoRoot = FindRoot();

        internal static string Version => File.ReadAllText(Path.Combine(RepoRoot, "GUIRO_VERSION")).Trim();

        internal static string Exe => RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "guiro.exe" : "guiro";

        internal static string Binary
        {
            get
            {
                var path = Environment.GetEnvironmentVariable("GUIRO_BIN");
                if (string.IsNullOrEmpty(path)) path = Path.Combine(RepoRoot, ".guiro", Exe);
                if (!File.Exists(path))
                {
                    throw new InvalidOperationException(
                        $"no guiro binary at {path}: run scripts/fetch-guiro.sh, or set GUIRO_BIN");
                }
                return path!;
            }
        }

        internal static string ConformanceDir
        {
            get
            {
                var dir = Environment.GetEnvironmentVariable("GUIRO_CONFORMANCE_DIR");
                if (string.IsNullOrEmpty(dir)) dir = Path.Combine(RepoRoot, ".guiro", $"guiro-conformance-{Version}");
                if (!File.Exists(Path.Combine(dir, "cases.json")))
                {
                    throw new InvalidOperationException(
                        $"no conformance suite at {dir}: run scripts/fetch-guiro.sh, or set GUIRO_CONFORMANCE_DIR");
                }
                return dir!;
            }
        }

        internal static string Fixture => Path.Combine(ConformanceDir, "fixtures", "sample-app.json");

        internal static GuiroOptions FixtureOptions() => new GuiroOptions { Port = 0, Binary = Binary, Fixture = Fixture };

        private static string FindRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "GUIRO_VERSION"))) return dir.FullName;
            }
            throw new InvalidOperationException("GUIRO_VERSION not found above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>A server of its own on a free port, answering from the conformance fixture.</summary>
    public sealed class SampleServer : GuiroFixture
    {
        /// <inheritdoc />
        protected override GuiroOptions CreateOptions() => TestEnv.FixtureOptions();
    }
}
