using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditorInternal;
using UnityEngine;
using Assembly = System.Reflection.Assembly;
using Debug = UnityEngine.Debug;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Applies changed scripts to the running editor in a few seconds, without a script reload. The objects, the static data and Play
    /// mode stay as they are. When a change needs a script reload, for example a new field, the editor does the normal reload.
    /// </summary>
    /// <remarks>
    /// While it is on, the automatic refresh of Unity is off, because the refresh would reload all scripts. This class does the refresh of
    /// the other files instead, when the editor gets the focus. Assets > Refresh always does the full script reload.
    /// </remarks>
    [InitializeOnLoad]
    public static class LoogaHotReload
    {
        private const string MenuPath = "LoogaSoft/Toolkit/Hot Reload";
        private const string EnabledKey = "LoogaHotReload.Enabled";
        private const string AutoRefreshKey = "kAutoRefreshMode";
        private const string BaselineFolder = "Library/LoogaHotReload/Baseline";
        // Script editors write a file in several steps. This is the wait after the last one, in milliseconds.
        private const int WriteDelay = 150;

        private static readonly ConcurrentQueue<string> _events = new();
        private static readonly HashSet<string> _scripts = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _otherFiles = new(StringComparer.OrdinalIgnoreCase);
        // An editor without the focus does no updates for a long time. These two wake it.
        private static SynchronizationContext _mainThread;
        private static readonly Timer _wakeTimer = new(_ => Wake());
        // The assemblies with a patch in the editor now.
        private static readonly HashSet<string> _patched = new();
        private static HotReloadWorker _worker;
        private static Task _baseline;
        private static Task<HotReloadResponse[]> _work;
        private static string[] _workAssemblies;
        private static double _workStart;
        private static double _lastEvent;
        private static int _patches;
        private static bool _isHeld;
        private static bool _wasActive;
        // A refresh finds the files that changed before the watcher started.
        private static bool _needsRefresh;

        /// <summary>Raised after new code runs. The names have the form Type.Method.</summary>
        public static event Action<IReadOnlyList<string>> Patched;

        /// <summary>True when this editor can apply changed scripts. It needs the 64-bit Windows editor with Mono.</summary>
        public static bool IsSupported => MethodReplacement.IsSupported && MethodAccess.IsSupported;

        /// <summary>The choice of the user. It is the same in all projects.</summary>
        public static bool IsEnabled
        {
            get => IsSupported && EditorPrefs.GetBool(EnabledKey, false);
            set
            {
                if (value == IsEnabled) return;

                EditorPrefs.SetBool(EnabledKey, value);
                if (value) Start();
                else Stop(true);
            }
        }

        /// <summary>True when the editor runs code that the script assemblies do not have yet.</summary>
        public static bool HasPatches => _patched.Count > 0;

        static LoogaHotReload()
        {
            // The import workers of Unity load the scripts too.
            if (IsEnabled && !Application.isBatchMode && !AssetDatabase.IsAssetImportWorkerProcess()) Start();
        }

        [MenuItem(MenuPath, priority = 26)]
        private static void Toggle()
        {
            IsEnabled = !IsEnabled;
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateToggle()
        {
            Menu.SetChecked(MenuPath, IsEnabled);
            return IsSupported;
        }

        #region Start and stop
        private static void Start()
        {
            _worker = new HotReloadWorker();
            // The next compilation of Unity overwrites the files that belong to the loaded assemblies.
            string[] assemblies = GetProjectAssemblies();
            _baseline = Task.Run(() => CopyBaseline(assemblies));
            _worker.Watch(GetScriptFolders(), OnFileChanged);
            _needsRefresh = true;
            _wasActive = InternalEditorUtility.isApplicationActive;
            Hold(true);
            EditorApplication.update += Update;
            AssemblyReloadEvents.beforeAssemblyReload += StopForReload;
            EditorApplication.quitting += StopForReload;
            LoogaActivity.Register("Hot Reload", AddActivity);
        }

        private static void StopForReload() => Stop(false);

        private static void Stop(bool refresh)
        {
            EditorApplication.update -= Update;
            AssemblyReloadEvents.beforeAssemblyReload -= StopForReload;
            EditorApplication.quitting -= StopForReload;
            LoogaActivity.Unregister("Hot Reload");
            _worker?.Dispose();
            _worker = null;
            _work = null;
            Hold(false);
            if (refresh && HasPatches) AssetDatabase.Refresh();
        }

        private static void Hold(bool hold)
        {
            if (hold == _isHeld) return;

            _isHeld = hold;
            if (hold) AssetDatabase.DisallowAutoRefresh();
            else AssetDatabase.AllowAutoRefresh();
        }

        private static IEnumerable<string> GetScriptFolders()
        {
            return PackageInfo.GetAllRegisteredPackages()
                .Where(package => package.source is UnityEditor.PackageManager.PackageSource.Local or UnityEditor.PackageManager.PackageSource.Embedded)
                .Select(package => package.resolvedPath).Append(Application.dataPath);
        }

        private static string[] GetProjectAssemblies()
        {
            return CompilationPipeline.GetAssemblies(AssembliesType.Editor)
                .Where(assembly => assembly.sourceFiles.Any(file => !Path.GetFullPath(file).Contains("PackageCache")))
                .Select(assembly => assembly.name).ToArray();
        }

        private static void CopyBaseline(string[] assemblies)
        {
            Directory.CreateDirectory(BaselineFolder);
            foreach (string assembly in assemblies)
            {
                string folder = HotReloadPatch.FindBuildFolder(assembly);
                if (folder == null) continue;

                var source = new FileInfo($"{folder}/{assembly}.dll");
                var target = new FileInfo($"{BaselineFolder}/{assembly}.dll");
                if (target.Exists && target.LastWriteTimeUtc == source.LastWriteTimeUtc && target.Length == source.Length) continue;

                source.CopyTo(target.FullName, true);
            }
        }
        #endregion

        #region Files
        private static void OnFileChanged(string path)
        {
            _events.Enqueue(path);
            // Each change starts the wait again.
            _wakeTimer.Change(WriteDelay + 50, Timeout.Infinite);
        }

        private static void Wake() => _mainThread?.Post(_ => Update(), null);

        private static void ReadEvents(bool isActive)
        {
            while (_events.TryDequeue(out string path))
            {
                if (path.Length == 0)
                {
                    _needsRefresh = true;
                }
                else if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                {
                    _scripts.Add(path);
                    _lastEvent = EditorApplication.timeSinceStartup;
                }
                else if (!isActive)
                {
                    _otherFiles.Add(path);
                }
            }
        }

        // As the automatic refresh of Unity: other programs change files while the editor does not have the focus.
        private static void RefreshOtherFiles()
        {
            if (!HasPatches)
            {
                if (_needsRefresh || _otherFiles.Count > 0) Refresh();
                return;
            }
            // A refresh would also reload the scripts. New and changed files can import alone.
            string[] paths = _otherFiles.Where(File.Exists).Select(GetAssetPath)
                .Where(path => !string.IsNullOrEmpty(path) && !path.EndsWith(".meta")).ToArray();
            _otherFiles.Clear();
            foreach (string path in paths)
            {
                AssetDatabase.ImportAsset(path);
            }
        }

        // The path that starts with Assets or Packages.
        private static string GetAssetPath(string file)
        {
            string path = file.Replace('\\', '/');
            string projectPath = FileUtil.GetProjectRelativePath(path);
            return projectPath.Length > 0 ? projectPath : FileUtil.GetLogicalPath(path);
        }

        private static void Refresh()
        {
            // The choice in Preferences > Asset Pipeline: off, on, or on outside Play mode.
            int mode = EditorPrefs.GetInt(AutoRefreshKey, 1);
            if (mode == 0 || mode == 2 && EditorApplication.isPlaying) return;

            _otherFiles.Clear();
            _needsRefresh = false;
            AssetDatabase.Refresh();
        }
        #endregion

        #region Patches
        private static void Update()
        {
            if (_worker == null) return;

            _mainThread ??= SynchronizationContext.Current;
            bool isActive = InternalEditorUtility.isApplicationActive;
            ReadEvents(isActive);
            if (EditorApplication.isCompiling || EditorApplication.isUpdating) return;

            if (_work != null)
            {
                if (_work.IsCompleted) Finish();
                return;
            }
            if (_scripts.Count > 0)
            {
                if ((EditorApplication.timeSinceStartup - _lastEvent) * 1000 > WriteDelay) Begin();
                return;
            }
            if (isActive && !_wasActive) RefreshOtherFiles();
            _wasActive = isActive;
        }

        private static void Begin()
        {
            string[] scripts = _scripts.ToArray();
            _scripts.Clear();
            var assemblies = new Dictionary<string, List<string>>();
            foreach (string script in scripts)
            {
                string file = CompilationPipeline.GetAssemblyNameFromScriptPath(GetAssetPath(script));
                if (string.IsNullOrEmpty(file)) continue;

                string assembly = Path.GetFileNameWithoutExtension(file);
                if (!assemblies.TryGetValue(assembly, out List<string> list)) assemblies[assembly] = list = new List<string>();
                list.Add(script);
            }
            if (assemblies.Count == 0) return;

            _workStart = EditorApplication.timeSinceStartup;
            _workAssemblies = assemblies.Keys.ToArray();
            HotReloadRequest[] requests = assemblies.Select(pair => CreateRequest(pair.Key, pair.Value)).ToArray();
            HotReloadWorker worker = _worker;
            Task baseline = _baseline;
            _work = Task.Run(async () =>
            {
                await baseline;
                var responses = new HotReloadResponse[requests.Length];
                for (int index = 0; index < requests.Length; index++)
                {
                    responses[index] = await worker.Send(requests[index]);
                }
                return responses;
            });
            _work.ContinueWith(_ => Wake());
        }

        private static HotReloadRequest CreateRequest(string assembly, List<string> scripts)
        {
            string folder = HotReloadPatch.FindBuildFolder(assembly);
            return new HotReloadRequest
            {
                Arguments = Path.GetFullPath($"{folder ?? BaselineFolder}/{assembly}.rsp"),
                Scripts = scripts.ToArray(),
                Baseline = Path.GetFullPath($"{BaselineFolder}/{assembly}.dll"),
                BaselineFolder = Path.GetFullPath(BaselineFolder),
                PatchName = $"LoogaHotReload.{assembly}.{++_patches}",
                Inlines = HotReloadPatch.IsOptimized
            };
        }

        private static void Finish()
        {
            Task<HotReloadResponse[]> work = _work;
            _work = null;
            if (work.IsFaulted)
            {
                Reload(work.Exception?.GetBaseException().Message);
                return;
            }

            string[] errors = work.Result.SelectMany(response => response.Errors).ToArray();
            if (errors.Length > 0)
            {
                // A new member of one assembly is not visible to the others before Unity compiles all of them.
                if (_patched.Union(_workAssemblies).Count() > 1) Reload("the changes are in more than one assembly");
                else LogErrors(errors);
                return;
            }

            string reason = work.Result.Select((response, index) => GetReloadReason(response, _workAssemblies[index])).FirstOrDefault(text => text != null);
            if (reason != null)
            {
                Reload(reason);
                return;
            }
            Apply(work.Result);
        }

        private static string GetReloadReason(HotReloadResponse response, string assembly)
        {
            if (!string.IsNullOrEmpty(response.Failure)) return response.Failure;
            if (response.ReloadReasons.Length > 0) return string.Join(", ", response.ReloadReasons);

            Assembly loaded = HotReloadPatch.FindLoaded(assembly);
            return loaded == null || loaded.ManifestModule.ModuleVersionId.ToString() != response.BaselineId ? $"{assembly} is not the last build" : null;
        }

        private static void Apply(HotReloadResponse[] responses)
        {
            var methods = new List<string>();
            for (int index = 0; index < responses.Length; index++)
            {
                HotReloadResponse response = responses[index];
                // Without a patch, the scripts are the same as at the last script load.
                if (string.IsNullOrEmpty(response.Assembly) && !_patched.Contains(_workAssemblies[index])) continue;

                string reason = HotReloadPatch.Apply(_workAssemblies[index], response);
                if (reason != null)
                {
                    Reload(reason);
                    return;
                }
                _patched.Add(_workAssemblies[index]);
                methods.AddRange(response.Methods);
            }
            if (methods.Count == 0 && !HasPatches) return;

            string list = methods.Count == 0 ? "back to the code of the last script reload"
                : $"{methods.Count} methods: " + string.Join(", ", methods.Take(8)) + (methods.Count > 8 ? "..." : "");
            Debug.Log($"[Hot Reload] {EditorApplication.timeSinceStartup - _workStart:F1} s, {list}");
            InternalEditorUtility.RepaintAllViews();
            Patched?.Invoke(methods);
        }

        private static void Reload(string reason)
        {
            Debug.Log($"[Hot Reload] Script reload: {reason}");
            _patched.Clear();
            _needsRefresh = true;
            // Unity also refreshes only with the focus. The next focus does it then.
            if (InternalEditorUtility.isApplicationActive) Refresh();
        }

        private static void LogErrors(string[] errors)
        {
            foreach (string error in errors.Take(20))
            {
                Debug.LogError($"[Hot Reload] {error}");
            }
        }

        private static void AddActivity(List<string> entries)
        {
            if (_work != null) entries.Add("Hot Reload: " + string.Join(", ", _workAssemblies));
        }
        #endregion
    }
}
