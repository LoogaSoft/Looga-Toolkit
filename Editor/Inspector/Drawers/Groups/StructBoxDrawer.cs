using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace LoogaSoft.Inspector.Editor
{
    [CustomPropertyDrawer(typeof(StructBoxAttribute))]
    public sealed class StructBoxDrawer : PropertyDrawerBase
    {
        private const float Spacing = 3f;

        protected override void OnGUI_Internal(Rect position, SerializedProperty property, GUIContent label)
        {
            LoogaPropertyFields.DrawStructBox(position, property, (StructBoxAttribute)attribute, label);
        }

        protected override float GetPropertyHeight_Internal(SerializedProperty property, GUIContent label)
        {
            return LoogaPropertyFields.GetStructBoxHeight(property);
        }

        protected override VisualElement CreatePropertyGUI_Internal(SerializedProperty property, string label)
        {
            StructBoxAttribute boxAttribute = (StructBoxAttribute)attribute;
            VisualElement box = LoogaUiToolkitStyle.CreateCard();
            string title = string.IsNullOrWhiteSpace(boxAttribute.Title) ? label : boxAttribute.Title;
            Label heading = new(title);
            heading.style.unityFontStyleAndWeight = FontStyle.Bold;
            heading.style.marginBottom = Spacing;
            box.Add(heading);

            if (property.propertyType != SerializedPropertyType.Generic
                || !property.hasVisibleChildren
                || property.isArray)
            {
                box.Add(LoogaPropertyDrawerUi.CreateSerializedField(property, string.Empty, fieldInfo?.FieldType));
                return box;
            }

            foreach (SerializedProperty child in LoogaPropertyDrawerUi.EnumerateVisibleChildren(property))
            {
                PropertyField field = new(child.Copy());
                field.Bind(property.serializedObject);
                box.Add(field);
            }

            return box;
        }
    }
}
