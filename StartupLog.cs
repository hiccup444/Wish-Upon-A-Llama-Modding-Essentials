using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using Mono.Cecil;
using BepInEx.Configuration;
using HarmonyLib;

[assembly: AssemblyCompany("Sniccup")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Sniccup
{
    public static class StartupLog
    {
        public static IEnumerable<string> TargetDLLs { get { yield break; } }
        public static void Patch(AssemblyDefinition assembly) { }

        // Mono drops digits on save
        static void PreservePrecision(ConfigEntryBase __instance, ref string __result)
        {
            var entry = __instance as ConfigEntry<float>;
            if (entry == null)
            {
                var precise = __instance as ConfigEntry<double>;
                double roundTrip;
                if (precise != null && double.TryParse(__result, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out roundTrip) && roundTrip != precise.Value)
                    __result = precise.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                return;
            }
            float saved;
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            if (float.TryParse(__result, System.Globalization.NumberStyles.Float, invariant, out saved) && saved != entry.Value)
                __result = entry.Value.ToString("R", invariant);
        }

        // loader calls this before any plugin Awake
        public static void Initialize()
        {
            var listener = new StartupListener();
            Logger.Listeners.Add(listener);
            AppDomain.CurrentDomain.SetData("sniccup.llama.startup", new Func<KeyValuePair<string, string>[]>(listener.Take));
            // Bind can trigger a save
            try
            {
                new Harmony("sniccup.llama.precision").Patch(AccessTools.Method(typeof(ConfigEntryBase), "GetSerializedValue"),
                    postfix: new HarmonyMethod(typeof(StartupLog), "PreservePrecision"));
            }
            catch (Exception e) { Logger.CreateLogSource("Modding Essentials").LogError(e); }
        }

        sealed class StartupListener : ILogListener
        {
            const int maxIssues = 512; // cap unique errors per launch
            readonly List<KeyValuePair<string, string>> messages = new List<KeyValuePair<string, string>>();
            bool finished;

            public void LogEvent(object sender, LogEventArgs args)
            {
                try
                {
                    string source = args.Source.SourceName;
                    if (source == "BepInEx" && args.Data as string == "Chainloader startup complete")
                    {
                        Dispose();
                        return;
                    }
                    if ((args.Level & (LogLevel.Error | LogLevel.Fatal)) == 0 || source == "Unity Log") return;
                    string text = Convert.ToString(args.Data).Trim();
                    var issue = new KeyValuePair<string, string>(source, text);
                    lock (messages)
                    {
                        if (!finished && messages.Count < maxIssues && !messages.Contains(issue)) messages.Add(issue);
                    }
                }
                catch (Exception) { } // broken ToString on a logged object
            }

            public KeyValuePair<string, string>[] Take()
            {
                Dispose();
                Logger.Listeners.Remove(this);
                lock (messages) return messages.ToArray();
            }

            public void Dispose()
            {
                lock (messages) finished = true;
            }
        }
    }
}
