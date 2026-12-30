using System;
using System.Threading;
using UnityEditor;

namespace LoogaSoft.HotReload
{
    /// <summary>
    /// Frees a text that the Mono runtime forgets for each script method that it compiles, in the memory of the running editor. The files of
    /// Unity do not change.
    /// </summary>
    /// <remarks>
    /// While a program listens to the .NET events of Windows (security and diagnostic tools do), Mono sends an event with the name of each compiled
    /// method. It makes four texts for the event and frees three. The signature of the method stays, thus the memory grows with each script reload.
    /// The last use of the signature is its conversion to UTF-16. This class puts a step between Mono and that conversion: the step calls the
    /// conversion and then frees the signature. The events do not change. The step keeps no data, so all threads can use it together.
    /// </remarks>
    internal static unsafe class MonoSignatureText
    {
        private const string StateKey = "LoogaReloadFix.Signature";

        // The part that makes the texts, from the signature to its conversion. The last instruction replaces the only pointer to the signature.
        private const string TextCode =
            "BA 01 00 00 00 48 8B C8 E8 ?? ?? ?? ?? 4C 8B 46 18 48 8D 0D ?? ?? ?? ?? 48 8B 53 48 48 8B F8 E8 ?? ?? ?? ?? 48 8B 4B 50 48 8B " +
            "F0 4C 8B 6B 40 48 C7 C3 FF FF FF FF 4D 8B 7E 10 48 8B D3 45 8B 66 1C 48 89 84 24 A0 00 00 00 48 8B 44 24 58 8B 40 04 89 44 24 " +
            "78 66 0F 1F 44 00 00 48 FF C2 80 3C 11 00 75 F7 33 C0 45 33 C9 48 89 44 24 40 45 33 C0 48 89 44 24 38 48 89 44 24 30 89 44 24 " +
            "28 89 44 24 20 E8 ?? ?? ?? ?? 4C 8B F0 48 8B CB 48 FF C1 80 3C 0E 00 75 F7 33 C0 8B D1 48 89 44 24 40 45 33 C9 48 89 44 24 38 " +
            "45 33 C0 48 89 44 24 30 48 8B CE 89 44 24 28 89 44 24 20 E8 ?? ?? ?? ?? 48 8B F0 48 8B CB 0F 1F 44 00 00 48 FF C1 80 3C 0F 00 " +
            "75 F7 33 C0 8B D1 48 89 44 24 40 45 33 C9 48 89 44 24 38 45 33 C0 48 89 44 24 30 48 8B CF 89 44 24 28 89 44 24 20 E8 ?? ?? ?? " +
            "?? 83 7C 24 50 00 48 8B F8";
        // The distance in the call of the conversion, from the end of the code.
        private const int CallOffset = -12;

        // The start of the conversion. It has 9 arguments, and the fifth to the last are on the stack.
        private const string ConversionCode = "40 55 56 57 41 56 41 57 48 83 EC 30 48 8B AC 24 A0 00 00 00 4C 8B F9 33 C9 4D 8B F1 49 8B F0 8B C2";

        // The end of the function, which frees the last of the other texts. It has the address of the free function.
        private const string FreeCode = "48 8B 8C 24 A0 00 00 00 48 85 C9 74 06 FF 15 ?? ?? ?? ??";
        private const int FreeDistance = 2048;

        // Input and output as the conversion: rcx = signature, 8 more arguments, rax = converted text.
        private static readonly byte[] s_step =
        {
            0x53,                                                                                   // push rbx
            0x48, 0x83, 0xEC, 0x50,                                                                 // sub rsp, 80
            0x48, 0x8B, 0xD9,                                                                       // rbx = signature
            0x48, 0x8B, 0x84, 0x24, 0x80, 0, 0, 0, 0x48, 0x89, 0x44, 0x24, 0x20,                    // copy argument 5
            0x48, 0x8B, 0x84, 0x24, 0x88, 0, 0, 0, 0x48, 0x89, 0x44, 0x24, 0x28,                    // copy argument 6
            0x48, 0x8B, 0x84, 0x24, 0x90, 0, 0, 0, 0x48, 0x89, 0x44, 0x24, 0x30,                    // copy argument 7
            0x48, 0x8B, 0x84, 0x24, 0x98, 0, 0, 0, 0x48, 0x89, 0x44, 0x24, 0x38,                    // copy argument 8
            0x48, 0x8B, 0x84, 0x24, 0xA0, 0, 0, 0, 0x48, 0x89, 0x44, 0x24, 0x40,                    // copy argument 9
            0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xD0,                                         // rax = conversion(...)
            0x48, 0x8B, 0xCB,                                                                       // rcx = signature
            0x48, 0x8B, 0xD8,                                                                       // rbx = converted text
            0x48, 0xB8, 0, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0x10,                                         // (*free)(signature)
            0x48, 0x8B, 0xC3,                                                                       // rax = converted text
            0x48, 0x83, 0xC4, 0x50, 0x5B, 0xC3                                                      // return
        };
        private const int StepConversion = 75;
        private const int StepFree = 93;

#if UNITY_EDITOR_WIN && ENABLE_MONO
        // The call, the conversion of Mono, the place with the address of the free function, and the step (null until the first use).
        private static byte* s_call;
        private static byte* s_conversion;
        private static byte* s_free;
        private static byte* s_stepCode;

        /// <summary>True when the Mono runtime of this editor has exactly the code that this class knows.</summary>
        internal static bool IsSupported => s_call != null;

        /// <summary>True when Mono frees the signatures now.</summary>
        internal static bool IsFixed => IsSupported && MonoCode.GetTarget(s_call) != s_conversion;

        static MonoSignatureText()
        {
            // After a script reload the call can already go to the step.
            string[] state = SessionState.GetString(StateKey, "").Split(';');
            if (state.Length == 4)
            {
                s_call = MonoCode.ParsePlace(state[0]);
                s_conversion = MonoCode.ParsePlace(state[1]);
                s_free = MonoCode.ParsePlace(state[2]);
                s_stepCode = MonoCode.ParsePlace(state[3]);
                return;
            }

            if (MonoCode.FindOnly(TextCode, out byte* end) == null) return;

            byte* call = end + CallOffset;
            byte* conversion = MonoCode.GetTarget(call);
            byte* free = MonoCode.FindOnly(end, end + FreeDistance, FreeCode, out byte* freeEnd);
            if (free == null || !MonoCode.Matches(conversion, ConversionCode)) return;
            // SetTarget writes 2 bytes at an even address, and the step has the same position in its block of 64 KB as the conversion.
            if (((long)call & 1) != 0 || ((long)conversion & (MonoCode.BlockSize - 1)) > MonoCode.BlockSize - s_step.Length) return;

            s_call = call;
            s_conversion = conversion;
            s_free = MonoCode.GetTarget(freeEnd - sizeof(int));
        }

        /// <summary>Changes the call of the conversion. The change stays until the editor closes, also over script reloads.</summary>
        internal static bool SetFixed(bool isFixed)
        {
            if (!IsSupported) return false;
            if (isFixed == IsFixed) return true;

            if (isFixed && s_stepCode == null)
            {
                byte* block = MonoCode.AllocateNear(s_call);
                if (block == null) return false;

                s_stepCode = block + ((long)s_conversion & (MonoCode.BlockSize - 1));
                WriteStep(s_stepCode, s_conversion, s_free);
                MonoCode.Flush(s_stepCode, s_step.Length);
                SessionState.SetString(StateKey,
                    FormattableString.Invariant($"{(long)s_call};{(long)s_conversion};{(long)s_free};{(long)s_stepCode}"));
            }
            return SetTarget(isFixed ? s_stepCode : s_conversion);
        }

        internal static void WriteStep(byte* code, byte* conversion, byte* free)
        {
            for (int index = 0; index < s_step.Length; index++) code[index] = s_step[index];
            *(byte**)(code + StepConversion) = conversion;
            *(byte**)(code + StepFree) = free;
        }

        private static bool SetTarget(byte* target)
        {
            int distance = (int)(target - (s_call + sizeof(int)));
            // The 4 bytes can be in two cache lines, and then another thread could read a mix. So the lower 2 bytes must stay the same,
            // and one write changes the upper 2 bytes. The other thread uses the old or the new target. Both give the same text.
            if ((ushort)distance != *(ushort*)s_call) return false;
            if (!MonoCode.Unprotect(s_call, sizeof(int), out uint protection)) return false;

            Volatile.Write(ref *(ushort*)(s_call + sizeof(ushort)), (ushort)(distance >> 16));
            MonoCode.Protect(s_call, sizeof(int), protection);
            return true;
        }
#else
        internal static bool IsSupported => false;
        internal static bool IsFixed => false;
        internal static bool SetFixed(bool isFixed) => false;
#endif
    }
}
