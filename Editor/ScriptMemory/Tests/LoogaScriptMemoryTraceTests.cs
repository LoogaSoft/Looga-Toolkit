#if UNITY_EDITOR_WIN && ENABLE_MONO
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine.Profiling;

namespace LoogaSoft.ScriptMemory.Tests
{
    public sealed class LoogaScriptMemoryTraceTests
    {
        private const int Megabyte = 1 << 20;
        // The tests make the heap larger until the editor closes, so they do not run in the editor of a large project.
        private const long MaximumHeap = 1536L << 20;

        [SetUp]
        public void SetUp()
        {
            Assume.That(Profiler.GetMonoHeapSizeLong(), Is.LessThan(MaximumHeap), "Run this test in a small project.");
            LoogaScriptMemoryTrace.Start(LoogaScriptMemoryTrace.SmallestBlock);
            Assert.IsTrue(LoogaScriptMemoryTrace.IsRunning);
        }

        [TearDown]
        public void TearDown()
        {
            if (LoogaScriptMemoryTrace.IsEnabled) LoogaScriptMemoryTrace.Start(LoogaScriptMemoryTrace.SmallestBlock);
            else LoogaScriptMemoryTrace.Stop();
        }

        [Test]
        public void GrowthHasTheMethodAndTheSize()
        {
            long size = GetLargeSize();
            long before = Profiler.GetMonoHeapSizeLong();
            DateTime start = DateTime.Now;
            byte[] block = MakeBlock(size);
            long growth = Profiler.GetMonoHeapSizeLong() - before;

            List<ScriptMemoryGrowth> found = LoogaScriptMemoryTrace.Read(start.AddMilliseconds(-20), DateTime.Now);
            Assert.Greater(growth, 0);
            Assert.AreEqual(growth, found.Sum(item => item.Bytes));
            ScriptMemoryGrowth own = found.Single(item => item.ObjectBytes > block.Length);
            Assert.AreEqual("LoogaScriptMemoryTraceTests.MakeBlock", own.Code);
            Assert.AreEqual("System.Byte[]", own.ObjectType);
            StringAssert.Contains("LoogaScriptMemoryTraceTests.MakeBlock", LoogaScriptMemoryTrace.Describe(start.AddMilliseconds(-20), DateTime.Now));
        }

        [Test]
        public void GrowthOfAWorkerHasTheMethodAroundTheLambda()
        {
            long size = GetLargeSize();
            DateTime start = DateTime.Now.AddMilliseconds(-20);
            int length = Task.Run(() => MakeBlock(size).Length).Result;

            ScriptMemoryGrowth own = LoogaScriptMemoryTrace.Read(start, DateTime.Now).Single(item => item.ObjectBytes > length);
            Assert.AreEqual("LoogaScriptMemoryTraceTests.MakeBlock", own.Code);
            Assert.IsTrue(own.Callers.Any(item => item.Contains(nameof(GrowthOfAWorkerHasTheMethodAroundTheLambda))));
        }

        [Test]
        public void LargeObjectHasALine()
        {
            long size = new FileInfo(LoogaScriptMemoryTrace.BlockPath).Length;
            GC.KeepAlive(new byte[Megabyte / 2]);
            Assert.AreEqual(size, new FileInfo(LoogaScriptMemoryTrace.BlockPath).Length);
            GC.KeepAlive(new byte[Megabyte]);
            Assert.Greater(new FileInfo(LoogaScriptMemoryTrace.BlockPath).Length, size);
        }

        [Test]
        public void StoppedTraceWritesNothing()
        {
            LoogaScriptMemoryTrace.Stop();
            DateTime start = DateTime.Now.AddMilliseconds(-20);
            GC.KeepAlive(MakeBlock(GetLargeSize()));
            Assert.IsEmpty(LoogaScriptMemoryTrace.Read(start, DateTime.Now));
        }

        // Each object of 32 bytes or more gets a line, also the ones that Mono makes while a thread starts.
        [Test]
        public void ManyThreadsDoNotStopTheEditor()
        {
            LoogaScriptMemoryTrace.Start(32);
            for (int round = 0; round < 8; round++)
            {
                var threads = Enumerable.Range(0, 32).Select(_ => new Thread(() => MakeObjects(20))).ToArray();
                foreach (Thread thread in threads) thread.Start();
                foreach (Thread thread in threads) Assert.IsTrue(thread.Join(20000));
            }
        }

        [Test, Explicit("Measures the cost of the trace for small objects.")]
        public void CostOfSmallObjects()
        {
            const int Count = 20_000_000;
            MakeObjects(Count);
            var times = new List<string>();
            for (int round = 0; round < 4; round++)
            {
                LoogaScriptMemoryTrace.Stop();
                double off = Time(Count);
                LoogaScriptMemoryTrace.Start(LoogaScriptMemoryTrace.SmallestBlock);
                double on = Time(Count);
                times.Add($"off {off:F1} ns, on {on:F1} ns");
            }
            TestContext.WriteLine(string.Join("; ", times));
        }

        private static double Time(int count)
        {
            GC.Collect();
            var clock = Stopwatch.StartNew();
            MakeObjects(count);
            return clock.Elapsed.TotalMilliseconds * 1e6 / count;
        }

        // An object that is larger than all free space never fits. Main thread.
        private static long GetLargeSize()
        {
            // The collection of the allocation must not find more space than this one.
            GC.Collect();
            return Profiler.GetMonoHeapSizeLong() - Profiler.GetMonoUsedSizeLong() + 16 * Megabyte;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static byte[] MakeBlock(long size) => new byte[size];

        private static void MakeObjects(int count)
        {
            object last = null;
            for (int index = 0; index < count; index++) last = new Version(index, 1);
            GC.KeepAlive(last);
        }
    }
}
#endif
