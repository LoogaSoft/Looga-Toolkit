using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Inspector.Editor
{
    /// <summary>
    /// Draws the stylized LoogaSoft banner at the top of an inspector: a dark blue bar with a light caustics overlay and
    /// the title in the Looga header font.
    /// </summary>
    /// <remarks>
    /// <see cref="LoogaEditor"/> draws the banner for each component type that has a registered title. Packages register
    /// their titles from editor code, so runtime assemblies need no reference to this package. Custom editors that do not
    /// derive from <see cref="LoogaEditor"/> call <see cref="DrawFor(Type)"/> or <see cref="Draw(string)"/> themselves.
    /// </remarks>
    public static class LoogaBanner
    {
        private const string ResourceFolder = "Packages/com.loogasoft.loogatoolkit/Editor/Inspector/Banner/";
        private const float Height = 36f;
        private const float OverlayAlpha = 0.16f;
        private static readonly Color BackgroundColor = new Color(0.1f, 0.16f, 0.23f);
        private static readonly Color TitleColor = new Color(0.7f, 0.9f, 1f);
        private static readonly Dictionary<Type, string> _titles = new();

        private static Texture2D _overlay;
        private static Font _font;
        private static GUIStyle _titleStyle;

        /// <summary>Registers a banner with the type name as the title, for example "LOOGA HEIGHT STAMP".</summary>
        public static void Register(Type type)
        {
            if (type == null) return;
            Register(type, ObjectNames.NicifyVariableName(type.Name).ToUpperInvariant());
        }

        /// <summary>Registers the banner title of a component type. The title also applies to derived types.</summary>
        public static void Register(Type type, string title)
        {
            if (type == null || string.IsNullOrEmpty(title)) return;
            _titles[type] = title;
        }

        /// <summary>Returns the registered title of the type or of its nearest registered base type.</summary>
        public static bool TryGetTitle(Type type, out string title)
        {
            for (Type current = type; current != null; current = current.BaseType)
            {
                if (_titles.TryGetValue(current, out title)) return true;
            }
            title = null;
            return false;
        }

        /// <summary>Draws the banner when the type has a registered title.</summary>
        public static void DrawFor(Type type)
        {
            if (TryGetTitle(type, out string title))
            {
                Draw(title);
            }
        }

        /// <summary>Draws the banner with a title, at the full inspector width.</summary>
        public static void Draw(string title)
        {
            EnsureResources();
            Rect rect = GUILayoutUtility.GetRect(0f, Height, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;

            EditorGUI.DrawRect(rect, BackgroundColor);
            if (_overlay)
            {
                Color previous = GUI.color;
                GUI.color = new Color(1f, 1f, 1f, OverlayAlpha);
                GUI.DrawTexture(rect, _overlay, ScaleMode.ScaleAndCrop);
                GUI.color = previous;
            }
            GUI.Label(rect, title, _titleStyle);
        }

        private static void EnsureResources()
        {
            if (!_overlay)
            {
                _overlay = AssetDatabase.LoadAssetAtPath<Texture2D>(ResourceFolder + "HeaderCaustics.png");
            }
            if (!_font)
            {
                _font = AssetDatabase.LoadAssetAtPath<Font>(ResourceFolder + "Matcha Cih.ttf");
                _titleStyle = null;
            }
            _titleStyle ??= new GUIStyle(EditorStyles.boldLabel)
            {
                font = _font,
                fontSize = 20,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = TitleColor }
            };
        }
    }
}
