using System;
using System.Collections.Generic;
using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Inspector.Editor
{
    [CustomPropertyDrawer(typeof(LoogaCatalogAttribute))]
    public sealed class LoogaCatalogDrawer : PropertyDrawerBase
    {
        private const float Gap = 3f;
        private const float Padding = 4f;
        private const float RowHeight = 24f;
        private const float ButtonHeight = 24f;
        private const float IconButtonSize = 22f;
        private const float IconGlyphSize = 14f;
        private const float IconButtonGap = 3f;
        private const float AccentWidth = LoogaEditorStyle.AccentRailWidth;
        private const float TreeStep = 12f;
        private const float AddButtonWidth = 72f;
        private const float CancelButtonWidth = 72f;
        private const float SyncButtonWidth = 64f;
        private const string ActiveAddingKey = "LoogaCatalog_ActiveAddingKey";
        private const string ActivePendingNameKey = "LoogaCatalog_ActivePendingNameKey";
        private const string ActiveOwnerKey = "LoogaCatalog_ActiveOwner";
        private const string EditIconPath = "Packages/com.loogasoft.loogatoolkit/Editor/Inspector/Icons/Remix/edit-fill.png";
        private const string DeleteIconPath = "Packages/com.loogasoft.loogatoolkit/Editor/Inspector/Icons/Remix/delete-bin-6-fill.png";

        private static Texture2D _editIcon;
        private static Texture2D _deleteIcon;

        private static Color CatalogColor => LoogaEditorStyle.BoxColor;
        private static Color RowColor => LoogaEditorStyle.ListRowColor;
        private static Color RowHoverColor => LoogaEditorStyle.ListHoverColor;
        private static Color EmptyColor => LoogaEditorStyle.ListRowColor;
        private static Color AccentColor => LoogaEditorStyle.ActionAccentColor;
        private static Color TreeLineColor => LoogaEditorStyle.TreeLineColor;

        static LoogaCatalogDrawer()
        {
            Selection.selectionChanged -= CancelPendingAddWhenSelectionLeavesCatalog;
            Selection.selectionChanged += CancelPendingAddWhenSelectionLeavesCatalog;
        }

        protected override void OnGUI_Internal(Rect position, SerializedProperty property, GUIContent label)
        {
            LoogaCatalogAttribute catalog = (LoogaCatalogAttribute)attribute;
            Type entryType = GetEntryType(fieldInfo?.FieldType);
            if (!CanDraw(property, entryType))
            {
                EditorGUI.PropertyField(position, property, label, true);
                return;
            }

            Draw(position, property, catalog, entryType);
        }

        protected override float GetPropertyHeight_Internal(SerializedProperty property, GUIContent label)
        {
            Type entryType = GetEntryType(fieldInfo?.FieldType);
            if (!CanDraw(property, entryType))
                return EditorGUI.GetPropertyHeight(property, label, true);

            LoogaCatalogAttribute catalog = (LoogaCatalogAttribute)attribute;
            return GetHeight(property, catalog, entryType);
        }

        protected override UnityEngine.UIElements.VisualElement CreatePropertyGUI_Internal(
            SerializedProperty property,
            string label)
        {
            LoogaCatalogAttribute catalog = (LoogaCatalogAttribute)attribute;
            Type entryType = GetEntryType(fieldInfo?.FieldType);
            if (!CanDraw(property, entryType))
                return LoogaPropertyDrawerUi.CreateSerializedField(property, label, fieldInfo?.FieldType);

            SerializedObject owner = property.serializedObject;
            string propertyPath = property.propertyPath;
            UnityEngine.UIElements.VisualElement root = LoogaUiToolkitStyle.CreateCard();
            UnityEngine.UIElements.Label title = new();
            title.style.unityFontStyleAndWeight = FontStyle.Bold;
            UnityEngine.UIElements.VisualElement toolbar = new();
            toolbar.style.flexDirection = UnityEngine.UIElements.FlexDirection.Row;
            UnityEngine.UIElements.VisualElement rows = new();
            root.Add(title);
            root.Add(toolbar);
            root.Add(rows);
            int renderedSignature = int.MinValue;

            SerializedProperty CurrentProperty()
            {
                owner.UpdateIfRequiredOrScript();
                return owner.FindProperty(propertyPath);
            }

            int GetSignature(SerializedProperty current)
            {
                if (current == null)
                    return 0;

                unchecked
                {
                    int signature = current.arraySize;
                    for (int i = 0; i < current.arraySize; i++)
                    {
                        UnityEngine.Object value = current.GetArrayElementAtIndex(i).objectReferenceValue;
                        signature = signature * 397 ^ (value != null ? value.GetEntityId().GetHashCode() : 0);
                    }

                    return signature;
                }
            }

            void Rebuild(SerializedProperty current, bool force = false)
            {
                if (current == null)
                    return;

                int signature = GetSignature(current);
                if (!force && signature == renderedSignature)
                    return;

                renderedSignature = signature;
                string catalogTitle = string.IsNullOrWhiteSpace(catalog.Title) ? label : catalog.Title;
                title.text = $"{catalogTitle} ({current.arraySize})";
                toolbar.Clear();
                rows.Clear();

                bool canSync = CanSyncFromSubAssets(current, entryType);
                if (catalog.AllowAdd)
                {
                    UnityEngine.UIElements.Button add = new(() =>
                    {
                        SerializedProperty fresh = CurrentProperty();
                        if (fresh != null)
                            AddEntry(fresh, catalog, entryType, GetDefaultCreateName(catalog, entryType));
                    })
                    {
                        text = $"Add {ObjectNames.NicifyVariableName(entryType.Name)}"
                    };
                    toolbar.Add(add);
                }

                if (canSync)
                {
                    UnityEngine.UIElements.Button sync = new(() =>
                    {
                        SerializedProperty fresh = CurrentProperty();
                        if (fresh != null)
                            SyncFromSubAssets(fresh, entryType);
                    })
                    {
                        text = "Sync"
                    };
                    toolbar.Add(sync);
                }

                toolbar.style.display = toolbar.childCount > 0
                    ? UnityEngine.UIElements.DisplayStyle.Flex
                    : UnityEngine.UIElements.DisplayStyle.None;

                if (current.arraySize == 0)
                {
                    rows.Add(new UnityEngine.UIElements.Label(
                        $"No {ObjectNames.NicifyVariableName(entryType.Name)} entries."));
                    return;
                }

                for (int i = 0; i < current.arraySize; i++)
                {
                    int index = i;
                    ScriptableObject definition = current.GetArrayElementAtIndex(i).objectReferenceValue as ScriptableObject;
                    UnityEngine.UIElements.VisualElement row = new();
                    row.style.flexDirection = UnityEngine.UIElements.FlexDirection.Row;
                    row.style.alignItems = UnityEngine.UIElements.Align.Center;
                    row.style.minHeight = RowHeight;
                    GUIContent content = definition != null
                        ? EditorGUIUtility.ObjectContent(definition, entryType)
                        : new GUIContent("<Missing>");
                    UnityEngine.UIElements.Image icon = new()
                    {
                        image = content.image
                    };
                    icon.style.width = IconGlyphSize;
                    icon.style.height = IconGlyphSize;
                    icon.style.marginRight = Gap;
                    row.Add(icon);

                    UnityEngine.UIElements.Label entryLabel = new(
                        definition != null ? GetEntryLabel(definition, catalog) : "<Missing>");
                    entryLabel.style.flexGrow = 1f;
                    entryLabel.RegisterCallback<UnityEngine.UIElements.MouseDownEvent>(evt =>
                    {
                        if (evt.button != 0 || definition == null)
                            return;

                        Selection.activeObject = definition;
                        EditorGUIUtility.PingObject(definition);
                    });
                    row.Add(entryLabel);

                    UnityEngine.UIElements.Button edit = new(() =>
                    {
                        if (definition == null)
                            return;

                        Selection.activeObject = definition;
                        EditorGUIUtility.PingObject(definition);
                    })
                    {
                        text = "Edit",
                        tooltip = "Select and edit this definition"
                    };
                    edit.SetEnabled(definition != null);
                    row.Add(edit);

                    UnityEngine.UIElements.Button delete = new(() =>
                    {
                        SerializedProperty fresh = CurrentProperty();
                        if (fresh != null)
                            DeleteEntry(fresh, index, definition, catalog);
                    })
                    {
                        text = "Delete"
                    };
                    delete.SetEnabled(catalog.AllowDelete);
                    row.Add(delete);
                    rows.Add(row);
                }
            }

            void RefreshFromProject()
            {
                SerializedProperty current = CurrentProperty();
                Rebuild(current, force: true);
            }

            root.RegisterCallback<UnityEngine.UIElements.AttachToPanelEvent>(_ =>
                EditorApplication.projectChanged += RefreshFromProject);
            root.RegisterCallback<UnityEngine.UIElements.DetachFromPanelEvent>(_ =>
                EditorApplication.projectChanged -= RefreshFromProject);
            Rebuild(property, force: true);
            LoogaPropertyDrawerUi.Track(root, property, current => Rebuild(current));
            return root;
        }

        public static void Draw(Rect position, SerializedProperty property, LoogaCatalogAttribute catalog, Type entryType)
        {
            EditorGUI.DrawRect(position, CatalogColor);
            EditorGUI.DrawRect(new Rect(position.x, position.y, AccentWidth, position.height), AccentColor);

            Rect headerRect = new(position.x, position.y, position.width, RowHeight);
            DrawHeader(headerRect, property, catalog);

            Rect bodyRect = new(
                position.x,
                headerRect.yMax,
                position.width,
                position.height - RowHeight);

            DrawBody(bodyRect, property, catalog, entryType);
        }

        public static float GetHeight(SerializedProperty property, LoogaCatalogAttribute catalog, Type entryType)
        {
            float height = RowHeight + Padding * 2f;

            if (catalog.AllowAdd || CanSyncFromSubAssets(property, entryType))
                height += ButtonHeight + Gap;

            height += property.arraySize > 0 ? property.arraySize * RowHeight : RowHeight;

            return height;
        }

        public static bool CanDraw(SerializedProperty property, Type entryType)
        {
            return property.isArray
                && property.propertyType != SerializedPropertyType.String
                && entryType != null
                && typeof(ScriptableObject).IsAssignableFrom(entryType);
        }

        public static Type GetEntryType(Type fieldType)
        {
            if (fieldType == null)
                return null;

            if (fieldType.IsArray)
                return fieldType.GetElementType();

            if (fieldType.IsGenericType && fieldType.GetGenericTypeDefinition() == typeof(List<>))
                return fieldType.GetGenericArguments()[0];

            return null;
        }

        private static void DrawHeader(Rect rect, SerializedProperty property, LoogaCatalogAttribute catalog)
        {
            Rect labelRect = new(rect.x + AccentWidth + Padding, rect.y, rect.width - AccentWidth - Padding * 2f, rect.height);
            string title = string.IsNullOrWhiteSpace(catalog.Title) ? property.displayName : catalog.Title;
            EditorGUI.LabelField(labelRect, $"{title} ({property.arraySize})", EditorStyles.boldLabel);
        }

        private static void DrawBody(Rect rect, SerializedProperty property, LoogaCatalogAttribute catalog, Type entryType)
        {
            Rect contentRect = new(rect.x + AccentWidth + Padding, rect.y + Padding, rect.width - AccentWidth - Padding * 2f, rect.height - Padding * 2f);
            float y = contentRect.y;
            bool canSync = CanSyncFromSubAssets(property, entryType);

            if (catalog.AllowAdd || canSync)
            {
                DrawButtons(new Rect(contentRect.x, y, contentRect.width, ButtonHeight), property, catalog, entryType, canSync);
                y += ButtonHeight + Gap;
            }

            if (property.arraySize == 0)
            {
                Rect emptyRect = new(contentRect.x, y, contentRect.width, RowHeight);
                EditorGUI.DrawRect(emptyRect, EmptyColor);
                EditorGUI.LabelField(new Rect(emptyRect.x + 8f, emptyRect.y, emptyRect.width - 16f, emptyRect.height), $"No {ObjectNames.NicifyVariableName(entryType.Name)} entries.");
                y = emptyRect.yMax + Gap;
            }
            else
            {
                for (int i = 0; i < property.arraySize; i++)
                {
                    Rect rowRect = new(contentRect.x, y, contentRect.width, RowHeight);
                    DrawRow(rowRect, property, i, catalog, entryType);
                    y += RowHeight;
                }

                y += Gap;
            }
        }

        private static void DrawRow(Rect rect, SerializedProperty property, int index, LoogaCatalogAttribute catalog, Type entryType)
        {
            SerializedProperty element = property.GetArrayElementAtIndex(index);
            ScriptableObject definition = element.objectReferenceValue as ScriptableObject;
            bool hovering = rect.Contains(Event.current.mousePosition);
            EditorGUI.DrawRect(rect, hovering ? RowHoverColor : RowColor);

            float actionsWidth = IconButtonSize * 2f + IconButtonGap + 8f;
            Rect labelRect = new(rect.x + 8f, rect.y, rect.width - actionsWidth - 8f, rect.height);
            DrawEntryContent(labelRect, property, definition, catalog, entryType);

            float buttonY = LoogaEditorStyle.PixelSnapValue(rect.center.y - IconButtonSize * 0.5f);
            Rect editRect = LoogaEditorStyle.PixelSnap(new Rect(
                rect.xMax - IconButtonSize * 2f - IconButtonGap - 4f,
                buttonY,
                IconButtonSize,
                IconButtonSize));
            using (new EditorGUI.DisabledScope(definition == null))
            {
                if (DrawIconButton(editRect, GetEditIcon(), "Edit"))
                    ToggleEditing(definition);
            }

            Rect deleteRect = LoogaEditorStyle.PixelSnap(new Rect(
                editRect.xMax + IconButtonGap,
                buttonY,
                IconButtonSize,
                IconButtonSize));
            using (new EditorGUI.DisabledScope(!catalog.AllowDelete))
            {
                if (DrawIconButton(deleteRect, GetDeleteIcon(), "Delete"))
                {
                    DeleteEntry(property, index, definition, catalog);
                }
            }

        }

        private static void DrawEntryContent(Rect rect, SerializedProperty property, ScriptableObject definition, LoogaCatalogAttribute catalog, Type entryType)
        {
            GUIContent content = definition != null
                ? EditorGUIUtility.ObjectContent(definition, entryType)
                : new GUIContent("<Missing>");

            string label = definition != null ? GetEntryLabel(definition, catalog) : "<Missing>";
            int depth = GetTreeDepth(label, catalog);
            float treeIndent = depth * TreeStep;
            Rect iconRect = new(rect.x + treeIndent, rect.y + 4f, 16f, 16f);
            Rect labelRect = new(rect.x + treeIndent + 20f, rect.y, rect.width - treeIndent - 20f, rect.height);

            DrawTreeLines(rect, depth);

            if (content.image != null)
                GUI.DrawTexture(iconRect, content.image, ScaleMode.ScaleToFit);

            if (definition == null)
            {
                EditorGUI.LabelField(labelRect, label);
                return;
            }

            if (IsEditing(definition))
            {
                EditorGUI.BeginChangeCheck();
                string editedLabel = EditorGUI.DelayedTextField(labelRect, label);
                if (EditorGUI.EndChangeCheck())
                {
                    RenameEntry(property, definition, catalog, editedLabel);
                    SetEditing(definition, false);
                }
            }
            else
            {
                EditorGUI.LabelField(labelRect, label);

                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && rect.Contains(Event.current.mousePosition))
                {
                    Selection.activeObject = definition;
                    EditorGUIUtility.PingObject(definition);
                    Event.current.Use();
                }
            }
        }

        private static bool DrawIconButton(Rect rect, Texture2D icon, string tooltip)
        {
            int controlId = GUIUtility.GetControlID(FocusType.Passive, rect);
            Event current = Event.current;
            bool enabled = GUI.enabled;
            bool hovering = rect.Contains(current.mousePosition);
            bool clicked = false;

            switch (current.GetTypeForControl(controlId))
            {
                case EventType.MouseDown when enabled && hovering && current.button == 0:
                    GUIUtility.hotControl = controlId;
                    current.Use();
                    break;

                case EventType.MouseDrag when GUIUtility.hotControl == controlId:
                    current.Use();
                    break;

                case EventType.MouseUp when GUIUtility.hotControl == controlId:
                    GUIUtility.hotControl = 0;
                    clicked = enabled && hovering && current.button == 0;
                    current.Use();
                    break;
            }

            bool pressed = enabled && hovering && GUIUtility.hotControl == controlId;
            DrawIconButtonFrame(rect, enabled, hovering, pressed);
            EditorGUIUtility.AddCursorRect(rect, enabled ? MouseCursor.Link : MouseCursor.Arrow);

            if (hovering)
                GUI.Label(rect, new GUIContent(string.Empty, tooltip), GUIStyle.none);

            if (icon == null)
                return clicked;

            Rect iconRect = LoogaEditorStyle.PixelSnap(new Rect(
                rect.center.x - IconGlyphSize * 0.5f,
                rect.center.y - IconGlyphSize * 0.5f,
                IconGlyphSize,
                IconGlyphSize));

            Color previousColor = GUI.color;
            if (!GUI.enabled)
                GUI.color = new Color(previousColor.r, previousColor.g, previousColor.b, previousColor.a * 0.4f);

            GUI.DrawTexture(iconRect, icon, ScaleMode.ScaleToFit, true);
            GUI.color = previousColor;
            return clicked;
        }

        private static void DrawIconButtonFrame(Rect rect, bool enabled, bool hovering, bool pressed)
        {
            Color fill = LoogaEditorStyle.TabBarColor;
            if (!enabled)
                fill = Color.Lerp(fill, RowColor, 0.45f);
            else if (pressed)
                fill = Color.Lerp(fill, Color.black, 0.18f);
            else if (hovering)
                fill = LoogaEditorStyle.HoverColor;

            Rect frameRect = LoogaEditorStyle.PixelSnap(rect);
            EditorGUI.DrawRect(frameRect, fill);
        }

        private static Texture2D GetEditIcon()
        {
            return _editIcon != null
                ? _editIcon
                : _editIcon = AssetDatabase.LoadAssetAtPath<Texture2D>(EditIconPath);
        }

        private static Texture2D GetDeleteIcon()
        {
            return _deleteIcon != null
                ? _deleteIcon
                : _deleteIcon = AssetDatabase.LoadAssetAtPath<Texture2D>(DeleteIconPath);
        }

        private static bool IsEditing(ScriptableObject definition)
        {
            return definition != null && SessionState.GetBool(GetEditingKey(definition), false);
        }

        private static void ToggleEditing(ScriptableObject definition)
        {
            if (definition == null)
                return;

            SetEditing(definition, !IsEditing(definition));
        }

        private static void SetEditing(ScriptableObject definition, bool editing)
        {
            if (definition != null)
                SessionState.SetBool(GetEditingKey(definition), editing);
        }

        private static string GetEditingKey(ScriptableObject definition)
        {
            return $"LoogaCatalog_Edit_{definition.GetEntityId()}";
        }

        private static void RenameEntry(SerializedProperty property, ScriptableObject definition, LoogaCatalogAttribute catalog, string rawName)
        {
            string newName = NormalizeEntryName(rawName, catalog);
            string oldName = GetEntryLabel(definition, catalog);
            if (string.IsNullOrWhiteSpace(newName) || string.Equals(oldName, newName, StringComparison.Ordinal))
                return;

            RenameSingleEntry(definition, catalog, newName);

            if (!string.IsNullOrWhiteSpace(catalog.TreePath))
                RenameChildEntries(property, definition, catalog, oldName, newName);

            AssetDatabase.SaveAssets();
        }

        private static void RenameSingleEntry(ScriptableObject definition, LoogaCatalogAttribute catalog, string newName)
        {
            Undo.RecordObject(definition, "Rename Catalog Entry");
            definition.name = newName;

            if (!string.IsNullOrWhiteSpace(catalog.TreePath))
            {
                SerializedObject serializedDefinition = new(definition);
                SerializedProperty treePath = serializedDefinition.FindProperty(catalog.TreePath);
                if (treePath != null && treePath.propertyType == SerializedPropertyType.String)
                {
                    treePath.stringValue = newName;
                    serializedDefinition.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            EditorUtility.SetDirty(definition);
        }

        private static void RenameChildEntries(
            SerializedProperty property,
            ScriptableObject renamedDefinition,
            LoogaCatalogAttribute catalog,
            string oldParentPath,
            string newParentPath)
        {
            if (property == null || string.IsNullOrWhiteSpace(oldParentPath))
                return;

            string oldPrefix = $"{oldParentPath}.";
            for (int i = 0; i < property.arraySize; i++)
            {
                SerializedProperty element = property.GetArrayElementAtIndex(i);
                if (element.objectReferenceValue is not ScriptableObject child || child == renamedDefinition)
                    continue;

                string childPath = GetEntryLabel(child, catalog);
                if (!childPath.StartsWith(oldPrefix, StringComparison.Ordinal))
                    continue;

                string childSuffix = childPath.Substring(oldPrefix.Length);
                RenameSingleEntry(child, catalog, $"{newParentPath}.{childSuffix}");
            }
        }

        private static string NormalizeEntryName(string rawName, LoogaCatalogAttribute catalog)
        {
            string name = string.IsNullOrWhiteSpace(rawName) ? string.Empty : rawName.Trim();
            if (string.IsNullOrWhiteSpace(catalog.TreePath))
                return name;

            return name.Replace('/', '.').Replace('\\', '.').Replace(' ', '.');
        }

        private static int GetTreeDepth(string label, LoogaCatalogAttribute catalog)
        {
            if (string.IsNullOrWhiteSpace(catalog.TreePath))
                return 0;

            int depth = 0;
            for (int i = 0; i < label.Length; i++)
            {
                if (label[i] == '.')
                    depth++;
            }

            return depth;
        }

        private static void DrawTreeLines(Rect rect, int depth)
        {
            if (depth <= 0)
                return;

            float centerY = Mathf.Round(rect.y + rect.height * 0.5f);
            float startX = rect.x + 8f;
            for (int i = 0; i < depth; i++)
            {
                float x = Mathf.Round(startX + i * TreeStep);
                EditorGUI.DrawRect(new Rect(x, rect.y, 1f, rect.height), TreeLineColor);
            }

            float lastX = Mathf.Round(startX + (depth - 1) * TreeStep);
            float endX = Mathf.Round(rect.x + depth * TreeStep - 2f);
            EditorGUI.DrawRect(new Rect(lastX, centerY, Mathf.Max(1f, endX - lastX), 1f), TreeLineColor);
        }

        private static string GetEntryLabel(ScriptableObject definition, LoogaCatalogAttribute catalog)
        {
            if (definition == null)
                return "<Missing>";

            if (!string.IsNullOrWhiteSpace(catalog.TreePath))
            {
                SerializedObject serializedDefinition = new(definition);
                SerializedProperty treePath = serializedDefinition.FindProperty(catalog.TreePath);
                if (treePath != null && treePath.propertyType == SerializedPropertyType.String && !string.IsNullOrWhiteSpace(treePath.stringValue))
                    return treePath.stringValue;
            }

            return definition.name;
        }

        private static void DrawButtons(Rect rect, SerializedProperty property, LoogaCatalogAttribute catalog, Type entryType, bool canSync)
        {
            if (catalog.AllowAdd)
            {
                string nameKey = GetPendingNameKey(property, entryType);
                string addingKey = GetAddingKey(property, entryType);
                float syncWidth = canSync ? SyncButtonWidth + Gap : 0f;
                bool isAdding = SessionState.GetBool(addingKey, false);

                if (!isAdding)
                {
                    Rect addRect = new(rect.x, rect.y, Mathf.Max(80f, rect.width - syncWidth), rect.height);
                    if (GUI.Button(addRect, $"Add {ObjectNames.NicifyVariableName(entryType.Name)}"))
                    {
                        SessionState.SetBool(addingKey, true);
                        SessionState.SetString(nameKey, GetDefaultCreateName(catalog, entryType));
                        SetActiveAddState(property, addingKey, nameKey);
                    }

                    if (canSync)
                    {
                        Rect syncRect = new(addRect.xMax + Gap, rect.y, SyncButtonWidth, rect.height);
                        if (GUI.Button(syncRect, "Sync"))
                        {
                            SyncFromSubAssets(property, entryType);
                        }
                    }

                    return;
                }

                Rect nameRect = new(rect.x, rect.y, Mathf.Max(80f, rect.width - AddButtonWidth - CancelButtonWidth - Gap * 2f - syncWidth), rect.height);
                Rect createRect = new(nameRect.xMax + Gap, rect.y, AddButtonWidth, rect.height);
                Rect cancelRect = new(createRect.xMax + Gap, rect.y, CancelButtonWidth, rect.height);

                EditorGUI.BeginChangeCheck();
                string pendingName = EditorGUI.TextField(nameRect, SessionState.GetString(nameKey, string.Empty));
                if (EditorGUI.EndChangeCheck())
                {
                    SessionState.SetString(nameKey, pendingName);
                }

                if (GUI.Button(createRect, "Create"))
                {
                    AddEntry(property, catalog, entryType, pendingName);
                    CancelPendingAdd(addingKey, nameKey);
                }

                if (GUI.Button(cancelRect, "Cancel"))
                {
                    CancelPendingAdd(addingKey, nameKey);
                }

                if (canSync)
                {
                    Rect syncRect = new(cancelRect.xMax + Gap, rect.y, SyncButtonWidth, rect.height);
                    if (GUI.Button(syncRect, "Sync"))
                    {
                        SyncFromSubAssets(property, entryType);
                    }
                }

                return;
            }

            if (canSync && GUI.Button(rect, "Sync"))
                SyncFromSubAssets(property, entryType);
        }

        private static void SetActiveAddState(SerializedProperty property, string addingKey, string nameKey)
        {
            UnityEngine.Object owner = property.serializedObject.targetObject;
            SessionState.SetString(ActiveAddingKey, addingKey);
            SessionState.SetString(ActivePendingNameKey, nameKey);
            SessionState.SetString(ActiveOwnerKey, owner != null ? owner.GetEntityId().ToString() : string.Empty);
        }

        private static void CancelPendingAdd(string addingKey, string nameKey)
        {
            SessionState.SetBool(addingKey, false);
            SessionState.EraseString(nameKey);
            SessionState.EraseString(ActiveAddingKey);
            SessionState.EraseString(ActivePendingNameKey);
            SessionState.EraseString(ActiveOwnerKey);
            GUI.FocusControl(null);
        }

        private static void CancelPendingAddWhenSelectionLeavesCatalog()
        {
            string addingKey = SessionState.GetString(ActiveAddingKey, string.Empty);
            if (string.IsNullOrEmpty(addingKey))
                return;

            string ownerId = SessionState.GetString(ActiveOwnerKey, string.Empty);
            UnityEngine.Object selected = Selection.activeObject;
            if (selected != null && selected.GetEntityId().ToString() == ownerId)
                return;

            string nameKey = SessionState.GetString(ActivePendingNameKey, string.Empty);
            SessionState.SetBool(addingKey, false);
            if (!string.IsNullOrEmpty(nameKey))
                SessionState.EraseString(nameKey);

            SessionState.EraseString(ActiveAddingKey);
            SessionState.EraseString(ActivePendingNameKey);
            SessionState.EraseString(ActiveOwnerKey);
        }

        private static void AddEntry(SerializedProperty property, LoogaCatalogAttribute catalog, Type entryType, string requestedName)
        {
            UnityEngine.Object owner = property.serializedObject.targetObject;
            string assetPath = AssetDatabase.GetAssetPath(owner);
            if (catalog.StoreAsSubAssets && string.IsNullOrWhiteSpace(assetPath))
            {
                EditorUtility.DisplayDialog("Save Catalog First", "Save this catalog asset before adding nested definitions.", "OK");
                return;
            }

            ScriptableObject entry = ScriptableObject.CreateInstance(entryType);
            entry.name = GetUniqueName(owner, catalog, entryType, requestedName);
            InitializeTreePath(entry, catalog);

            Undo.RegisterCreatedObjectUndo(entry, $"Add {ObjectNames.NicifyVariableName(entryType.Name)}");
            if (catalog.StoreAsSubAssets)
            {
                AssetDatabase.AddObjectToAsset(entry, owner);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(assetPath);
            }

            property.serializedObject.Update();
            int index = property.arraySize;
            property.arraySize++;
            property.GetArrayElementAtIndex(index).objectReferenceValue = entry;
            property.serializedObject.ApplyModifiedProperties();
            EditorUtility.SetDirty(owner);

            Selection.activeObject = entry;
            EditorGUIUtility.PingObject(entry);
        }

        private static string GetPendingNameKey(SerializedProperty property, Type entryType)
        {
            UnityEngine.Object owner = property.serializedObject.targetObject;
            EntityId ownerId = owner != null ? owner.GetEntityId() : EntityId.None;
            return $"LoogaCatalog_PendingName_{ownerId}_{property.propertyPath}_{entryType.FullName}";
        }

        private static string GetAddingKey(SerializedProperty property, Type entryType)
        {
            UnityEngine.Object owner = property.serializedObject.targetObject;
            EntityId ownerId = owner != null ? owner.GetEntityId() : EntityId.None;
            return $"LoogaCatalog_Adding_{ownerId}_{property.propertyPath}_{entryType.FullName}";
        }

        private static void DeleteEntry(SerializedProperty property, int index, ScriptableObject definition, LoogaCatalogAttribute catalog)
        {
            if (definition == null)
            {
                RemoveReferenceAt(property, index);
                return;
            }

            bool isSubAsset = AssetDatabase.IsSubAsset(definition);
            string action = isSubAsset && catalog.StoreAsSubAssets ? "Delete" : "Remove";
            string message = isSubAsset && catalog.StoreAsSubAssets
                ? $"Delete nested definition '{definition.name}' from this catalog?"
                : $"Remove reference '{definition.name}' from this catalog? The asset itself will not be deleted.";

            if (!EditorUtility.DisplayDialog($"{action} Catalog Entry", message, action, "Cancel"))
                return;

            if (isSubAsset && catalog.StoreAsSubAssets)
            {
                UnityEngine.Object owner = property.serializedObject.targetObject;
                string assetPath = AssetDatabase.GetAssetPath(owner);
                Undo.RecordObject(owner, "Delete Catalog Entry");
                RemoveReferenceAt(property, index);
                UnityEngine.Object.DestroyImmediate(definition, allowDestroyingAssets: true);
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(assetPath);
                return;
            }

            RemoveReferenceAt(property, index);
        }

        private static void RemoveReferenceAt(SerializedProperty property, int index)
        {
            property.serializedObject.Update();
            SerializedProperty element = property.GetArrayElementAtIndex(index);
            element.objectReferenceValue = null;
            property.DeleteArrayElementAtIndex(index);
            property.serializedObject.ApplyModifiedProperties();
            EditorUtility.SetDirty(property.serializedObject.targetObject);
        }

        private static bool CanSyncFromSubAssets(SerializedProperty property, Type entryType)
        {
            string assetPath = AssetDatabase.GetAssetPath(property.serializedObject.targetObject);
            if (string.IsNullOrWhiteSpace(assetPath))
                return false;

            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] != property.serializedObject.targetObject && entryType.IsInstanceOfType(assets[i]))
                    return true;
            }

            return false;
        }

        private static void SyncFromSubAssets(SerializedProperty property, Type entryType)
        {
            string assetPath = AssetDatabase.GetAssetPath(property.serializedObject.targetObject);
            if (string.IsNullOrWhiteSpace(assetPath))
                return;

            UnityEngine.Object[] assets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
            List<ScriptableObject> entries = new(assets.Length);
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] != property.serializedObject.targetObject && assets[i] is ScriptableObject scriptable && entryType.IsInstanceOfType(scriptable))
                {
                    entries.Add(scriptable);
                }
            }

            entries.Sort((left, right) => string.Compare(left.name, right.name, StringComparison.OrdinalIgnoreCase));

            property.serializedObject.Update();
            property.arraySize = entries.Count;
            for (int i = 0; i < entries.Count; i++)
            {
                property.GetArrayElementAtIndex(i).objectReferenceValue = entries[i];
            }

            property.serializedObject.ApplyModifiedProperties();
            EditorUtility.SetDirty(property.serializedObject.targetObject);
        }

        private static string GetUniqueName(UnityEngine.Object owner, LoogaCatalogAttribute catalog, Type entryType, string requestedName)
        {
            string normalizedRequest = NormalizeEntryName(requestedName, catalog);
            string baseName = !string.IsNullOrWhiteSpace(normalizedRequest)
                ? normalizedRequest
                : GetDefaultCreateName(catalog, entryType);

            if (owner == null)
                return baseName;

            string assetPath = AssetDatabase.GetAssetPath(owner);
            UnityEngine.Object[] assets = string.IsNullOrWhiteSpace(assetPath)
                ? Array.Empty<UnityEngine.Object>()
                : AssetDatabase.LoadAllAssetsAtPath(assetPath);

            string candidate = baseName;
            int suffix = 1;
            while (NameExists(assets, candidate))
            {
                suffix++;
                candidate = $"{baseName} {suffix}";
            }

            return candidate;
        }

        private static string GetDefaultCreateName(LoogaCatalogAttribute catalog, Type entryType)
        {
            return !string.IsNullOrWhiteSpace(catalog.CreateName)
                ? catalog.CreateName
                : $"New {ObjectNames.NicifyVariableName(entryType.Name)}";
        }

        private static bool NameExists(UnityEngine.Object[] assets, string name)
        {
            for (int i = 0; i < assets.Length; i++)
            {
                if (assets[i] != null && string.Equals(assets[i].name, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static void InitializeTreePath(ScriptableObject entry, LoogaCatalogAttribute catalog)
        {
            if (entry == null || string.IsNullOrWhiteSpace(catalog.TreePath))
                return;

            SerializedObject serializedEntry = new(entry);
            SerializedProperty treePath = serializedEntry.FindProperty(catalog.TreePath);
            if (treePath == null || treePath.propertyType != SerializedPropertyType.String || !string.IsNullOrWhiteSpace(treePath.stringValue))
                return;

            treePath.stringValue = entry.name.Replace(' ', '.');
            serializedEntry.ApplyModifiedPropertiesWithoutUndo();
        }

    }
}
