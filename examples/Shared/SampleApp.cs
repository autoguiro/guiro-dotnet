using System;
using System.IO;
using Guiro;

namespace Examples
{
    /// <summary>
    /// The examples run in CI without a desktop, against guiro's recorded sample application
    /// (<c>guiro serve --fixture sample-app.json</c> from the conformance suite). In a real test suite drop
    /// <see cref="GuiroOptions.Fixture"/> and launch the application instead.
    /// </summary>
    internal static class SampleApp
    {
        internal static GuiroOptions Options()
        {
            var fixture = Environment.GetEnvironmentVariable("GUIRO_FIXTURE");
            if (string.IsNullOrEmpty(fixture))
            {
                var root = AppContext.BaseDirectory;
                while (root != null && !File.Exists(Path.Combine(root, "GUIRO_VERSION"))) root = Path.GetDirectoryName(root);
                if (root == null) throw new InvalidOperationException("set GUIRO_FIXTURE to fixtures/sample-app.json of the conformance suite");
                var version = File.ReadAllText(Path.Combine(root, "GUIRO_VERSION")).Trim();
                fixture = Path.Combine(root, ".guiro", $"guiro-conformance-{version}", "fixtures", "sample-app.json");
                var binary = Path.Combine(root, ".guiro", Environment.OSVersion.Platform == PlatformID.Win32NT ? "guiro.exe" : "guiro");
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GUIRO_BIN")) && File.Exists(binary))
                {
                    return new GuiroOptions { Port = 0, Fixture = fixture, Binary = binary };
                }
            }
            // Port 0: a server of its own on a free port, so examples and tests can run side by side.
            return new GuiroOptions { Port = 0, Fixture = fixture };
        }
    }
}
