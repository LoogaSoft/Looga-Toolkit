using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace LoogaSoft.HotReload.Worker
{
    /// <summary>Compiles the scripts, compares the result with the loaded assembly and writes the patch.</summary>
    public sealed class PatchService
    {
        private readonly Dictionary<string, ScriptCompiler> _compilers = new();

        public Response Create(Request request)
        {
            var response = new Response();
            var watch = Stopwatch.StartNew();
            if (!_compilers.TryGetValue(request.Arguments, out ScriptCompiler compiler))
            {
                _compilers[request.Arguments] = compiler = new ScriptCompiler(request.Arguments);
            }
            foreach (string script in request.Scripts)
            {
                if (!File.Exists(script)) response.ReloadReasons.Add($"{Path.GetFileName(script)}: removed script");
                else if (!compiler.Contains(script)) response.ReloadReasons.Add($"{Path.GetFileName(script)}: new script");
            }
            if (response.ReloadReasons.Count > 0) return response;

            using var assembly = new MemoryStream();
            using var symbols = new MemoryStream();
            response.Errors = compiler.Compile(assembly, symbols);
            response.CompileMs = (int)watch.ElapsedMilliseconds;
            if (response.Errors.Count > 0) return response;

            watch.Restart();
            assembly.Position = 0;
            symbols.Position = 0;
            using var resolver = new References(request.Arguments);
            using ModuleDefinition oldModule = ModuleDefinition.ReadModule(new MemoryStream(File.ReadAllBytes(request.Baseline)),
                new ReaderParameters { AssemblyResolver = resolver });
            using ModuleDefinition newModule = ModuleDefinition.ReadModule(assembly, new ReaderParameters
            {
                AssemblyResolver = resolver, ReadSymbols = true, SymbolStream = symbols, SymbolReaderProvider = new PortablePdbReaderProvider()
            });

            var changes = new AssemblyChanges(oldModule, newModule, request.Inlines);
            if (request.All) changes.AddAll();
            else changes.Find(request.BaselineFolder);
            response.BaselineId = oldModule.Mvid.ToString();
            response.ReloadReasons = changes.ReloadReasons;
            response.Methods = changes.Changed.Select(AssemblyChanges.GetName).ToList();
            if (changes.ReloadReasons.Count == 0 && changes.Changed.Count > 0)
            {
                var writer = new PatchWriter(newModule, changes, request.PatchName, resolver);
                (byte[] patch, byte[] patchSymbols) = writer.Write();
                response.Assembly = Convert.ToBase64String(patch);
                response.Symbols = Convert.ToBase64String(patchSymbols);
            }
            response.PatchMs = (int)watch.ElapsedMilliseconds;
            return response;
        }

        // Unchanged scripts must give no change. This test compares the assemblies of a project with their own scripts.
        public int Verify(string folder, string[] names)
        {
            int failures = 0;
            foreach (string arguments in Directory.GetFiles(folder, "*.rsp").Where(file => !file.EndsWith(".dll.mvfrm.rsp")).OrderBy(file => file))
            {
                string name = Path.GetFileNameWithoutExtension(arguments);
                if (names.Length > 0 && !names.Any(name.Contains)) continue;

                Response response;
                try
                {
                    response = Create(new Request
                    {
                        Arguments = arguments, Baseline = Path.Combine(folder, name + ".dll"), BaselineFolder = folder, PatchName = "Verify", Inlines = false
                    });
                }
                catch (Exception exception)
                {
                    response = new Response { Failure = exception.ToString() };
                }
                _compilers.Clear();
                bool same = response.Failure == null && response.Errors.Count + response.Methods.Count + response.ReloadReasons.Count == 0;
                if (!same) failures++;
                string detail = same ? "same" : string.Join("; ", new[] { response.Failure }.Concat(response.Errors).Concat(response.ReloadReasons)
                    .Concat(response.Methods).Where(text => text != null).Take(6));
                Console.WriteLine($"{name}: {response.CompileMs} + {response.PatchMs} ms, {detail}");
            }
            Console.WriteLine($"{failures} assemblies are different");
            return failures;
        }

        /// <summary>Finds the assemblies that the compiler arguments name.</summary>
        private sealed class References : BaseAssemblyResolver
        {
            private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
            private readonly Dictionary<string, AssemblyDefinition> _assemblies = new(StringComparer.OrdinalIgnoreCase);

            public References(string arguments)
            {
                foreach (string line in File.ReadLines(arguments))
                {
                    if (!line.StartsWith("-r:") && !line.StartsWith("/r:")) continue;

                    string file = line[3..].Trim('"');
                    string name = Path.GetFileNameWithoutExtension(file);
                    _files[name.EndsWith(".ref") ? name[..^4] : name] = file;
                }
            }

            public override AssemblyDefinition Resolve(AssemblyNameReference name, ReaderParameters parameters)
            {
                if (_assemblies.TryGetValue(name.Name, out AssemblyDefinition assembly)) return assembly;
                if (!_files.TryGetValue(name.Name, out string file)) throw new AssemblyResolutionException(name);

                return _assemblies[name.Name] = AssemblyDefinition.ReadAssembly(file, new ReaderParameters { AssemblyResolver = this });
            }

            protected override void Dispose(bool disposing)
            {
                foreach (AssemblyDefinition assembly in _assemblies.Values)
                {
                    assembly.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
