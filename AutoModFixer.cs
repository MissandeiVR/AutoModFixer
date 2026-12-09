using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace AutoModFixer
{
    public static class Patcher
    {
        private static readonly ManualLogSource Log = Logger.CreateLogSource("AutoModFixer");
        private static readonly string PatcherDir = Path.GetDirectoryName(typeof(Patcher).Assembly.Location);
        private static readonly string ScanFile = Path.Combine(PatcherDir, "scan.json");
        private static readonly string GameMethodsFile = Path.Combine(PatcherDir, "game_methods.json");
        private static readonly string FixesFile = Path.Combine(PatcherDir, "fixes.json");
        private static readonly string PythonScript = Path.Combine(PatcherDir, "automodfixer.py");

        private static Dictionary<string, string> _fixes = new Dictionary<string, string>();
        private static readonly HashSet<string> _patchedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static IEnumerable<string> TargetDLLs => Enumerable.Empty<string>();

        public static void Initialize()
        {
            try
            {
                ExportPluginReferences();
                ExportGameMethods();
                TryRunPythonMatcher();
                LoadFixes();

                // Hook Assembly.LoadFrom and Assembly.LoadFile so every plugin .dll gets patched in memory right before BepInEx loads it
                var harmony = new Harmony("com.snugglebunny.automodfixer");
                var loadFrom = typeof(Assembly).GetMethod(nameof(Assembly.LoadFrom), new[] { typeof(string) });
                var prefixFrom = typeof(Patcher).GetMethod(nameof(OnAssemblyLoadFrom), BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(loadFrom, prefix: new HarmonyMethod(prefixFrom));

                var loadFile = typeof(Assembly).GetMethod(nameof(Assembly.LoadFile), new[] { typeof(string) });
                var prefixFile = typeof(Patcher).GetMethod(nameof(OnAssemblyLoadFile), BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(loadFile, prefix: new HarmonyMethod(prefixFile));

                Log.LogInfo($"Ready with {_fixes.Count} active fix rule(s).");
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Bridge initialization warning: {ex.Message}");
            }
        }

        public static void Patch(AssemblyDefinition assembly) { }

        private static bool OnAssemblyLoadFile(string path, ref Assembly __result)
        {
            return OnAssemblyLoadFrom(path, ref __result);
        }

        private static bool OnAssemblyLoadFrom(string assemblyFile, ref Assembly __result)
        {
            if (string.IsNullOrEmpty(assemblyFile) || !assemblyFile.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                return true;

            if (!assemblyFile.StartsWith(Paths.PluginPath, StringComparison.OrdinalIgnoreCase))
                return true;

            if (_patchedPaths.Contains(assemblyFile))
                return true;

            try
            {
                _patchedPaths.Add(assemblyFile);

                var resolver = new DefaultAssemblyResolver();
                resolver.AddSearchDirectory(Paths.BepInExAssemblyDirectory);
                resolver.AddSearchDirectory(Paths.ManagedPath);
                resolver.AddSearchDirectory(Paths.PluginPath);

                using var asm = AssemblyDefinition.ReadAssembly(assemblyFile, new ReaderParameters { AssemblyResolver = resolver });
                bool modified = ApplyFixesToAssembly(asm);

                if (modified)
                {
                    using var ms = new MemoryStream();
                    asm.Write(ms);
                    __result = Assembly.Load(ms.ToArray());
                    Log.LogInfo($"Successfully patched & loaded {Path.GetFileName(assemblyFile)} in memory!");
                    return false; // Skip original disk load; use our patched in-memory assembly
                }
            }
            catch (Exception ex)
            {
                Log.LogWarning($"Could not auto-patch {Path.GetFileName(assemblyFile)} (skipping cleanly): {ex.Message}");
            }

            return true;
        }

        private static bool ApplyFixesToAssembly(AssemblyDefinition assembly)
        {
            bool modified = false;

            foreach (var module in assembly.Modules)
            {
                // 1. Strip unused MelonMod subclasses if MelonLoader isn't installed so GetTypes() never throws
                bool hasMelonLoader = AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "MelonLoader");
                if (!hasMelonLoader)
                {
                    var melonTypes = module.Types
                        .Where(t => t.BaseType != null && t.BaseType.FullName.Contains("MelonLoader"))
                        .ToList();

                    foreach (var mt in melonTypes)
                    {
                        module.Types.Remove(mt);
                        modified = true;
                        Log.LogInfo($"Stripped unused MelonLoader type '{mt.Name}' in {assembly.Name.Name}");
                    }
                }

                if (_fixes.Count == 0) continue;

                // 2. Patch string literals & [HarmonyPatch(..., "MethodName")] attributes (including nested classes)
                foreach (var type in module.GetTypes())
                {
                    foreach (var attr in type.CustomAttributes)
                    {
                        for (int i = 0; i < attr.ConstructorArguments.Count; i++)
                        {
                            if (attr.ConstructorArguments[i].Value is string argStr && _fixes.TryGetValue(argStr, out var newArg))
                            {
                                attr.ConstructorArguments[i] = new CustomAttributeArgument(attr.ConstructorArguments[i].Type, newArg);
                                modified = true;
                                Log.LogInfo($"Patched attribute '{argStr}' -> '{newArg}' on {type.Name}");
                            }
                        }
                    }

                    foreach (var method in type.Methods.Where(m => m.HasBody))
                    {
                        foreach (var instr in method.Body.Instructions)
                        {
                            if (instr.OpCode == OpCodes.Ldstr && instr.Operand is string s && _fixes.TryGetValue(s, out var replacement))
                            {
                                instr.Operand = replacement;
                                modified = true;
                                Log.LogInfo($"Patched string '{s}' -> '{replacement}' in {assembly.Name.Name}");
                            }
                        }
                    }
                }
            }

            return modified;
        }

        private static void ExportPluginReferences()
        {
            var entries = new List<string>();
            if (!Directory.Exists(Paths.PluginPath)) return;

            foreach (var dll in Directory.GetFiles(Paths.PluginPath, "*.dll", SearchOption.AllDirectories))
            {
                try
                {
                    using var asm = AssemblyDefinition.ReadAssembly(dll);
                    var modName = Path.GetFileName(dll);
                    var refs = asm.MainModule.GetMemberReferences()
                        .Select(r => $"\"{Escape(r.FullName)}\"")
                        .Distinct();

                    entries.Add($"  \"{Escape(modName)}\": [{string.Join(", ", refs)}]");
                }
                catch { }
            }

            File.WriteAllText(ScanFile, "{\n" + string.Join(",\n", entries) + "\n}");
        }

        private static void ExportGameMethods()
        {
            string managedDir = Paths.ManagedPath;
            string assemblyCSharp = Path.Combine(managedDir, "Assembly-CSharp.dll");
            if (!File.Exists(assemblyCSharp)) return;

            using var gameAsm = AssemblyDefinition.ReadAssembly(assemblyCSharp);
            var entries = new List<string>();

            foreach (var type in gameAsm.MainModule.Types.Where(t => t.IsPublic || t.Methods.Count > 0))
            {
                var methods = type.Methods.Select(m => $"\"{Escape(m.Name)}\"").Distinct().ToList();
                if (methods.Count > 0)
                    entries.Add($"  \"{Escape(type.FullName)}\": [{string.Join(", ", methods)}]");
            }

            File.WriteAllText(GameMethodsFile, "{\n" + string.Join(",\n", entries) + "\n}");
        }

        private static void TryRunPythonMatcher()
        {
            if (!File.Exists(PythonScript)) return;
            try
            {
                string pythonExe = File.Exists(@"Z:\run\host\usr\bin\python3")
                    ? @"Z:\run\host\usr\bin\python3"
                    : (File.Exists(@"Z:\usr\bin\python3") ? @"Z:\usr\bin\python3" : "python");

                var psi = new ProcessStartInfo
                {
                    FileName = pythonExe,
                    Arguments = $"\"{PythonScript}\" \"{ScanFile}\" \"{GameMethodsFile}\" \"{FixesFile}\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using var proc = Process.Start(psi);
                proc?.WaitForExit(5000);
            }
            catch { }
        }

        private static void LoadFixes()
        {
            if (!File.Exists(FixesFile)) return;
            string json = File.ReadAllText(FixesFile);
            foreach (Match m in Regex.Matches(json, "\"([^\"]+)\"\\s*:\\s*\"([^\"]+)\""))
            {
                _fixes[m.Groups[1].Value] = m.Groups[2].Value;
            }
        }

        private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
