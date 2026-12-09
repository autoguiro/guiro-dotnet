using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Hangui.DownloadProbe
{
    /// <summary>
    /// A process of its own for the §11.6 tests (contracts.md §11.5): each run has its own environment, stderr and
    /// "announce once per process" state, and two runs at once test the download lock.
    ///
    ///   Hangui.DownloadProbe ensure [--sha HEX]
    ///   Hangui.DownloadProbe start  [--sha HEX] --fixture FILE
    ///
    /// --sha replaces the checksum table compiled into the package (the language's means, not an environment
    /// variable) with one entry for this platform. Prints the binary path (ensure) or the server version (start) on
    /// stdout; on a hangui error prints "error: CODE" and exits 3.
    /// </summary>
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            var mode = args.Length > 0 ? args[0] : "ensure";
            string? fixture = null;
            for (var i = 1; i < args.Length - 1; i++)
            {
                if (args[i] == "--sha")
                {
                    BinaryResolver.ChecksumsOverride = new Dictionary<string, string> { [BinaryResolver.Platform()] = args[i + 1] };
                }
                if (args[i] == "--fixture") fixture = args[i + 1];
            }
            try
            {
                if (mode == "start")
                {
                    await using var client = await HanguiClient.StartAsync(new HanguiOptions { Port = 0, Fixture = fixture });
                    Console.WriteLine(client.Health.Version);
                }
                else
                {
                    Console.WriteLine(await HanguiClient.EnsureBinaryAsync());
                }
                return 0;
            }
            catch (HanguiException e)
            {
                Console.WriteLine("error: " + e.Code);
                Console.Error.WriteLine(e.Message);
                return 3;
            }
        }
    }
}
