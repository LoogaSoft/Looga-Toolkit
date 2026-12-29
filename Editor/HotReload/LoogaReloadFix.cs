using UnityEditor;
using UnityEngine;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Keeps script reloads fast in a long editor session. Without it, the Mono runtime of Unity makes each reload slower than the one before.
    /// </summary>
    [InitializeOnLoad]
    internal static class LoogaReloadFix
    {
        private const string WarnedKey = "LoogaReloadFix.Warned";

        static LoogaReloadFix()
        {
#if UNITY_EDITOR_WIN && ENABLE_MONO
            // The import workers of Unity load the scripts too.
            if (AssetDatabase.IsAssetImportWorkerProcess() || MonoListSearch.SetFast(true) || SessionState.GetBool(WarnedKey, false)) return;

            SessionState.SetBool(WarnedKey, true);
            Debug.LogWarning($"Looga Toolkit: the script reload fix does nothing in Unity {Application.unityVersion}, because the Mono runtime " +
                "of this version is different. Script reloads get slower in a long session.");
#endif
        }
    }
}
