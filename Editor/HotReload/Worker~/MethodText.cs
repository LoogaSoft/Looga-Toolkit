using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace LoogaSoft.HotReload.Worker
{
    /// <summary>
    /// Writes a method as text, so two versions can be compared. The compiler numbers its own types and methods (lambdas, iterators) in
    /// the order of the file. The text has no such numbers. It has the content of these types and methods instead.
    /// </summary>
    public sealed class MethodText
    {
        private static readonly Regex s_numbers = new(@"__\d+(_\d+)?|\|\d+_\d+|AnonymousType\d+", RegexOptions.Compiled);

        private readonly HashSet<string> _open = new();
        private readonly StringBuilder _text = new();

        public static string Of(MethodDefinition method)
        {
            var text = new MethodText();
            text.Add(method);
            return text._text.ToString();
        }

        public static bool IsGenerated(string name) => name.StartsWith('<');

        /// <summary>True when the type or one of its parents comes from the compiler and not from a script.</summary>
        public static bool IsGenerated(TypeReference type)
        {
            for (TypeReference current = type.GetElementType(); current != null; current = current.DeclaringType)
            {
                if (IsGenerated(current.Name)) return true;
            }
            return false;
        }

        private void Add(MethodDefinition method)
        {
            if (!_open.Add(method.FullName)) return;

            _text.Append(method.ImplAttributes).Append('\n');
            if (!method.HasBody) return;

            MethodBody body = method.Body;
            foreach (VariableDefinition variable in body.Variables)
            {
                Add(variable.VariableType);
            }
            var indices = new Dictionary<Instruction, int>(body.Instructions.Count);
            foreach (Instruction instruction in body.Instructions)
            {
                indices[instruction] = indices.Count;
            }
            foreach (Instruction instruction in body.Instructions)
            {
                _text.Append(instruction.OpCode.Name).Append(' ');
                AddOperand(instruction.Operand, indices);
                _text.Append('\n');
            }
            foreach (ExceptionHandler handler in body.ExceptionHandlers)
            {
                _text.Append(handler.HandlerType);
                foreach (Instruction instruction in new[] { handler.TryStart, handler.TryEnd, handler.FilterStart, handler.HandlerStart, handler.HandlerEnd })
                {
                    _text.Append(' ').Append(instruction != null ? indices[instruction] : -1);
                }
                if (handler.CatchType != null) Add(handler.CatchType);
                _text.Append('\n');
            }
        }

        private void AddOperand(object operand, Dictionary<Instruction, int> indices)
        {
            switch (operand)
            {
                case null:
                    break;
                case Instruction target:
                    _text.Append(indices[target]);
                    break;
                case Instruction[] targets:
                    _text.AppendJoin(',', targets.Select(target => indices[target]));
                    break;
                case VariableDefinition variable:
                    _text.Append(variable.Index);
                    break;
                case ParameterDefinition parameter:
                    _text.Append(parameter.Index);
                    break;
                case FieldReference field:
                    Add(field.DeclaringType);
                    _text.Append(s_numbers.Replace(field.Name, "#")).Append(' ');
                    if (IsGenerated(field.DeclaringType) && field.Resolve() is { InitialValue: { Length: > 0 } value })
                    {
                        _text.Append(Convert.ToBase64String(value));
                    }
                    break;
                case MethodReference method:
                    AddReference(method);
                    break;
                case TypeReference type:
                    Add(type);
                    break;
                case float number:
                    _text.Append(BitConverter.SingleToInt32Bits(number));
                    break;
                case double number:
                    _text.Append(BitConverter.DoubleToInt64Bits(number));
                    break;
                default:
                    _text.Append(operand);
                    break;
            }
        }

        private void AddReference(MethodReference method)
        {
            _text.Append(s_numbers.Replace(method.FullName, "#")).Append(' ');
            Add(method.DeclaringType);
            if (!IsGenerated(method.Name) && !IsGenerated(method.DeclaringType)) return;

            if (method.Resolve() is { } definition && definition.Module == method.Module) Add(definition);
        }

        private void Add(TypeReference type)
        {
            _text.Append(s_numbers.Replace(type.FullName, "#")).Append(' ');
            // No instruction names the methods of an iterator or an async method.
            TypeReference element = type.GetElementType();
            if (!element.Name.Contains(">d") || !_open.Add(element.FullName)) return;

            foreach (MethodDefinition method in element.Resolve().Methods)
            {
                Add(method);
            }
        }
    }
}
