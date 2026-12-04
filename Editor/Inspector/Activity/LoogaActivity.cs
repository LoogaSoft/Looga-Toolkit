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
    /// A source from <see cref="RegisterWork"/> also tells if its work waits to start or runs. After each script load,
    /// <see cref="LoadSettled"/> is raised once, when no such source has pending work.
    /// </remarks>
    public static class LoogaActivity
    {
        private const double PollInterval = 0.25;
        private const string ShaderSource = "Unity/Shaders";
        // The load settles after this many reads in a row without pending work. Two reads let one system give its work
        // to the next one in a later editor frame.
        private const int SettledReads = 2;

        // Progress task of a source and the description that it shows.
        private sealed class Task
        {
            internal int Id;
            internal string Description;
        }

        // A source adds its entries and returns true while its work waits or runs. Sources from Register return false.
        private static readonly Dictionary<string, Func<List<string>, bool>> _sources = new();
        private static readonly Dictionary<string, Task> _tasks = new();
        private static readonly List<string> _entries = new();
        private static readonly List<string> _next = new();
        private static readonly List<string> _pending = new();
        private static readonly List<string> _nextPending = new();
        private static double _nextPoll;
        private static int _quietReads;

        /// <summary>Raised after the entries change.</summary>
        public static event Action Changed;

        /// <summary>
        /// Raised once after each script load, when the sources from <see cref="RegisterWork"/> report no pending work
        /// in two reads in a row.
        /// </summary>
        public static event Action LoadSettled;

        /// <summary>The entries of the last read, one line for each task that runs.</summary>
        public static IReadOnlyList<string> Entries => _entries;

        /// <summary>The keys of the sources with pending work at the last read.</summary>
        public static IReadOnlyList<string> PendingWork => _pending;

        /// <summary>True after <see cref="LoadSettled"/> was raised for this script load.</summary>
        public static bool IsLoadSettled { get; private set; }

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
            if (source == null) return;
            RegisterSource(key, entries =>
            {
                source(entries);
                return false;
            });
        }

        /// <summary>
        /// Registers a source as <see cref="Register"/> does, for work that <see cref="LoadSettled"/> waits for. The
        /// source returns true while its work waits to start or runs, for example a terrain update that waits for its
        /// sources. It must return false on its own when the work ends, also when the work cannot run.
        /// </summary>
        public static void RegisterWork(string key, Func<List<string>, bool> source)
        {
            RegisterSource(key, source);
        }

        private static void RegisterSource(string key, Func<List<string>, bool> source)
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
            _nextPending.Clear();
            foreach (KeyValuePair<string, Func<List<string>, bool>> source in _sources)
            {
                int first = _next.Count;
                try
                {
                    if (source.Value(_next))
                    {
                        _nextPending.Add(source.Key);
                    }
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
            _pending.Clear();
            _pending.AddRange(_nextPending);
            if (!SameEntries())
            {
                _entries.Clear();
                _entries.AddRange(_next);
                Changed?.Invoke();
            }
            UpdateLoadSettled();
        }

        // Script compilation and asset imports can start more work, so the load does not settle during them.
        private static void UpdateLoadSettled()
        {
            if (IsLoadSettled) return;
            bool quiet = _pending.Count == 0 && !EditorApplication.isCompiling && !EditorApplication.isUpdating;
            _quietReads = quiet ? _quietReads + 1 : 0;
            if (_quietReads < SettledReads) return;
            IsLoadSettled = true;
            LoadSettled?.Invoke();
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
