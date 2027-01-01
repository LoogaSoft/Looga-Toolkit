using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Inspector.Editor
{
    public static class DecoratorSystem
    {
        private static readonly Dictionary<Type, Type> _drawerCache = new();
        private static readonly FieldInfo _attributeField;

        static DecoratorSystem()
        {
            _attributeField = typeof(DecoratorDrawer).GetField("m_Attribute", BindingFlags.Instance | BindingFlags.NonPublic);

            FieldInfo typeField = typeof(CustomPropertyDrawer).GetField(
                "m_Type",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

            if (typeField == null)
                return;

            var drawerTypes = TypeCache.GetTypesDerivedFrom<DecoratorDrawer>();
            foreach (Type drawerType in drawerTypes)
            {
                object[] drawerAttributes = drawerType.GetCustomAttributes(typeof(CustomPropertyDrawer), true);
                for (int i = 0; i < drawerAttributes.Length; i++)
                {
                    if (drawerAttributes[i] is not CustomPropertyDrawer customDrawerAttribute)
                        continue;

                    Type targetAttributeType = (Type)typeField.GetValue(customDrawerAttribute);
                    if (targetAttributeType != null && !_drawerCache.ContainsKey(targetAttributeType))
                        _drawerCache[targetAttributeType] = drawerType;

                    break;
                }
            }
        }

        /// <summary>
        /// Draws the decorators of a list, for example headers, above the list in the current layout.
        /// </summary>
        public static void DrawDecorators(SerializedProperty property)
        {
            float height = GetHeight(property);
            if (height <= 0f)
                return;

            // The layout adds the last space.
            Rect position = EditorGUILayout.GetControlRect(false, height - EditorGUIUtility.standardVerticalSpacing);
            DrawDecorators(position, property);
        }

        /// <summary>
        /// Draws the decorators of a list from the top of the given rect.
        /// </summary>
        public static void DrawDecorators(Rect position, SerializedProperty property)
        {
            foreach (DecoratorDrawer drawer in GetDrawers(property))
            {
                position.height = drawer.GetHeight();
                drawer.OnGUI(position);
                position.y += position.height + EditorGUIUtility.standardVerticalSpacing;
            }
        }

        /// <summary>
        /// Returns the height of the decorators of a list with the space below each one.
        /// </summary>
        public static float GetHeight(SerializedProperty property)
        {
            float height = 0f;
            foreach (DecoratorDrawer drawer in GetDrawers(property))
            {
                height += drawer.GetHeight() + EditorGUIUtility.standardVerticalSpacing;
            }

            return height;
        }

        private static IEnumerable<DecoratorDrawer> GetDrawers(SerializedProperty property)
        {
            PropertyAttribute[] attributes = PropertyUtils.GetAttributes<PropertyAttribute>(property);
            for (int i = 0; i < attributes.Length; i++)
            {
                if (!_drawerCache.TryGetValue(attributes[i].GetType(), out Type drawerType))
                    continue;

                var drawer = (DecoratorDrawer)Activator.CreateInstance(drawerType);
                _attributeField?.SetValue(drawer, attributes[i]);
                yield return drawer;
            }
        }
    }
}
