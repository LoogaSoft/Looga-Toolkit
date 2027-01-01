using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Inspector.Editor
{
    /// <summary>
    /// Gives a list with <see cref="LoogaListAttribute"/> the Looga list control when Unity draws the field.
    /// </summary>
    [CustomPropertyDrawer(typeof(LoogaListAttribute))]
    public sealed class LoogaListDrawer : PropertyDrawer
    {
        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            LoogaFieldStyle style = LoogaFieldStyle.Get(property);
            if (style.Kind == LoogaFieldKind.List)
            {
                LoogaListControl.Draw(EditorGUI.IndentedRect(position), property, label, style);
                return;
            }

            EditorGUI.PropertyField(position, property, label, true);
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            LoogaFieldStyle style = LoogaFieldStyle.Get(property);
            return style.Kind == LoogaFieldKind.List
                ? LoogaListControl.GetHeight(property, style)
                : EditorGUI.GetPropertyHeight(property, label, true);
        }
    }
}
