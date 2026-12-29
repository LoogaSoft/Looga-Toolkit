using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using NUnit.Framework;

namespace LoogaSoft.HotReload.Tests
{
    /// <summary>
    /// Each test builds a small assembly, loads it, changes its script and applies the patch. The scripts of the project do not change.
    /// </summary>
    public sealed class HotReloadTests
    {
        private const string Folder = "Temp/LoogaHotReloadTests";
        private const BindingFlags AllMembers = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private static int s_samples;
        private HotReloadWorker _worker;

        // One script in two versions. The marks /*1*/ and /*2*/ start a line that only this version has.
        private sealed class Sample
        {
            internal string Name;
            internal string Script;
            internal string Arguments;
            internal string Baseline;
            internal Assembly Loaded;

            internal object Call(string type, string method, object target = null, params object[] arguments)
            {
                return Loaded.GetType(type).GetMethod(method, AllMembers).Invoke(target, arguments);
            }

            internal object New(string type) => Activator.CreateInstance(Loaded.GetType(type), true);
        }

        [OneTimeSetUp]
        public void StartWorker()
        {
            if (!LoogaHotReload.IsSupported) Assert.Ignore("This editor cannot replace methods.");
            _worker = new HotReloadWorker();
        }

        [OneTimeTearDown]
        public void StopWorker()
        {
            _worker?.Dispose();
            if (Directory.Exists(Folder)) Directory.Delete(Folder, true);
        }

        #region Changes
        [Test]
        public void ChangedMethodUsesTheSameObject()
        {
            Sample sample = Load(@"
public class Thing
{
    private int _count = 5;
    private static int s_total = 100;
    private int Hidden { get; set; } = 7;
    public string Read(int a, float b, string c, double d, long e)
    {
/*1*/   return ""old"" + a;
/*2*/   _count += a; s_total += 1; Hidden *= 2; return $""{_count} {s_total} {Hidden} {a} {b} {c} {d} {e} {Secret(a)}"";
    }
    private static int Secret(int a) => a * 1000 + new Inner().Value;
    private class Inner { internal int Value = 3; }
}");
            object thing = sample.New("Thing");
            Assert.AreEqual("old1", sample.Call("Thing", "Read", thing, 1, 2f, "c", 3d, 4L));
            Apply(sample);
            Assert.AreEqual("6 101 14 1 2 c 3 4 1003", sample.Call("Thing", "Read", thing, 1, 2f, "c", 3d, 4L));
        }

        [Test]
        public void LambdasIteratorsAndTasks()
        {
            Sample sample = Load(@"
using System; using System.Collections.Generic; using System.Linq; using System.Threading.Tasks;
public class Thing
{
    private int _factor = 10;
    public string Run(int n)
    {
        int offset = n;
/*1*/   var a = Enumerable.Range(0, 3).Select(x => x + 1).Sum();
/*2*/   var a = Enumerable.Range(0, 3).Select(x => x + 2).Where(x => x > 2).Sum();
        var b = Enumerable.Range(0, 3).Select(x => x * _factor).Sum();
        var c = Enumerable.Range(0, 3).Select(x => x * _factor + offset).Sum();
/*1*/   int Local(int x) => x + offset;
/*2*/   int Local(int x) => x * offset * _factor;
        return $""{a} {b} {c} {Local(2)} {string.Join("","", Items(3))} {Later(n).Result}"";
    }
    private IEnumerable<int> Items(int n)
    {
        for (int i = 0; i < n; i++)
        {
/*1*/       yield return i;
/*2*/       yield return i * _factor;
        }
    }
    private async Task<int> Later(int n)
    {
        await Task.CompletedTask;
/*1*/   return n;
/*2*/   return n + _factor;
    }
}");
            object thing = sample.New("Thing");
            Assert.AreEqual("6 30 33 3 0,1,2 1", sample.Call("Thing", "Run", thing, 1));
            Apply(sample);
            Assert.AreEqual("7 30 33 20 0,10,20 11", sample.Call("Thing", "Run", thing, 1));
        }

        [Test]
        public void NewMembersAndTypes()
        {
            Sample sample = Load(@"
using System; using System.Collections.Generic; using System.Linq;
public class Thing
{
    private readonly List<int> _list = new List<int> { 4, 5 };
    private static int s_offset = 100;
    private interface IHidden { int Get(); }
/*2*/ private sealed class Hidden : IHidden { int IHidden.Get() => s_offset; }
/*2*/ private const int Extra = 40;
/*2*/ private enum Kind { None, Big = 9 }
/*2*/ private sealed class Pair<T> where T : struct { public T First; public int Count(IEnumerable<T> items) => items.Count(i => i.Equals(First)) + s_offset; }
/*2*/ private int Added(int value) => _list.Sum(x => x * value) + Extra;
/*2*/ private static int s_Get(string text) { switch (text) { case ""a"": return 1; case ""b"": return 2; case ""c"": return 3; case ""d"": return 4; case ""e"": return 5; case ""f"": return 6; case ""g"": return 7; default: return 0; } }
    public string Run()
    {
/*1*/   return ""old"";
/*2*/   var numbers = new[] { 11, 22, 33, 44, 55 }; var pair = new Pair<int> { First = 22 }; Func<int, int> f = Added;
/*2*/   var unnamed = new { A = 1, B = ""x"" };
/*2*/   return $""{Added(2)} {f(1)} {s_Get(""f"")} {numbers.Sum()} {pair.Count(numbers)} {Kind.Big} {unnamed} {((IHidden)new Hidden()).Get()}"";
    }
}");
            object thing = sample.New("Thing");
            Assert.AreEqual("old", sample.Call("Thing", "Run", thing));
            Apply(sample);
            Assert.AreEqual("58 49 6 165 101 Big { A = 1, B = x } 100", sample.Call("Thing", "Run", thing));
        }

        [Test]
        public void StructsVirtualMethodsAndLargeResults()
        {
            Sample sample = Load(@"
public struct Counter
{
    public int Value; public long A, B, C;
/*1*/ public void Add(int n) { Value += n; }
/*2*/ public void Add(int n) { Value += n * 10; A = 1; C = 3; }
}
public class Parent { public virtual string Name() => ""parent""; protected int Shared() => 3; }
public class Child : Parent
{
/*1*/ public override string Name() => ""child"";
/*2*/ public override string Name() => ""new child of "" + base.Name() + Shared();
/*1*/ public Counter Large(int a, float b) { return new Counter { Value = a, A = 1 }; }
/*2*/ public Counter Large(int a, float b) { return new Counter { Value = a * 2, A = 2, B = (long)b, C = Shared() }; }
/*1*/ public static Counter LargeStatic(object o, int a) { return new Counter { Value = a, A = 1 }; }
/*2*/ public static Counter LargeStatic(object o, int a) { return new Counter { Value = a * 3, A = 2, C = 9 }; }
    public string Run()
    {
        var counter = new Counter(); counter.Add(2);
        Counter large = Large(4, 6f), other = LargeStatic(this, 5);
        Parent parent = this;
        return $""{counter.Value} {counter.C} {parent.Name()} {large.Value} {large.A} {large.B} {large.C} {other.Value} {other.A} {other.C}"";
    }
}");
            object child = sample.New("Child");
            Assert.AreEqual("2 0 child 4 1 0 0 5 1 0", sample.Call("Child", "Run", child));
            Apply(sample);
            Assert.AreEqual("20 3 new child of parent3 8 2 6 3 15 2 9", sample.Call("Child", "Run", child));
        }

        [Test]
        public void DelegatesFromBeforeThePatch()
        {
            Sample sample = Load(@"
using System;
public class Thing
{
    public event Action Raised;
    public string Text = """";
    public void Subscribe() { Raised += OnRaised; }
    public void Unsubscribe()
    {
/*2*/   Text += ""-"";
        Raised -= OnRaised;
    }
    public string Raise() { Raised?.Invoke(); return Text; }
/*1*/ private void OnRaised() { Text += ""old""; }
/*2*/ private void OnRaised() { Text += ""new""; }
}");
            object thing = sample.New("Thing");
            sample.Call("Thing", "Subscribe", thing);
            Assert.AreEqual("old", sample.Call("Thing", "Raise", thing));
            Apply(sample);
            Assert.AreEqual("oldnew", sample.Call("Thing", "Raise", thing));
            sample.Call("Thing", "Unsubscribe", thing);
            Assert.AreEqual("oldnew-", sample.Call("Thing", "Raise", thing));
        }

        [Test]
        public void SmallMethodsInsideTheirCallers()
        {
            Sample sample = Load(@"
public class Thing
{
/*1*/ private static int Small() => 1;
/*2*/ private static int Small() => 2;
    private int Middle => Small() + 10;
    public int Run() { int sum = 0; for (int i = 0; i < 3; i++) sum += Middle; System.Func<int> f = () => Small(); return sum * 100 + f(); }
}");
            object thing = sample.New("Thing");
            Assert.AreEqual(3301, sample.Call("Thing", "Run", thing));
            Apply(sample);
            Assert.AreEqual(3602, sample.Call("Thing", "Run", thing));
        }

        [Test]
        public void ChangeBackRestoresTheMethod()
        {
            Sample sample = Load(@"
public class Thing
{
/*1*/ public static string First() => ""old"";
/*2*/ public static string First() => ""new"";
}");
            string changed = File.ReadAllText(sample.Script);
            Apply(sample);
            Assert.AreEqual("new", sample.Call("Thing", "First"));
            Write(sample.Script, changed.Replace("\"new\"", "\"old\""));
            HotReloadResponse response = Send(sample);
            Assert.IsEmpty(response.Methods);
            Assert.IsNull(HotReloadPatch.Apply(sample.Name, response));
            Assert.AreEqual("old", sample.Call("Thing", "First"));
        }

        // The short jump needs free memory near the method. The long jump does not.
        [TestCase(true)]
        [TestCase(false)]
        public void BothJumpsReplaceAndRestore(bool shortJump)
        {
            Sample sample = Load(@"
public class Thing
{
    public static string Join(string[] parts, int count)
    {
        string text = """";
/*1*/   for (int i = 0; i < count; i++) text += parts[i];
/*2*/   for (int i = count - 1; i >= 0; i--) text += parts[i];
        return text;
    }
}");
            string script = File.ReadAllText(sample.Script);
            string[] parts = { "a", "b", "c" };
            MethodReplacement.AllowsShortJump = shortJump;
            try
            {
                Assert.AreEqual("abc", sample.Call("Thing", "Join", null, parts, 3));
                Apply(sample);
                Assert.AreEqual("cba", sample.Call("Thing", "Join", null, parts, 3));
                Write(sample.Script, script.Replace("return text;", "return text + 1;"));
                Apply(sample);
                Assert.AreEqual("cba1", sample.Call("Thing", "Join", null, parts, 3));
                Write(sample.Script, script.Replace("int i = count - 1; i >= 0; i--", "int i = 0; i < count; i++"));
                Apply(sample);
                Assert.AreEqual("abc", sample.Call("Thing", "Join", null, parts, 3));
            }
            finally
            {
                MethodReplacement.AllowsShortJump = true;
            }
        }

        [Test]
        public void ErrorNamesTheLineOfTheScript()
        {
            Sample sample = Load(@"
public class Thing
{
    public static void Run()
    {
/*2*/
/*2*/   throw new System.InvalidOperationException();
    }
}");
            Apply(sample);
            Exception exception = Assert.Throws<TargetInvocationException>(() => sample.Call("Thing", "Run")).InnerException;
            StringAssert.Contains(Path.GetFileName(sample.Script) + ":6", exception?.StackTrace);
        }
        #endregion

        #region Limits
        [TestCase("/*2*/ private int _new;", "changed fields (_new)")]
        [TestCase("/*2*/ private int New { get; set; }", "changed fields")]
        [TestCase("/*1*/ private int _type;\n/*2*/ private long _type;", "changed fields (_type)")]
        [TestCase("/*1*/ public T Get<T>() => default;\n/*2*/ public T Get<T>() { System.GC.Collect(); return default; }", "changed generic method")]
        [TestCase("/*1*/ private static int s_a = 1;\n/*2*/ private static int s_a = 2;", "changed start value of a static field")]
        [TestCase("/*1*/ public void Go(int a) { }\n/*2*/ public void Go(long a) { }", "removed method")]
        [TestCase("/*2*/ public override string ToString() => null;", "new virtual method")]
        [TestCase("/*2*/ [System.Obsolete] public void Old() { }", "new method with an attribute")]
        [TestCase("/*2*/ public class Part : UnityEngine.MonoBehaviour { }", "new type that Unity must know")]
        [TestCase("/*1*/ public class Part { }", "removed type")]
        [TestCase("public class Part : UnityEngine.MonoBehaviour {\n/*2*/ private void Update() { }\n }", "new Unity message")]
        public void ChangeNeedsScriptReload(string member, string reason)
        {
            Sample sample = Load("public class Thing\n{\n" + member + "\n}");
            HotReloadResponse response = Send(sample);
            StringAssert.Contains(reason, string.Join("; ", response.ReloadReasons));
            Assert.That(response.Assembly, Is.Null.Or.Empty);
        }

        [Test]
        public void ScriptErrorsAreInTheAnswer()
        {
            HotReloadResponse response = Send(Load("public class Thing\n{\n/*2*/ int\n}"));
            Assert.AreEqual(1, response.Errors.Length);
            StringAssert.Contains(".cs(", response.Errors[0]);
        }

        // The runtime compiles a new version of each method of a real assembly. It refuses wrong code and missing access.
        [TestCase("LoogaSoft.Hierarchy.Editor")]
        [TestCase("LoogaSoft.Inspector.Editor")]
        [TestCase("LoogaSoft.PrefabBrowser.Editor")]
        public void RuntimeAcceptsEachMethod(string assembly)
        {
            string folder = HotReloadPatch.FindBuildFolder(assembly);
            Assert.IsNotNull(folder);
            HotReloadResponse response = _worker.Send(new HotReloadRequest
            {
                Arguments = Path.GetFullPath($"{folder}/{assembly}.rsp"), Baseline = Path.GetFullPath($"{folder}/{assembly}.dll"),
                PatchName = $"LoogaHotReloadTest.{assembly}.{++s_samples}", All = true
            }).Result;
            Assert.IsTrue(string.IsNullOrEmpty(response.Failure), response.Failure);
            Assert.AreEqual(HotReloadPatch.FindLoaded(assembly).ManifestModule.ModuleVersionId.ToString(), response.BaselineId);
            Assert.Greater(response.Methods.Length, 50);

            RuntimeMethodHandle[] methods = HotReloadPatch.Load(response);
            var failures = new List<string>();
            for (int index = 0; index < methods.Length; index++)
            {
                try
                {
                    RuntimeHelpers.PrepareMethod(methods[index]);
                }
                catch (Exception exception)
                {
                    failures.Add($"{response.Methods[index / 2]}: {exception.Message}");
                }
            }
            Assert.IsEmpty(failures);
        }
        #endregion

        #region Samples
        private Sample Load(string source)
        {
            string name = $"HotReloadSample{++s_samples}_{Guid.NewGuid():N}";
            string folder = Path.GetFullPath($"{Folder}/{name}");
            Directory.CreateDirectory(folder);
            var sample = new Sample
            {
                Name = name, Script = $"{folder}/{name}.cs", Arguments = $"{folder}/{name}.rsp", Baseline = $"{folder}/{name}.dll"
            };
            string test = typeof(HotReloadTests).Assembly.GetName().Name;
            IEnumerable<string> references = File.ReadLines($"{HotReloadPatch.FindBuildFolder(test)}/{test}.rsp").Where(line => line.StartsWith("-r:"));
            File.WriteAllLines(sample.Arguments, references.Concat(new[]
            {
                "-target:library", "-optimize+", "-debug:portable", "-deterministic", "-nologo", "-langversion:9.0", $"-out:\"{sample.Baseline}\"",
                $"\"{sample.Script}\""
            }));
            Write(sample.Script, SelectVersion(source, 1));
            _worker.Compile(sample.Arguments);
            sample.Loaded = HotReloadPatch.LoadAssembly(File.ReadAllBytes(sample.Baseline), null);
            Write(sample.Script, SelectVersion(source, 2));
            return sample;
        }

        private static string SelectVersion(string source, int version)
        {
            string other = $"/*{3 - version}*/";
            return string.Join("\n", source.Trim().Split('\n').Select(line => line.TrimEnd('\r')).Where(line => !line.TrimStart().StartsWith(other)));
        }

        // The compiler of the worker reads a script again when its time is different.
        private static void Write(string script, string text)
        {
            DateTime time = File.Exists(script) ? File.GetLastWriteTimeUtc(script).AddSeconds(1) : DateTime.UtcNow;
            File.WriteAllText(script, text);
            File.SetLastWriteTimeUtc(script, time);
        }

        private HotReloadResponse Send(Sample sample)
        {
            HotReloadResponse response = _worker.Send(new HotReloadRequest
            {
                Arguments = sample.Arguments, Scripts = new[] { sample.Script }, Baseline = sample.Baseline,
                BaselineFolder = Path.GetDirectoryName(sample.Baseline), PatchName = $"LoogaHotReloadTest.{++s_samples}", Inlines = true
            }).Result;
            Assert.IsTrue(string.IsNullOrEmpty(response.Failure), response.Failure);
            return response;
        }

        private void Apply(Sample sample)
        {
            HotReloadResponse response = Send(sample);
            Assert.IsEmpty(response.Errors);
            Assert.IsEmpty(response.ReloadReasons);
            Assert.IsNull(HotReloadPatch.Apply(sample.Name, response));
        }
        #endregion
    }
}
