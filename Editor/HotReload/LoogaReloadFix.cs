using UnityEditor;
using UnityEngine;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Keeps script reloads fast and their memory small in a long editor session. Without it, the Mono runtime of Unity makes each reload slower
    /// than the one before, and each reload leaves texts in the memory.
    /// </summary>
    [InitializeOnLoad]
    internal static class LoogaReloadFix
    {
        private const string WarnedKey = "LoogaReloadFix.Warned";

        static LoogaReloadFix()
        {
#if UNITY_EDITOR_WIN && ENABLE_MONO
            // The import workers of Unity load the scripts too.
            if (AssetDatabase.IsAssetImportWorkerProcess()) return;

            bool isFast = MonoListSearch.SetFast(true);
            bool freesTexts = MonoSignatureText.SetFixed(true);
            if (isFast && freesTexts || SessionState.GetBool(WarnedKey, false)) return;

            SessionState.SetBool(WarnedKey, true);
            string result = isFast ? "take more memory" : freesTexts ? "get slower" : "get slower and take more memory";
            Debug.LogWarning($"Looga Toolkit: a part of the script reload fix does nothing in Unity {Application.unityVersion}, because the Mono " +
                $"runtime of this version is different. Script reloads {result} in a long session.");
#endif
        }
    }
}
