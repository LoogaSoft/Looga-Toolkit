using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.HotReload
{
    /// <summary>A request to the helper program. See Worker~/Worker.cs.</summary>
    [Serializable]
    internal sealed class HotReloadRequest
    {
        public int Id;
        public string Arguments;
        public string[] Scripts = Array.Empty<string>();
        public string Baseline;
        public string BaselineFolder;
        public string PatchName;
        public bool Inlines;
        public bool All;
    }

    /// <summary>The answer of the helper program. See Worker~/Worker.cs.</summary>
    [Serializable]
    internal sealed class HotReloadResponse
    {
        public int Id;
        public string Assembly;
        public string Symbols;
        public string BaselineId;
        public string[] Methods = Array.Empty<string>();
        public string[] ReloadReasons = Array.Empty<string>();
        public string[] Errors = Array.Empty<string>();
        public string Failure;
        public int CompileMs;
        public int PatchMs;
    }

    /// <summary>
    /// The helper program that compiles scripts and writes patches. It is a separate process, because the script memory of the editor never
    /// shrinks. The compiler of the Unity editor builds it from Worker~ into the Library folder at the first use.
    /// </summary>
    internal sealed class HotReloadWorker : IDisposable
    {
        private const string Name = "LoogaHotReload";

        private readonly object _lock = new();
        private readonly string _editorData = EditorApplication.applicationContentsPath;
        private readonly string _sourceFolder = GetSourceFolder();
        private Process _process;
        private Process _watcher;
        private bool _isDisposed;
        private int _requests;

        /// <summary>Sends a request and waits for its answer on another thread.</summary>
        internal Task<HotReloadResponse> Send(HotReloadRequest request)
        {
            return Task.Run(() =>
            {
                lock (_lock)
                {
                    try
                    {
                        return Exchange(request);
                    }
                    catch (Exception exception)
                    {
                        End(ref _process);
                        return new HotReloadResponse { Failure = exception.Message };
                    }
                }
            });
        }

        /// <summary>
        /// Reports each changed file in the folders, on another thread. An empty path means that some changes are unknown.
        /// </summary>
        internal Task Watch(IEnumerable<string> folders, Action<string> onChange)
        {
            string arguments = "watch " + string.Join(" ", folders.Select(folder => $"\"{folder}\""));
            return Task.Run(() =>
            {
                lock (_lock)
                {
                    if (_isDisposed) return;

                    _watcher = Start(arguments);
                }
                _watcher.OutputDataReceived += (_, line) =>
                {
                    if (line.Data != null) onChange(line.Data);
                };
                _watcher.BeginOutputReadLine();
                // The editor can end while the process starts.
                if (_isDisposed) End(ref _watcher);
            });
        }

        public void Dispose()
        {
            // Without the lock: a request can wait for the compiler now, and the processes must end with the scripts of the editor.
            _isDisposed = true;
            End(ref _process);
            End(ref _watcher);
        }

        private HotReloadResponse Exchange(HotReloadRequest request)
        {
            if (_process == null || _process.HasExited) _process = Start("");
            request.Id = ++_requests;
            byte[] line = Encoding.UTF8.GetBytes(JsonUtility.ToJson(request) + "\n");
            _process.StandardInput.BaseStream.Write(line, 0, line.Length);
            _process.StandardInput.BaseStream.Flush();
            string answer = _process.StandardOutput.ReadLine();
            if (answer == null) throw new IOException("The hot reload program stopped. " + _process.StandardError.ReadToEnd());

            return JsonUtility.FromJson<HotReloadResponse>(answer);
        }

        private static void End(ref Process field)
        {
            Process process = field;
            field = null;
            if (process == null) return;

            try
            {
                if (!process.HasExited) process.Kill();
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // The process ended at the same time.
            }
            process.Dispose();
        }

        #region Program
        private Process Start(string arguments)
        {
            string compiler = FindCompiler();
            string cecil = Path.Combine(_editorData, "Tools/BuildPipeline/Compilation/Unity.CompilationPipeline.Common");
            string program = Build(compiler, cecil);
            return StartDotNet($"exec \"{program}\" \"{compiler}\" \"{cecil}\" {arguments}");
        }

        private string FindCompiler()
        {
            string sdks = Path.Combine(_editorData, "DotNetSdk/sdk");
            string folder = Directory.Exists(sdks) ? Directory.GetDirectories(sdks).Select(sdk => Path.Combine(sdk, "Roslyn/bincore"))
                .LastOrDefault(path => File.Exists(Path.Combine(path, "csc.dll"))) : null;
            return folder ?? throw new NotSupportedException("This Unity version has no compiler that the hot reload knows.");
        }

        // The folder name contains the version of the sources and of the editor, so a new version builds the program again.
        private string Build(string compiler, string cecil)
        {
            string[] sources = Directory.GetFiles(_sourceFolder, "*.cs").OrderBy(file => file, StringComparer.Ordinal).ToArray();
            string text = compiler + string.Concat(sources.Select(File.ReadAllText));
            using var hash = MD5.Create();
            string version = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text)), 0, 6).Replace("-", "");
            string root = Path.GetFullPath("Library/LoogaHotReload");
            string folder = Path.Combine(root, "Program " + version);
            string program = Path.Combine(folder, Name + ".dll");
            // The compiler writes this file last.
            string settings = Path.Combine(folder, Name + ".runtimeconfig.json");
            if (File.Exists(settings)) return program;

            Directory.CreateDirectory(folder);
            string runtime = Directory.GetDirectories(Path.Combine(_editorData, "DotNetSdk/shared/Microsoft.NETCore.App")).Last();
            var arguments = new List<string> { "-target:exe", "-optimize+", "-nologo", $"-out:\"{program}\"" };
            arguments.AddRange(Directory.GetFiles(runtime, "*.dll").Where(IsManaged).Select(file => $"-r:\"{file}\""));
            arguments.AddRange(new[] { "Microsoft.CodeAnalysis", "Microsoft.CodeAnalysis.CSharp" }.Select(name => $"-r:\"{compiler}/{name}.dll\""));
            arguments.AddRange(new[] { "Mono.Cecil", "Mono.Cecil.Rocks" }.Select(name => $"-r:\"{cecil}/{name}.dll\""));
            arguments.AddRange(sources.Select(file => $"\"{file}\""));
            string argumentsFile = Path.Combine(folder, "build.rsp");
            File.WriteAllLines(argumentsFile, arguments);
            Compile(argumentsFile);
            string[] frameworkVersion = Path.GetFileName(runtime).Split('.');
            File.WriteAllText(settings, "{\"runtimeOptions\":{\"tfm\":\"net" + frameworkVersion[0] + ".0\",\"framework\":" +
                "{\"name\":\"Microsoft.NETCore.App\",\"version\":\"" + frameworkVersion[0] + ".0.0\"}}}");
            DeleteOldPrograms(root, folder);
            return program;
        }

        private static void DeleteOldPrograms(string root, string current)
        {
            foreach (string folder in Directory.GetDirectories(root, "Program *").Where(folder => folder != current))
            {
                try
                {
                    Directory.Delete(folder, true);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // The program still runs. The next version deletes it.
                }
            }
        }

        /// <summary>Runs the compiler of the Unity editor with a file of arguments.</summary>
        internal void Compile(string argumentsFile)
        {
            using Process process = StartDotNet($"exec \"{FindCompiler()}/csc.dll\" \"@{argumentsFile}\"");
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException("The compiler found errors.\n" + output);
        }

        private static bool IsManaged(string file)
        {
            string name = Path.GetFileName(file);
            return !name.Contains(".Native.") && (name.StartsWith("System.") || name.StartsWith("Microsoft.Win32") || name is "netstandard.dll" or "mscorlib.dll");
        }

        private Process StartDotNet(string arguments)
        {
            string file = Path.Combine(_editorData, "DotNetSdk/dotnet" + (Path.DirectorySeparatorChar == '\\' ? ".exe" : ""));
            return Process.Start(new ProcessStartInfo(file, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            });
        }

        private static string GetSourceFolder([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)), "Worker~");
        #endregion
    }
}
