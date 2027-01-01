using System.Collections.Generic;
using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Inspector.Editor
{
    /// <summary>
    /// Draws serialized fields. All lists use <see cref="LoogaListControl"/>, also lists inside settings groups and
    /// list rows. Fields with their own drawer keep it. All other fields use the Unity control.
    /// </summary>
    internal static class LoogaPropertyFields
    {
        private const float StructBoxPadding = 8f;
        private const float StructBoxHeaderHeight = 20f;
        private const float StructBoxSpacing = 3f;

        public static void Draw(Rect position, SerializedProperty property, GUIContent label, bool includeChildren)
        {
            LoogaFieldStyle style = LoogaFieldStyle.Get(property);
            label ??= GetLabel(property, style);
            switch (style.Kind)
            {
                case LoogaFieldKind.List:
                    DrawList(position, property, label, style, true);
                    break;
                case LoogaFieldKind.InlineRow:
                    DrawInlineRow(position, property, label, style);
                    break;
                case LoogaFieldKind.StructBox:
                    DrawStructBox(position, property, style.StructBox, label);
                    break;
                case LoogaFieldKind.Group when includeChildren:
                    DrawGroup(position, property, label, style);
                    break;
                default:
                    DrawUnityField(position, property, label, style, includeChildren);
                    break;
            }
        }

        public static float GetHeight(SerializedProperty property, bool includeChildren)
        {
            if (property.propertyType != SerializedPropertyType.Generic)
                return EditorGUI.GetPropertyHeight(property, includeChildren);

            LoogaFieldStyle style = LoogaFieldStyle.Get(property);
            switch (style.Kind)
            {
                case LoogaFieldKind.List:
                    return GetListHeight(property, style);
                case LoogaFieldKind.InlineRow:
                    return InlineRowEditorUtility.SingleLineHeight;
                case LoogaFieldKind.StructBox:
                    return GetStructBoxHeight(property);
                case LoogaFieldKind.Group when includeChildren:
                    return GetGroupHeight(property);
                default:
                    return EditorGUI.GetPropertyHeight(property, includeChildren);
            }
        }

        private static void DrawUnityField(
            Rect position,
            SerializedProperty property,
            GUIContent label,
            LoogaFieldStyle style,
            bool includeChildren)
        {
            label = PropertyUtils.GetFittedLabel(label, position);
            // The copy protects the shared labels from a drawer that changes its label.
            EditorGUI.PropertyField(position, property, style.HasDrawer ? new GUIContent(label) : label, includeChildren);
        }

        #region Lists
        /// <summary>
        /// Draws a list in the full width of the current layout, as all Looga boxes.
        /// </summary>
        public static void DrawListLayout(SerializedProperty property, GUIContent label)
        {
            LoogaFieldStyle style = LoogaFieldStyle.Get(property);
            Rect position = EditorGUILayout.GetControlRect(false, GetListHeight(property, style));
            DrawList(position, property, label ?? GetLabel(property, style), style, false);
        }

        private static void DrawList(
            Rect position,
            SerializedProperty property,
            GUIContent label,
            LoogaFieldStyle style,
            bool indentBox)
        {
            if (style.HasDecorators)
            {
                DecoratorSystem.DrawDecorators(position, property);
                position.yMin += DecoratorSystem.GetHeight(property);
            }

            LoogaListControl.Draw(indentBox ? EditorGUI.IndentedRect(position) : position, property, label, style);
        }

        private static float GetListHeight(SerializedProperty property, LoogaFieldStyle style)
        {
            float decoratorHeight = style.HasDecorators ? DecoratorSystem.GetHeight(property) : 0f;
            return decoratorHeight + LoogaListControl.GetHeight(property, style);
        }
        #endregion

        #region Groups
        // Draws the same foldout as Unity, but each child goes through Looga. Thus lists in the group get the Looga look.
        private static void DrawGroup(Rect position, SerializedProperty property, GUIContent label, LoogaFieldStyle style)
        {
            position.height = EditorGUI.GetPropertyHeight(property, false);
            DrawUnityField(position, property, label, style, false);
            if (!property.isExpanded)
                return;

            EditorGUI.indentLevel++;
            int depth = property.depth;
            SerializedProperty child = property.Copy();
            bool enterChildren = true;
            while (child.NextVisible(enterChildren) && child.depth > depth)
            {
                enterChildren = false;
                position.y += position.height + EditorGUIUtility.standardVerticalSpacing;
                position.height = GetHeight(child, true);
                Draw(position, child, null, true);
            }
            EditorGUI.indentLevel--;
        }

        private static float GetGroupHeight(SerializedProperty property)
        {
            float height = EditorGUI.GetPropertyHeight(property, false);
            if (!property.isExpanded)
                return height;

            int depth = property.depth;
            SerializedProperty child = property.Copy();
            bool enterChildren = true;
            while (child.NextVisible(enterChildren) && child.depth > depth)
            {
                enterChildren = false;
                height += EditorGUIUtility.standardVerticalSpacing + GetHeight(child, true);
            }

            return height;
        }

        private static void DrawInlineRow(
            Rect position,
            SerializedProperty property,
            GUIContent label,
            LoogaFieldStyle style)
        {
            Rect contentRect = style.IsElement ? position : EditorGUI.PrefixLabel(position, label);
            List<SerializedProperty> children = InlineRowEditorUtility.GetVisibleChildren(property);
            List<GUIContent> labels = new(children.Count);
            List<float> weights = new(children.Count);
            foreach (SerializedProperty child in children)
            {
                labels.Add(PropertyUtils.GetLabel(child));
                weights.Add(PropertyUtils.GetAttribute<InlineRowAttribute>(child)?.Width ?? 1f);
            }

            InlineRowEditorUtility.DrawProperties(contentRect, children, labels, weights);
        }

        public static void DrawStructBox(
            Rect position,
            SerializedProperty property,
            StructBoxAttribute structBox,
            GUIContent label)
        {
            GUI.Box(position, GUIContent.none, LoogaEditorFoldouts.SmallBoxStyle);

            Rect headerRect = new(
                position.x + StructBoxPadding,
                position.y + StructBoxSpacing,
                position.width - StructBoxPadding * 2f,
                StructBoxHeaderHeight);
            string title = string.IsNullOrWhiteSpace(structBox.Title) ? label.text : structBox.Title;
            EditorGUI.LabelField(headerRect, title, EditorStyles.boldLabel);

            Rect contentRect = new(
                headerRect.x,
                headerRect.yMax + StructBoxSpacing,
                headerRect.width,
                position.height - StructBoxHeaderHeight - StructBoxPadding);
            if (!HasBoxChildren(property))
            {
                EditorGUI.PropertyField(contentRect, property, GUIContent.none, true);
                return;
            }

            using LoogaEditorFoldouts.BoxContentScope scope = LoogaEditorFoldouts.BoxContentScope.Begin();
            foreach (SerializedProperty child in InlineRowEditorUtility.GetVisibleChildren(property))
            {
                contentRect.height = GetHeight(child, true);
                Draw(contentRect, child, null, true);
                contentRect.y += contentRect.height + EditorGUIUtility.standardVerticalSpacing;
            }
        }

        public static float GetStructBoxHeight(SerializedProperty property)
        {
            float height = StructBoxHeaderHeight + StructBoxPadding + StructBoxSpacing;
            if (!HasBoxChildren(property))
                return height + EditorGUI.GetPropertyHeight(property, true);

            foreach (SerializedProperty child in InlineRowEditorUtility.GetVisibleChildren(property))
            {
                height += GetHeight(child, true) + EditorGUIUtility.standardVerticalSpacing;
            }

            return height;
        }

        private static bool HasBoxChildren(SerializedProperty property)
        {
            return property.propertyType == SerializedPropertyType.Generic
                && property.hasVisibleChildren
                && !property.isArray;
        }
        #endregion

        private static GUIContent GetLabel(SerializedProperty property, LoogaFieldStyle style)
        {
            return style.IsElement ? new GUIContent(property.displayName) : PropertyUtils.GetLabel(property);
        }
    }
}
