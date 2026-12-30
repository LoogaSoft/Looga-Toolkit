#if UNITY_EDITOR_WIN && ENABLE_MONO
using System;
using System.Runtime.InteropServices;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Pauses the automatic garbage collection from a script load until the load settles (<see cref="LoogaActivity.LoadSettled"/>).
    /// </summary>
    /// <remarks>
    /// The script load makes many new objects that stay. The incremental collector takes a part of its work at many of these allocations, but
    /// it finds almost nothing to free. After the pause it continues as before. A direct call of <see cref="GC.Collect()"/> works in the pause.
    /// The script heap never gets smaller, so the pause needs much free space in the heap, and it ends early when the space gets small.
    /// </remarks>
    [InitializeOnLoad]
    internal static class LoadCollectionPause
    {
        private const string Mono = "mono-2.0-bdwgc";
        // MonoGCMode of the Unity runtime.
        private const int AutomaticMode = 1;
        private const int ManualMode = 2;
        private const long StartFreeBytes = 2L << 30;
        private const long MinimumFreeBytes = 1L << 30;
        private const double MaximumSeconds = 60.0;
        private static double _end;

        static LoadCollectionPause()
        {
            // Without a window, the editor can end or block without an update that ends the pause.
            if (Application.isBatchMode || AssetDatabase.IsAssetImportWorkerProcess()) return;
            try
            {
                if (FreeBytes < StartFreeBytes) return;
                mono_unity_gc_set_mode(ManualMode);
            }
            catch (EntryPointNotFoundException)
            {
                // The runtime of this Unity version has no such mode. The load works without the pause.
                return;
            }
            IsPaused = true;
            _end = EditorApplication.timeSinceStartup + MaximumSeconds;
            EditorApplication.update += CheckEnd;
            LoogaActivity.LoadSettled += End;
            AssemblyReloadEvents.beforeAssemblyReload += End;
        }

        /// <summary>True while the automatic garbage collection is paused.</summary>
        internal static bool IsPaused { get; private set; }

        private static long FreeBytes => mono_gc_get_heap_size() - mono_gc_get_used_size();

        private static void CheckEnd()
        {
            if (EditorApplication.timeSinceStartup > _end || EditorApplication.isPlayingOrWillChangePlaymode || FreeBytes < MinimumFreeBytes)
            {
                End();
            }
        }

        private static void End()
        {
            if (!IsPaused) return;

            IsPaused = false;
            mono_unity_gc_set_mode(AutomaticMode);
            EditorApplication.update -= CheckEnd;
            LoogaActivity.LoadSettled -= End;
            AssemblyReloadEvents.beforeAssemblyReload -= End;
        }

        #region Mono
        [DllImport(Mono)]
        private static extern void mono_unity_gc_set_mode(int mode);

        [DllImport(Mono)]
        private static extern long mono_gc_get_heap_size();

        [DllImport(Mono)]
        private static extern long mono_gc_get_used_size();
        #endregion
    }
}
#endif
