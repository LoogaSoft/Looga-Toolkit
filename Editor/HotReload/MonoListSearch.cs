using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEditor;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Makes one slow loop of the Mono runtime fast, in the memory of the running editor. The files of Unity do not change.
    /// </summary>
    /// <remarks>
    /// Mono keeps lists for generic code. The assemblies of the runtime keep their lists over a script reload, and each reload adds entries.
    /// When Mono uses a new class, it copies the lists of the parent class. The loop finds each entry by its index, and each search starts at
    /// the first entry. Thus the time grows with the square of the number of entries.
    /// This class puts a step between the loop and the search. The step remembers the last entry. For the next index it returns the entry after
    /// that one, and in all other cases it calls the search of Mono. The loop holds the loader lock of Mono, so one memory is sufficient.
    /// </remarks>
    internal static unsafe class MonoListSearch
    {
        private const string Mono = "mono-2.0-bdwgc.dll";
        private const string StateKey = "LoogaReloadFix.State";
        private const int BlockSize = 65536;
        private const int DataOffset = 4096;
        private const long SearchDistance = 0x40000000;

        // The part of the loop that calls the search. The addresses in the code are not compared (??).
        private const string LoopCode =
            "48 8B CB E8 ?? ?? ?? ?? 44 8B C7 41 8B D7 48 8B C8 E8 ?? ?? ?? ?? 48 8B D8 48 85 C0 75 20 4C 8D 0D ?? ?? ?? ?? 41 B8 8B 03 00 00";
        // The distance in the call of the search.
        private const int CallOffset = 18;

        // The complete search function. The step depends on the position of the next entry, 48 8B 40 10.
        private const string SearchCode =
            "48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 41 8B D8 8B FA 48 8B F1 45 85 C0 79 39 4C 8D 0D ?? ?? ?? ?? 41 B8 DF 00 00 00 " +
            "48 8D 15 ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 8B D7 48 8B CE 48 8B 5C 24 30 48 8B 74 24 38 48 83 C4 20 5F " +
            "E9 ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 C9 85 DB 7E 1F 48 85 C0 74 1A 48 8B 40 10 FF C1 3B CB 7C F1 48 8B 5C 24 30 48 8B 74 24 38 " +
            "48 83 C4 20 5F C3 48 8B 5C 24 30 48 8B 74 24 38 48 83 C4 20 5F C3";

        // Input: rcx = owner of the lists, edx = number of type arguments, r8d = index. Output: rax = entry.
        // Data: +0 owner, +8 number of type arguments, +12 index, +16 entry.
        private static readonly byte[] s_step =
        {
            0x49, 0xB9, 0, 0, 0, 0, 0, 0, 0, 0,             // mov r9, data
            0x45, 0x85, 0xC0, 0x7E, 0x2B,                   // if (index <= 0) goto search
            0x49, 0x3B, 0x09, 0x75, 0x26,                   // if (owner != data.owner) goto search
            0x41, 0x3B, 0x51, 0x08, 0x75, 0x20,             // if (arguments != data.arguments) goto search
            0x41, 0x8D, 0x40, 0xFF,                         // eax = index - 1
            0x41, 0x3B, 0x41, 0x0C, 0x75, 0x16,             // if (eax != data.index) goto search
            0x49, 0x8B, 0x41, 0x10,                         // rax = data.entry
            0x48, 0x85, 0xC0, 0x74, 0x0D,                   // if (rax == null) goto search
            0x48, 0x8B, 0x40, 0x10,                         // rax = rax.next
            0x45, 0x89, 0x41, 0x0C,                         // data.index = index
            0x49, 0x89, 0x41, 0x10,                         // data.entry = rax
            0xC3,                                           // return
            0x48, 0x83, 0xEC, 0x28,                         // search:
            0x49, 0x89, 0x09,                               // data.owner = owner
            0x41, 0x89, 0x51, 0x08,                         // data.arguments = arguments
            0x45, 0x89, 0x41, 0x0C,                         // data.index = index
            0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0,             // mov rax, search function of Mono
            0xFF, 0xD0,                                     // call rax
            0x49, 0xB9, 0, 0, 0, 0, 0, 0, 0, 0,             // mov r9, data
            0x49, 0x89, 0x41, 0x10,                         // data.entry = rax
            0x48, 0x83, 0xC4, 0x28, 0xC3                    // return
        };

#if UNITY_EDITOR_WIN && ENABLE_MONO
        // The call in the loop, the search function of Mono, and the step. The step is null until the first use.
        private static byte* s_call;
        private static byte* s_search;
        private static byte* s_stepCode;

        /// <summary>True when the Mono runtime of this editor has exactly the code that this class knows.</summary>
        internal static bool IsSupported => s_call != null;

        /// <summary>True when the loop uses the step now.</summary>
        internal static bool IsFast => IsSupported && GetTarget(s_call) != s_search;

        /// <summary>For tests: the search function of Mono.</summary>
        internal static byte* Search => s_search;

        static MonoListSearch()
        {
            if (IntPtr.Size != 8 || RuntimeInformation.ProcessArchitecture != Architecture.X64) return;

            // After a script reload the call can already go to the step.
            string[] state = SessionState.GetString(StateKey, "").Split(';');
            if (state.Length == 3)
            {
                s_call = ParsePlace(state[0]);
                s_search = ParsePlace(state[1]);
                s_stepCode = ParsePlace(state[2]);
                return;
            }

            ProcessModule module = Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
                .FirstOrDefault(item => string.Equals(item.ModuleName, Mono, StringComparison.OrdinalIgnoreCase));
            byte* loop = module != null ? FindOnly((byte*)module.BaseAddress, LoopCode) : null;
            if (loop == null) return;

            byte* call = loop + CallOffset;
            byte* search = GetTarget(call);
            // The processor changes the 4 bytes of the call in one step only when they are in one cache line.
            if (((long)call & 63) > 60 || !Matches(search, Parse(SearchCode))) return;

            s_call = call;
            s_search = search;
        }

        /// <summary>Changes the call in the loop. The change stays until the editor closes, also over script reloads.</summary>
        internal static bool SetFast(bool fast)
        {
            if (!IsSupported) return false;
            if (fast == IsFast) return true;

            if (fast && s_stepCode == null)
            {
                s_stepCode = AddStep(s_call, s_search);
                if (s_stepCode == null) return false;
                SessionState.SetString(StateKey, FormattableString.Invariant($"{(long)s_call};{(long)s_search};{(long)s_stepCode}"));
            }
            return SetTarget(s_call, fast ? s_stepCode : s_search);
        }

        private static byte* ParsePlace(string place) => (byte*)long.Parse(place, CultureInfo.InvariantCulture);

        // Finds the code in the code section of the module. Returns null when it is there not exactly one time.
        private static byte* FindOnly(byte* module, string code)
        {
            short[] pattern = Parse(code);
            byte* header = module + *(int*)(module + 0x3C);
            // The first section of the module is the code.
            byte* section = header + 24 + *(ushort*)(header + 20);
            byte* start = module + *(uint*)(section + 12);
            byte* end = start + *(uint*)(section + 8) - pattern.Length;
            byte* found = null;
            for (byte* place = start; place < end; place++)
            {
                if (*place != pattern[0] || !Matches(place, pattern)) continue;
                if (found != null) return null;
                found = place;
            }
            return found;
        }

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

        // Writes the step near the loop, because the call reaches only 2 GB. The step stays there until the editor closes.
        private static byte* AddStep(byte* call, byte* search)
        {
            byte* block = AllocateNear(call);
            if (block == null) return null;

            WriteStep(block, block + DataOffset, search);
            FlushInstructionCache(GetCurrentProcess(), (IntPtr)block, (IntPtr)s_step.Length);
            return block;
        }

        internal static void WriteStep(byte* code, byte* data, byte* search)
        {
            for (int index = 0; index < s_step.Length; index++) code[index] = s_step[index];
            *(byte**)(code + 0x02) = data;
            *(byte**)(code + 0x4B) = search;
            *(byte**)(code + 0x57) = data;
        }

        private static byte* AllocateNear(byte* address)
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

        private static byte* GetTarget(byte* call) => call + sizeof(int) + *(int*)call;

        private static bool SetTarget(byte* call, byte* target)
        {
            if (!VirtualProtect((IntPtr)call, (IntPtr)sizeof(int), 0x40, out uint protection)) return false;

            // Another thread can run the loop now. It uses the old or the new target, and both give the same result.
            Interlocked.Exchange(ref *(int*)call, (int)(target - (call + sizeof(int))));
            VirtualProtect((IntPtr)call, (IntPtr)sizeof(int), protection, out _);
            FlushInstructionCache(GetCurrentProcess(), (IntPtr)call, (IntPtr)sizeof(int));
            return true;
        }

        [DllImport("kernel32")] private static extern IntPtr VirtualAlloc(IntPtr address, IntPtr size, uint type, uint protection);
        [DllImport("kernel32")] private static extern bool VirtualProtect(IntPtr address, IntPtr size, uint protection, out uint oldProtection);
        [DllImport("kernel32")] private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, IntPtr size);
        [DllImport("kernel32")] private static extern IntPtr GetCurrentProcess();
#else
        internal static bool IsSupported => false;
        internal static bool IsFast => false;
        internal static bool SetFast(bool fast) => false;
#endif
    }
}
