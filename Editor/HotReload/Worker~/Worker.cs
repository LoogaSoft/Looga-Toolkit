using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace LoogaSoft.HotReload.Worker
{
    /// <summary>One changed assembly. The editor sends one request in each line of the standard input.</summary>
    public sealed class Request
    {
        public int Id { get; set; }
        /// <summary>The compiler arguments that Unity wrote for the assembly.</summary>
        public string Arguments { get; set; }
        /// <summary>The scripts that changed.</summary>
        public string[] Scripts { get; set; } = Array.Empty<string>();
        /// <summary>The assembly that the editor loaded, before the post-processors of Unity.</summary>
        public string Baseline { get; set; }
        /// <summary>The baselines of all assemblies that can call this one.</summary>
        public string BaselineFolder { get; set; }
        public string PatchName { get; set; }
        /// <summary>True when the editor runs optimized code, so small methods can be part of their callers.</summary>
        public bool Inlines { get; set; }
        /// <summary>For tests: replaces each method, also without a change.</summary>
        public bool All { get; set; }
    }

    /// <summary>The answer to one request, in one line of the standard output.</summary>
    public sealed class Response
    {
        public int Id { get; set; }
        /// <summary>The patch is ready (Assembly), nothing changed (no Assembly), or one of the lists says why not.</summary>
        public string Assembly { get; set; }
        public string Symbols { get; set; }
        /// <summary>The ID of the baseline. It must be the ID of the loaded assembly.</summary>
        public string BaselineId { get; set; }
        public List<string> Methods { get; set; } = new();
        /// <summary>Changes that only a script reload can apply.</summary>
        public List<string> ReloadReasons { get; set; } = new();
        public List<string> Errors { get; set; } = new();
        public string Failure { get; set; }
        public int CompileMs { get; set; }
        public int PatchMs { get; set; }
    }

    /// <summary>
    /// Makes small patch assemblies from changed scripts, for the hot reload of the Looga Toolkit. It runs outside the editor, so the
    /// compiler data does not stay in the script memory of the editor. It ends when the editor closes the standard input.
    /// </summary>
    public static class Program
    {
        // Arguments: the compiler folder and the Cecil folder of the Unity editor, then an optional mode.
        public static int Main(string[] arguments)
        {
            string[] folders = arguments.Take(2).ToArray();
            AssemblyLoadContext.Default.Resolving += (context, name) =>
            {
                string file = folders.Select(folder => Path.Combine(folder, name.Name + ".dll")).FirstOrDefault(File.Exists);
                return file != null ? context.LoadFromAssemblyPath(Path.GetFullPath(file)) : null;
            };
            return Run(arguments.Skip(2).ToArray());
        }

        private static int Run(string[] arguments)
        {
            if (arguments.Length > 0 && arguments[0] == "watch") return ScriptWatcher.Run(arguments.Skip(1).ToArray());

            var service = new PatchService();
            if (arguments.Length > 0 && arguments[0] == "verify") return service.Verify(arguments[1], arguments.Skip(2).ToArray());

            TextWriter output = Console.Out;
            // Nothing else can write between the answers.
            Console.SetOut(TextWriter.Null);
            string line;
            while ((line = Console.In.ReadLine()) != null)
            {
                if (line.Length == 0) continue;

                var request = JsonSerializer.Deserialize<Request>(line);
                Response response;
                try
                {
                    response = service.Create(request);
                }
                catch (Exception exception)
                {
                    response = new Response { Failure = exception.ToString() };
                }
                response.Id = request.Id;
                output.WriteLine(JsonSerializer.Serialize(response));
                output.Flush();
            }
            return 0;
        }
    }
}
