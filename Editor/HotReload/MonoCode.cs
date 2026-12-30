using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;

namespace LoogaSoft.HotReload
{
    /// <summary>Finds and changes the code of the Mono runtime in the memory of the running editor. The files of Unity do not change.</summary>
    internal static unsafe class MonoCode
    {
#if UNITY_EDITOR_WIN && ENABLE_MONO
        internal const int BlockSize = 65536;

        private const string Mono = "mono-2.0-bdwgc.dll";
        private const long SearchDistance = 0x40000000;

        /// <summary>Finds a code in the Mono runtime. Null when it is there not exactly one time.</summary>
        /// <param name="code">The bytes. ?? is any byte.</param>
        internal static byte* FindOnly(string code) => FindOnly(code, out _);

        /// <param name="end">The first byte after the code.</param>
        internal static byte* FindOnly(string code, out byte* end)
        {
            end = null;
            if (IntPtr.Size != 8 || RuntimeInformation.ProcessArchitecture != Architecture.X64) return null;

            ProcessModule process = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
                .FirstOrDefault(item => string.Equals(item.ModuleName, Mono, StringComparison.OrdinalIgnoreCase));
            if (process == null) return null;

            var module = (byte*)process.BaseAddress;
            byte* header = module + *(int*)(module + 0x3C);
            // The first section of the module is the code.
            byte* section = header + 24 + *(ushort*)(header + 20);
            byte* start = module + *(uint*)(section + 12);
            return FindOnly(start, start + *(uint*)(section + 8), code, out end);
        }

        /// <summary>Finds a code between two addresses. Null when it is there not exactly one time.</summary>
        internal static byte* FindOnly(byte* start, byte* limit, string code, out byte* end)
        {
            end = null;
            short[] pattern = Parse(code);
            byte* last = limit - pattern.Length;
            byte* found = null;
            for (byte* place = start; place <= last; place++)
            {
                if (*place != pattern[0] || !Matches(place, pattern)) continue;
                if (found != null) return null;
                found = place;
            }
            end = found != null ? found + pattern.Length : null;
            return found;
        }

        internal static bool Matches(byte* place, string code) => Matches(place, Parse(code));

        private static bool Matches(byte* place, short[] pattern)
        {
            for (int index = 0; index < pattern.Length; index++)
            {
                if (pattern[index] >= 0 && place[index] != pattern[index]) return false;
            }
            return true;
        }

        private static short[] Parse(string code)
        {
            return code.Split(' ').Select(part => part == "??" ? (short)-1 : Convert.ToInt16(part, 16)).ToArray();
        }

        /// <summary>Reads an address from the state of the editor session.</summary>
        internal static byte* ParsePlace(string place) => (byte*)long.Parse(place, CultureInfo.InvariantCulture);

        /// <summary>Memory for code, near an address, because a call reaches only 2 GB. It stays until the editor closes.</summary>
        internal static byte* AllocateNear(byte* address)
        {
            long middle = (long)address / BlockSize * BlockSize;
            for (long distance = BlockSize; distance < SearchDistance; distance += BlockSize)
            {
                byte* block = Allocate((byte*)(middle - distance));
                if (block == null) block = Allocate((byte*)(middle + distance));
                if (block != null) return block;
            }
            return null;
        }

        internal static byte* Allocate(byte* address)
        {
            return (byte*)VirtualAlloc((IntPtr)address, (IntPtr)BlockSize, 0x3000, 0x40);
        }

        /// <summary>The target of a call. The address is the one of the 4 bytes with the distance.</summary>
        internal static byte* GetTarget(byte* call) => call + sizeof(int) + *(int*)call;

        internal static bool Unprotect(byte* address, int bytes, out uint protection)
        {
            return VirtualProtect((IntPtr)address, (IntPtr)bytes, 0x40, out protection);
        }

        internal static void Protect(byte* address, int bytes, uint protection)
        {
            VirtualProtect((IntPtr)address, (IntPtr)bytes, protection, out _);
            Flush(address, bytes);
        }

        internal static void Flush(byte* address, int bytes)
        {
            FlushInstructionCache(GetCurrentProcess(), (IntPtr)address, (IntPtr)bytes);
        }

        [DllImport("kernel32")] private static extern IntPtr VirtualAlloc(IntPtr address, IntPtr size, uint type, uint protection);
        [DllImport("kernel32")] private static extern bool VirtualProtect(IntPtr address, IntPtr size, uint protection, out uint oldProtection);
        [DllImport("kernel32")] private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, IntPtr size);
        [DllImport("kernel32")] private static extern IntPtr GetCurrentProcess();
#endif
    }
}
