using System;
using System.IO;
using Hangui;

namespace Examples
{
    /// <summary>
    /// The examples run in CI without a desktop, against hangui's recorded sample application
    /// (<c>hangui serve --fixture sample-app.json</c> from the conformance suite). In a real test suite drop
    /// <see cref="HanguiOptions.Fixture"/> and launch the application instead.
    /// </summary>
    internal static class SampleApp
    {
        internal static HanguiOptions Options()
        {
            var fixture = Environment.GetEnvironmentVariable("HANGUI_FIXTURE");
            if (string.IsNullOrEmpty(fixture))
            {
                var root = AppContext.BaseDirectory;
                while (root != null && !File.Exists(Path.Combine(root, "HANGUI_VERSION"))) root = Path.GetDirectoryName(root);
                if (root == null) throw new InvalidOperationException("set HANGUI_FIXTURE to fixtures/sample-app.json of the conformance suite");
                var version = File.ReadAllText(Path.Combine(root, "HANGUI_VERSION")).Trim();
                fixture = Path.Combine(root, ".hangui", $"hangui-conformance-{version}", "fixtures", "sample-app.json");
                var binary = Path.Combine(root, ".hangui", Environment.OSVersion.Platform == PlatformID.Win32NT ? "hangui.exe" : "hangui");
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HANGUI_BIN")) && File.Exists(binary))
                {
                    return new HanguiOptions { Port = 0, Fixture = fixture, Binary = binary };
                }
            }
            // Port 0: a server of its own on a free port, so examples and tests can run side by side.
            return new HanguiOptions { Port = 0, Fixture = fixture };
        }
    }
}
