using System;
using System.Globalization;
using System.Linq;

namespace LoogaSoft.ScriptMemory
{
    /// <summary>One growth of the script heap, with the scripts that caused it.</summary>
    public readonly struct ScriptMemoryGrowth
    {
        private const string FrameSeparator = " < ";
        private const int CellCount = 5;

        // Code that allocates for the scripts of the project.
        private static readonly string[] s_hiddenSpaces = { "System.", "Mono.", "Unity.", "UnityEngine.", "UnityEditor.", "UnityEditorInternal." };

        /// <summary>The local time.</summary>
        public readonly DateTime Time;
        /// <summary>The growth in bytes.</summary>
        public readonly long Bytes;
        /// <summary>The size of the heap after the growth, in bytes.</summary>
        public readonly long HeapBytes;
        /// <summary>The size of the object that did not fit, in bytes.</summary>
        public readonly long ObjectBytes;
        /// <summary>The type of the object that did not fit.</summary>
        public readonly string ObjectType;
        /// <summary>The calling methods, the last call first, each as Namespace.Type:Method. Empty for an allocation of Unity itself.</summary>
        public readonly string[] Callers;

        private ScriptMemoryGrowth(DateTime time, string[] cells)
        {
            Time = time;
            Bytes = long.Parse(cells[1], CultureInfo.InvariantCulture);
            HeapBytes = long.Parse(cells[2], CultureInfo.InvariantCulture);
            ObjectBytes = long.Parse(cells[3], CultureInfo.InvariantCulture);
            ObjectType = cells[4];
            Callers = cells.Length > CellCount ? cells[5].Split(new[] { FrameSeparator }, StringSplitOptions.None) : Array.Empty<string>();
        }

        /// <summary>The method of the project that caused the growth, as Type.Method. Without one, the method of Unity.</summary>
        public string Code
        {
            get
            {
                string caller = Callers.FirstOrDefault(item => !s_hiddenSpaces.Any(space => item.StartsWith(space, StringComparison.Ordinal))) ??
                    Callers.FirstOrDefault(item => !item.StartsWith("System.", StringComparison.Ordinal));
                if (caller == null) return "Unity (no script code)";

                int method = caller.IndexOf(':');
                int type = caller.LastIndexOf('.', method);
                return caller.Substring(type + 1, method - type - 1) + "." + GetMethodName(caller.Substring(method + 1));
            }
        }

        /// <summary>Reads a line of a trace file. False for a line that is not complete.</summary>
        internal static bool TryParse(string line, out ScriptMemoryGrowth growth)
        {
            growth = default;
            string[] cells = line.Split('\t');
            if (cells.Length < CellCount || !DateTime.TryParse(cells[0], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime time))
            {
                return false;
            }
            growth = new ScriptMemoryGrowth(time, cells);
            return true;
        }

        // The compiler gives a lambda of Write the name <Write>b__0.
        private static string GetMethodName(string name)
        {
            int end = name.IndexOf('>');
            return name.StartsWith("<", StringComparison.Ordinal) && end > 1 ? name.Substring(1, end - 1) : name;
        }
    }
}
