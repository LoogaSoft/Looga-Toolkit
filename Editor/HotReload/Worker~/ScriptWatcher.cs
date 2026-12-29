using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LoogaSoft.HotReload.Worker
{
    /// <summary>
    /// Writes the path of each changed file to the standard output. An empty line means that Windows lost some changes. The Mono runtime of
    /// the editor cannot do this: its watcher scans all folders again and again.
    /// </summary>
    internal static class ScriptWatcher
    {
        internal static int Run(IReadOnlyList<string> folders)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            using var changes = new BlockingCollection<string>();
            FileSystemWatcher[] watchers = folders.Select(folder => Watch(folder, changes)).ToArray();
            new Thread(() => Write(changes)) { IsBackground = true }.Start();

            // The editor closes the input at the end.
            while (Console.In.ReadLine() != null)
            {
            }
            foreach (FileSystemWatcher watcher in watchers)
            {
                watcher.Dispose();
            }
            return 0;
        }

        private static void Write(BlockingCollection<string> changes)
        {
            foreach (string change in changes.GetConsumingEnumerable())
            {
                Console.Out.WriteLine(change);
            }
        }

        private static FileSystemWatcher Watch(string folder, BlockingCollection<string> changes)
        {
            var watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true, InternalBufferSize = 65536,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
            };
            void Add(string path)
            {
                if (IsUnityFile(Path.GetRelativePath(folder, path)) && !Directory.Exists(path)) changes.Add(path);
            }
            watcher.Changed += (_, change) => Add(change.FullPath);
            watcher.Created += (_, change) => Add(change.FullPath);
            watcher.Deleted += (_, change) => Add(change.FullPath);
            watcher.Renamed += (_, change) =>
            {
                Add(change.OldFullPath);
                Add(change.FullPath);
            };
            watcher.Error += (_, _) => changes.Add("");
            watcher.EnableRaisingEvents = true;
            return watcher;
        }

        // Unity ignores hidden folders and folders such as Worker~.
        private static bool IsUnityFile(string path)
        {
            return !path.Split('/', '\\').Any(part => part.EndsWith('~') || part.StartsWith('.') || part.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        }
    }
}
