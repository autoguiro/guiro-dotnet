using System.Diagnostics;
using System.Text;

namespace Hangui
{
    internal static class Compat
    {
        /// <summary><c>ProcessStartInfo.ArgumentList.Add</c>, which netstandard2.0 lacks: there the argument is quoted
        /// into <c>Arguments</c> by the rules of <c>CommandLineToArgvW</c>, which .NET also uses on Unix.</summary>
        internal static void ArgumentList_Add(this ProcessStartInfo psi, string arg)
        {
#if NET8_0_OR_GREATER
            psi.ArgumentList.Add(arg);
#else
            var sb = new StringBuilder(psi.Arguments);
            if (sb.Length > 0) sb.Append(' ');
            Quote(sb, arg);
            psi.Arguments = sb.ToString();
#endif
        }

        internal static void Quote(StringBuilder sb, string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
            {
                sb.Append(arg);
                return;
            }
            sb.Append('"');
            var backslashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') sb.Append('\\', backslashes * 2 + 1);
                else sb.Append('\\', backslashes);
                backslashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
        }

        internal static int CurrentPid()
        {
#if NET8_0_OR_GREATER
            return System.Environment.ProcessId;
#else
            using var p = Process.GetCurrentProcess();
            return p.Id;
#endif
        }
    }
}
