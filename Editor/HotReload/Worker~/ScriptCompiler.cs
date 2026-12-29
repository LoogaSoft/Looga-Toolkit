using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace LoogaSoft.HotReload.Worker
{
    /// <summary>Compiles one assembly with the arguments of Unity. The parsed scripts stay, so a later compilation is fast.</summary>
    public sealed class ScriptCompiler
    {
        private static readonly Encoding s_utf8 = new UTF8Encoding(false, true);

        private readonly CSharpCommandLineArguments _arguments;
        private readonly Dictionary<string, DateTime> _times = new();
        private readonly Dictionary<string, SyntaxTree> _trees = new();
        private CSharpCompilation _compilation;
        private GeneratorDriver _generators;

        public ScriptCompiler(string argumentsFile)
        {
            string folder = Directory.GetCurrentDirectory();
            string[] arguments = File.Exists(argumentsFile + "2") ?
                new[] { "@" + argumentsFile, "@" + argumentsFile + "2" } : new[] { "@" + argumentsFile };
            _arguments = CSharpCommandLineParser.Default.Parse(arguments, folder, null);
            _compilation = CSharpCompilation.Create(_arguments.CompilationName, null,
                _arguments.MetadataReferences.Select(reference => MetadataReference.CreateFromFile(reference.Reference, reference.Properties)),
                _arguments.CompilationOptions);
            _generators = CreateGenerators();
        }

        /// <summary>True when the assembly of the last script load had this script.</summary>
        public bool Contains(string path)
        {
            path = Path.GetFullPath(path);
            return _arguments.SourceFiles.Any(file => string.Equals(Path.GetFullPath(file.Path), path, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Compiles the scripts as they are on the disk now. Returns the errors.</summary>
        public List<string> Compile(Stream assembly, Stream symbols)
        {
            foreach (CommandLineSourceFile file in _arguments.SourceFiles)
            {
                DateTime time = File.GetLastWriteTimeUtc(file.Path);
                if (_times.TryGetValue(file.Path, out DateTime oldTime) && time == oldTime) continue;

                // The path must be the same as in the build of Unity, because some calls contain it (CallerFilePath).
                SyntaxTree tree = CSharpSyntaxTree.ParseText(ReadText(file.Path), _arguments.ParseOptions, Path.GetFullPath(file.Path));
                _compilation = _trees.TryGetValue(file.Path, out SyntaxTree oldTree) ?
                    _compilation.ReplaceSyntaxTree(oldTree, tree) : _compilation.AddSyntaxTrees(tree);
                _trees[file.Path] = tree;
                _times[file.Path] = time;
            }

            Compilation compilation = _compilation;
            if (_generators != null)
            {
                _generators = _generators.RunGeneratorsAndUpdateCompilation(_compilation, out compilation, out _);
            }
            EmitOptions options = _arguments.EmitOptions.WithDebugInformationFormat(DebugInformationFormat.PortablePdb);
            EmitResult result = compilation.Emit(assembly, symbols, options: options);
            return result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(diagnostic => diagnostic.ToString()).ToList();
        }

        private static SourceText ReadText(string path)
        {
            // The script editor can still have the file open.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                return SourceText.From(stream, s_utf8, SourceHashAlgorithm.Sha256);
            }
            catch (DecoderFallbackException)
            {
                // As the compiler does it: a script that is not UTF-8 has the code page of Windows.
                stream.Position = 0;
                return SourceText.From(stream, CodePagesEncodingProvider.Instance.GetEncoding(0), SourceHashAlgorithm.Sha256);
            }
        }

        private GeneratorDriver CreateGenerators()
        {
            var loader = new AnalyzerLoader();
            ISourceGenerator[] generators = _arguments.AnalyzerReferences
                .SelectMany(reference => new AnalyzerFileReference(Path.GetFullPath(reference.FilePath), loader).GetGenerators(LanguageNames.CSharp))
                .ToArray();
            if (generators.Length == 0) return null;

            return CSharpGeneratorDriver.Create(generators,
                _arguments.AdditionalFiles.Select(file => (AdditionalText)new TextFile(file.Path)), _arguments.ParseOptions);
        }

        private sealed class AnalyzerLoader : IAnalyzerAssemblyLoader
        {
            public void AddDependencyLocation(string fullPath)
            {
            }

            public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
        }

        private sealed class TextFile : AdditionalText
        {
            public TextFile(string path)
            {
                Path = path;
            }

            public override string Path { get; }

            public override SourceText GetText(System.Threading.CancellationToken cancellationToken = default) => ReadText(Path);
        }
    }
}
