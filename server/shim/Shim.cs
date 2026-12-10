// DedicatedServer.EOE1700Compat - resolver shim (server only), v0.6.0
// Co-op 0.1.8's server orders the modules itself: Coop, Bannerlord.Harmony, Europe1700, DedicatedServer.Windows,
// then the other DedicatedServer.* modules. Bannerlord.EOEPatches (Europe1700) creates a Harmony instance while its
// SubModule object is constructed, but on the server 0Harmony is only resolvable from Coop's server bin, and the
// resolver for that (DedicatedServer.EOE1700Compat's static constructor) now runs AFTER Europe1700. The engine then
// reports "Europe1700 could not be loaded correctly" and stops (exit code 5, 10.12.2026 03:47 log).
// This tiny submodule is listed FIRST in the server copy of Europe1700's SubModule.xml and installs the same resolver.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using TaleWorlds.MountAndBlade;

namespace EOE1700ServerShim
{
    public class ResolverSubModule : MBSubModuleBase
    {
        private static string _coopBin;

        static ResolverSubModule()
        {
            try
            {
                string own = Path.GetDirectoryName(typeof(ResolverSubModule).Assembly.Location); // .../Modules/Europe1700/bin/Win64_Shipping_Server
                _coopBin = Path.GetFullPath(Path.Combine(own, "..", "..", "..", "Coop", "bin", "Win64_Shipping_Server"));
                AppDomain.CurrentDomain.AssemblyResolve += Resolve;
                Console.WriteLine("[EOE1700Compat] shim: assembly resolver installed before Europe1700 -> " + _coopBin + (Directory.Exists(_coopBin) ? "" : "  (FOLDER NOT FOUND)"));
            }
            catch (Exception e) { Console.WriteLine("[EOE1700Compat] shim: ERROR installing resolver: " + e); }
        }

        private static Assembly Resolve(object sender, ResolveEventArgs args)
        {
            try
            {
                string name = new AssemblyName(args.Name).Name;
                Assembly loaded = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name);
                if (loaded != null) return loaded;
                string file = Path.Combine(_coopBin, name + ".dll");
                if (!File.Exists(file)) return null;
                Console.WriteLine("[EOE1700Compat] shim: resolving " + name + " from Coop bin");
                return Assembly.LoadFrom(file);
            }
            catch (Exception e) { Console.WriteLine("[EOE1700Compat] shim: resolver failed for " + args.Name + ": " + e.Message); return null; }
        }
    }
}
