using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace LoogaSoft.ScriptMemory
{
    /// <summary>
    /// Finds the code that makes the script heap grow. The heap gets smaller only when the editor closes, so each growth stays. While the trace is
    /// on, it writes one line with the calling methods for each growth, and for each large script object, into Logs/ScriptMemory.
    /// </summary>
    /// <remarks>
    /// The trace also sees worker threads and script reloads. The object of a line is the one that did not fit. Other objects that the code made
    /// before it can have filled the heap, so read the large objects of the same time too.
    /// </remarks>
    [InitializeOnLoad]
    public static class LoogaScriptMemoryTrace
    {
        /// <summary>The smallest script object that the file of the large objects lists, in bytes.</summary>
        public const int SmallestBlock = 1 << 20;

        private const string MenuPath = "LoogaSoft/Toolkit/Trace Script Memory";
        private const string EnabledKey = "LoogaScriptMemoryTrace.Enabled";
        private const string WarnedKey = "LoogaScriptMemoryTrace.Warned";
        private const string Folder = "Logs/ScriptMemory";
        private const string GrowthName = " growth.tsv";
        private const string BlockName = " large objects.tsv";
        private const int KeptSessions = 10;
        private const double Megabyte = 1024.0 * 1024.0;

        static LoogaScriptMemoryTrace()
        {
            // The import workers of Unity load the scripts too.
            if (IsEnabled && !AssetDatabase.IsAssetImportWorkerProcess()) Start(SmallestBlock);
        }

        /// <summary>The choice of the user. It is the same in all projects.</summary>
        public static bool IsEnabled
        {
            get => EditorPrefs.GetBool(EnabledKey, true);
            set
            {
                EditorPrefs.SetBool(EnabledKey, value);
                if (value) Start(SmallestBlock);
                else Stop();
            }
        }

        /// <summary>True while the trace writes lines.</summary>
        public static bool IsRunning { get; private set; }

        /// <summary>The file with each growth of the script heap in this editor session.</summary>
        public static string GrowthPath { get; } = Path.GetFullPath(Folder + "/" + SessionName + GrowthName);

        /// <summary>The file with the script objects of <see cref="SmallestBlock"/> or more in this editor session.</summary>
        public static string BlockPath { get; } = Path.GetFullPath(Folder + "/" + SessionName + BlockName);

        private static string SessionName
        {
            get
            {
                using Process process = Process.GetCurrentProcess();
                return process.StartTime.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>Reads each growth of the script heap between two local times.</summary>
        public static List<ScriptMemoryGrowth> Read(DateTime from, DateTime to)
        {
            var growths = new List<ScriptMemoryGrowth>();
            if (!File.Exists(GrowthPath)) return growths;

            using var reader = new StreamReader(new FileStream(GrowthPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
            while (reader.ReadLine() is { } line)
            {
                if (ScriptMemoryGrowth.TryParse(line, out ScriptMemoryGrowth growth) && growth.Time >= from && growth.Time <= to) growths.Add(growth);
            }
            return growths;
        }

        /// <summary>Names the methods with the most growth between two local times, for example "Type.Method 118 MB". Null without growth.</summary>
        public static string Describe(DateTime from, DateTime to, int methods = 3)
        {
            List<ScriptMemoryGrowth> growths = Read(from, to);
            if (growths.Count == 0) return null;

            return string.Join(", ", growths.GroupBy(growth => growth.Code).Select(group => (group.Key, Bytes: group.Sum(growth => growth.Bytes)))
                .OrderByDescending(item => item.Bytes).Take(methods)
                .Select(item => string.Format(CultureInfo.InvariantCulture, "{0} {1:F0} MB", item.Key, item.Bytes / Megabyte)));
        }

        internal static void Start(int smallestBlock)
        {
#if UNITY_EDITOR_WIN && ENABLE_MONO
            int error;
            try
            {
                Directory.CreateDirectory(Folder);
                if (!File.Exists(GrowthPath)) DeleteOldSessions();
                error = LoogaScriptMemoryStart(GrowthPath, BlockPath, (uint)smallestBlock);
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or IOException)
            {
                Warn(exception.Message);
                return;
            }
            IsRunning = error == 0;
            if (error != 0) Warn("error " + error);
#endif
        }

        internal static void Stop()
        {
#if UNITY_EDITOR_WIN && ENABLE_MONO
            if (!IsRunning) return;

            IsRunning = false;
            LoogaScriptMemoryStop();
#endif
        }

        private static void Warn(string reason)
        {
            if (SessionState.GetBool(WarnedKey, false)) return;

            SessionState.SetBool(WarnedKey, true);
            Debug.LogWarning($"Looga Toolkit: the script memory trace does not run in Unity {Application.unityVersion} ({reason}).");
        }

        // The names start with the time, so the order of the names is the order of the sessions.
        private static void DeleteOldSessions()
        {
            foreach (string name in new[] { GrowthName, BlockName })
            {
                foreach (string path in Directory.GetFiles(Folder, "*" + name).OrderByDescending(path => path, StringComparer.Ordinal).Skip(KeptSessions - 1))
                {
                    File.Delete(path);
                }
            }
        }

        [MenuItem(MenuPath, priority = 27)]
        private static void Toggle()
        {
            IsEnabled = !IsEnabled;
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateToggle()
        {
            Menu.SetChecked(MenuPath, IsEnabled);
#if UNITY_EDITOR_WIN && ENABLE_MONO
            return true;
#else
            return false;
#endif
        }

#if UNITY_EDITOR_WIN && ENABLE_MONO
        private const string Library = "LoogaScriptMemoryTrace";

        [DllImport(Library, CharSet = CharSet.Unicode)]
        private static extern int LoogaScriptMemoryStart(string growthPath, string blockPath, uint smallestBlock);

        [DllImport(Library)]
        private static extern void LoogaScriptMemoryStop();
#endif
    }
}
