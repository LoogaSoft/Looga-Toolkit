using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEditor;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Makes a loaded method continue in another method. It writes a jump at the start of the machine code of the loaded method. Each caller
    /// uses the new method then, also delegates and Unity. It works in the 64-bit Windows editor with the Mono runtime.
    /// </summary>
    internal static class MethodReplacement
    {
        // Jump to an address in a distance of up to 2 GB: E9 and the distance.
        private const int JumpSize = 5;
        // Jump to any address: FF 25 00000000 and the address.
        private const int LongJumpSize = 14;
        private const int StepSize = 16;
        private const int PageSize = 65536;
        private const long SearchDistance = 0x40000000;
        private const string PagesKey = "LoogaHotReload.Pages";
        private const string Mono = "mono-2.0-bdwgc";

        private static readonly Dictionary<IntPtr, byte[]> _originals = new();
        private static IntPtr _page;
        private static int _pageUsed;
        private static IntPtr _fullArea;

        /// <summary>True when this editor can replace methods.</summary>
        internal static bool IsSupported =>
#if UNITY_EDITOR_WIN && ENABLE_MONO
            IntPtr.Size == 8 && RuntimeInformation.ProcessArchitecture == Architecture.X64;
#else
            false;
#endif

        /// <summary>For tests: false makes each method that is large enough use the long jump.</summary>
        internal static bool AllowsShortJump { get; set; } = true;

#if UNITY_EDITOR_WIN && ENABLE_MONO
        [InitializeOnLoadMethod]
        private static void FreeOldPages()
        {
            // The code that jumped to these pages ended with the last script load.
            foreach (string page in SessionState.GetString(PagesKey, "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                VirtualFree((IntPtr)long.Parse(page, CultureInfo.InvariantCulture), IntPtr.Zero, 0x8000);
            }
            SessionState.EraseString(PagesKey);
        }

        /// <summary>Replaces a method. Returns false when its machine code is too small for the jump.</summary>
        internal static bool Replace(RuntimeMethodHandle oldMethod, RuntimeMethodHandle newMethod)
        {
            IntPtr start = GetCode(oldMethod);
            IntPtr target = GetCode(newMethod);
            int size = GetCodeSize(start);
            if (size < JumpSize) return false;

            bool canUseLongJump = size >= LongJumpSize;
            IntPtr step = AllowsShortJump || !canUseLongJump ? AddStep(start, target) : IntPtr.Zero;
            if (step == IntPtr.Zero && !canUseLongJump) return false;

            if (!_originals.TryGetValue(start, out byte[] original))
            {
                original = new byte[canUseLongJump ? LongJumpSize : sizeof(long)];
                Marshal.Copy(start, original, 0, original.Length);
                _originals[start] = original;
            }
            var code = (byte[])original.Clone();
            if (step == IntPtr.Zero)
            {
                GetLongJump(target).CopyTo(code, 0);
            }
            else
            {
                code[0] = 0xE9;
                BitConverter.GetBytes((int)(step.ToInt64() - (start.ToInt64() + JumpSize))).CopyTo(code, 1);
            }
            Write(start, code);
            return true;
        }

        /// <summary>Returns a replaced method to the code of the last script load.</summary>
        internal static void Restore(IntPtr code)
        {
            if (_originals.Remove(code, out byte[] original)) Write(code, original);
        }

        internal static IntPtr GetCode(RuntimeMethodHandle method)
        {
            RuntimeHelpers.PrepareMethod(method);
            return method.GetFunctionPointer();
        }

        private static int GetCodeSize(IntPtr code)
        {
            IntPtr info = mono_jit_info_table_find(mono_domain_get(), code);
            return info != IntPtr.Zero ? mono_jit_info_get_code_size(info) : 0;
        }

        // The first 8 bytes change in one write, so another thread never sees one half of a jump.
        private static void Write(IntPtr address, byte[] code)
        {
            const int headSize = sizeof(long);
            VirtualProtect(address, (IntPtr)code.Length, 0x40, out uint protection);
            if (code.Length > headSize)
            {
                // Other threads wait in a jump to itself (EB FE) while the other bytes change.
                WriteHead(address, Marshal.ReadInt64(address) & ~0xFFFFL | 0xFEEB);
                Marshal.Copy(code, headSize, address + headSize, code.Length - headSize);
            }
            WriteHead(address, BitConverter.ToInt64(code, 0));
            VirtualProtect(address, (IntPtr)code.Length, protection, out _);
            FlushInstructionCache(GetCurrentProcess(), address, (IntPtr)code.Length);
        }

        private static void WriteHead(IntPtr address, long value)
        {
            if (address.ToInt64() % sizeof(long) == 0) Marshal.WriteInt64(address, value);
            else Marshal.Copy(BitConverter.GetBytes(value), 0, address, sizeof(long));
        }

        private static byte[] GetLongJump(IntPtr target)
        {
            return new byte[] { 0xFF, 0x25, 0, 0, 0, 0 }.Concat(BitConverter.GetBytes(target.ToInt64())).ToArray();
        }

        // The short jump cannot reach each address, so it goes to a step near the method, and the step goes to the new method.
        // Returns zero when the memory near the method is full.
        private static IntPtr AddStep(IntPtr start, IntPtr target)
        {
            if (IsNear(_fullArea, start, PageSize * 1024L)) return IntPtr.Zero;
            if (!IsNear(_page, start, SearchDistance) || _pageUsed + StepSize > PageSize)
            {
                _page = AllocateNear(start);
                _pageUsed = 0;
                if (_page == IntPtr.Zero)
                {
                    // The search is slow, so the methods beside this one do not repeat it.
                    _fullArea = start;
                    return IntPtr.Zero;
                }

                SessionState.SetString(PagesKey, SessionState.GetString(PagesKey, "") + _page.ToInt64().ToString(CultureInfo.InvariantCulture) + ";");
            }
            IntPtr step = _page + _pageUsed;
            _pageUsed += StepSize;
            Marshal.Copy(GetLongJump(target), 0, step, LongJumpSize);
            return step;
        }

        private static bool IsNear(IntPtr place, IntPtr address, long distance)
        {
            return place != IntPtr.Zero && Math.Abs(place.ToInt64() - address.ToInt64()) < distance;
        }

        private static IntPtr AllocateNear(IntPtr address)
        {
            long middle = address.ToInt64() / PageSize * PageSize;
            for (long distance = PageSize; distance < SearchDistance; distance += PageSize)
            {
                foreach (long place in new[] { middle - distance, middle + distance })
                {
                    IntPtr page = VirtualAlloc((IntPtr)place, (IntPtr)PageSize, 0x3000, 0x40);
                    if (page != IntPtr.Zero) return page;
                }
            }
            return IntPtr.Zero;
        }

        [DllImport(Mono)] private static extern IntPtr mono_domain_get();
        [DllImport(Mono)] private static extern IntPtr mono_jit_info_table_find(IntPtr domain, IntPtr address);
        [DllImport(Mono)] private static extern int mono_jit_info_get_code_size(IntPtr info);
        [DllImport("kernel32")] private static extern IntPtr VirtualAlloc(IntPtr address, IntPtr size, uint type, uint protection);
        [DllImport("kernel32")] private static extern bool VirtualFree(IntPtr address, IntPtr size, uint type);
        [DllImport("kernel32")] private static extern bool VirtualProtect(IntPtr address, IntPtr size, uint protection, out uint oldProtection);
        [DllImport("kernel32")] private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, IntPtr size);
        [DllImport("kernel32")] private static extern IntPtr GetCurrentProcess();
#else
        internal static bool Replace(RuntimeMethodHandle oldMethod, RuntimeMethodHandle newMethod) => false;

        internal static void Restore(IntPtr code)
        {
        }

        internal static IntPtr GetCode(RuntimeMethodHandle method) => IntPtr.Zero;
#endif
    }
}
