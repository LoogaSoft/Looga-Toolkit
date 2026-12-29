#if UNITY_EDITOR_WIN && ENABLE_MONO
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace LoogaSoft.HotReload.Tests
{
    /// <summary>Compares the step of <see cref="MonoListSearch"/> with the search function of Mono on lists that the test makes.</summary>
    public sealed unsafe class MonoListSearchTests
    {
        private const int Lists = 3;
        private const int Length = 50;

        private readonly List<IntPtr> _memory = new();
        private byte* _step;

        [SetUp]
        public void MakeStep()
        {
            if (!MonoListSearch.IsSupported) Assert.Ignore("The Mono runtime of this editor is different.");
            _step = MonoListSearch.Allocate(null);
            MonoListSearch.WriteStep(_step, _step + 4096, MonoListSearch.Search);
        }

        [TearDown]
        public void Free()
        {
            if (_step != null) VirtualFree((IntPtr)_step, IntPtr.Zero, 0x8000);
            _step = null;
            _memory.ForEach(Marshal.FreeHGlobal);
            _memory.Clear();
        }

        [Test]
        public void IndexesInOrderGiveTheSameEntries()
        {
            byte* owner = MakeOwner(out byte*[,] entries);
            for (int list = 0; list < Lists; list++)
            {
                // The last indexes are after the end of the list.
                for (int index = 0; index < Length + 3; index++)
                {
                    AssertSame(owner, list, index, index < Length ? entries[list, index] : null);
                }
            }
        }

        [Test]
        public void MixedCallsGiveTheSameEntries()
        {
            byte*[] owners = { MakeOwner(out byte*[,] first), MakeOwner(out byte*[,] second) };
            var random = new Random(1);
            int index = 0;
            for (int call = 0; call < 20000; call++)
            {
                int owner = random.Next(8) == 0 ? 1 : 0;
                int list = random.Next(8) == 0 ? random.Next(Lists) : 0;
                index = random.Next(8) == 0 ? random.Next(Length) : (index + 1) % Length;
                AssertSame(owners[owner], list, index, (owner == 0 ? first : second)[list, index]);
            }
        }

        [Test]
        public void EntryAddedBetweenTwoCallsIsFound()
        {
            byte* owner = MakeOwner(out byte*[,] entries);
            AssertSame(owner, 0, Length - 2, entries[0, Length - 2]);
            AssertSame(owner, 0, Length - 1, entries[0, Length - 1]);
            byte* added = Allocate(24);
            *(byte**)(entries[0, Length - 1] + 16) = added;
            AssertSame(owner, 0, Length, added);
        }

        [Test]
        public void SwitchChangesTheLoopAndRestoresIt()
        {
            bool wasFast = MonoListSearch.IsFast;
            try
            {
                Assert.IsTrue(MonoListSearch.SetFast(!wasFast));
                Assert.AreEqual(!wasFast, MonoListSearch.IsFast);
            }
            finally
            {
                Assert.IsTrue(MonoListSearch.SetFast(wasFast));
            }
            Assert.AreEqual(wasFast, MonoListSearch.IsFast);
        }

        private void AssertSame(byte* owner, int arguments, int index, byte* expected)
        {
            var search = (delegate* unmanaged[Cdecl]<byte*, int, int, byte*>)MonoListSearch.Search;
            var step = (delegate* unmanaged[Cdecl]<byte*, int, int, byte*>)_step;
            Assert.AreEqual((IntPtr)expected, (IntPtr)search(owner, arguments, index), "Mono, list {0}, index {1}", arguments, index);
            Assert.AreEqual((IntPtr)expected, (IntPtr)step(owner, arguments, index), "Step, list {0}, index {1}", arguments, index);
        }

        // An owner has the list for no type arguments at +8, and at +16 a chain (list, next) with the lists for 1, 2 and more arguments.
        private byte* MakeOwner(out byte*[,] entries)
        {
            entries = new byte*[Lists, Length];
            byte* owner = Allocate(24);
            byte** chain = (byte**)(owner + 16);
            for (int list = 0; list < Lists; list++)
            {
                byte** next = (byte**)(owner + 8);
                if (list > 0)
                {
                    byte* link = Allocate(16);
                    *chain = link;
                    chain = (byte**)(link + 8);
                    next = (byte**)link;
                }
                for (int index = 0; index < Length; index++)
                {
                    // An entry has its kind, its data and at +16 the next entry.
                    byte* entry = Allocate(24);
                    entries[list, index] = entry;
                    *next = entry;
                    next = (byte**)(entry + 16);
                }
            }
            return owner;
        }

        private byte* Allocate(int size)
        {
            IntPtr memory = Marshal.AllocHGlobal(size);
            _memory.Add(memory);
            new Span<byte>((void*)memory, size).Clear();
            return (byte*)memory;
        }

        [DllImport("kernel32")] private static extern bool VirtualFree(IntPtr address, IntPtr size, uint type);
    }
}
#endif
