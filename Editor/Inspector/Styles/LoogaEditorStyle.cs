using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Inspector.Editor
{
    /// <summary>
    /// Provides shared colors and pixel helpers for Looga editor UI.
    /// Colors stay close to Unity's editor skin so Looga controls fit beside native controls.
    /// </summary>
    public static class LoogaEditorStyle
    {
        public const int AccentRailWidth = 4;
        public const float FoldoutTriangleSize = 9.45f;

        public static Color BoxColor => SkinColor(
            new Color(0.220f, 0.220f, 0.220f, 1f),
            new Color(0.820f, 0.820f, 0.820f, 1f));

        public static Color ComponentToolbarColor => SkinColor(
            new Color(0.175f, 0.175f, 0.175f, 1f),
            new Color(0.760f, 0.760f, 0.760f, 1f));

        public static Color AlternateBoxColor => SkinColor(
            new Color(0.255f, 0.255f, 0.255f, 1f),
            new Color(0.860f, 0.860f, 0.860f, 1f));

        public static Color HoverColor => SkinColor(
            new Color(0.300f, 0.300f, 0.300f, 1f),
            new Color(0.900f, 0.900f, 0.900f, 1f));

        public static Color AccentRailColor => SkinColor(
            new Color(0.34f, 0.34f, 0.34f, 1f),
            new Color(0.62f, 0.62f, 0.62f, 1f));

        public static Color ActionAccentColor => SkinColor(
            new Color(0.24f, 0.49f, 0.74f, 1f),
            new Color(0.24f, 0.49f, 0.74f, 1f));

        public static Color SeparatorColor => SkinColor(
            new Color(0.145f, 0.145f, 0.145f, 1f),
            new Color(0.68f, 0.68f, 0.68f, 1f));

        public static Color ArrowColor => SkinColor(
            EditorStyles.foldout.normal.textColor,
            EditorStyles.foldout.normal.textColor);

        public static Color DragHandleColor => SkinColor(
            new Color(0.48f, 0.48f, 0.48f, 1f),
            new Color(0.36f, 0.36f, 0.36f, 1f));

        public static Color ListRowColor => SkinColor(
            new Color(0.245f, 0.245f, 0.245f, 1f),
            new Color(0.850f, 0.850f, 0.850f, 1f));

        public static Color ListHoverColor => SkinColor(
            new Color(0.300f, 0.300f, 0.300f, 1f),
            new Color(0.910f, 0.910f, 0.910f, 1f));

        public static Color SelectionColor => SkinColor(
            new Color(0.24f, 0.49f, 0.74f, 1f),
            new Color(0.24f, 0.49f, 0.74f, 1f));

        public static Color TreeLineColor => SkinColor(
            new Color(0.37f, 0.37f, 0.37f, 1f),
            new Color(0.55f, 0.55f, 0.55f, 1f));

        public static Color TabBarColor => SkinColor(
            new Color(0.190f, 0.190f, 0.190f, 1f),
            new Color(0.760f, 0.760f, 0.760f, 1f));

        public static Color TabColor => SkinColor(
            new Color(0.220f, 0.220f, 0.220f, 1f),
            new Color(0.820f, 0.820f, 0.820f, 1f));

        public static Color SelectedTabColor => SkinColor(
            new Color(0.300f, 0.300f, 0.300f, 1f),
            new Color(0.900f, 0.900f, 0.900f, 1f));

        public static Color TabHoverColor => SkinColor(
            new Color(0.290f, 0.290f, 0.290f, 1f),
            new Color(0.880f, 0.880f, 0.880f, 1f));

        public static Color TextColor => EditorStyles.label.normal.textColor;

        public static Rect PixelSnap(Rect rect)
        {
            return Rect.MinMaxRect(
                PixelSnapValue(rect.xMin),
                PixelSnapValue(rect.yMin),
                PixelSnapValue(rect.xMax),
                PixelSnapValue(rect.yMax));
        }

        public static Rect PixelSnapInside(Rect rect)
        {
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            return Rect.MinMaxRect(
                Mathf.Ceil(rect.xMin * pixelsPerPoint) / pixelsPerPoint,
                Mathf.Ceil(rect.yMin * pixelsPerPoint) / pixelsPerPoint,
                Mathf.Floor(rect.xMax * pixelsPerPoint) / pixelsPerPoint,
                Mathf.Floor(rect.yMax * pixelsPerPoint) / pixelsPerPoint);
        }

        public static float PixelSnapValue(float value)
        {
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            return Mathf.Round(value * pixelsPerPoint) / pixelsPerPoint;
        }

        public static float PixelCeil(float value)
        {
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            return Mathf.Ceil(value * pixelsPerPoint) / pixelsPerPoint;
        }

        public static float PixelFloor(float value)
        {
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            return Mathf.Floor(value * pixelsPerPoint) / pixelsPerPoint;
        }

        /// <summary>
        /// Returns the Y of a control in the vertical center of a row, on a whole device pixel.
        /// The distance from the snapped row top is the same for all rows at one display scale.
        /// </summary>
        /// <param name="rowY">Top of the row, in points. The value does not need to be snapped.</param>
        /// <param name="rowHeight">Height of the row, in points.</param>
        /// <param name="height">Height of the control, in points. Use a value from <see cref="PixelFloor"/>.</param>
        public static float CenterInRow(float rowY, float rowHeight, float height)
        {
            return PixelSnapValue(rowY) + PixelFloor((rowHeight - height) * 0.5f);
        }

        public static float Pixels(float pixelCount)
        {
            return pixelCount / EditorGUIUtility.pixelsPerPoint;
        }

        /// <summary>
        /// Draws the canonical triangle used by Looga foldouts and expandable collection headers.
        /// </summary>
        public static void DrawFoldoutTriangle(Rect rect, bool expanded)
        {
            if (Event.current.type != EventType.Repaint)
                return;

            Color previousColor = Handles.color;
            Handles.color = ArrowColor;

            Vector2 center = rect.center;
            float radius = FoldoutTriangleSize * 0.5f;
            float verticalRadius = radius * Mathf.Sqrt(3f) * 0.5f;
            Vector3[] points = expanded
                ? new[]
                {
                    new Vector3(center.x - radius, center.y - verticalRadius * 0.75f, 0f),
                    new Vector3(center.x + radius, center.y - verticalRadius * 0.75f, 0f),
                    new Vector3(center.x, center.y + verticalRadius * 0.75f, 0f)
                }
                : new[]
                {
                    new Vector3(center.x - verticalRadius * 0.5f, center.y - radius, 0f),
                    new Vector3(center.x - verticalRadius * 0.5f, center.y + radius, 0f),
                    new Vector3(center.x + verticalRadius, center.y, 0f)
                };

            Handles.BeginGUI();
            Handles.DrawAAConvexPolygon(points);
            Handles.EndGUI();
            Handles.color = previousColor;
        }

        private static Color SkinColor(Color pro, Color personal)
        {
            return EditorGUIUtility.isProSkin ? pro : personal;
        }
    }
}
