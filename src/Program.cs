using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace OniProbe
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            OniPatcher.EnsurePatched();
            AssemblyLoadContext.Default.Resolving += Resolve;
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
            {
                try { return Resolve(AssemblyLoadContext.Default, new AssemblyName(e.Name)); }
                catch { return null; }
            };

            try
            {
                Probe.Run(args);
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("==== FATAL ====");
                Console.Error.WriteLine(ex);
                return 1;
            }
        }

        private static Assembly Resolve(AssemblyLoadContext ctx, AssemblyName name)
        {
            var n = name.Name;
            if (n.StartsWith("System", StringComparison.Ordinal) || n == "mscorlib" || n == "netstandard" ||
                n.StartsWith("Mono.", StringComparison.Ordinal))
            {
                return null;
            }
            var p = Path.Combine(OniPatcher.OutputRoot, n + ".dll");
            if (!File.Exists(p)) p = Path.Combine(OniPatcher.ManagedDir, n + ".dll");
            if (!File.Exists(p)) return null;
            try
            {
                return ctx.LoadFromAssemblyPath(p);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[resolve] {n} failed: {e.Message}");
                return null;
            }
        }
    }
}
