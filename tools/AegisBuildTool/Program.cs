using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;

namespace AegisBuildTool
{
    internal static class Program
    {
        private const string MonoGameMac = "MonoGame.Framework.MacOS.NetStandard";
        private const string MonoGameWin = "MonoGame.Framework.Windows.NetStandard";
        private const string MonoGameLin = "MonoGame.Framework.Linux.NetStandard";

        private static readonly string[] AssembliesToPublicize =
        {
            "Barotrauma.dll",
            "BarotraumaCore.dll",
            "DedicatedServer.dll"
        };

        private static int Main(string[] args)
        {
            if (args.Length == 0)
            {
                PrintUsage();
                return 2;
            }

            try
            {
                switch (args[0])
                {
                    case "publicize":
                        if (args.Length != 3)
                        {
                            Console.Error.WriteLine("Usage: AegisBuildTool publicize <BaroDir> <OutDir>");
                            return 2;
                        }
                        return PublicizeAssemblies(args[1], args[2]);

                    case "retarget-client":
                        if (args.Length == 4)
                        {
                            return RetargetClientAssembly(args[1], macOutDll: null, winOutDll: args[2], linOutDll: args[3]);
                        }
                        if (args.Length == 5)
                        {
                            return RetargetClientAssembly(args[1], macOutDll: args[2], winOutDll: args[3], linOutDll: args[4]);
                        }
                        Console.Error.WriteLine("Usage: AegisBuildTool retarget-client <SrcClientDll> [<MacOutDll>] <WinOutDll> <LinOutDll>");
                        return 2;

                    case "verify-dlls":
                        if (args.Length != 3)
                        {
                            Console.Error.WriteLine("Usage: AegisBuildTool verify-dlls <ModBinDir> <ExpectedGameVersion>");
                            return 2;
                        }
                        return VerifyModDlls(args[1], args[2]);

                    default:
                        Console.Error.WriteLine($"Unknown subcommand: {args[0]}");
                        PrintUsage();
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[AegisBuildTool] FATAL: {ex.GetType().Name}: {ex.Message}");
                Console.Error.WriteLine(ex.StackTrace);
                return 1;
            }
        }

        private static void PrintUsage()
        {
            Console.Error.WriteLine("AegisBuildTool — Mono.Cecil build utility for Aegis Energy Shields v2.0");
            Console.Error.WriteLine("  publicize <BaroDir> <OutDir>");
            Console.Error.WriteLine("  retarget-client <SrcClientDll> [<MacOutDll>] <WinOutDll> <LinOutDll>");
            Console.Error.WriteLine("  verify-dlls <ModBinDir> <ExpectedGameVersion>");
        }

        // ---- 1. publicize <BaroDir> <OutDir> ----

        private static int PublicizeAssemblies(string baroDir, string outDir)
        {
            if (!Directory.Exists(baroDir))
            {
                Console.Error.WriteLine($"[publicize] ERROR: Barotrauma directory not found: {baroDir}");
                return 1;
            }

            Directory.CreateDirectory(outDir);

            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(baroDir);

            foreach (string dllName in AssembliesToPublicize)
            {
                string srcPath = Path.Combine(baroDir, dllName);
                if (!File.Exists(srcPath))
                {
                    Console.Error.WriteLine($"[publicize] ERROR: Missing game assembly: {srcPath}");
                    return 1;
                }

                string dstPath = Path.Combine(outDir, dllName);
                var readerParams = new ReaderParameters
                {
                    AssemblyResolver = resolver,
                    InMemory = true,
                    ReadSymbols = false
                };

                using var asm = AssemblyDefinition.ReadAssembly(srcPath, readerParams);

                int typesPub = 0;
                int methodsPub = 0;
                int fieldsPub = 0;
                int skippedFields = 0;

                foreach (var module in asm.Modules)
                {
                    foreach (var type in module.Types)
                    {
                        PublicizeTypeRecursive(type, isNested: false, ref typesPub, ref methodsPub, ref fieldsPub, ref skippedFields);
                    }
                }

                string tmpPath = dstPath + ".tmp";
                asm.Write(tmpPath);
                File.Move(tmpPath, dstPath, overwrite: true);

                Console.WriteLine(
                    $"[publicize] OK: {dllName} -> {dstPath} " +
                    $"(types={typesPub}, methods={methodsPub}, fields={fieldsPub}, skipped_event_or_gen_fields={skippedFields})");
            }

            return 0;
        }

        private static void PublicizeTypeRecursive(
            TypeDefinition type,
            bool isNested,
            ref int typesPub,
            ref int methodsPub,
            ref int fieldsPub,
            ref int skippedFields)
        {
            if (isNested)
            {
                if (!type.IsNestedPublic)
                {
                    type.IsNestedPublic = true;
                    typesPub++;
                }
            }
            else
            {
                if (!type.IsPublic)
                {
                    type.IsPublic = true;
                    typesPub++;
                }
            }

            // Collect event names so we never publicize event backing fields (prevents CS0229 ambiguity)
            HashSet<string>? eventNames = null;
            if (type.HasEvents)
            {
                eventNames = new HashSet<string>(StringComparer.Ordinal);
                foreach (var ev in type.Events)
                {
                    eventNames.Add(ev.Name);
                }
            }

            if (type.HasFields)
            {
                foreach (var field in type.Fields)
                {
                    if (field.IsPublic)
                    {
                        continue;
                    }

                    bool isEventBacking = eventNames != null && eventNames.Contains(field.Name);
                    bool isCompilerGenerated =
                        HasCompilerGeneratedAttribute(field) ||
                        field.Name.IndexOf('<') >= 0 ||
                        field.Name.IndexOf('>') >= 0;

                    if (isEventBacking || isCompilerGenerated)
                    {
                        skippedFields++;
                        continue;
                    }

                    field.IsPublic = true;
                    fieldsPub++;
                }
            }

            if (type.HasMethods)
            {
                foreach (var method in type.Methods)
                {
                    if (method.IsPublic)
                    {
                        continue;
                    }

                    // Keep explicit interface implementations untouched to avoid overload collisions
                    if (method.HasOverrides && method.Name.IndexOf('.') >= 0)
                    {
                        continue;
                    }

                    method.IsPublic = true;
                    methodsPub++;
                }
            }

            if (type.HasNestedTypes)
            {
                foreach (var nested in type.NestedTypes)
                {
                    PublicizeTypeRecursive(nested, isNested: true, ref typesPub, ref methodsPub, ref fieldsPub, ref skippedFields);
                }
            }
        }

        private static bool HasCompilerGeneratedAttribute(ICustomAttributeProvider provider)
        {
            if (!provider.HasCustomAttributes)
            {
                return false;
            }
            foreach (var attr in provider.CustomAttributes)
            {
                if (attr.AttributeType.FullName == "System.Runtime.CompilerServices.CompilerGeneratedAttribute")
                {
                    return true;
                }
            }
            return false;
        }

        // ---- 2. retarget-client <SrcClientDll> [<MacOutDll>] <WinOutDll> <LinOutDll> ----

        private static readonly string[] AllMonoGameNames =
        {
            MonoGameMac,
            MonoGameWin,
            MonoGameLin
        };

        private static int RetargetClientAssembly(string srcClientDll, string? macOutDll, string winOutDll, string linOutDll)
        {
            if (!File.Exists(srcClientDll))
            {
                Console.Error.WriteLine($"[retarget-client] ERROR: Source client DLL not found: {srcClientDll}");
                return 1;
            }

            if (!string.IsNullOrWhiteSpace(macOutDll))
            {
                RetargetSingleClient(srcClientDll, macOutDll, MonoGameMac);
            }
            RetargetSingleClient(srcClientDll, winOutDll, MonoGameWin);
            RetargetSingleClient(srcClientDll, linOutDll, MonoGameLin);
            return 0;
        }

        private static void RetargetSingleClient(string srcDll, string dstDll, string targetMonoGameName)
        {
            var readerParams = new ReaderParameters
            {
                InMemory = true,
                ReadSymbols = false
            };

            using var asm = AssemblyDefinition.ReadAssembly(srcDll, readerParams);
            int matched = 0;
            bool alreadyTarget = false;

            foreach (var module in asm.Modules)
            {
                foreach (var asmRef in module.AssemblyReferences)
                {
                    if (AllMonoGameNames.Contains(asmRef.Name, StringComparer.Ordinal))
                    {
                        alreadyTarget = string.Equals(asmRef.Name, targetMonoGameName, StringComparison.Ordinal) &&
                                        asmRef.Version == new Version(3, 7, 0, 0);
                        asmRef.Name = targetMonoGameName;
                        asmRef.Version = new Version(3, 7, 0, 0);
                        asmRef.PublicKeyToken = Array.Empty<byte>();
                        matched++;
                    }
                }
            }

            if (matched != 1)
            {
                throw new InvalidOperationException(
                    $"Expected exactly 1 MonoGame.Framework.*.NetStandard reference in {srcDll}, found {matched}.");
            }

            string fullSrc = Path.GetFullPath(srcDll);
            string fullDst = Path.GetFullPath(dstDll);
            if (alreadyTarget && string.Equals(fullSrc, fullDst, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"[retarget-client] OK (native): {targetMonoGameName} (3.7.0.0) -> {dstDll}");
                return;
            }

            string? dstDir = Path.GetDirectoryName(fullDst);
            if (!string.IsNullOrEmpty(dstDir))
            {
                Directory.CreateDirectory(dstDir);
            }

            string tmpPath = dstDll + ".tmp";
            asm.Write(tmpPath);
            File.Move(tmpPath, dstDll, overwrite: true);

            Console.WriteLine($"[retarget-client] OK: {targetMonoGameName} (3.7.0.0) -> {dstDll}");
        }

        // ---- 3. verify-dlls <ModBinDir> <ExpectedGameVersion> ----

        private sealed record ExpectedDllSpec(
            string RelativePath,
            string ExpectedAssemblyName,
            string? ExpectedMonoGameRef,
            string RequiredHostRef,
            string ForbiddenHostRef);

        private static int VerifyModDlls(string modBinDir, string expectedGameVersion)
        {
            if (!Directory.Exists(modBinDir))
            {
                Console.Error.WriteLine($"[verify-dlls] ERROR: mod/bin directory not found: {modBinDir}");
                return 1;
            }

            if (!Version.TryParse(expectedGameVersion, out _))
            {
                Console.Error.WriteLine($"[verify-dlls] ERROR: ExpectedGameVersion '{expectedGameVersion}' is not a valid System.Version.");
                return 1;
            }

            var specs = new[]
            {
                new ExpectedDllSpec("Client/Mac/AegisEnergyShieldsClient.dll", "AegisEnergyShieldsClient", MonoGameMac, "Barotrauma", "DedicatedServer"),
                new ExpectedDllSpec("Client/Windows/AegisEnergyShieldsClient.dll", "AegisEnergyShieldsClient", MonoGameWin, "Barotrauma", "DedicatedServer"),
                new ExpectedDllSpec("Client/Linux/AegisEnergyShieldsClient.dll", "AegisEnergyShieldsClient", MonoGameLin, "Barotrauma", "DedicatedServer"),
                new ExpectedDllSpec("Server/AegisEnergyShieldsServer.dll", "AegisEnergyShieldsServer", null, "DedicatedServer", "Barotrauma")
            };

            var errors = new List<string>();
            var expectedFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var spec in specs)
            {
                string fullPath = Path.GetFullPath(Path.Combine(modBinDir, spec.RelativePath));
                expectedFullPaths.Add(fullPath);

                if (!File.Exists(fullPath))
                {
                    errors.Add($"Missing required plugin DLL: {spec.RelativePath}");
                    continue;
                }

                VerifySingleDll(fullPath, spec, expectedGameVersion, errors);
            }

            // Fail if stray .pdb, .deps.json, or copied dependency DLLs pollute mod/bin/
            foreach (string file in Directory.EnumerateFiles(modBinDir, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file).Equals(".DS_Store", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string full = Path.GetFullPath(file);
                if (!expectedFullPaths.Contains(full))
                {
                    string rel = Path.GetRelativePath(modBinDir, full);
                    errors.Add($"Unexpected stray artifact inside mod/bin/: {rel}");
                }
            }

            if (errors.Count > 0)
            {
                Console.Error.WriteLine($"[verify-dlls] FAILED ({errors.Count} error(s)):");
                foreach (string err in errors)
                {
                    Console.Error.WriteLine($"  [FAIL] {err}");
                }
                return 1;
            }

            Console.WriteLine($"[verify-dlls] PASS: All 4 cross-platform plugin DLLs verified cleanly (Version=2.0.0.0, GameVersion={expectedGameVersion}, System.Runtime=8.0.0.0, 0 stray files).");
            return 0;
        }

        private static void VerifySingleDll(
            string fullPath,
            ExpectedDllSpec spec,
            string expectedGameVersion,
            List<string> errors)
        {
            using var asm = AssemblyDefinition.ReadAssembly(fullPath, new ReaderParameters { InMemory = true, ReadSymbols = false });
            var refs = asm.MainModule.AssemblyReferences;

            // 1. Assembly name & Version=2.0.0.0
            if (!string.Equals(asm.Name.Name, spec.ExpectedAssemblyName, StringComparison.Ordinal))
            {
                errors.Add($"{spec.RelativePath}: AssemblyName is '{asm.Name.Name}', expected '{spec.ExpectedAssemblyName}'.");
            }
            if (asm.Name.Version != new Version(2, 0, 0, 0))
            {
                errors.Add($"{spec.RelativePath}: Assembly Version is '{asm.Name.Version}', expected '2.0.0.0'.");
            }

            // 2. System.Runtime 8.0.0.0 (and NEVER System.Private.CoreLib)
            var sysRuntime = refs.FirstOrDefault(r => r.Name == "System.Runtime");
            if (sysRuntime == null || sysRuntime.Version != new Version(8, 0, 0, 0))
            {
                errors.Add($"{spec.RelativePath}: Missing System.Runtime 8.0.0.0 reference (found: {sysRuntime?.Version?.ToString() ?? "none"}).");
            }
            if (refs.Any(r => r.Name == "System.Private.CoreLib"))
            {
                errors.Add($"{spec.RelativePath}: Must NOT reference System.Private.CoreLib directly (breaks cross-platform net8.0 ref contract).");
            }

            // 3. Forbidden legacy/DLC/platform-specific direct refs
            foreach (var r in refs)
            {
                if (r.Name.StartsWith("LuaCs", StringComparison.OrdinalIgnoreCase) ||
                    r.Name.StartsWith("HomeAndHarbor", StringComparison.OrdinalIgnoreCase) ||
                    r.Name.StartsWith("Facepunch.Steamworks", StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{spec.RelativePath}: Forbidden direct assembly reference '{r.Name}'.");
                }
            }

            // 3b. Standalone SteamCMD Dedicated Servers ship System.Collections.Immutable 8.0.0.0 (NOT 9.0.0.0)
            if (spec.ExpectedMonoGameRef == null)
            {
                var sciRef = refs.FirstOrDefault(r => r.Name == "System.Collections.Immutable");
                if (sciRef != null && sciRef.Version > new Version(8, 0, 0, 0))
                {
                    errors.Add(
                        $"{spec.RelativePath}: Server DLL must NOT reference System.Collections.Immutable > 8.0.0.0 " +
                        $"(found {sciRef.Version}; breaks standalone Dedicated Server app 1026340).");
                }
            }

            // 4. Host refs (Barotrauma vs DedicatedServer) + BarotraumaCore
            if (!refs.Any(r => r.Name == spec.RequiredHostRef))
            {
                errors.Add($"{spec.RelativePath}: Missing required host reference '{spec.RequiredHostRef}'.");
            }
            if (!refs.Any(r => r.Name == "BarotraumaCore"))
            {
                errors.Add($"{spec.RelativePath}: Missing required reference 'BarotraumaCore'.");
            }
            if (refs.Any(r => r.Name == spec.ForbiddenHostRef))
            {
                errors.Add($"{spec.RelativePath}: Forbidden host reference '{spec.ForbiddenHostRef}'.");
            }

            // 5. OS-specific MonoGame references
            var monoGameRefs = refs
                .Where(r => r.Name.StartsWith("MonoGame.Framework.", StringComparison.Ordinal))
                .ToList();

            if (spec.ExpectedMonoGameRef == null)
            {
                if (monoGameRefs.Count > 0)
                {
                    errors.Add($"{spec.RelativePath}: Server DLL must have 0 MonoGame references, found: {string.Join(", ", monoGameRefs.Select(r => r.Name))}.");
                }
            }
            else
            {
                if (monoGameRefs.Count != 1 || monoGameRefs[0].Name != spec.ExpectedMonoGameRef)
                {
                    errors.Add(
                        $"{spec.RelativePath}: Expected exact MonoGame reference '{spec.ExpectedMonoGameRef}', " +
                        $"found: [{string.Join(", ", monoGameRefs.Select(r => $"{r.Name} {r.Version}"))}].");
                }
                else if (monoGameRefs[0].Version != new Version(3, 7, 0, 0))
                {
                    errors.Add($"{spec.RelativePath}: Expected {spec.ExpectedMonoGameRef} version 3.7.0.0, found {monoGameRefs[0].Version}.");
                }
            }

            // 6. Mandatory Barotrauma PluginLoader metadata: AssemblyCompany + AssemblyMetadata("GameVersion", expected)
            string? company = null;
            string? gameVersion = null;
            var ignoresAccess = new HashSet<string>(StringComparer.Ordinal);

            foreach (var attr in asm.CustomAttributes)
            {
                string fullName = attr.AttributeType.FullName;
                if (fullName == "System.Reflection.AssemblyCompanyAttribute" && attr.ConstructorArguments.Count == 1)
                {
                    company = attr.ConstructorArguments[0].Value as string;
                }
                else if (fullName == "System.Reflection.AssemblyMetadataAttribute" && attr.ConstructorArguments.Count == 2)
                {
                    string? key = attr.ConstructorArguments[0].Value as string;
                    string? val = attr.ConstructorArguments[1].Value as string;
                    if (string.Equals(key, "GameVersion", StringComparison.Ordinal))
                    {
                        gameVersion = val;
                    }
                }
                else if (fullName == "System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute" && attr.ConstructorArguments.Count == 1)
                {
                    if (attr.ConstructorArguments[0].Value is string targetAsm)
                    {
                        ignoresAccess.Add(targetAsm);
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(company))
            {
                errors.Add($"{spec.RelativePath}: Missing non-empty [AssemblyCompany] attribute (PluginLoader returns MissingMetadata).");
            }
            if (!string.Equals(gameVersion, expectedGameVersion, StringComparison.Ordinal))
            {
                errors.Add($"{spec.RelativePath}: [AssemblyMetadata(\"GameVersion\")] is '{gameVersion ?? "<missing>"}', expected '{expectedGameVersion}'.");
            }
            if (!ignoresAccess.Contains(spec.RequiredHostRef) || !ignoresAccess.Contains("BarotraumaCore"))
            {
                errors.Add(
                    $"{spec.RelativePath}: Missing [IgnoresAccessChecksTo] for '{spec.RequiredHostRef}' and/or 'BarotraumaCore' " +
                    $"(found: [{string.Join(", ", ignoresAccess)}]).");
            }

            // 7. Native IBarotraumaPlugin entry point present (no legacy IAssemblyPlugin)
            bool hasNativePlugin = false;
            foreach (var type in asm.MainModule.Types)
            {
                if (!type.IsClass || type.IsAbstract || !type.IsPublic) { continue; }
                foreach (var iface in type.Interfaces)
                {
                    if (iface.InterfaceType.FullName == "Barotrauma.Plugins.IBarotraumaPlugin")
                    {
                        hasNativePlugin = true;
                    }
                }
            }
            if (!hasNativePlugin)
            {
                errors.Add($"{spec.RelativePath}: No public non-abstract Barotrauma.Plugins.IBarotraumaPlugin implementation found.");
            }

            Console.WriteLine(
                $"[verify-dlls]   checked {spec.RelativePath} " +
                $"(Version={asm.Name.Version}, Company={company}, GameVersion={gameVersion}, " +
                $"MonoGame={spec.ExpectedMonoGameRef ?? "none"}, IgnoresAccess=[{string.Join(",", ignoresAccess)}])");
        }
    }
}
