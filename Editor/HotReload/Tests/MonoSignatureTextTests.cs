#if UNITY_EDITOR_WIN && ENABLE_MONO
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace LoogaSoft.HotReload.Tests
{
    /// <summary>Calls the step of <see cref="MonoSignatureText"/> with functions of the test, and changes the call in Mono and back.</summary>
    public sealed unsafe class MonoSignatureTextTests
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate long Conversion(long text, long b, long c, long d, long e, long f, long g, long h, long i);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void Free(long text);

        [Test]
        public void StepConvertsThenFreesTheText()
        {
            var calls = new List<string>();
            Conversion conversion = (text, b, c, d, e, f, g, h, i) =>
            {
                calls.Add($"convert {text} {b} {c} {d} {e} {f} {g} {h} {i}");
                return long.MaxValue - text;
            };
            Free free = text => calls.Add($"free {text}");
            byte* step = MonoCode.Allocate(null);
            IntPtr place = Marshal.AllocHGlobal(sizeof(void*));
            try
            {
                *(IntPtr*)place = Marshal.GetFunctionPointerForDelegate(free);
                MonoSignatureText.WriteStep(step, (byte*)Marshal.GetFunctionPointerForDelegate(conversion), (byte*)place);
                var run = (delegate* unmanaged[Cdecl]<long, long, long, long, long, long, long, long, long, long>)step;

                Assert.AreEqual(long.MaxValue - 11, run(11, 12, 13, 14, 1L << 40, 16, -17, 18, 19));
                CollectionAssert.AreEqual(new[] { $"convert 11 12 13 14 {1L << 40} 16 -17 18 19", "free 11" }, calls);
            }
            finally
            {
                Marshal.FreeHGlobal(place);
                VirtualFree((IntPtr)step, IntPtr.Zero, 0x8000);
                GC.KeepAlive(conversion);
                GC.KeepAlive(free);
            }
        }

        [Test]
        public void SwitchChangesTheCallAndRestoresIt()
        {
            if (!MonoSignatureText.IsSupported) Assert.Ignore("The Mono runtime of this editor is different.");

            bool wasFixed = MonoSignatureText.IsFixed;
            try
            {
                Assert.IsTrue(MonoSignatureText.SetFixed(!wasFixed));
                Assert.AreEqual(!wasFixed, MonoSignatureText.IsFixed);
            }
            finally
            {
                Assert.IsTrue(MonoSignatureText.SetFixed(wasFixed));
            }
            Assert.AreEqual(wasFixed, MonoSignatureText.IsFixed);
        }

        [Test]
        public void SearchRefusesTwoMatches()
        {
            byte* bytes = stackalloc byte[16];
            new Span<byte>(bytes, 16).Clear();
            new byte[] { 0x11, 0x22, 0x33 }.CopyTo(new Span<byte>(bytes + 4, 3));
            Assert.AreEqual((IntPtr)(bytes + 4), (IntPtr)MonoCode.FindOnly(bytes, bytes + 16, "11 ?? 33", out byte* end));
            Assert.AreEqual((IntPtr)(bytes + 7), (IntPtr)end);

            // The second place ends exactly at the limit.
            new byte[] { 0x11, 0x44, 0x33 }.CopyTo(new Span<byte>(bytes + 13, 3));
            Assert.AreEqual(IntPtr.Zero, (IntPtr)MonoCode.FindOnly(bytes, bytes + 16, "11 ?? 33", out end));
            Assert.AreEqual(IntPtr.Zero, (IntPtr)end);
        }

        [DllImport("kernel32")] private static extern bool VirtualFree(IntPtr address, IntPtr size, uint type);
    }
}
#endif
