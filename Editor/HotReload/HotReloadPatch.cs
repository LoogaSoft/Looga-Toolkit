using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Compilation;
using Assembly = System.Reflection.Assembly;

namespace LoogaSoft.HotReload
{
    /// <summary>Loads the patch of an answer into the editor.</summary>
    internal static class HotReloadPatch
    {
        // The names in Worker~/PatchWriter.cs.
        private const string TypeName = "LoogaHotReloadPatch";
        private const string TableName = "GetMethods";

        // The machine code of the replaced methods of each assembly.
        private static readonly Dictionary<string, HashSet<IntPtr>> _replaced = new();

        /// <summary>
        /// Replaces the methods of the patch. A patch has all changes since the last script load, so a method that is not in it is again as it
        /// was then. Returns null, or the reason why a script reload is necessary.
        /// </summary>
        internal static string Apply(string assembly, HotReloadResponse response)
        {
            RuntimeMethodHandle[] methods = string.IsNullOrEmpty(response.Assembly) ? Array.Empty<RuntimeMethodHandle>() : Load(response);
            try
            {
                // The runtime compiles all methods before the first change, so a fault leaves the editor as it was.
                foreach (RuntimeMethodHandle method in methods)
                {
                    MethodReplacement.GetCode(method);
                }
            }
            catch (Exception exception)
            {
                return exception.Message;
            }

            _replaced.TryGetValue(assembly, out HashSet<IntPtr> earlier);
            var current = new HashSet<IntPtr>();
            _replaced[assembly] = current;
            for (int index = 0; index < methods.Length; index += 2)
            {
                current.Add(MethodReplacement.GetCode(methods[index]));
                if (!MethodReplacement.Replace(methods[index], methods[index + 1])) return $"{response.Methods[index / 2]}: too small to replace";
            }
            foreach (IntPtr code in earlier?.Except(current) ?? Array.Empty<IntPtr>())
            {
                MethodReplacement.Restore(code);
            }
            return null;
        }

        /// <summary>Loads the patch. The result has the loaded method and then its new version, for each method.</summary>
        internal static RuntimeMethodHandle[] Load(HotReloadResponse response)
        {
            Assembly patch = LoadAssembly(Convert.FromBase64String(response.Assembly), Convert.FromBase64String(response.Symbols));
            MethodAccess.Open(patch);
            return (RuntimeMethodHandle[])patch.GetType(TypeName).GetMethod(TableName).Invoke(null, null);
        }

        /// <summary>True when the editor runs optimized script code.</summary>
        internal static bool IsOptimized => CompilationPipeline.codeOptimization == CodeOptimization.Release;

        /// <summary>The folder with the compiler files of the loaded assemblies.</summary>
        internal static string FindBuildFolder(string assembly)
        {
            const string root = "Library/Bee/artifacts";
            if (!Directory.Exists(root)) return null;

            return Directory.GetDirectories(root, "*.dag").Where(folder => File.Exists($"{folder}/{assembly}.rsp") && File.Exists($"{folder}/{assembly}.dll"))
                .OrderByDescending(folder => File.GetLastWriteTimeUtc($"{folder}/{assembly}.dll")).FirstOrDefault();
        }

        internal static Assembly FindLoaded(string assembly)
        {
#if UNITY_6000_7_OR_NEWER
            IEnumerable<Assembly> assemblies = UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
#else
            IEnumerable<Assembly> assemblies = AppDomain.CurrentDomain.GetAssemblies();
#endif
            return assemblies.FirstOrDefault(loaded => !loaded.IsDynamic && loaded.GetName().Name == assembly);
        }

        internal static Assembly LoadAssembly(byte[] assembly, byte[] symbols)
        {
#if UNITY_6000_7_OR_NEWER
            return UnityEngine.Assemblies.CurrentAssemblies.LoadFromBytes(assembly, symbols);
#else
            return Assembly.Load(assembly, symbols);
#endif
        }
    }
}
