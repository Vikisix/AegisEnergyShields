using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;

namespace AegisEnergyShields.Patches
{
    /// <summary>
    /// Version-resilient Harmony target lookup and patch-parameter validation helpers.
    /// Prevents hotfix trailing optional parameter additions (e.g. Barotrauma 1.15.40.0 adding
    /// <c>ignoreFriendlyFireRestrictions</c> to <c>Character.DamageLimb</c>) from breaking
    /// Harmony patch resolution across game updates.
    /// </summary>
    internal static class HarmonyTargetResolver
    {
        public const BindingFlags AllDeclared =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        public const BindingFlags AllMembers =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        /// <summary>
        /// Applies a Harmony patch to <paramref name="target"/> if non-null; otherwise logs a startup-safe
        /// lookup miss via <see cref="AegisShieldsMod.LogPatchLookupMiss"/> and returns <c>false</c>.
        /// </summary>
        internal static bool TryPatch(
            Harmony harmony,
            MethodInfo? target,
            Type patchType,
            string missMsg,
            string? prefix = null,
            string? postfix = null,
            string? finalizer = null)
        {
            if (target == null)
            {
                AegisShieldsMod.LogPatchLookupMiss(missMsg);
                return false;
            }

            harmony.Patch(
                target,
                prefix: !string.IsNullOrEmpty(prefix) ? new HarmonyMethod(patchType, prefix) : null,
                postfix: !string.IsNullOrEmpty(postfix) ? new HarmonyMethod(patchType, postfix) : null,
                finalizer: !string.IsNullOrEmpty(finalizer) ? new HarmonyMethod(patchType, finalizer) : null);
            return true;
        }

        /// <summary>
        /// Resolves a method on <paramref name="declaringType"/> whose leading parameters match
        /// <paramref name="requiredPrefixTypes"/> in order (tolerating trailing parameters added in
        /// newer Barotrauma builds). Prefers declared members over inherited ones, then exact
        /// <paramref name="preferredExactLength"/> if provided, else the shortest matching overload.
        /// </summary>
        internal static MethodInfo? FindMethodByPrefix(
            Type declaringType,
            string methodName,
            Type[] requiredPrefixTypes,
            BindingFlags flags = AllMembers,
            int? preferredExactLength = null,
            Func<MethodInfo, bool>? extraFilter = null)
        {
            if (declaringType == null || string.IsNullOrEmpty(methodName) || requiredPrefixTypes == null)
            {
                return null;
            }

            MethodInfo[] methods = declaringType.GetMethods(flags);
            MethodInfo? bestDeclared = null;
            int bestDeclaredLen = int.MaxValue;
            MethodInfo? bestInherited = null;
            int bestInheritedLen = int.MaxValue;
            bool bestInheritedExact = false;

            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (!string.Equals(m.Name, methodName, StringComparison.Ordinal)) { continue; }
                if (m.IsAbstract) { continue; }

                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length < requiredPrefixTypes.Length) { continue; }

                bool prefixMatches = true;
                for (int p = 0; p < requiredPrefixTypes.Length; p++)
                {
                    if (ps[p].ParameterType != requiredPrefixTypes[p])
                    {
                        prefixMatches = false;
                        break;
                    }
                }
                if (!prefixMatches) { continue; }
                if (extraFilter != null && !extraFilter(m)) { continue; }

                bool isDeclared = m.DeclaringType == declaringType;
                bool isExact = preferredExactLength.HasValue && ps.Length == preferredExactLength.Value;
                if (isDeclared)
                {
                    if (isExact)
                    {
                        return m;
                    }
                    if (bestDeclared == null || ps.Length < bestDeclaredLen)
                    {
                        bestDeclared = m;
                        bestDeclaredLen = ps.Length;
                    }
                }
                else
                {
                    if (isExact)
                    {
                        if (!bestInheritedExact)
                        {
                            bestInherited = m;
                            bestInheritedLen = ps.Length;
                            bestInheritedExact = true;
                        }
                    }
                    else if (!bestInheritedExact && (bestInherited == null || ps.Length < bestInheritedLen))
                    {
                        bestInherited = m;
                        bestInheritedLen = ps.Length;
                    }
                }
            }

            if (bestDeclared != null) { return bestDeclared; }

            if (bestInherited != null &&
                bestInherited.DeclaringType != null &&
                bestInherited.ReflectedType != bestInherited.DeclaringType)
            {
                ParameterInfo[] bps = bestInherited.GetParameters();
                Type[] bTypes = new Type[bps.Length];
                for (int i = 0; i < bps.Length; i++)
                {
                    bTypes[i] = bps[i].ParameterType;
                }
                return bestInherited.DeclaringType.GetMethod(bestInherited.Name, AllDeclared, binder: null, types: bTypes, modifiers: null)
                    ?? bestInherited;
            }

            return bestInherited;
        }

        /// <summary>
        /// Resolves all declared methods matching <paramref name="methodName"/> on <paramref name="declaringType"/>.
        /// </summary>
        internal static List<MethodInfo> FindAllDeclaredMethods(
            Type declaringType,
            string methodName,
            BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        {
            var results = new List<MethodInfo>(2);
            if (declaringType == null || string.IsNullOrEmpty(methodName))
            {
                return results;
            }

            MethodInfo[] methods = declaringType.GetMethods(flags);
            for (int i = 0; i < methods.Length; i++)
            {
                MethodInfo m = methods[i];
                if (!m.IsAbstract && string.Equals(m.Name, methodName, StringComparison.Ordinal))
                {
                    results.Add(m);
                }
            }
            return results;
        }

        /// <summary>
        /// Validates that every parameter on <paramref name="patchMethod"/> can bind cleanly against
        /// <paramref name="target"/> under Harmony's exact parameter-name &amp; special-injection rules
        /// (<c>__instance</c>, <c>__result</c>, <c>__state</c>, <c>__originalMethod</c>, <c>__args</c>,
        /// <c>__exception</c>, <c>__runOriginal</c>, <c>___field</c>, and exact target parameter names).
        /// </summary>
        internal static bool ValidatePatchParameters(MethodInfo target, MethodInfo patchMethod, out string error)
        {
            error = string.Empty;

            if (target == null)
            {
                error = "Target method is null.";
                return false;
            }
            if (patchMethod == null)
            {
                error = "Patch method is null.";
                return false;
            }
            if (!patchMethod.IsStatic)
            {
                error = $"Patch method {patchMethod.DeclaringType?.Name}.{patchMethod.Name} must be static.";
                return false;
            }
            if (target.IsAbstract)
            {
                error = $"Target method {target.DeclaringType?.FullName}.{target.Name} is abstract and cannot be patched.";
                return false;
            }
            if (target.DeclaringType != target.ReflectedType)
            {
                error = $"Target method {target.DeclaringType?.FullName}.{target.Name} is not a declared member of {target.ReflectedType?.FullName}.";
                return false;
            }

            ParameterInfo[] targetParams = target.GetParameters();
            var targetParamsByName = new Dictionary<string, ParameterInfo>(targetParams.Length, StringComparer.Ordinal);
            for (int i = 0; i < targetParams.Length; i++)
            {
                string? tpName = targetParams[i].Name;
                if (!string.IsNullOrEmpty(tpName))
                {
                    targetParamsByName[tpName] = targetParams[i];
                }
            }

            ParameterInfo[] patchParams = patchMethod.GetParameters();
            for (int i = 0; i < patchParams.Length; i++)
            {
                ParameterInfo pp = patchParams[i];
                string pName = pp.Name ?? string.Empty;
                bool pIsByRef = pp.ParameterType.IsByRef;
                Type pElemType = pIsByRef ? pp.ParameterType.GetElementType()! : pp.ParameterType;

                if (pName == "__instance")
                {
                    if (target.IsStatic)
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} declares __instance for static target {target.DeclaringType?.Name}.{target.Name}.";
                        return false;
                    }
                    if (target.DeclaringType != null &&
                        !IsTypeCompatible(pElemType, target.DeclaringType, pIsByRef, targetIsByRef: false))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} __instance type {pp.ParameterType.Name} is incompatible with {target.DeclaringType.Name}.";
                        return false;
                    }
                    continue;
                }

                if (pName == "__result")
                {
                    if (target.ReturnType == typeof(void))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} declares __result for void target {target.DeclaringType?.Name}.{target.Name}.";
                        return false;
                    }
                    if (!IsTypeCompatible(pElemType, target.ReturnType, pIsByRef, targetIsByRef: false))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} __result type {pp.ParameterType.Name} is incompatible with target return type {target.ReturnType.Name}.";
                        return false;
                    }
                    continue;
                }

                if (pName == "__state")
                {
                    continue;
                }

                if (pName == "__originalMethod")
                {
                    if (!pElemType.IsAssignableFrom(typeof(MethodBase)))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} __originalMethod type {pElemType.Name} must be assignable from MethodBase.";
                        return false;
                    }
                    continue;
                }

                if (pName == "__args")
                {
                    if (pElemType != typeof(object[]))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} __args type {pElemType.Name} must be object[].";
                        return false;
                    }
                    continue;
                }

                if (pName == "__exception")
                {
                    if (!pElemType.IsAssignableFrom(typeof(Exception)))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} __exception type {pElemType.Name} must be assignable from Exception.";
                        return false;
                    }
                    continue;
                }

                if (pName == "__runOriginal")
                {
                    if (pElemType != typeof(bool))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} __runOriginal type {pElemType.Name} must be bool.";
                        return false;
                    }
                    continue;
                }

                if (pName.StartsWith("___", StringComparison.Ordinal))
                {
                    string fieldName = pName.Substring(3);
                    FieldInfo? field = FindFieldInHierarchy(target.DeclaringType, fieldName);
                    if (field == null)
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} field injection '{pName}' not found on {target.DeclaringType?.FullName}.";
                        return false;
                    }
                    if (target.IsStatic && !field.IsStatic)
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} field injection '{pName}' references instance field on static target {target.DeclaringType?.Name}.{target.Name}.";
                        return false;
                    }
                    if (!IsTypeCompatible(pElemType, field.FieldType, pIsByRef, targetIsByRef: false))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} field injection '{pName}' type {pp.ParameterType.Name} is incompatible with {field.FieldType.Name}.";
                        return false;
                    }
                    continue;
                }

                // Positional numeric injection (__0, __1, ...)
                if (pName.Length > 2 && pName.StartsWith("__", StringComparison.Ordinal) &&
                    int.TryParse(pName.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out int posIndex) && posIndex >= 0)
                {
                    if (posIndex >= targetParams.Length)
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} positional param '{pName}' out of range for {target.DeclaringType?.Name}.{target.Name} ({targetParams.Length} params).";
                        return false;
                    }
                    ParameterInfo tpPos = targetParams[posIndex];
                    bool tIsByRefPos = tpPos.ParameterType.IsByRef;
                    Type tElemPos = tIsByRefPos ? tpPos.ParameterType.GetElementType()! : tpPos.ParameterType;
                    if (!IsTypeCompatible(pElemType, tElemPos, pIsByRef, tIsByRefPos))
                    {
                        error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} positional param '{pName}' type {pp.ParameterType.Name} incompatible with {tpPos.ParameterType.Name}.";
                        return false;
                    }
                    continue;
                }

                // Standard named parameter binding (Harmony requires exact case-sensitive name match)
                if (!targetParamsByName.TryGetValue(pName, out ParameterInfo? matchedTargetParam))
                {
                    error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} parameter '{pName}' does not match any parameter name on {target.DeclaringType?.Name}.{target.Name}.";
                    return false;
                }

                bool targetIsByRef = matchedTargetParam.ParameterType.IsByRef;
                Type targetElemType = targetIsByRef
                    ? matchedTargetParam.ParameterType.GetElementType()!
                    : matchedTargetParam.ParameterType;

                if (!IsTypeCompatible(pElemType, targetElemType, pIsByRef, targetIsByRef))
                {
                    error = $"{patchMethod.DeclaringType?.Name}.{patchMethod.Name} parameter '{pName}' type {pp.ParameterType.Name} is incompatible with target parameter type {matchedTargetParam.ParameterType.Name}.";
                    return false;
                }
            }

            return true;
        }

        private static bool IsTypeCompatible(Type patchElemType, Type targetElemType, bool patchIsByRef, bool targetIsByRef)
        {
            if (patchElemType == targetElemType)
            {
                return true;
            }
            if (patchIsByRef || targetIsByRef)
            {
                // Harmony allows ref object / exact matching for ByRef bindings
                return patchElemType == typeof(object) && !targetElemType.IsValueType;
            }
            return patchElemType.IsAssignableFrom(targetElemType);
        }

        private static FieldInfo? FindFieldInHierarchy(Type? type, string fieldName)
        {
            while (type != null)
            {
                FieldInfo? f = type.GetField(fieldName, AllDeclared);
                if (f != null) { return f; }
                type = type.BaseType;
            }
            return null;
        }
    }
}
