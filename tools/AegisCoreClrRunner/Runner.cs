using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;

namespace AegisCoreClrRunner
{
    internal sealed class CollectiblePluginLoadContext : AssemblyLoadContext
    {
        public CollectiblePluginLoadContext(string name)
            : base(name, isCollectible: true)
        {
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            // Delegate Barotrauma, MonoGame, Farseer, Harmony, and BCL assemblies to Default ALC
            // (exact mirror of Barotrauma's PluginLoadContext behavior).
            return null;
        }
    }

    public static class Runner
    {
        private const int DefaultMinSelfTests = 38;
        private const int MaxUnloadGcPasses = 10;

        public static int RunFromNative(IntPtr modePtr, IntPtr pluginDllPtr, IntPtr repoRootPtr, IntPtr baroDirPtr)
        {
            string mode = (Marshal.PtrToStringUTF8(modePtr) ?? "client").Trim().ToLowerInvariant();
            string pluginDll = Marshal.PtrToStringUTF8(pluginDllPtr) ?? string.Empty;
            string repoRoot = Marshal.PtrToStringUTF8(repoRootPtr) ?? string.Empty;
            string baroDir = Marshal.PtrToStringUTF8(baroDirPtr) ?? string.Empty;

            Console.WriteLine($"[CoreCLR] Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture}) | Mode: {mode}");

            try
            {
                if (!string.IsNullOrEmpty(baroDir) && Directory.Exists(baroDir))
                {
                    Directory.SetCurrentDirectory(baroDir);
                }

                if (mode == "smoke")
                {
                    return RunSmokeTest(repoRoot);
                }

                if (mode != "client" && mode != "server")
                {
                    Console.Error.WriteLine($"[CoreCLR] ERROR: Unsupported mode '{mode}' (expected client, server, or smoke).");
                    return 2;
                }

                if (!File.Exists(pluginDll))
                {
                    Console.Error.WriteLine($"[CoreCLR] ERROR: Plugin DLL not found: {pluginDll}");
                    return 1;
                }

                int minTests = DefaultMinSelfTests;
                string? minEnv = Environment.GetEnvironmentVariable("AEGIS_MIN_TESTS");
                if (!string.IsNullOrWhiteSpace(minEnv) && int.TryParse(minEnv, out int parsedMin) && parsedMin >= 0)
                {
                    minTests = parsedMin;
                }

                // 1. Load real unpublicized game assemblies into Default ALC
                string hostAsmName = mode == "client" ? "Barotrauma" : "DedicatedServer";
                Assembly hostAsm = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(hostAsmName));
                Assembly coreAsm = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("BarotraumaCore"));
                Console.WriteLine($"[CoreCLR] Loaded real unpublicized host: {hostAsm.GetName().Name} {hostAsm.GetName().Version} + {coreAsm.GetName().Name}");

                // 2. Client-pass real Barotrauma.SubmarineInfo validation (outside collectible ALC)
                if (mode == "client")
                {
                    if (!VerifySubmarineInfo(hostAsm, repoRoot))
                    {
                        return 1;
                    }
                }

                // 3. Load plugin into a collectible AssemblyLoadContext, run JIT + Definitions + SelfTests + Dispose + Unload
                var (alcWeakRef, gateExit) = ExecuteInCollectibleAlc(mode, pluginDll, repoRoot, minTests);
                if (gateExit != 0)
                {
                    return gateExit;
                }

                // 4. Collectible ALC Unload Gate (exact mirror of Barotrauma PluginUnloadVerifier)
                if (!VerifyCollectibleAlcUnloaded(alcWeakRef))
                {
                    return 1;
                }

                Console.WriteLine($"[CoreCLR] PASS: All {mode.ToUpperInvariant()} gates succeeded (0 failures, collectible ALC unloaded cleanly).");
                return 0;
            }
            catch (Exception ex)
            {
                Exception? cur = ex;
                int depth = 0;
                while (cur != null && depth < 6)
                {
                    Console.Error.WriteLine($"[CoreCLR] FATAL[{depth}]: {cur.GetType().FullName}: {cur.Message}");
                    Console.Error.WriteLine(cur.StackTrace);
                    cur = cur.InnerException;
                    depth++;
                }
                return 1;
            }
        }

        private static int RunSmokeTest(string repoRoot)
        {
            Assembly hostAsm = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("Barotrauma"));
            Assembly coreAsm = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName("BarotraumaCore"));
            Console.WriteLine($"[CoreCLR-Smoke] Loaded {hostAsm.GetName().Name} {hostAsm.GetName().Version} + {coreAsm.GetName().Name}");

            if (!VerifySubmarineInfo(hostAsm, repoRoot))
            {
                return 1;
            }

            WeakReference alcRef = CreateAndUnloadEmptyCollectibleAlc();
            if (!VerifyCollectibleAlcUnloaded(alcRef))
            {
                return 1;
            }

            Console.WriteLine("[CoreCLR-Smoke] PASS: Real x86_64 .NET 8 CoreCLR host + Barotrauma.SubmarineInfo + collectible ALC unload verified.");
            return 0;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference CreateAndUnloadEmptyCollectibleAlc()
        {
            var alc = new CollectiblePluginLoadContext("AegisSmokeAlc");
            var wr = new WeakReference(alc, trackResurrection: true);
            alc.Unload();
            return wr;
        }

        private static bool VerifySubmarineInfo(Assembly baroAsm, string repoRoot)
        {
            string subPath = Path.Combine(repoRoot, "mod", "Content", "Submarines", "AegisProvingGround.sub");
            if (!File.Exists(subPath))
            {
                Console.Error.WriteLine($"[SubmarineInfo] ERROR: Tutorial submarine not found: {subPath}");
                return false;
            }

            Type? subInfoType = baroAsm.GetType("Barotrauma.SubmarineInfo", throwOnError: false);
            if (subInfoType == null)
            {
                Console.Error.WriteLine("[SubmarineInfo] ERROR: Could not resolve Barotrauma.SubmarineInfo.");
                return false;
            }

            ConstructorInfo? ctor = subInfoType
                .GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Where(c =>
                {
                    var ps = c.GetParameters();
                    return ps.Length >= 1 && ps[0].ParameterType == typeof(string) && ps.Skip(1).All(p => p.HasDefaultValue);
                })
                .OrderBy(c => c.GetParameters().Length)
                .FirstOrDefault();

            if (ctor == null)
            {
                Console.Error.WriteLine("[SubmarineInfo] ERROR: Could not locate Barotrauma.SubmarineInfo(string, ...) constructor.");
                return false;
            }

            var ctorParams = ctor.GetParameters();
            var args = new object?[ctorParams.Length];
            args[0] = subPath;
            for (int i = 1; i < ctorParams.Length; i++)
            {
                args[i] = ctorParams[i].DefaultValue;
            }

            object subInfo = ctor.Invoke(args);

            bool isCorrupted = Convert.ToBoolean(subInfoType.GetProperty("IsFileCorrupted")?.GetValue(subInfo) ?? true);
            object? subElement = subInfoType.GetProperty("SubmarineElement")?.GetValue(subInfo);
            object? dimsObj = subInfoType.GetProperty("Dimensions")?.GetValue(subInfo);
            object? reqPkgs = subInfoType.GetProperty("RequiredContentPackages")?.GetValue(subInfo);
            string? name = subInfoType.GetProperty("Name")?.GetValue(subInfo)?.ToString();
            string md5Str = "<unavailable>";
            try
            {
                object? md5 = subInfoType.GetProperty("MD5Hash")?.GetValue(subInfo);
                md5Str = md5?.ToString() ?? "<null>";
            }
            catch (Exception ex)
            {
                md5Str = $"<skipped:{ex.GetBaseException().GetType().Name}>";
            }

            int reqCount = 0;
            if (reqPkgs is ICollection col)
            {
                reqCount = col.Count;
            }
            else if (reqPkgs is IEnumerable en)
            {
                foreach (object? _ in en) { reqCount++; }
            }

            string dimsStr = dimsObj?.ToString() ?? "<null>";
            Console.WriteLine(
                $"[SubmarineInfo] Name=\"{name}\" Dimensions={dimsStr} IsFileCorrupted={isCorrupted} " +
                $"SubmarineElement={(subElement != null ? "ok" : "null")} RequiredContentPackages={reqCount} MD5Hash={md5Str}");

            if (isCorrupted || subElement == null || reqCount != 0)
            {
                var openFileMethod = subInfoType
                    .GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                    .FirstOrDefault(m => m.Name == "OpenFile" && m.GetParameters().Length == 2);
                if (openFileMethod != null)
                {
                    object?[] openArgs = new object?[] { subPath, null };
                    try
                    {
                        openFileMethod.Invoke(null, openArgs);
                        if (openArgs[1] is Exception openEx)
                        {
                            Exception? c = openEx;
                            int d = 0;
                            while (c != null && d < 5)
                            {
                                Console.Error.WriteLine($"[SubmarineInfo] OpenFile[{d}]: {c.GetType().FullName}: {c.Message}");
                                Console.Error.WriteLine(c.StackTrace);
                                c = c.InnerException;
                                d++;
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"[SubmarineInfo] OpenFile threw: {ex.GetBaseException()}");
                    }
                }
                Console.Error.WriteLine("[SubmarineInfo] FAIL: SubmarineInfo validation failed.");
                return false;
            }

            // Confirm expected bounding box dimensions (2620 x 978)
            if (dimsObj != null)
            {
                Type dt = dimsObj.GetType();
                float dx = Convert.ToSingle(dt.GetField("X")?.GetValue(dimsObj) ?? dt.GetProperty("X")?.GetValue(dimsObj) ?? 0f);
                float dy = Convert.ToSingle(dt.GetField("Y")?.GetValue(dimsObj) ?? dt.GetProperty("Y")?.GetValue(dimsObj) ?? 0f);
                if (Math.Abs(dx - 2620f) > 4f || Math.Abs(dy - 978f) > 4f)
                {
                    Console.Error.WriteLine($"[SubmarineInfo] FAIL: Unexpected Dimensions ({dx}, {dy}), expected ~(2620, 978).");
                    return false;
                }
            }

            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static (WeakReference AlcWeakRef, int ExitCode) ExecuteInCollectibleAlc(
            string mode,
            string pluginDllPath,
            string repoRoot,
            int minTests)
        {
            var alc = new CollectiblePluginLoadContext("AegisPluginTest");
            var alcWeakRef = new WeakReference(alc, trackResurrection: true);
            int exitCode = 0;

            try
            {
                byte[] dllBytes = File.ReadAllBytes(pluginDllPath);
                using var ms = new MemoryStream(dllBytes);
                Assembly pluginAsm = alc.LoadFromStream(ms);

                Console.WriteLine($"[Plugin] Loaded into collectible ALC: {pluginAsm.FullName}");

                // Gate 1: Full RuntimeHelpers.PrepareMethod JIT verification (also proves IgnoresAccessChecksTo at runtime!)
                if (!RunFullJitPrepareGate(pluginAsm))
                {
                    exitCode = 1;
                    return (alcWeakRef, exitCode);
                }

                // Gate 2: Real ShieldDefinitions.Load() + mod/Content/ShieldDefinitions.xml parse
                if (!RunShieldDefinitionsGate(pluginAsm, repoRoot))
                {
                    exitCode = 1;
                    return (alcWeakRef, exitCode);
                }

                // Gate 3: SelfTests.RunAll()
                if (!RunSelfTestsGate(pluginAsm, minTests))
                {
                    exitCode = 1;
                    return (alcWeakRef, exitCode);
                }

                // Gate 4: Native IBarotraumaPlugin instantiation + Dispose() + static cache reset before unload
                if (!RunNativePluginDisposeGate(pluginAsm))
                {
                    exitCode = 1;
                    return (alcWeakRef, exitCode);
                }
            }
            catch (Exception ex)
            {
                // Never return exception objects referencing ALC types across the NoInlining boundary!
                Console.Error.WriteLine($"[Plugin] EXCEPTION in collectible ALC ({mode}): {ex.GetType().FullName}: {ex.Message}");
                if (ex.InnerException != null)
                {
                    Console.Error.WriteLine($"[Plugin]   Inner: {ex.InnerException.GetType().FullName}: {ex.InnerException.Message}");
                }
                Console.Error.WriteLine(ex.StackTrace);
                exitCode = 1;
            }
            finally
            {
                alc.Unload();
            }

            return (alcWeakRef, exitCode);
        }

        private static bool RunFullJitPrepareGate(Assembly pluginAsm)
        {
            const BindingFlags AllMembers =
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

            Type[] types;
            try
            {
                types = pluginAsm.GetTypes();
            }
            catch (ReflectionTypeLoadException rtle)
            {
                Console.Error.WriteLine($"[JIT] FAIL: ReflectionTypeLoadException loading types from {pluginAsm.GetName().Name}:");
                foreach (var le in rtle.LoaderExceptions)
                {
                    if (le != null)
                    {
                        Console.Error.WriteLine($"  [LoaderError] {le.GetType().Name}: {le.Message}");
                    }
                }
                return false;
            }

            int prepared = 0;
            int failures = 0;

            foreach (Type t in types)
            {
                if (t.ContainsGenericParameters)
                {
                    continue;
                }

                foreach (ConstructorInfo ctor in t.GetConstructors(AllMembers))
                {
                    if (ctor.ContainsGenericParameters || ctor.IsAbstract)
                    {
                        continue;
                    }
                    try
                    {
                        RuntimeHelpers.PrepareMethod(ctor.MethodHandle);
                        prepared++;
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        Console.Error.WriteLine($"[JIT] FAIL ctor {t.FullName}..ctor: {ex.GetType().Name}: {ex.Message}");
                    }
                }

                foreach (MethodInfo method in t.GetMethods(AllMembers))
                {
                    if (method.ContainsGenericParameters || method.IsAbstract)
                    {
                        continue;
                    }
                    if ((method.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0)
                    {
                        continue;
                    }
                    if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0)
                    {
                        continue;
                    }
                    try
                    {
                        RuntimeHelpers.PrepareMethod(method.MethodHandle);
                        prepared++;
                    }
                    catch (Exception ex)
                    {
                        failures++;
                        Console.Error.WriteLine($"[JIT] FAIL method {t.FullName}.{method.Name}: {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }

            Console.WriteLine($"[JIT] Types={types.Length}, Methods/Ctors Prepared={prepared}, Failures={failures}");
            return failures == 0 && prepared > 0;
        }

        private static bool RunShieldDefinitionsGate(Assembly pluginAsm, string repoRoot)
        {
            Type? defsType = pluginAsm.GetType("AegisEnergyShields.ShieldDefinitions", throwOnError: false);
            if (defsType == null)
            {
                Console.Error.WriteLine("[ShieldDefinitions] FAIL: Type AegisEnergyShields.ShieldDefinitions not found.");
                return false;
            }

            MethodInfo? loadMethod = defsType
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .FirstOrDefault(m => m.Name == "Load" && m.GetParameters().Length <= 1);

            if (loadMethod == null)
            {
                Console.Error.WriteLine("[ShieldDefinitions] FAIL: ShieldDefinitions.Load method not found.");
                return false;
            }

            if (loadMethod.GetParameters().Length == 1)
            {
                loadMethod.Invoke(null, new object?[] { null });
            }
            else
            {
                loadMethod.Invoke(null, Array.Empty<object>());
            }

            string xmlPath = Path.Combine(repoRoot, "mod", "Content", "ShieldDefinitions.xml");
            if (!File.Exists(xmlPath))
            {
                Console.Error.WriteLine($"[ShieldDefinitions] FAIL: XML not found: {xmlPath}");
                return false;
            }

            MethodInfo? mergeMethod = defsType.GetMethod(
                "TryMergeFromXml",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static,
                binder: null,
                types: new[] { typeof(string) },
                modifiers: null);

            if (mergeMethod != null)
            {
                mergeMethod.Invoke(null, new object[] { xmlPath });
            }

            PropertyInfo? allProp = defsType.GetProperty("All", BindingFlags.Public | BindingFlags.Static);
            object? allVal = allProp?.GetValue(null);
            int count = 0;
            if (allVal is ICollection col)
            {
                count = col.Count;
            }
            else if (allVal is IEnumerable en)
            {
                foreach (object? _ in en) { count++; }
            }

            Console.WriteLine($"[ShieldDefinitions] Loaded {count} definitions (XML: {Path.GetFileName(xmlPath)})");
            if (count < 12)
            {
                Console.Error.WriteLine($"[ShieldDefinitions] FAIL: Expected >= 12 shield definitions, got {count}.");
                return false;
            }
            return true;
        }

        private static bool RunSelfTestsGate(Assembly pluginAsm, int minTests)
        {
            Type? testsType = pluginAsm.GetType("AegisEnergyShields.SelfTests", throwOnError: false);
            if (testsType == null)
            {
                Console.Error.WriteLine("[SelfTests] FAIL: Type AegisEnergyShields.SelfTests not found.");
                return false;
            }

            MethodInfo? runAll = testsType.GetMethod("RunAll", BindingFlags.Public | BindingFlags.Static);
            if (runAll == null)
            {
                Console.Error.WriteLine("[SelfTests] FAIL: SelfTests.RunAll() not found.");
                return false;
            }

            object? summary = runAll.Invoke(null, Array.Empty<object>());
            if (summary == null)
            {
                Console.Error.WriteLine("[SelfTests] FAIL: SelfTests.RunAll() returned null.");
                return false;
            }

            Type st = summary.GetType();
            int passed = Convert.ToInt32(st.GetField("Passed")?.GetValue(summary) ?? st.GetProperty("Passed")?.GetValue(summary) ?? 0);
            int failed = Convert.ToInt32(st.GetField("Failed")?.GetValue(summary) ?? st.GetProperty("Failed")?.GetValue(summary) ?? -1);
            var logs = (st.GetField("Logs")?.GetValue(summary) ?? st.GetProperty("Logs")?.GetValue(summary)) as IEnumerable;

            if (logs != null)
            {
                foreach (object? entry in logs)
                {
                    string line = entry?.ToString() ?? string.Empty;
                    if (line.StartsWith("[FAIL]", StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"[SelfTests]   {line}");
                    }
                }
            }

            Console.WriteLine($"[SelfTests] Result: {passed} passed, {failed} failed (required >= {minTests}, 0 failed)");
            if (failed != 0 || passed < minTests)
            {
                Console.Error.WriteLine($"[SelfTests] FAIL: Expected >= {minTests} passed and 0 failed.");
                return false;
            }
            return true;
        }

        private static bool RunNativePluginDisposeGate(Assembly pluginAsm)
        {
            Type? pluginType = pluginAsm
                .GetTypes()
                .FirstOrDefault(t =>
                    t.IsClass && !t.IsAbstract && t.IsPublic &&
                    t.GetInterfaces().Any(i => i.FullName == "Barotrauma.Plugins.IBarotraumaPlugin"));

            if (pluginType == null)
            {
                Console.Error.WriteLine("[Lifecycle] FAIL: No public non-abstract Barotrauma.Plugins.IBarotraumaPlugin implementation found.");
                return false;
            }

            object? instance = Activator.CreateInstance(pluginType);
            if (instance is not IDisposable disposable)
            {
                Console.Error.WriteLine($"[Lifecycle] FAIL: {pluginType.FullName} could not be instantiated as IDisposable.");
                return false;
            }

            // Verify idempotent Dispose() succeeds cleanly (and clears static caches)
            disposable.Dispose();
            disposable.Dispose();

            // Defensive static cleanup of caches touched during SelfTests/ShieldDefinitions gates
            InvokeOptionalStatic(pluginAsm, "AegisEnergyShields.Patches.ProjectileInterceptPatches", "ClearRuntimeCaches");
            InvokeOptionalStatic(pluginAsm, "AegisEnergyShields.SubmarineShieldManager", "ClearRuntimeCaches");
            InvokeOptionalStatic(pluginAsm, "AegisEnergyShields.ShieldStateStore", "ResetAll");
            InvokeOptionalStatic(pluginAsm, "AegisEnergyShields.ShieldDefinitions", "Reset");

            Console.WriteLine($"[Lifecycle] OK: {pluginType.FullName} instantiated & disposed cleanly (idempotent).");
            return true;
        }

        private static void InvokeOptionalStatic(Assembly asm, string typeName, string methodName)
        {
            Type? t = asm.GetType(typeName, throwOnError: false);
            MethodInfo? m = t?.GetMethod(methodName, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, Type.EmptyTypes, null);
            m?.Invoke(null, Array.Empty<object>());
        }

        private static bool VerifyCollectibleAlcUnloaded(WeakReference alcWeakRef)
        {
            int pass = 0;
            for (; pass < MaxUnloadGcPasses && alcWeakRef.IsAlive; pass++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                if (alcWeakRef.IsAlive)
                {
                    Thread.Sleep(50);
                }
            }

            if (alcWeakRef.IsAlive)
            {
                Console.Error.WriteLine($"[UnloadGate] FAIL: Collectible AssemblyLoadContext remained alive after {MaxUnloadGcPasses} GC passes! Possible PluginUnloadVerifier root leak.");
                return false;
            }

            Console.WriteLine($"[UnloadGate] PASS: Collectible AssemblyLoadContext unloaded & collected cleanly in {pass} GC pass(es).");
            return true;
        }
    }
}
