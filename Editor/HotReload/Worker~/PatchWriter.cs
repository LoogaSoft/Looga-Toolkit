using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

namespace LoogaSoft.HotReload.Worker
{
    /// <summary>
    /// Writes an assembly with the new versions of the changed methods. Each one is a static method with the object as its first parameter.
    /// All other members stay references to the loaded assembly, so the patch uses the objects and the static fields of the editor.
    /// Compiler types (lambdas, iterators) and new script types are copies in the patch. The editor opens the private members for the patch.
    /// </summary>
    public sealed class PatchWriter
    {
        /// <summary>The type of the patch with the new methods.</summary>
        public const string TypeName = "LoogaHotReloadPatch";
        /// <summary>The method that returns the handles: the loaded method, then its new version, for each changed method.</summary>
        public const string TableName = "GetMethods";

        private readonly ModuleDefinition _source;
        private readonly HashSet<IMemberDefinition> _added;
        private readonly HashSet<string> _changed;
        private readonly List<MethodDefinition> _changedMethods;
        private readonly AssemblyDefinition _patch;
        private readonly ModuleDefinition _module;
        private readonly TypeDefinition _holder;
        private readonly AssemblyNameReference _original;
        private readonly Dictionary<TypeDefinition, TypeDefinition> _types = new();
        private readonly Dictionary<MethodDefinition, MethodDefinition> _methods = new();
        private readonly Dictionary<FieldDefinition, FieldDefinition> _fields = new();
        private readonly Dictionary<GenericParameter, GenericParameter> _parameters = new();
        private readonly Dictionary<string, Document> _documents = new();
        private readonly Queue<(MethodDefinition Source, MethodDefinition Target)> _bodies = new();

        public PatchWriter(ModuleDefinition source, AssemblyChanges changes, string name, IAssemblyResolver resolver)
        {
            _source = source;
            _added = changes.Added;
            _changedMethods = changes.Changed;
            _changed = new HashSet<string>(changes.Changed.Select(method => method.FullName));
            _patch = AssemblyDefinition.CreateAssembly(new AssemblyNameDefinition(name, new Version(1, 0)), name + ".dll",
                new ModuleParameters { Kind = ModuleKind.Dll, Runtime = source.Runtime, AssemblyResolver = resolver });
            _module = _patch.MainModule;
            foreach (AssemblyNameReference reference in source.AssemblyReferences)
            {
                _module.AssemblyReferences.Add(new AssemblyNameReference(reference.Name, reference.Version)
                {
                    PublicKeyToken = reference.PublicKeyToken, Culture = reference.Culture
                });
            }
            _original = new AssemblyNameReference(source.Assembly.Name.Name, source.Assembly.Name.Version);
            _module.AssemblyReferences.Add(_original);
            _holder = new TypeDefinition("", TypeName, TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed, Map(source.TypeSystem.Object));
            _module.Types.Add(_holder);
        }

        public (byte[] Assembly, byte[] Symbols) Write()
        {
            var pairs = new List<(MethodReference Old, MethodReference New)>();
            foreach (MethodDefinition method in _changedMethods)
            {
                pairs.Add((CreateReference(method, CreateTypeReference(method.DeclaringType)), GetCopy(method)));
            }
            while (_bodies.Count > 0)
            {
                (MethodDefinition source, MethodDefinition target) = _bodies.Dequeue();
                CopyBody(source, target);
            }
            AddTable(pairs);

            using var assembly = new MemoryStream();
            using var symbols = new MemoryStream();
            _patch.Write(assembly, new WriterParameters
            {
                WriteSymbols = true, SymbolStream = symbols, SymbolWriterProvider = new PortablePdbWriterProvider()
            });
            return (assembly.ToArray(), symbols.ToArray());
        }

        #region Patch members
        private void AddTable(List<(MethodReference Old, MethodReference New)> pairs)
        {
            TypeReference handle = Map(new TypeReference("System", "RuntimeMethodHandle", _source, _source.TypeSystem.CoreLibrary, true));
            var table = new MethodDefinition(TableName, MethodAttributes.Public | MethodAttributes.Static, new ArrayType(handle));
            ILProcessor code = table.Body.GetILProcessor();
            code.Emit(OpCodes.Ldc_I4, pairs.Count * 2);
            code.Emit(OpCodes.Newarr, handle);
            int index = 0;
            foreach (MethodReference method in pairs.SelectMany(pair => new[] { pair.Old, pair.New }))
            {
                code.Emit(OpCodes.Dup);
                code.Emit(OpCodes.Ldc_I4, index++);
                code.Emit(OpCodes.Ldtoken, method);
                code.Emit(OpCodes.Stelem_Any, handle);
            }
            code.Emit(OpCodes.Ret);
            _holder.Methods.Add(table);
        }

        // True when the patch has its own version of the type. All other types of the script assembly stay in the loaded assembly.
        private bool IsCopied(TypeDefinition type)
        {
            for (TypeDefinition current = type; current != null; current = current.DeclaringType)
            {
                if (MethodText.IsGenerated(current.Name) || _added.Contains(current)) return true;
            }
            return false;
        }

        private TypeDefinition GetCopy(TypeDefinition type)
        {
            if (_types.TryGetValue(type, out TypeDefinition copy)) return copy;

            // The name of the parent type keeps the name unique. A copy in a copied parent stays there.
            bool nested = type.DeclaringType != null && IsCopied(type.DeclaringType);
            string name = nested || type.DeclaringType == null ? type.Name : type.DeclaringType.FullName.Replace('/', '.').Replace('`', '_') + "." + type.Name;
            TypeAttributes visibility = nested ? TypeAttributes.NestedPublic : TypeAttributes.Public;
            copy = new TypeDefinition(nested ? "" : type.Namespace, name, type.Attributes & ~TypeAttributes.VisibilityMask | visibility)
            {
                PackingSize = type.PackingSize, ClassSize = type.ClassSize
            };
            _types[type] = copy;
            if (nested) GetCopy(type.DeclaringType).NestedTypes.Add(copy);
            else _module.Types.Add(copy);
            CopyParameters(type, copy);
            if (type.BaseType != null) copy.BaseType = Map(type.BaseType);
            foreach (InterfaceImplementation item in type.Interfaces)
            {
                copy.Interfaces.Add(new InterfaceImplementation(Map(item.InterfaceType)));
            }

            // These two types contain the members of the whole assembly or of a whole class. The patch copies only the used ones.
            bool shared = type.Name == "<PrivateImplementationDetails>" || type.Name.StartsWith("<>c") && !type.Name.StartsWith("<>c__") || type.Name.StartsWith("<>O");
            if (!shared)
            {
                foreach (FieldDefinition field in type.Fields)
                {
                    GetCopy(field);
                }
            }
            foreach (MethodDefinition method in type.Methods)
            {
                if (!shared || method.IsConstructor) GetCopy(method);
            }
            return copy;
        }

        private FieldDefinition GetCopy(FieldDefinition field)
        {
            if (_fields.TryGetValue(field, out FieldDefinition copy)) return copy;

            TypeDefinition type = GetCopy(field.DeclaringType);
            if (_fields.TryGetValue(field, out copy)) return copy;

            FieldAttributes attributes = field.Attributes & ~FieldAttributes.FieldAccessMask | FieldAttributes.Public;
            copy = new FieldDefinition(field.Name, attributes, Map(field.FieldType));
            if (field.HasLayoutInfo) copy.Offset = field.Offset;
            if (field.HasConstant) copy.Constant = field.Constant;
            if (field.InitialValue.Length > 0) copy.InitialValue = field.InitialValue;
            type.Fields.Add(copy);
            return _fields[field] = copy;
        }

        private MethodDefinition GetCopy(MethodDefinition method)
        {
            if (_methods.TryGetValue(method, out MethodDefinition copy)) return copy;

            bool inCopy = IsCopied(method.DeclaringType);
            TypeDefinition type = inCopy ? GetCopy(method.DeclaringType) : _holder;
            if (_methods.TryGetValue(method, out copy)) return copy;

            MethodAttributes attributes = inCopy ? method.Attributes & ~MethodAttributes.MemberAccessMask | MethodAttributes.Public :
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig;
            // The names of one class can be the same as those of another class.
            string name = inCopy ? method.Name : $"{method.DeclaringType.Name}.{method.Name}#{_methods.Count}";
            copy = new MethodDefinition(name, attributes, Map(_source.TypeSystem.Void)) { ImplAttributes = method.ImplAttributes };
            _methods[method] = copy;
            type.Methods.Add(copy);
            CopyParameters(method, copy);
            copy.ReturnType = Map(method.ReturnType);
            if (!inCopy && method.HasThis)
            {
                TypeReference owner = CreateTypeReference(method.DeclaringType);
                copy.Parameters.Add(new ParameterDefinition("this", ParameterAttributes.None, owner.IsValueType ? new ByReferenceType(owner) : owner));
            }
            foreach (ParameterDefinition parameter in method.Parameters)
            {
                copy.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes & ~(ParameterAttributes.HasDefault | ParameterAttributes.HasFieldMarshal),
                    Map(parameter.ParameterType)));
            }
            if (inCopy)
            {
                foreach (MethodReference item in method.Overrides)
                {
                    copy.Overrides.Add(Map(item));
                }
            }
            if (method.HasBody) _bodies.Enqueue((method, copy));
            return copy;
        }

        private void CopyParameters(IGenericParameterProvider source, IGenericParameterProvider target)
        {
            foreach (GenericParameter parameter in source.GenericParameters)
            {
                var copy = new GenericParameter(parameter.Name, target) { Attributes = parameter.Attributes };
                target.GenericParameters.Add(copy);
                _parameters[parameter] = copy;
            }
            foreach (GenericParameter parameter in source.GenericParameters)
            {
                foreach (GenericParameterConstraint constraint in parameter.Constraints)
                {
                    _parameters[parameter].Constraints.Add(new GenericParameterConstraint(Map(constraint.ConstraintType)));
                }
            }
        }
        #endregion

        #region Bodies
        private void CopyBody(MethodDefinition source, MethodDefinition target)
        {
            MethodBody from = source.Body;
            MethodBody to = target.Body;
            to.InitLocals = from.InitLocals;
            // The short forms do not fit after the object becomes a parameter.
            from.SimplifyMacros();
            foreach (VariableDefinition variable in from.Variables)
            {
                to.Variables.Add(new VariableDefinition(Map(variable.VariableType)));
            }
            var instructions = new Dictionary<Instruction, Instruction>();
            foreach (Instruction instruction in from.Instructions)
            {
                Instruction copy = Instruction.Create(OpCodes.Nop);
                instructions[instruction] = copy;
                to.Instructions.Add(copy);
            }
            foreach (Instruction instruction in from.Instructions)
            {
                Instruction copy = instructions[instruction];
                copy.OpCode = instruction.OpCode;
                copy.Operand = instruction.Operand switch
                {
                    Instruction item => instructions[item],
                    Instruction[] items => items.Select(item => instructions[item]).ToArray(),
                    VariableDefinition variable => to.Variables[variable.Index],
                    ParameterDefinition parameter => GetParameter(source, target, parameter),
                    FieldReference field => Map(field),
                    MethodReference method => MapCall(method, copy),
                    TypeReference type => Map(type),
                    CallSite site => Map(site),
                    _ => instruction.Operand
                };
            }
            foreach (ExceptionHandler handler in from.ExceptionHandlers)
            {
                to.ExceptionHandlers.Add(new ExceptionHandler(handler.HandlerType)
                {
                    TryStart = Find(handler.TryStart), TryEnd = Find(handler.TryEnd), FilterStart = Find(handler.FilterStart),
                    HandlerStart = Find(handler.HandlerStart), HandlerEnd = Find(handler.HandlerEnd),
                    CatchType = handler.CatchType != null ? Map(handler.CatchType) : null
                });
            }
            Dictionary<int, Instruction> offsets = from.Instructions.ToDictionary(instruction => instruction.Offset);
            foreach (SequencePoint point in source.DebugInformation.SequencePoints)
            {
                if (!offsets.TryGetValue(point.Offset, out Instruction instruction)) continue;

                target.DebugInformation.SequencePoints.Add(new SequencePoint(instructions[instruction], Map(point.Document))
                {
                    StartLine = point.StartLine, StartColumn = point.StartColumn, EndLine = point.EndLine, EndColumn = point.EndColumn
                });
            }
            to.OptimizeMacros();

            Instruction Find(Instruction instruction) => instruction != null ? instructions[instruction] : null;
        }

        private static ParameterDefinition GetParameter(MethodDefinition source, MethodDefinition target, ParameterDefinition parameter)
        {
            // The object of a method has the index -1.
            if (parameter == source.Body.ThisParameter) return target.HasThis ? target.Body.ThisParameter : target.Parameters[0];
            return target.Parameters[parameter.Index + (source.HasThis && !target.HasThis ? 1 : 0)];
        }

        private Document Map(Document document)
        {
            if (!_documents.TryGetValue(document.Url, out Document copy))
            {
                _documents[document.Url] = copy = new Document(document.Url)
                {
                    Hash = document.Hash, HashAlgorithm = document.HashAlgorithm, Language = document.Language, LanguageVendor = document.LanguageVendor,
                    Type = document.Type
                };
            }
            return copy;
        }
        #endregion

        #region References
        private MethodReference MapCall(MethodReference method, Instruction instruction)
        {
            if (method is GenericInstanceMethod || method.DeclaringType is GenericInstanceType || method.Resolve() is not { } definition ||
                definition.Module != _source || IsCopied(definition.DeclaringType))
            {
                return Map(method);
            }

            // A delegate must stay the method of the loaded assembly. If not, "event -= Method" does not find the earlier one.
            bool isCall = instruction.OpCode.Code is Code.Call or Code.Callvirt;
            bool isPatched = _changed.Contains(definition.FullName) && !definition.IsVirtual && !definition.IsConstructor && isCall;
            if (!isPatched && !IsNew(definition)) return Map(method);

            if (isCall) instruction.OpCode = OpCodes.Call;
            return GetCopy(definition);
        }

        private bool IsNew(MethodDefinition method) => _added.Contains(method) || MethodText.IsGenerated(method.Name);

        private MethodReference Map(MethodReference method)
        {
            if (method is GenericInstanceMethod instance)
            {
                var copy = new GenericInstanceMethod(Map(instance.ElementMethod));
                foreach (TypeReference argument in instance.GenericArguments)
                {
                    copy.GenericArguments.Add(Map(argument));
                }
                return copy;
            }

            MethodDefinition definition = method.DeclaringType is ArrayType ? null : method.Resolve();
            if (definition != null && definition.Module == _source)
            {
                bool inCopy = IsCopied(definition.DeclaringType);
                if (inCopy || IsNew(definition))
                {
                    MethodDefinition copy = GetCopy(definition);
                    return method.DeclaringType is GenericInstanceType ? CreateReference(method, Map(method.DeclaringType)) : copy;
                }
            }
            return CreateReference(method, Map(method.DeclaringType));
        }

        private MethodReference CreateReference(MethodReference method, TypeReference type)
        {
            var copy = new MethodReference(method.Name, Map(_source.TypeSystem.Void), type)
            {
                HasThis = method.HasThis, ExplicitThis = method.ExplicitThis, CallingConvention = method.CallingConvention
            };
            foreach (GenericParameter parameter in method.GenericParameters)
            {
                copy.GenericParameters.Add(new GenericParameter(parameter.Name, copy));
            }
            copy.ReturnType = Map(method.ReturnType, copy);
            foreach (ParameterDefinition parameter in method.Parameters)
            {
                copy.Parameters.Add(new ParameterDefinition(Map(parameter.ParameterType, copy)));
            }
            return copy;
        }

        private FieldReference Map(FieldReference field)
        {
            FieldDefinition definition = field.Resolve();
            if (definition != null && definition.Module == _source && IsCopied(definition.DeclaringType))
            {
                FieldDefinition copy = GetCopy(definition);
                if (field.DeclaringType is not GenericInstanceType) return copy;
            }
            TypeReference type = Map(field.DeclaringType);
            return new FieldReference(field.Name, Map(field.FieldType, null, type), type);
        }

        private CallSite Map(CallSite site)
        {
            var copy = new CallSite(Map(site.ReturnType)) { HasThis = site.HasThis, ExplicitThis = site.ExplicitThis, CallingConvention = site.CallingConvention };
            foreach (ParameterDefinition parameter in site.Parameters)
            {
                copy.Parameters.Add(new ParameterDefinition(Map(parameter.ParameterType)));
            }
            return copy;
        }

        // The method and the type own the generic parameters in a reference. Without them, the parameters belong to the copied code.
        private TypeReference Map(TypeReference type, MethodReference method = null, TypeReference owner = null)
        {
            switch (type)
            {
                case GenericParameter parameter:
                    if (method != null && parameter.Type == GenericParameterType.Method) return method.GenericParameters[parameter.Position];
                    owner ??= method?.DeclaringType;
                    if (owner != null && parameter.Type == GenericParameterType.Type) return owner.GetElementType().GenericParameters[parameter.Position];
                    return _parameters[parameter];
                case ArrayType array:
                {
                    var copy = new ArrayType(Map(array.ElementType, method, owner), array.Rank);
                    for (int index = 0; index < array.Rank; index++)
                    {
                        copy.Dimensions[index] = array.Dimensions[index];
                    }
                    return copy;
                }
                case ByReferenceType reference:
                    return new ByReferenceType(Map(reference.ElementType, method, owner));
                case PointerType pointer:
                    return new PointerType(Map(pointer.ElementType, method, owner));
                case PinnedType pinned:
                    return new PinnedType(Map(pinned.ElementType, method, owner));
                case RequiredModifierType modifier:
                    return new RequiredModifierType(Map(modifier.ModifierType, method, owner), Map(modifier.ElementType, method, owner));
                case OptionalModifierType modifier:
                    return new OptionalModifierType(Map(modifier.ModifierType, method, owner), Map(modifier.ElementType, method, owner));
                case GenericInstanceType instance:
                {
                    var copy = new GenericInstanceType(Map(instance.ElementType));
                    foreach (TypeReference argument in instance.GenericArguments)
                    {
                        copy.GenericArguments.Add(Map(argument, method, owner));
                    }
                    return copy;
                }
                case FunctionPointerType function:
                {
                    var copy = new FunctionPointerType
                    {
                        HasThis = function.HasThis, ExplicitThis = function.ExplicitThis, CallingConvention = function.CallingConvention,
                        ReturnType = Map(function.ReturnType, method, owner)
                    };
                    foreach (ParameterDefinition parameter in function.Parameters)
                    {
                        copy.Parameters.Add(new ParameterDefinition(Map(parameter.ParameterType, method, owner)));
                    }
                    return copy;
                }
            }

            if (type.Scope == _source)
            {
                TypeDefinition definition = type.Resolve();
                return IsCopied(definition) ? GetCopy(definition) : CreateTypeReference(definition);
            }
            return CreateTypeReference(type);
        }

        private TypeReference CreateTypeReference(TypeReference type)
        {
            // The basic types, for example int, must stay basic types in the signatures.
            TypeReference basic = GetBasicType(type);
            if (basic != null) return basic;

            IMetadataScope scope = type.Scope == _source ? _original :
                _module.AssemblyReferences.First(reference => reference.Name == ((AssemblyNameReference)type.Scope).Name);
            var copy = new TypeReference(type.Namespace, type.Name, _module, scope, type.IsValueType);
            if (type.DeclaringType != null) copy.DeclaringType = CreateTypeReference(type.DeclaringType);
            foreach (GenericParameter parameter in type.GenericParameters)
            {
                copy.GenericParameters.Add(new GenericParameter(parameter.Name, copy));
            }
            return copy;
        }

        private TypeReference GetBasicType(TypeReference type)
        {
            TypeSystem system = _module.TypeSystem;
            return type.MetadataType switch
            {
                MetadataType.Void => system.Void, MetadataType.Boolean => system.Boolean, MetadataType.Char => system.Char,
                MetadataType.SByte => system.SByte, MetadataType.Byte => system.Byte, MetadataType.Int16 => system.Int16,
                MetadataType.UInt16 => system.UInt16, MetadataType.Int32 => system.Int32, MetadataType.UInt32 => system.UInt32,
                MetadataType.Int64 => system.Int64, MetadataType.UInt64 => system.UInt64, MetadataType.Single => system.Single,
                MetadataType.Double => system.Double, MetadataType.String => system.String, MetadataType.Object => system.Object,
                MetadataType.IntPtr => system.IntPtr, MetadataType.UIntPtr => system.UIntPtr, MetadataType.TypedByReference => system.TypedReference,
                _ => null
            };
        }
        #endregion
    }
}
