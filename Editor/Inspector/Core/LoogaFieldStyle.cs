using System;
using System.Collections.Generic;
using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Inspector.Editor
{
    internal enum LoogaFieldKind
    {
        /// <summary>A field that Unity or its own drawer draws.</summary>
        Unity,
        /// <summary>An array or list without a drawer of its own.</summary>
        List,
        /// <summary>A settings group without a drawer of its own.</summary>
        Group,
        InlineRow,
        StructBox
    }

    /// <summary>
    /// How Looga draws one serialized field. The type and the attributes of a field decide this, so it is found one
    /// time for each field and kept until the next script reload.
    /// </summary>
    internal sealed class LoogaFieldStyle
    {
        private static readonly Dictionary<(Type, string, bool), LoogaFieldStyle> Styles = new();

        public LoogaFieldKind Kind { get; private set; }
        public StructBoxAttribute StructBox { get; private set; }
        public ValidateInputAttribute Validation { get; private set; }
        public bool IsAlwaysExpanded { get; private set; }
        public bool HasDecorators { get; private set; }

        /// <summary>
        /// Whether the field is an element of a list. Its attributes are those of the list.
        /// </summary>
        public bool IsElement { get; private set; }

        /// <summary>
        /// Whether a drawer gets the label. A drawer can change the text of its label.
        /// </summary>
        public bool HasDrawer { get; private set; }

        public static LoogaFieldStyle Get(SerializedProperty property)
        {
            (Type, string, bool) key = (
                property.serializedObject.targetObject.GetType(),
                property.propertyPath,
                property.isArray);
            if (!Styles.TryGetValue(key, out LoogaFieldStyle style))
            {
                style = Create(property);
                Styles.Add(key, style);
            }

            return style;
        }

        private static LoogaFieldStyle Create(SerializedProperty property)
        {
            bool isGeneric = property.propertyType == SerializedPropertyType.Generic;
            bool isList = isGeneric && property.isArray;
            bool isElement = property.propertyPath.EndsWith("]");
            bool hasAttributeDrawer = HasAttributeDrawer(property, isList, isElement);
            LoogaFieldStyle style = new()
            {
                IsElement = isElement,
                HasDrawer = hasAttributeDrawer || !isList && CustomDrawerUtil.HasCustomDrawer(property)
            };

            if (isList)
            {
                LoogaListAttribute list = PropertyUtils.GetAttribute<LoogaListAttribute>(property);
                style.Kind = list != null || !hasAttributeDrawer ? LoogaFieldKind.List : LoogaFieldKind.Unity;
                style.IsAlwaysExpanded = list?.Mode == LoogaListMode.AlwaysExpanded;
                style.Validation = PropertyUtils.GetAttribute<ValidateInputAttribute>(property);
                style.HasDecorators = DecoratorSystem.GetHeight(property) > 0f;
                return style;
            }

            if (!isGeneric || property.isFixedBuffer)
                return style;

            style.StructBox = GetFieldOrTypeAttribute<StructBoxAttribute>(property);
            if (property.hasVisibleChildren && GetFieldOrTypeAttribute<InlineRowAttribute>(property) != null)
            {
                style.Kind = LoogaFieldKind.InlineRow;
            }
            else if (style.StructBox != null)
            {
                style.Kind = LoogaFieldKind.StructBox;
            }
            else if (property.hasVisibleChildren && !style.HasDrawer)
            {
                style.Kind = LoogaFieldKind.Group;
            }

            return style;
        }

        private static T GetFieldOrTypeAttribute<T>(SerializedProperty property) where T : Attribute
        {
            return PropertyUtils.GetAttribute<T>(property) ?? CustomDrawerUtil.GetTargetTypeAttribute<T>(property);
        }

        // Unity gives an attribute of a list field to the list or to its elements, but not to both.
        private static bool HasAttributeDrawer(SerializedProperty property, bool isList, bool isElement)
        {
            PropertyAttribute[] attributes = PropertyUtils.GetAttributes<PropertyAttribute>(property);
            for (int i = 0; i < attributes.Length; i++)
            {
                bool applies = isList ? attributes[i].applyToCollection : !isElement || !attributes[i].applyToCollection;
                if (applies && CustomDrawerUtil.HasCustomDrawer(attributes[i].GetType()))
                    return true;
            }

            return false;
        }
    }
}
