using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEngine;
using UnityEngine.Pool;
using Object = UnityEngine.Object;

namespace LoogaSoft.Inspector.Editor
{
    /// <summary>
    /// The one Looga control for arrays and lists. It draws inside the given rect, so it fits all Looga boxes.
    /// </summary>
    internal static class LoogaListControl
    {
        private const float HeaderHeight = 23f;
        private const float HeaderInset = 6f;
        private const float HeaderButtonSize = 18f;
        private const float HeaderGap = 2f;
        private const float SizeFieldWidth = 48f;
        private const float BodyPaddingX = 7f;
        private const float BodyPaddingY = 5f;
        private const float RowPaddingX = 7f;
        private const float RowPaddingY = 3f;
        private const float DragHandleWidth = 16f;
        private const float DeleteButtonWidth = 20f;
        private const float DeleteButtonInset = 3f;
        private const float EmptyRowHeight = 22f;
        private const float ReorderAnimationSeconds = 0.08f;

        private static readonly int DragControlHint = nameof(LoogaListControl).GetHashCode();
        private static readonly GUIContent AddContent = new("+", "Add item");
        private static readonly GUIContent RemoveSelectedContent = new("-", "Remove selected items");
        private static readonly GUIContent RemoveContent = new("-", "Remove item");

        // The visible part of the current view is internal in Unity. Without it, the control draws all rows, which is slower.
        private static readonly Func<Rect> GetVisibleRect = (Func<Rect>)typeof(GUI).Assembly
            .GetType("UnityEngine.GUIClip")?
            .GetProperty("visibleRect", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?
            .GetGetMethod(true)?
            .CreateDelegate(typeof(Func<Rect>));

        private static readonly Dictionary<(EntityId, string), ListState> States = new();
        private static (EntityId, string) _dragKey;
        private static int _dragIndex = -1;
        private static int _dropIndex;
        private static int _previousDropIndex;
        private static float _dragOffsetY;
        private static double _dropChangeTime;

        private static float RowGap => LoogaEditorStyle.Pixels(1f);

        static LoogaListControl()
        {
            // The states belong to the inspected objects.
            Selection.selectionChanged += States.Clear;
        }

        public static void Draw(Rect position, SerializedProperty property, GUIContent label, LoogaFieldStyle style)
        {
            int previousIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            LoogaEditorFoldouts.RequestMouseMoveRepaint();
            DrawValidation(ref position, property, style);

            (EntityId, string) key = (property.serializedObject.targetObject.GetEntityId(), property.propertyPath);
            bool expanded = IsExpanded(property, style);
            Rect headerRect = LoogaEditorStyle.PixelSnap(new Rect(position.x, position.y, position.width, HeaderHeight));
            Rect bodyRect = new(headerRect.x, headerRect.yMax, headerRect.width, expanded ? position.height - HeaderHeight : 0f);
            GUI.Box(
                LoogaEditorStyle.PixelSnap(new Rect(headerRect.x, headerRect.y, headerRect.width, headerRect.height + bodyRect.height)),
                GUIContent.none,
                LoogaEditorFoldouts.FoldoutBoxStyle);

            DrawHeader(headerRect, property, label, style, key);
            if (expanded && IsExpanded(property, style))
            {
                DrawBody(bodyRect, property, key);
            }

            EditorGUI.indentLevel = previousIndent;
        }

        public static float GetHeight(SerializedProperty property, LoogaFieldStyle style)
        {
            float bodyHeight = IsExpanded(property, style) ? GetBodyHeight(property) : 0f;
            return GetValidationHeight(property, style) + HeaderHeight + bodyHeight;
        }

        #region Header
        private static void DrawHeader(
            Rect headerRect,
            SerializedProperty property,
            GUIContent label,
            LoogaFieldStyle style,
            (EntityId, string) key)
        {
            // All header parts use the snapped top, so one list cannot sit 1 px lower than another list.
            float controlHeight = LoogaEditorStyle.PixelFloor(EditorGUIUtility.singleLineHeight);
            float controlY = LoogaEditorStyle.CenterInRow(headerRect.y, HeaderHeight, controlHeight);
            Rect removeRect = new(headerRect.xMax - HeaderGap - HeaderButtonSize, controlY, HeaderButtonSize, controlHeight);
            Rect addRect = new(removeRect.x - HeaderGap - HeaderButtonSize, controlY, HeaderButtonSize, controlHeight);
            Rect sizeRect = new(addRect.x - HeaderGap - SizeFieldWidth, controlY, SizeFieldWidth, controlHeight);
            Rect toggleRect = new(
                headerRect.x,
                headerRect.y,
                Mathf.Max(0f, sizeRect.x - HeaderGap - headerRect.x),
                headerRect.height);

            // Unity shows prefab changes and the right-click menu. The Looga list commands are part of that menu.
            label = EditorGUI.BeginProperty(headerRect, label, property);
            ShowReadOnlyMenu(headerRect, property, label.text);
            HandleAssetDrop(headerRect, property);

            float labelX = headerRect.x + HeaderInset;
            if (!style.IsAlwaysExpanded)
            {
                Rect arrowRect = new(
                    labelX,
                    controlY + (controlHeight - LoogaEditorStyle.FoldoutTriangleSize) * 0.5f,
                    LoogaEditorStyle.FoldoutTriangleSize,
                    LoogaEditorStyle.FoldoutTriangleSize);
                DrawFoldout(headerRect, toggleRect, arrowRect, property);
                labelX = arrowRect.xMax + HeaderInset;
            }

            Rect labelRect = new(
                labelX,
                controlY + LoogaEditorStyle.Pixels(1f),
                Mathf.Max(0f, toggleRect.xMax - labelX - HeaderInset),
                controlHeight);
            EditorGUI.LabelField(labelRect, label, EditorStyles.label);

            EditorGUI.showMixedValue = property.FindPropertyRelative("Array.size").hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int newSize = EditorGUI.DelayedIntField(sizeRect, property.arraySize);
            if (EditorGUI.EndChangeCheck())
            {
                property.arraySize = Mathf.Max(0, newSize);
            }
            EditorGUI.showMixedValue = false;

            ListState state = GetState(key);
            state.Clamp(property.arraySize);
            if (GUI.Button(addRect, AddContent, EditorStyles.miniButton))
            {
                property.arraySize++;
                property.isExpanded = true;
                state.SelectOnly(property.arraySize - 1);
            }

            using (new EditorGUI.DisabledScope(state.Rows.Count == 0))
            {
                if (GUI.Button(removeRect, RemoveSelectedContent, EditorStyles.miniButton))
                {
                    foreach (int index in state.Rows.OrderByDescending(index => index).ToArray())
                    {
                        DeleteElement(property, index);
                    }
                    state.Rows.Clear();
                }
            }

            EditorGUI.EndProperty();
        }

        private static void DrawFoldout(Rect headerRect, Rect toggleRect, Rect arrowRect, SerializedProperty property)
        {
            Event current = Event.current;
            bool containsMouse = toggleRect.Contains(current.mousePosition);
            if (containsMouse)
            {
                LoogaEditorFoldouts.DrawHoverRect(headerRect);
            }

            // Unity hides mouse events from a read-only control, but the user must be able to open a read-only list.
            bool wasEnabled = GUI.enabled;
            GUI.enabled = true;
            if (containsMouse && current.type == EventType.MouseDown && current.button == 0)
            {
                property.isExpanded = !property.isExpanded;
                current.Use();
            }
            GUI.enabled = wasEnabled;

            LoogaEditorStyle.DrawFoldoutTriangle(arrowRect, property.isExpanded);
        }

        // The Unity menu could change a read-only list, so such a list shows only the Looga commands, without changes.
        private static void ShowReadOnlyMenu(Rect headerRect, SerializedProperty property, string displayName)
        {
            Event current = Event.current;
            if (GUI.enabled || current.rawType != EventType.ContextClick || !headerRect.Contains(current.mousePosition))
                return;

            LoogaPropertyContextMenu.ShowListMenu(
                property.serializedObject.targetObjects,
                property.propertyPath,
                displayName,
                false);
            current.Use();
        }

        // Adds the dropped assets that the list can hold.
        private static void HandleAssetDrop(Rect headerRect, SerializedProperty property)
        {
            Event current = Event.current;
            if (!GUI.enabled
                || current.type != EventType.DragUpdated && current.type != EventType.DragPerform
                || !headerRect.Contains(current.mousePosition))
                return;

            Type elementType = CustomDrawerUtil.GetTargetType(property);
            if (elementType == null || !typeof(Object).IsAssignableFrom(elementType))
                return;

            List<Object> references = new();
            foreach (Object reference in DragAndDrop.objectReferences)
            {
                Object match = reference is GameObject gameObject && typeof(Component).IsAssignableFrom(elementType)
                    ? gameObject.GetComponent(elementType)
                    : reference;
                if (match && elementType.IsInstanceOfType(match))
                {
                    references.Add(match);
                }
            }

            if (references.Count == 0)
                return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                foreach (Object reference in references)
                {
                    property.arraySize++;
                    property.GetArrayElementAtIndex(property.arraySize - 1).objectReferenceValue = reference;
                }
                GUI.changed = true;
            }
            current.Use();
        }
        #endregion

        #region Rows
        private static void DrawBody(Rect bodyRect, SerializedProperty property, (EntityId, string) key)
        {
            int dragControl = GUIUtility.GetControlID(DragControlHint, FocusType.Passive);
            // The rows have no place yet.
            if (Event.current.type == EventType.Layout)
                return;

            EditorGUIUtility.AddCursorRect(bodyRect, MouseCursor.Arrow);
            Rect contentRect = LoogaEditorStyle.PixelSnap(new Rect(
                bodyRect.x + BodyPaddingX,
                bodyRect.y + BodyPaddingY,
                Mathf.Max(0f, bodyRect.width - BodyPaddingX - BodyPaddingY),
                Mathf.Max(0f, bodyRect.height - BodyPaddingY * 2f)));

            if (property.arraySize == 0)
            {
                contentRect.height = EmptyRowHeight;
                DrawRowBackground(contentRect, false, contentRect.Contains(Event.current.mousePosition), false);
                EditorGUI.LabelField(contentRect, "Empty", EditorStyles.centeredGreyMiniLabel);
                return;
            }

            using (ListPool<float>.Get(out List<float> heights))
            {
                for (int i = 0; i < property.arraySize; i++)
                {
                    heights.Add(GetRowHeight(property.GetArrayElementAtIndex(i)));
                }
                DrawRows(contentRect, property, key, heights, dragControl);
            }
        }

        private static void DrawRows(
            Rect contentRect,
            SerializedProperty property,
            (EntityId, string) key,
            List<float> heights,
            int dragControl)
        {
            Event current = Event.current;
            bool dragging = UpdateDrag(contentRect, property, key, heights, dragControl, out bool dropped);
            if (dropped)
                return;

            ListState state = GetState(key);
            (int first, int last) = FindVisibleRows(contentRect, heights);
            if (current.type != EventType.Used)
            {
                state.SetVisibleRows((first, last));
            }

            float draggedSpace = dragging ? heights[_dragIndex] + RowGap : 0f;
            float animation = dragging ? GetReorderAnimation() : 1f;
            float top = contentRect.y;
            for (int i = 0; i < heights.Count; i++)
            {
                float y = top;
                top += heights[i] + RowGap;
                // A moved row can come into view from the next place.
                if (i < first - 1 || i > last + 1)
                    continue;

                if (dragging)
                {
                    if (i == _dragIndex)
                        continue;

                    y += draggedSpace * Mathf.Lerp(GetDragShift(i, _previousDropIndex), GetDragShift(i, _dropIndex), animation);
                }

                Rect rowRect = LoogaEditorStyle.PixelSnap(new Rect(contentRect.x, y, contentRect.width, heights[i]));
                HandleRowMouseDown(rowRect, i, key, state, dragControl);
                bool hovered = !dragging && rowRect.Contains(current.mousePosition);
                DrawRowBackground(rowRect, state.Rows.Contains(i), hovered, false);

                // The other rows have new indices after a delete. The next event draws them.
                if (!DrawRow(rowRect, property, i, state))
                    return;
            }

            if (dragging)
            {
                float y = ClampDraggedRowY(contentRect, heights[_dragIndex], current.mousePosition.y);
                Rect rowRect = LoogaEditorStyle.PixelSnap(new Rect(contentRect.x, y, contentRect.width, heights[_dragIndex]));
                DrawRowBackground(rowRect, true, false, true);
                DrawRow(rowRect, property, _dragIndex, state);
            }
        }

        private static (int, int) FindVisibleRows(Rect contentRect, List<float> heights)
        {
            if (GetVisibleRect == null)
                return (0, heights.Count - 1);

            Rect visibleRect = GetVisibleRect();
            int first = heights.Count;
            int last = 0;
            float top = contentRect.y;
            for (int i = 0; i < heights.Count; i++)
            {
                if (top + heights[i] >= visibleRect.yMin && top <= visibleRect.yMax)
                {
                    first = Mathf.Min(first, i);
                    last = i;
                }
                top += heights[i] + RowGap;
            }

            return (first, last);
        }

        // Returns false when the user deletes the row.
        private static bool DrawRow(Rect rowRect, SerializedProperty property, int index, ListState state)
        {
            Rect handleRect = GetDragHandleRect(rowRect);
            Rect deleteRect = LoogaEditorStyle.PixelSnap(new Rect(
                rowRect.xMax - DeleteButtonInset - DeleteButtonWidth,
                rowRect.y + Mathf.Max(0f, (rowRect.height - EditorGUIUtility.singleLineHeight) * 0.5f),
                DeleteButtonWidth,
                EditorGUIUtility.singleLineHeight));
            Rect elementRect = LoogaEditorStyle.PixelSnap(new Rect(
                handleRect.xMax + RowPaddingX,
                rowRect.y + RowPaddingY,
                Mathf.Max(0f, deleteRect.x - handleRect.xMax - RowPaddingX * 2f),
                rowRect.height - RowPaddingY * 2f));

            DrawDragHandle(handleRect);

            // In a narrow row, for example of a list in a list, the value keeps at least half of the width.
            float previousLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = Mathf.Min(previousLabelWidth, elementRect.width * 0.5f);
            LoogaPropertyFields.Draw(elementRect, property.GetArrayElementAtIndex(index), null, true);
            EditorGUIUtility.labelWidth = previousLabelWidth;

            if (!GUI.Button(deleteRect, RemoveContent, EditorStyles.miniButton))
                return true;

            DeleteElement(property, index);
            state.RemoveRow(index);
            GUI.changed = true;
            return false;
        }

        private static void DrawRowBackground(Rect rect, bool selected, bool hovered, bool dragged)
        {
            Color color = LoogaEditorStyle.ListRowColor;
            if (hovered)
            {
                color = Color.Lerp(color, LoogaEditorStyle.ListHoverColor, 0.65f);
            }
            if (selected)
            {
                color = Color.Lerp(color, LoogaEditorStyle.SelectionColor, 0.32f);
            }
            if (dragged)
            {
                color = Color.Lerp(color, LoogaEditorStyle.SelectionColor, 0.55f);
            }

            EditorGUI.DrawRect(rect, color);
        }

        private static void DrawDragHandle(Rect rect)
        {
            float x = LoogaEditorStyle.PixelSnapValue(rect.x + LoogaEditorStyle.Pixels(1f));
            float y = LoogaEditorStyle.PixelSnapValue(rect.center.y - LoogaEditorStyle.Pixels(3.5f));
            for (int i = 0; i < 3; i++)
            {
                Rect lineRect = new(
                    x,
                    y + LoogaEditorStyle.Pixels(i * 3f),
                    LoogaEditorStyle.Pixels(8f),
                    LoogaEditorStyle.Pixels(1f));
                EditorGUI.DrawRect(LoogaEditorStyle.PixelSnap(lineRect), LoogaEditorStyle.DragHandleColor);
            }
        }

        private static Rect GetDragHandleRect(Rect rowRect)
        {
            return LoogaEditorStyle.PixelSnap(new Rect(rowRect.x + RowPaddingX, rowRect.y, DragHandleWidth, rowRect.height));
        }

        private static float GetBodyHeight(SerializedProperty property)
        {
            float height = BodyPaddingY * 2f;
            if (property.arraySize == 0)
                return height + EmptyRowHeight;

            for (int i = 0; i < property.arraySize; i++)
            {
                height += GetRowHeight(property.GetArrayElementAtIndex(i));
            }

            return height + RowGap * (property.arraySize - 1);
        }

        private static float GetRowHeight(SerializedProperty element)
        {
            return LoogaEditorStyle.PixelCeil(LoogaPropertyFields.GetHeight(element, true) + RowPaddingY * 2f);
        }

        // Unity can clear an object reference on the first delete. The second delete then removes the element.
        private static void DeleteElement(SerializedProperty property, int index)
        {
            // A text field keeps its typed text, which would then show in another row.
            GUIUtility.keyboardControl = 0;
            int previousSize = property.arraySize;
            property.DeleteArrayElementAtIndex(index);
            if (property.arraySize == previousSize)
            {
                property.DeleteArrayElementAtIndex(index);
            }
        }
        #endregion

        #region Dragging
        private static void HandleRowMouseDown(
            Rect rowRect,
            int index,
            (EntityId, string) key,
            ListState state,
            int dragControl)
        {
            Event current = Event.current;
            if (current.type != EventType.MouseDown || current.button != 0 || !rowRect.Contains(current.mousePosition))
                return;

            state.Select(index, current.shift, EditorGUI.actionKey);
            HandleUtility.Repaint();
            if (!GetDragHandleRect(rowRect).Contains(current.mousePosition))
                return;

            GUIUtility.hotControl = dragControl;
            GUIUtility.keyboardControl = 0;
            _dragKey = key;
            _dragIndex = index;
            _dropIndex = index;
            _previousDropIndex = index;
            _dragOffsetY = current.mousePosition.y - rowRect.y;
            _dropChangeTime = EditorApplication.timeSinceStartup;
            current.Use();
        }

        // Returns true while the user drags a row of this list.
        private static bool UpdateDrag(
            Rect contentRect,
            SerializedProperty property,
            (EntityId, string) key,
            List<float> heights,
            int dragControl,
            out bool dropped)
        {
            dropped = false;
            Event current = Event.current;
            if (_dragIndex < 0 || _dragKey != key)
                return false;

            // A used event has no control IDs, so it cannot show who owns the mouse.
            bool lostMouse = current.type != EventType.Used && GUIUtility.hotControl != dragControl;
            if (lostMouse || _dragIndex >= heights.Count)
            {
                _dragIndex = -1;
                return false;
            }

            switch (current.GetTypeForControl(dragControl))
            {
                case EventType.MouseDrag:
                    int dropIndex = FindDropIndex(contentRect, heights, current.mousePosition.y);
                    if (dropIndex != _dropIndex)
                    {
                        _previousDropIndex = _dropIndex;
                        _dropIndex = dropIndex;
                        _dropChangeTime = EditorApplication.timeSinceStartup;
                    }
                    current.Use();
                    HandleUtility.Repaint();
                    break;
                case EventType.MouseUp:
                    int targetIndex = _dropIndex > _dragIndex ? _dropIndex - 1 : _dropIndex;
                    if (targetIndex != _dragIndex)
                    {
                        property.MoveArrayElement(_dragIndex, targetIndex);
                        GetState(key).SelectOnly(targetIndex);
                        GUI.changed = true;
                    }
                    _dragIndex = -1;
                    GUIUtility.hotControl = 0;
                    current.Use();
                    dropped = true;
                    return false;
            }

            return true;
        }

        private static int FindDropIndex(Rect contentRect, List<float> heights, float mouseY)
        {
            mouseY = Mathf.Clamp(mouseY, contentRect.y, contentRect.yMax);
            int dropIndex = _dragIndex;
            float top = contentRect.y;
            for (int i = 0; i < heights.Count; i++)
            {
                float bottom = top + heights[i];
                if (i < _dragIndex && mouseY < bottom)
                    return i;

                if (i > _dragIndex && mouseY > top)
                {
                    dropIndex = i + 1;
                }
                top = bottom + RowGap;
            }

            return dropIndex;
        }

        // Rows below the old place move up, and rows below the new place move down, by the space of the dragged row.
        private static float GetDragShift(int index, int dropIndex)
        {
            return (index >= dropIndex ? 1f : 0f) - (index > _dragIndex ? 1f : 0f);
        }

        private static float ClampDraggedRowY(Rect contentRect, float rowHeight, float mouseY)
        {
            return Mathf.Clamp(
                mouseY - _dragOffsetY,
                contentRect.y,
                Mathf.Max(contentRect.y, contentRect.yMax - rowHeight));
        }

        private static float GetReorderAnimation()
        {
            float time = Mathf.Clamp01((float)(EditorApplication.timeSinceStartup - _dropChangeTime) / ReorderAnimationSeconds);
            if (time < 1f)
            {
                HandleUtility.Repaint();
            }

            return Mathf.SmoothStep(0f, 1f, time);
        }
        #endregion

        #region Validation
        private static void DrawValidation(ref Rect position, SerializedProperty property, LoogaFieldStyle style)
        {
            float height = GetValidationHeight(property, style);
            if (height <= 0f)
                return;

            Rect messageRect = new(
                position.x,
                position.y,
                position.width,
                height - EditorGUIUtility.standardVerticalSpacing);
            EditorGUI.HelpBox(
                messageRect,
                style.Validation.message,
                ValidateInputDrawer.GetMessageType(style.Validation.messageMode));
            position.yMin += height;
        }

        private static float GetValidationHeight(SerializedProperty property, LoogaFieldStyle style)
        {
            ValidateInputAttribute validation = style.Validation;
            if (validation == null
                || !ValidateInputDrawer.GetCondition(PropertyUtils.GetTargetObjectWithProperty(property), validation.condition))
                return 0f;

            float textHeight = EditorStyles.helpBox.CalcHeight(
                new GUIContent(validation.message),
                EditorGUIUtility.currentViewWidth);
            return Mathf.Max(EditorGUIUtility.singleLineHeight * 2f, textHeight) + EditorGUIUtility.standardVerticalSpacing;
        }
        #endregion

        private static bool IsExpanded(SerializedProperty property, LoogaFieldStyle style)
        {
            return property.isExpanded || style.IsAlwaysExpanded;
        }

        private static ListState GetState((EntityId, string) key)
        {
            if (!States.TryGetValue(key, out ListState state))
            {
                state = new ListState();
                States.Add(key, state);
            }

            return state;
        }

        /// <summary>
        /// The selected and the visible rows of one list.
        /// </summary>
        private sealed class ListState
        {
            private int _anchor;
            private (int, int) _visibleRows = (-1, -1);

            public HashSet<int> Rows { get; } = new();

            // Unity finds the edited text field by its place in the draw order. Other visible rows change this order, and
            // the text could then go to another field. So the edit ends when the user scrolls to other rows.
            public void SetVisibleRows((int, int) rows)
            {
                if (_visibleRows != rows && _visibleRows.Item1 >= 0 && EditorGUIUtility.editingTextField)
                {
                    EditorGUIUtility.editingTextField = false;
                    GUIUtility.keyboardControl = 0;
                }
                _visibleRows = rows;
            }

            public void Select(int index, bool range, bool additive)
            {
                if (range && Rows.Count > 0)
                {
                    Rows.Clear();
                    for (int i = Mathf.Min(_anchor, index); i <= Mathf.Max(_anchor, index); i++)
                    {
                        Rows.Add(i);
                    }
                    return;
                }

                if (!additive)
                {
                    SelectOnly(index);
                    return;
                }

                _anchor = index;
                if (!Rows.Add(index))
                {
                    Rows.Remove(index);
                }
            }

            public void SelectOnly(int index)
            {
                Rows.Clear();
                Rows.Add(index);
                _anchor = index;
            }

            public void Clamp(int count)
            {
                Rows.RemoveWhere(index => index >= count);
                _anchor = Mathf.Clamp(_anchor, 0, Mathf.Max(0, count - 1));
            }

            public void RemoveRow(int removed)
            {
                int[] rows = Rows.Where(index => index != removed).Select(index => index > removed ? index - 1 : index).ToArray();
                Rows.Clear();
                Rows.UnionWith(rows);
                if (_anchor > removed)
                {
                    _anchor--;
                }
            }
        }
    }
}
