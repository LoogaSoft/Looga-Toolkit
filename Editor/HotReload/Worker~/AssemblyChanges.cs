using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Collections.Generic;

namespace LoogaSoft.HotReload.Worker
{
    /// <summary>Finds the changed methods of an assembly, and the changes that a patch cannot make.</summary>
    public sealed class AssemblyChanges
    {
        // Mono puts methods up to this size (bytes of IL) into their callers.
        private const int InlineSize = 60;
        private static readonly Regex s_unityMessage =
            new("^(Awake|Start|Reset|Update|LateUpdate|FixedUpdate|On[A-Z].*|Create.*GUI|Has.*GUI)$", RegexOptions.Compiled);

        private readonly ModuleDefinition _old;
        private readonly ModuleDefinition _new;
        private readonly bool _inlines;

        /// <summary>The new versions of the methods that the patch must replace.</summary>
        public List<MethodDefinition> Changed { get; } = new();
        /// <summary>Methods and types of the scripts that the loaded assembly does not have.</summary>
        public HashSet<IMemberDefinition> Added { get; } = new();
        public List<string> ReloadReasons { get; } = new();

        public AssemblyChanges(ModuleDefinition oldModule, ModuleDefinition newModule, bool inlines)
        {
            _old = oldModule;
            _new = newModule;
            _inlines = inlines;
        }

        public void Find(string baselineFolder)
        {
            CompareAttributes("The assembly", _old.Assembly, _new.Assembly);
            CompareTypes(_old.Types, _new.Types);
            if (ReloadReasons.Count > 0) return;

            if (_inlines) AddCallers(baselineFolder);
            foreach (MethodDefinition method in Changed)
            {
                string reason = GetReloadReason(method);
                if (reason != null) ReloadReasons.Add($"{GetName(method)}: {reason}");
            }
        }

        /// <summary>For tests: takes each method that a patch can replace.</summary>
        public void AddAll()
        {
            Changed.AddRange(GetAllTypes(_new.Types).Where(type => !MethodText.IsGenerated(type)).SelectMany(type => type.Methods)
                .Where(method => IsScriptMember(method) && GetReloadReason(method) == null));
        }

        public static string GetName(MethodReference method) => $"{method.DeclaringType.Name}.{method.Name}";

        #region Compare
        private void CompareTypes(IEnumerable<TypeDefinition> oldTypes, IEnumerable<TypeDefinition> newTypes)
        {
            Dictionary<string, TypeDefinition> old = oldTypes.Where(IsScriptMember).ToDictionary(type => type.FullName);
            foreach (TypeDefinition type in newTypes.Where(IsScriptMember))
            {
                if (old.Remove(type.FullName, out TypeDefinition oldType))
                {
                    CompareType(oldType, type);
                }
                else
                {
                    AddType(type);
                }
            }
            foreach (TypeDefinition type in old.Values)
            {
                ReloadReasons.Add($"{type.Name}: removed type");
            }
        }

        private void AddType(TypeDefinition type)
        {
            // Unity only knows the components, assets and editors of the last script load.
            if (IsUnityObject(type) || HasOwnAttributes(type)) ReloadReasons.Add($"{type.Name}: new type that Unity must know");
            Added.Add(type);
            foreach (TypeDefinition nested in type.NestedTypes.Where(IsScriptMember))
            {
                AddType(nested);
            }
        }

        private void CompareType(TypeDefinition oldType, TypeDefinition newType)
        {
            if (oldType.Attributes != newType.Attributes || oldType.BaseType?.FullName != newType.BaseType?.FullName ||
                !oldType.Interfaces.Select(item => item.InterfaceType.FullName).SequenceEqual(newType.Interfaces.Select(item => item.InterfaceType.FullName)))
            {
                ReloadReasons.Add($"{newType.Name}: changed declaration");
            }
            CompareAttributes(newType.Name, oldType, newType);
            CompareFields(oldType, newType);
            CompareProperties(oldType, newType);
            CompareMethods(oldType, newType);
            CompareTypes(oldType.NestedTypes, newType.NestedTypes);
        }

        private void CompareFields(TypeDefinition oldType, TypeDefinition newType)
        {
            // The order of the fields is the memory layout, so it must not change. A constant has no memory.
            string[] oldFields = GetFields(oldType);
            string[] newFields = GetFields(newType);
            if (!oldFields.SequenceEqual(newFields))
            {
                string[] different = newFields.Except(oldFields).Concat(oldFields.Except(newFields)).ToArray();
                ReloadReasons.Add($"{newType.Name}: changed fields ({string.Join(", ", different.Select(field => field.Split('|')[0]).Distinct())})");
                return;
            }
            Dictionary<string, FieldDefinition> old = oldType.Fields.ToDictionary(field => field.Name);
            foreach (FieldDefinition field in newType.Fields.Where(IsScriptMember))
            {
                if (!old.TryGetValue(field.Name, out FieldDefinition oldField))
                {
                    if (IsVisibleOutside(field)) ReloadReasons.Add($"{newType.Name}.{field.Name}: new constant that other assemblies can see");
                    continue;
                }
                CompareAttributes($"{newType.Name}.{field.Name}", oldField, field);
                if (field.HasConstant && !Equals(field.Constant, oldField.Constant) && (IsVisibleOutside(field) || newType.IsEnum))
                {
                    ReloadReasons.Add($"{newType.Name}.{field.Name}: changed constant that other assemblies can see");
                }
            }
        }

        private static string[] GetFields(TypeDefinition type)
        {
            // Lambdas without variables are in fields of a compiler type, and that type can change.
            return type.Fields.Where(field => !field.IsLiteral).Select(field => $"{field.Name}|{field.FieldType.FullName}|{field.Attributes}").ToArray();
        }

        private void CompareProperties(TypeDefinition oldType, TypeDefinition newType)
        {
            Dictionary<string, PropertyDefinition> old = oldType.Properties.ToDictionary(property => property.FullName);
            foreach (PropertyDefinition property in newType.Properties)
            {
                if (old.TryGetValue(property.FullName, out PropertyDefinition oldProperty))
                {
                    CompareAttributes($"{newType.Name}.{property.Name}", oldProperty, property);
                }
                else if (HasOwnAttributes(property))
                {
                    ReloadReasons.Add($"{newType.Name}.{property.Name}: new property with an attribute");
                }
            }
        }

        private void CompareMethods(TypeDefinition oldType, TypeDefinition newType)
        {
            Dictionary<string, MethodDefinition> old = oldType.Methods.Where(IsScriptMember).ToDictionary(method => method.FullName);
            foreach (MethodDefinition method in newType.Methods.Where(IsScriptMember))
            {
                if (!old.Remove(method.FullName, out MethodDefinition oldMethod))
                {
                    AddMethod(method);
                    continue;
                }
                if (oldMethod.Attributes != method.Attributes || !GetParameters(oldMethod).SequenceEqual(GetParameters(method)))
                {
                    ReloadReasons.Add($"{GetName(method)}: changed declaration");
                }
                CompareAttributes(GetName(method), oldMethod, method);
                if (MethodText.Of(oldMethod) != MethodText.Of(method)) Changed.Add(method);
            }
            foreach (MethodDefinition method in old.Values)
            {
                // Without a call from a script, a private method can stay in the loaded assembly.
                if (!method.IsPrivate || method.IsVirtual || HasOwnAttributes(method) || IsUnityMessage(method))
                {
                    ReloadReasons.Add($"{GetName(method)}: removed method");
                }
            }
        }

        private void AddMethod(MethodDefinition method)
        {
            Added.Add(method);
            string reason = method.IsVirtual ? "new virtual method" : method.IsConstructor ? "new constructor" :
                HasOwnAttributes(method) ? "new method with an attribute" : IsUnityMessage(method) ? "new Unity message" :
                method.HasGenericParameters || method.DeclaringType.HasGenericParameters ? "new generic method" : null;
            if (reason != null) ReloadReasons.Add($"{GetName(method)}: {reason}");
        }

        private static IEnumerable<string> GetParameters(MethodDefinition method)
        {
            return method.Parameters.Select(parameter => $"{parameter.Name}|{parameter.Attributes}|{parameter.Constant}");
        }

        private void CompareAttributes(string name, ICustomAttributeProvider oldMember, ICustomAttributeProvider newMember)
        {
            if (!GetAttributes(oldMember).SequenceEqual(GetAttributes(newMember))) ReloadReasons.Add($"{name}: changed attributes");
        }

        private static IEnumerable<string> GetAttributes(ICustomAttributeProvider member)
        {
            return member.CustomAttributes.Where(IsOwnAttribute).Select(GetText).OrderBy(text => text, StringComparer.Ordinal);
        }

        // Some attributes contain the line number of the script (CallerLineNumber). An edit above them does not change them.
        private static string GetText(CustomAttribute attribute)
        {
            Collection<ParameterDefinition> parameters = attribute.HasConstructorArguments ? attribute.Constructor.Resolve()?.Parameters : null;
            if (parameters == null || !parameters.Any(IsCallerInfo)) return attribute.AttributeType.FullName + Convert.ToBase64String(attribute.GetBlob());

            return attribute.AttributeType.FullName + string.Join('|', attribute.ConstructorArguments.Where((_, index) => !IsCallerInfo(parameters[index]))
                .Select(argument => GetText(argument)));
        }

        private static string GetText(CustomAttributeArgument argument)
        {
            return argument.Value switch
            {
                CustomAttributeArgument[] items => string.Join(',', items.Select(GetText)),
                CustomAttributeArgument item => GetText(item),
                _ => argument.Value?.ToString()
            };
        }

        private static bool IsCallerInfo(ParameterDefinition parameter)
        {
            return parameter.CustomAttributes.Any(attribute => attribute.AttributeType.Name.StartsWith("Caller"));
        }
        #endregion

        #region Callers
        // Optimized code can contain a copy of a small method, so its callers need the new version also.
        private void AddCallers(string baselineFolder)
        {
            var callers = new Dictionary<string, List<MethodDefinition>>();
            foreach (MethodDefinition method in GetAllTypes(_new.Types).SelectMany(type => type.Methods).Where(method => method.HasBody))
            {
                foreach (string called in method.Body.Instructions.Select(item => item.Operand).OfType<MethodReference>()
                    .Where(called => called.DeclaringType.Scope == _new).Select(called => called.GetElementMethod().FullName).Distinct())
                {
                    if (!callers.TryGetValue(called, out List<MethodDefinition> list)) callers[called] = list = new List<MethodDefinition>();
                    list.Add(method);
                }
            }

            var known = new HashSet<string>(Changed.Select(method => method.FullName));
            var small = new List<MethodDefinition>();
            for (int index = 0; index < Changed.Count; index++)
            {
                MethodDefinition method = Changed[index];
                if (!IsInlined(FindOld(method))) continue;

                if (IsVisibleOutside(method)) small.Add(method);
                if (!callers.TryGetValue(method.FullName, out List<MethodDefinition> list)) continue;

                foreach (MethodDefinition caller in list)
                {
                    foreach (MethodDefinition owner in FindOwners(caller, callers))
                    {
                        if (!Added.Contains(owner) && FindOld(owner) != null && known.Add(owner.FullName)) Changed.Add(owner);
                    }
                }
            }
            if (small.Count > 0) CheckOtherAssemblies(baselineFolder, small);
        }

        // The script methods that contain the lambda or the iterator, or the method itself.
        private static IEnumerable<MethodDefinition> FindOwners(MethodDefinition method, Dictionary<string, List<MethodDefinition>> callers)
        {
            if (IsScriptMember(method) && !MethodText.IsGenerated(method.DeclaringType)) return new[] { method };

            TypeDefinition type = method.DeclaringType;
            while (MethodText.IsGenerated(type) && type.DeclaringType != null) type = type.DeclaringType;
            // The name is <Owner>b__1_0, or the type name is <Owner>d__1.
            string text = method.Name.StartsWith('<') && !method.Name.StartsWith("<>") ? method.Name : method.DeclaringType.Name;
            int end = text.IndexOf('>');
            string name = end > 1 ? text[1..end] : null;
            return type.Methods.Where(owner => name == null ? owner.HasBody : owner.Name == name);
        }

        private void CheckOtherAssemblies(string baselineFolder, List<MethodDefinition> methods)
        {
            var names = new HashSet<string>(methods.Select(method => method.FullName));
            foreach (string file in Directory.GetFiles(baselineFolder, "*.dll"))
            {
                using ModuleDefinition module = ModuleDefinition.ReadModule(file);
                if (module.Name == _new.Name || module.AssemblyReferences.All(reference => reference.Name != _new.Assembly.Name.Name)) continue;

                foreach (MemberReference reference in module.GetMemberReferences())
                {
                    if (reference is not MethodReference method || !names.Remove(method.FullName)) continue;

                    ReloadReasons.Add($"{GetName(method)}: small method that {module.Assembly.Name.Name} also uses");
                }
            }
        }

        private static bool IsInlined(MethodDefinition method)
        {
            if (method == null || !method.HasBody || method.IsVirtual && !method.IsFinal || method.NoInlining) return false;

            return method.AggressiveInlining || method.Body.CodeSize < InlineSize && !method.Body.HasExceptionHandlers;
        }

        private MethodDefinition FindOld(MethodDefinition method)
        {
            return _old.GetType(method.DeclaringType.FullName)?.Methods.FirstOrDefault(old => old.FullName == method.FullName);
        }
        #endregion

        #region Members
        private static string GetReloadReason(MethodDefinition method)
        {
            if (!method.HasBody) return "changed method without a body";
            if (method.IsConstructor && method.IsStatic) return "changed start value of a static field";
            if (method.HasGenericParameters) return "changed generic method";
            for (TypeDefinition type = method.DeclaringType; type != null; type = type.DeclaringType)
            {
                if (type.HasGenericParameters) return "changed method of a generic type";
            }
            if (HasBurst(method) || method.DeclaringType.IsValueType && HasBurst(method.DeclaringType)) return "changed Burst code";
            // A static method gets the address for a large result before the first parameter. A struct method gets it after the struct.
            if (method.DeclaringType.IsValueType && !method.IsStatic && method.ReturnType.IsValueType && !method.ReturnType.IsPrimitive)
            {
                return "changed struct method with a struct result";
            }
            return null;
        }

        private static bool HasBurst(ICustomAttributeProvider member)
        {
            return member.CustomAttributes.Any(attribute => attribute.AttributeType.Name == "BurstCompileAttribute");
        }

        private static IEnumerable<TypeDefinition> GetAllTypes(IEnumerable<TypeDefinition> types)
        {
            return types.SelectMany(type => GetAllTypes(type.NestedTypes).Prepend(type));
        }

        private static bool IsScriptMember(IMemberDefinition member)
        {
            return !MethodText.IsGenerated(member.Name) || member.Name.EndsWith(">k__BackingField");
        }

        private static bool IsOwnAttribute(CustomAttribute attribute)
        {
            string scope = attribute.AttributeType.Namespace;
            return scope != "System.Runtime.CompilerServices" && scope != "System.Diagnostics" && scope != "Microsoft.CodeAnalysis" &&
                scope != "System.Security.Permissions";
        }

        private static bool HasOwnAttributes(ICustomAttributeProvider member) => member.CustomAttributes.Any(IsOwnAttribute);

        private static bool IsUnityMessage(MethodDefinition method) => s_unityMessage.IsMatch(method.Name) && IsUnityObject(method.DeclaringType);

        private static bool IsUnityObject(TypeDefinition type)
        {
            for (TypeReference current = type.BaseType; current != null; current = current.Resolve()?.BaseType)
            {
                if (current.FullName == "UnityEngine.Object") return true;
                if (current.FullName == "System.Object") return false;
            }
            return false;
        }

        private static bool IsVisibleOutside(MethodDefinition method)
        {
            return (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly || method.IsAssembly) && !method.DeclaringType.IsNestedPrivate;
        }

        private static bool IsVisibleOutside(FieldDefinition field)
        {
            return (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly) && !field.DeclaringType.IsNestedPrivate &&
                (field.DeclaringType.IsPublic || field.DeclaringType.IsNested);
        }
        #endregion
    }
}
