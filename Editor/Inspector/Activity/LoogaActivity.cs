using System;
using System.Collections.Generic;
using UnityEditor;

namespace LoogaSoft.Inspector.Editor
{
    /// <summary>
    /// Collects the editor work that runs now, for example terrain updates, rebuilds or shader compilation. Each source
    /// with entries shows as a task in the progress bar at the bottom right of the editor. Window > General > Background
    /// Tasks lists all tasks with their entries.
    /// </summary>
    /// <remarks>
    /// Packages register sources from editor code. The registry reads every source a few times each second, so a
    /// source must be cheap: no scene searches, and no allocations when nothing runs.
    /// </remarks>
    public static class LoogaActivity
    {
        private const double PollInterval = 0.25;
        private const string ShaderSource = "Unity/Shaders";

        // Progress task of a source and the description that it shows.
        private sealed class Task
        {
            internal int Id;
            internal string Description;
        }

        private static readonly Dictionary<string, Action<List<string>>> _sources = new();
        private static readonly Dictionary<string, Task> _tasks = new();
        private static readonly List<string> _entries = new();
        private static readonly List<string> _next = new();
        private static double _nextPoll;

        /// <summary>Raised after the entries change.</summary>
        public static event Action Changed;

        /// <summary>The entries of the last read, one line for each task that runs.</summary>
        public static IReadOnlyList<string> Entries => _entries;

        [InitializeOnLoadMethod]
        private static void Initialize()
        {
            Register(ShaderSource, AddShaderCompilation);
            EditorApplication.update += Poll;
            // The progress tasks stay after a script reload, but their IDs do not.
            AssemblyReloadEvents.beforeAssemblyReload += RemoveTasks;
        }

        /// <summary>
        /// Registers a source. It adds one line for each task that runs now, for example "Stamps: placing terrains 8 of
        /// 37". A registration with the same key replaces the earlier one. The key is the name of its progress task.
        /// </summary>
        public static void Register(string key, Action<List<string>> source)
        {
            if (string.IsNullOrEmpty(key) || source == null) return;
            _sources[key] = source;
        }

        /// <summary>Removes the source of a key.</summary>
        public static void Unregister(string key)
        {
            if (key == null) return;
            _sources.Remove(key);
            RemoveTask(key);
        }

        private static void Poll()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < _nextPoll) return;
            _nextPoll = now + PollInterval;
            _next.Clear();
            foreach (KeyValuePair<string, Action<List<string>>> source in _sources)
            {
                int first = _next.Count;
                try
                {
                    source.Value(_next);
                }
                catch (Exception exception)
                {
                    _next.Add(source.Key + ": status failed (" + exception.Message + ")");
                }
                // Unity shows shader compilation in the progress bar itself.
                if (source.Key != ShaderSource)
                {
                    ShowTask(source.Key, first);
                }
            }
            if (SameEntries()) return;
            _entries.Clear();
            _entries.AddRange(_next);
            Changed?.Invoke();
        }

        // Shows the entries of a source from index first as its progress task, or removes the task without entries.
        private static void ShowTask(string key, int first)
        {
            int count = _next.Count - first;
            if (count == 0)
            {
                RemoveTask(key);
                return;
            }
            string description = count == 1 ? _next[first] : string.Join("; ", _next.GetRange(first, count));
            if (!_tasks.TryGetValue(key, out Task task) || !Progress.Exists(task.Id))
            {
                task = new Task
                {
                    Id = Progress.Start(key, description, Progress.Options.Indefinite),
                    Description = description
                };
                _tasks[key] = task;
            }
            else if (!string.Equals(task.Description, description, StringComparison.Ordinal))
            {
                Progress.SetDescription(task.Id, description);
                task.Description = description;
            }
        }

        private static void RemoveTask(string key)
        {
            if (!_tasks.Remove(key, out Task task)) return;
            if (Progress.Exists(task.Id))
            {
                Progress.Remove(task.Id);
            }
        }

        private static void RemoveTasks()
        {
            foreach (Task task in _tasks.Values)
            {
                if (Progress.Exists(task.Id))
                {
                    Progress.Remove(task.Id);
                }
            }
            _tasks.Clear();
        }

        private static bool SameEntries()
        {
            if (_next.Count != _entries.Count) return false;
            for (int index = 0; index < _next.Count; index++)
            {
                if (!string.Equals(_next[index], _entries[index], StringComparison.Ordinal)) return false;
            }
            return true;
        }

        private static void AddShaderCompilation(List<string> entries)
        {
            if (ShaderUtil.anythingCompiling)
            {
                entries.Add("Shaders: compiling variants");
            }
        }
    }
}
