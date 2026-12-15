using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Guiro
{
    /// <summary>Screenshot and text tree of a failed test (contracts.md §11.5).</summary>
    public static class Artifacts
    {
        /// <summary>The directory for test artifacts: <c>GUIRO_ARTIFACTS_DIR</c>, otherwise
        /// <c>TestResults/guiro</c> under the current directory.</summary>
        public static string DefaultDirectory =>
            Settings.Env("GUIRO_ARTIFACTS_DIR") ?? Path.Combine(Directory.GetCurrentDirectory(), "TestResults", "guiro");

        /// <summary>Turns a test name into a file name.</summary>
        public static string FileName(string name)
        {
            var invalid = new HashSet<char>(Path.GetInvalidFileNameChars()) { ' ', '(', ')', '"', '\'' };
            var sb = new StringBuilder(name.Length);
            foreach (var c in name) sb.Append(invalid.Contains(c) ? '_' : c);
            var s = sb.ToString().Trim('_', '.');
            if (s.Length > 120) s = s.Substring(0, 120);
            return s.Length == 0 ? "test" : s;
        }

        /// <summary>The path of the artifact <paramref name="name"/> + <paramref name="extension"/> (<c>.mp4</c>,
        /// <c>.png</c>) in <paramref name="directory"/>, with the same file name the other artifacts of the test get.</summary>
        public static string PathFor(string directory, string name, string extension) =>
            Path.Combine(directory, FileName(name) + extension);

        /// <summary>Saves <c>&lt;name&gt;.png</c> and <c>&lt;name&gt;.tree.txt</c> of <paramref name="selector"/>; what
        /// could not be taken is written into the text file. Returns the files written.</summary>
        public static async Task<IReadOnlyList<string>> SaveAsync(GuiroClient client, string selector, string directory, string name,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(directory);
            var stem = Path.Combine(directory, FileName(name));
            var written = new List<string>();
            var notes = new StringBuilder();
            notes.Append("# selector: ").Append(selector).Append('\n');
            // An application node often has no bounds of its own: then its first window.
            foreach (var target in new[] { selector, selector + " > window:nth(1)" })
            {
                try
                {
                    var png = await client.ScreenshotAsync(target, timeout: TimeSpan.FromSeconds(2), marks: client.Supports("marks"),
                            cancellationToken: cancellationToken)
                        .ConfigureAwait(false);
                    File.WriteAllBytes(stem + ".png", png);
                    written.Add(stem + ".png");
                    if (target != selector) notes.Append("# screenshot: ").Append(target).Append('\n');
                    break;
                }
                catch (GuiroException e)
                {
                    notes.Append("# no screenshot of ").Append(target).Append(": ").Append(FirstLine(e.Message)).Append('\n');
                }
            }
            string tree;
            try
            {
                tree = await client.TreeTextAsync(selector, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (GuiroException e)
            {
                notes.Append("# no tree of the selector: ").Append(FirstLine(e.Message)).Append('\n');
                try
                {
                    tree = await client.TreeTextAsync(null, depth: 6, cancellationToken: cancellationToken).ConfigureAwait(false);
                    notes.Append("# all applications, depth 6:\n");
                }
                catch (GuiroException e2)
                {
                    tree = string.Empty;
                    notes.Append("# no tree: ").Append(FirstLine(e2.Message)).Append('\n');
                }
            }
            File.WriteAllText(stem + ".tree.txt", notes + tree, new UTF8Encoding(false));
            written.Add(stem + ".tree.txt");
            return written;
        }

        private static string FirstLine(string s) => s.Split('\n').FirstOrDefault() ?? s;
    }
}
