using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LoogaSoft.Inspector.Editor
{
    [CustomEditor(typeof(Object), true, isFallback = true)]
    [CanEditMultipleObjects]
    public class LoogaEditor : UnityEditor.Editor
    {
        private LoogaSidebarSerializedView _sidebarView;
        private SerializedObject _nestedSerializedObject;
        private readonly HashSet<EntityId> _inlineObjectStack = new();
        private readonly List<SerializedProperty> _rootSerializedProperties = new();
        private readonly Dictionary<string, SerializedProperty> _rootPropertiesByName = new(StringComparer.Ordinal);
        private static readonly Dictionary<Type, InspectorLayout> _layoutCache = new();
        private static readonly Dictionary<Type, LoogaInspectorMessageAttribute[]> _messageCache = new();
        private static readonly Dictionary<Type, NoticeAttribute[]> _noticeCache = new();
        private static readonly Dictionary<Type, OpenEditorWindowAttribute[]> _openWindowCache = new();
        
        #region Built-In
        private void OnDisable()
        {
            _sidebarView?.Dispose();
            _sidebarView = null;
            _nestedSerializedObject = null;
            _inlineObjectStack.Clear();
            _rootSerializedProperties.Clear();
            _rootPropertiesByName.Clear();
        }

        public override void OnInspectorGUI()
        {
            DrawInspectorContents(true, true);
        }

        /// <summary>
        /// Called immediately before Looga Inspector draws the target's serialized properties.
        /// Custom editors should add bespoke controls here instead of replacing the shared property pipeline.
        /// </summary>
        protected virtual void DrawBeforeProperties()
        {
        }

        /// <summary>
        /// Called after Looga Inspector draws the target's serialized properties and before changes are applied.
        /// </summary>
        protected virtual void DrawAfterProperties()
        {
        }

        /// <summary>
        /// Draws one named property through the same visibility, enabled-state, list, and attribute pipeline
        /// used by the default Looga inspector.
        /// </summary>
        protected SerializedProperty DrawLoogaProperty(string propertyName)
        {
            SerializedProperty property = InspectedSerializedObject.FindProperty(propertyName);
            if (property != null)
                DrawCustomPropertyField(property);

            return property;
        }

        /// <summary>
        /// Draws one property from another serialized object through the Looga property pipeline.
        /// </summary>
        protected SerializedProperty DrawLoogaProperty(SerializedObject owner, string propertyName)
        {
            if (owner == null)
                return null;

            SerializedObject previousObject = _nestedSerializedObject;
            try
            {
                _nestedSerializedObject = owner;
                return DrawLoogaProperty(propertyName);
            }
            finally
            {
                _nestedSerializedObject = previousObject;
            }
        }

        private SerializedObject InspectedSerializedObject => _nestedSerializedObject ?? serializedObject;
        private Object InspectedTarget => InspectedSerializedObject.targetObject;
        private Object[] InspectedTargets => InspectedSerializedObject.targetObjects;

        private void DrawInspectorContents(bool showScriptField, bool invokeCustomHooks)
        {
            SerializedObject inspectedObject = InspectedSerializedObject;
            if (inspectedObject == null || inspectedObject.targetObject == null)
                return;

            Object inspectedTarget = inspectedObject.targetObject;
            inspectedObject.UpdateIfRequiredOrScript();

            var rootProperties = GetSerializedProperties();

            InspectorLayout layout = GetLayoutForType(inspectedTarget.GetType());

            SerializedProperty scriptProperty = inspectedObject.FindProperty("m_Script");
            if (showScriptField && scriptProperty != null)
            {
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.PropertyField(scriptProperty);
            }
            
            EditorGUILayout.Space(1f);

            DrawHeaderAttributes(inspectedTarget.GetType());
            
            DrawButtons(layout, true);

            if (invokeCustomHooks)
                DrawBeforeProperties();

            if (invokeCustomHooks && LoogaSidebarSerializedView.Supports(inspectedTarget.GetType()))
            {
                _sidebarView ??= new LoogaSidebarSerializedView();
                _sidebarView.Draw(inspectedObject);
                DrawButtons(layout, false);
                DrawAfterProperties();
                ApplyPendingChanges(inspectedObject);
                return;
            }

            DrawPropertiesScope(rootProperties, inspectedTarget.GetType(), "");
            DrawUnmatchedSerializedProperties(rootProperties, layout);

            if (invokeCustomHooks)
                DrawAfterProperties();

            DrawButtons(layout, false);
            
            ApplyPendingChanges(inspectedObject);
        }

        private static void ApplyPendingChanges(SerializedObject inspectedObject)
        {
            if (inspectedObject.hasModifiedProperties)
                inspectedObject.ApplyModifiedProperties();
        }

        private void DrawEmbeddedObject(Object embeddedObject, bool showScriptField)
        {
            if (embeddedObject == null)
                return;

            EntityId currentTargetId = InspectedTarget != null ? InspectedTarget.GetEntityId() : EntityId.None;
            EntityId embeddedTargetId = embeddedObject.GetEntityId();
            if (embeddedTargetId == currentTargetId || _inlineObjectStack.Contains(embeddedTargetId))
            {
                EditorGUILayout.HelpBox(
                    "This inline asset contains a circular reference and cannot be expanded further.",
                    MessageType.Warning);
                return;
            }

            bool addedCurrentTarget = currentTargetId != EntityId.None && _inlineObjectStack.Add(currentTargetId);
            _inlineObjectStack.Add(embeddedTargetId);

            SerializedObject previousObject = _nestedSerializedObject;
            try
            {
                _nestedSerializedObject = new SerializedObject(embeddedObject);
                DrawInspectorContents(showScriptField, false);
            }
            finally
            {
                _nestedSerializedObject = previousObject;
                _inlineObjectStack.Remove(embeddedTargetId);
                if (addedCurrentTarget)
                    _inlineObjectStack.Remove(currentTargetId);
            }
        }
        #endregion
        
        #region Drawers
        protected void DrawHeaderAttributes(Type inspectedType)
        {
            LoogaBanner.DrawFor(inspectedType);
            DrawInspectorMessages(inspectedType);
            DrawNotices(inspectedType);
            DrawOpenEditorWindowButtons(inspectedType);
        }

        private void DrawInspectorMessages(Type inspectedType)
        {
            LoogaInspectorMessageAttribute[] messages = GetInspectorMessages(inspectedType);
            if (messages.Length == 0)
                return;

            for (int i = 0; i < messages.Length; i++)
            {
                LoogaInspectorMessageAttribute message = messages[i];
                if (!ShouldDrawInspectorMessage(message))
                    continue;

                EditorGUILayout.HelpBox(message.Message, ValidateInputDrawer.GetMessageType(message.MessageMode));
                EditorGUILayout.Space(1f);
            }
        }

        private bool ShouldDrawInspectorMessage(LoogaInspectorMessageAttribute message)
        {
            Object[] inspectedTargets = InspectedTargets;
            for (int i = 0; i < inspectedTargets.Length; i++)
            {
                bool condition = string.IsNullOrWhiteSpace(message.Condition)
                    || ValidateInputDrawer.GetCondition(inspectedTargets[i], message.Condition);

                if (message.Invert)
                    condition = !condition;

                if (condition)
                    return true;
            }

            return false;
        }

        private void DrawNotices(Type inspectedType)
        {
            NoticeAttribute[] notices = GetNotices(inspectedType);
            if (notices.Length == 0)
                return;

            for (int i = 0; i < notices.Length; i++)
            {
                NoticeAttribute notice = notices[i];
                if (!ShouldDrawNotice(notice, out string message))
                    continue;

                Rect statusRect = EditorGUILayout.GetControlRect(false, LoogaGUI.GetNoticeHeight(message));
                bool hasAction = !string.IsNullOrWhiteSpace(notice.AssetPath) || !string.IsNullOrWhiteSpace(notice.MenuPath);
                string tooltip = string.IsNullOrWhiteSpace(notice.ActionTooltip) ? "Open" : notice.ActionTooltip;
                if (LoogaGUI.Notice(
                        statusRect,
                        message,
                        notice.Type,
                        hasAction,
                        notice.ButtonLabel,
                        tooltip,
                        notice.ShowBackground))
                    ExecuteNoticeAction(notice, !string.IsNullOrWhiteSpace(notice.AssetPath));
                EditorGUILayout.Space(1f);
            }
        }

        private static void ExecuteNoticeAction(NoticeAttribute notice, bool hasAssetPath)
        {
            if (hasAssetPath)
            {
                SelectAssetAtPath(notice.AssetPath);
                return;
            }

            EditorApplication.ExecuteMenuItem(notice.MenuPath);
        }

        private static void SelectAssetAtPath(string assetPath)
        {
            Object asset = AssetDatabase.LoadAssetAtPath<Object>(assetPath);
            if (asset == null)
            {
                EditorUtility.DisplayDialog(
                    "Asset Not Found",
                    $"No asset was found at:\n{assetPath}",
                    "OK");
                return;
            }

            Selection.activeObject = asset;
            EditorGUIUtility.PingObject(asset);
        }

        private bool ShouldDrawNotice(NoticeAttribute notice, out string message)
        {
            message = string.Empty;
            if (notice == null)
                return false;

            Object[] inspectedTargets = InspectedTargets;
            for (int i = 0; i < inspectedTargets.Length; i++)
            {
                if (!NoticeDrawer.ShouldShow(inspectedTargets[i], notice))
                    continue;

                message = NoticeDrawer.ResolveMessage(inspectedTargets[i], notice);
                if (!string.IsNullOrWhiteSpace(message))
                    return true;
            }

            return false;
        }

        private void DrawOpenEditorWindowButtons(Type inspectedType)
        {
            OpenEditorWindowAttribute[] openWindows = GetOpenEditorWindowAttributes(inspectedType);
            if (openWindows.Length == 0)
                return;

            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < openWindows.Length; i++)
            {
                OpenEditorWindowAttribute openWindow = openWindows[i];
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(openWindow.MenuPath)))
                {
                    if (GUILayout.Button(openWindow.Label))
                        EditorApplication.ExecuteMenuItem(openWindow.MenuPath);
                }
            }
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.Space(1f);
        }

        private void DrawPropertiesScope(List<SerializedProperty> properties, Type scopeType, string basePath)
        {
            if (properties.Count == 0)
                return;
            
            InspectorLayout layout = GetLayoutForType(scopeType);
            
            if (layout.HasTabs)
                DrawPropertiesWithTabs(properties, layout, scopeType, basePath);
            else
                DrawPropertySequence(layout.elements, properties, scopeType, basePath);
        }

        private void DrawPropertiesWithTabs(List<SerializedProperty> properties, InspectorLayout layout, Type scopeType, string basePath)
        {
            int tabGroupIndex = 0;
            int index = 0;

            while (index < layout.elements.Count)
            {
                InspectorElement element = layout.elements[index];
                if (!element.inTabGroup)
                {
                    List<InspectorElement> chunk = new();
                    while (index < layout.elements.Count && !layout.elements[index].inTabGroup)
                    {
                        chunk.Add(layout.elements[index]);
                        index++;
                    }

                    DrawPropertySequence(chunk, properties, scopeType, basePath);
                    continue;
                }

                List<InspectorElement> tabChunk = new();
                while (index < layout.elements.Count && layout.elements[index].inTabGroup)
                {
                    tabChunk.Add(layout.elements[index]);
                    index++;
                }

                if (tabGroupIndex >= layout.tabGroups.Count)
                {
                    tabGroupIndex++;
                    continue;
                }

                if (index > tabChunk.Count)
                    EditorGUILayout.Space();

                EditorGUILayout.BeginVertical(LoogaEditorFoldouts.SmallBoxStyle);

                using (LoogaEditorFoldouts.BoxContentScope.Begin())
                {
                    DrawTabLevel(tabChunk, properties, scopeType, $"{basePath}_TabGroup{tabGroupIndex}", 0);
                }

                EditorGUILayout.EndVertical();
                EditorGUILayout.Space();
                tabGroupIndex++;
            }
        }

        private void DrawTabLevel(
            List<InspectorElement> elements,
            List<SerializedProperty> properties,
            Type scopeType,
            string basePath,
            int level)
        {
            List<string> tabNames = GetTabNamesAtLevel(elements, level);
            if (tabNames.Count == 0)
            {
                DrawPropertySequence(elements, properties, scopeType, basePath);
                return;
            }

            string stateKey = GetTabStateKey(scopeType, basePath, level);
            int currentTabIndex = SessionState.GetInt(stateKey, 0);
            currentTabIndex = Mathf.Clamp(currentTabIndex, 0, tabNames.Count - 1);

            int newIndex = LoogaGUILayout.Tabs(
                currentTabIndex,
                tabNames.ToArray(),
                $"{basePath}_Level{level}_toolbar");

            if (newIndex != currentTabIndex)
            {
                SessionState.SetInt(stateKey, newIndex);
                currentTabIndex = newIndex;
            }

            string currentTabName = tabNames[currentTabIndex];
            List<InspectorElement> activeElements = new();
            for (int i = 0; i < elements.Count; i++)
            {
                InspectorElement element = elements[i];
                if (element.tabPath.Count > level && element.tabPath[level] == currentTabName)
                    activeElements.Add(element);
            }

            DrawSelectedTabContent(activeElements, properties, scopeType, $"{basePath}_{currentTabName}", level);
        }

        private void DrawSelectedTabContent(
            List<InspectorElement> activeElements,
            List<SerializedProperty> properties,
            Type scopeType,
            string basePath,
            int level)
        {
            int index = 0;
            while (index < activeElements.Count)
            {
                bool nested = activeElements[index].tabPath.Count > level + 1;
                List<InspectorElement> chunk = new();

                while (index < activeElements.Count
                       && (activeElements[index].tabPath.Count > level + 1) == nested)
                {
                    chunk.Add(activeElements[index]);
                    index++;
                }

                if (nested)
                    DrawTabLevel(chunk, properties, scopeType, $"{basePath}_Nested{level + 1}", level + 1);
                else
                    DrawPropertySequence(chunk, properties, scopeType, basePath);
            }
        }

        private static List<string> GetTabNamesAtLevel(List<InspectorElement> elements, int level)
        {
            List<string> tabNames = new();

            foreach (InspectorElement element in elements)
            {
                if (element.tabPath.Count <= level)
                    continue;

                string tabName = element.tabPath[level];
                if (!tabNames.Contains(tabName))
                    tabNames.Add(tabName);
            }

            return tabNames;
        }

        private static void ApplyTabAttribute(List<string> currentTabPath, TabAttribute tabAttribute)
        {
            int targetLevel = Mathf.Clamp(tabAttribute.level, 0, currentTabPath.Count);

            if (currentTabPath.Count > targetLevel)
                currentTabPath.RemoveRange(targetLevel, currentTabPath.Count - targetLevel);

            currentTabPath.Add(tabAttribute.tabName);
        }

        private void DrawPropertySequence(
            List<InspectorElement> elements,
            List<SerializedProperty> properties,
            Type scopeType,
            string basePath)
        {
            for (int i = 0; i < elements.Count; i++)
            {
                InspectorElement element = elements[i];
                if (!element.inStyledGroup)
                {
                    if (TryDrawInlineRow(elements, properties, ref i))
                        continue;

                    SerializedProperty property = FindSerializedPropertyByName(properties, element.propertyName);
                    if (property != null)
                        DrawCustomPropertyField(property, element.metadata);

                    continue;
                }

                List<SerializedProperty> groupProperties = new();
                InspectorElement groupStart = element;
                string groupName = groupStart.styledGroupName;
                bool isFoldout = groupStart.styledGroupIsFoldout;
                bool isToggleFoldout = groupStart.styledGroupIsToggleFoldout;

                while (i < elements.Count)
                {
                    InspectorElement groupElement = elements[i];
                    if (!groupElement.inStyledGroup
                        || groupElement.styledGroupName != groupName
                        || groupElement.styledGroupIsFoldout != isFoldout
                        || groupElement.styledGroupIsToggleFoldout != isToggleFoldout)
                    {
                        i--;
                        break;
                    }

                    SerializedProperty groupProperty = FindSerializedPropertyByName(properties, groupElement.propertyName);
                    if (groupProperty != null)
                        groupProperties.Add(groupProperty);

                    if (groupElement.endsStyledGroup)
                        break;

                    i++;
                }

                if (groupProperties.Count > 0)
                    DrawStyledGroup(groupStart, groupProperties, scopeType, basePath);
            }
        }

        private void DrawUnmatchedSerializedProperties(List<SerializedProperty> properties, InspectorLayout layout)
        {
            bool drewProperty = false;

            for (int i = 0; i < properties.Count; i++)
            {
                SerializedProperty property = properties[i];
                if (layout.propertyNames.Contains(property.name))
                    continue;

                DrawCustomPropertyField(property);
                drewProperty = true;
            }

            if (drewProperty)
                EditorGUILayout.Space(1f);
        }
        private void DrawCustomPropertyField(SerializedProperty property, InspectorPropertyMetadata metadata = null)
        {
            if (!PropertyUtils.IsVisible(property))
                return;

            bool propertyEnabled = PropertyUtils.IsEnabled(property);
            bool isList = property.isArray && property.propertyType != SerializedPropertyType.String;
            LoogaCatalogAttribute catalogAttribute = PropertyUtils.GetAttribute<LoogaCatalogAttribute>(property);

            // Unity draws decorators for its own fields. The Looga list draws them itself.
            if (isList && catalogAttribute != null)
                DecoratorSystem.DrawDecorators(property);
              
            // Keep visibility and callbacks consistent for native and Looga-styled collections.
            using (new EditorGUI.DisabledScope(disabled: !propertyEnabled))
            {
                if (catalogAttribute != null && TryDrawCatalogProperty(property, metadata, catalogAttribute))
                    return;
                else if (LoogaFieldStyle.Get(property).Kind == LoogaFieldKind.List)
                    LoogaPropertyFields.DrawListLayout(property, GetPropertyLabel(property, metadata));
                else if (isList)
                {
                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.PropertyField(property, GetPropertyFieldLabel(property, metadata), true);

                    if (EditorGUI.EndChangeCheck())
                        PropertyUtils.CallOnFieldChangedCallbacks(property);
                }
                else
                {
                    EditorGUI.BeginChangeCheck();

                    ExposeScriptableAttribute exposeAttribute = PropertyUtils.GetAttribute<ExposeScriptableAttribute>(property);
                    FieldInfo exposedField = metadata?.fieldInfo
                        ?? ReflectionUtils.GetField(InspectedTarget.GetType(), property.name);
                    Type exposedType = null;
                    bool drewExposedObject = exposeAttribute != null
                        && ExposeScriptableDrawer.TryGetScriptableObjectType(exposedField, out exposedType);

                    if (drewExposedObject)
                    {
                        ExposeScriptableDrawer.DrawLayout(
                            property,
                            GetPropertyLabel(property, metadata),
                            exposeAttribute,
                            exposedType,
                            DrawEmbeddedObject);
                    }

                    bool drewStructuredProperty = drewExposedObject;
                    if (!drewStructuredProperty
                        && LoogaFieldStyle.Get(property).Kind is LoogaFieldKind.InlineRow or LoogaFieldKind.StructBox)
                    {
                        LoogaGUILayout.PropertyField(property, GetPropertyLabel(property, metadata), true);
                        drewStructuredProperty = true;
                    }

                    if (!drewStructuredProperty)
                    {
                        LoogaBoxAttribute boxAttribute = metadata?.boxAttribute ?? PropertyUtils.GetAttribute<LoogaBoxAttribute>(property);
                        LoogaFoldoutAttribute foldoutAttribute = metadata?.foldoutAttribute ?? PropertyUtils.GetAttribute<LoogaFoldoutAttribute>(property);
                        LoogaToggleFoldoutAttribute toggleFoldoutAttribute = metadata?.toggleFoldoutAttribute ?? PropertyUtils.GetAttribute<LoogaToggleFoldoutAttribute>(property);
                        if (toggleFoldoutAttribute != null)
                        {
                            DrawToggleFoldoutProperty(property, toggleFoldoutAttribute, metadata);
                        }
                        else if (foldoutAttribute != null)
                        {
                            DrawFoldoutProperty(property, foldoutAttribute, metadata);
                        }
                        else if (boxAttribute != null)
                        {
                            DrawBoxProperty(property, boxAttribute, metadata);
                        }
                        else
                        {
                            bool hasCustomDrawer = metadata?.hasCustomDrawer ?? CustomDrawerUtil.HasCustomDrawer(property);

                            bool customNestedFoldout = ShouldDrawNestedFoldout(property, hasCustomDrawer);
                            if (customNestedFoldout)
                            {
                                DrawNestedFoldoutProperty(property, metadata);
                            }
                            else
                            {
                                EditorGUILayout.PropertyField(property, GetPropertyFieldLabel(property, metadata), false);

                                if (!hasCustomDrawer && property.propertyType == SerializedPropertyType.Generic &&
                                    property.hasVisibleChildren && property.isExpanded)
                                    DrawNestedPropertyChildren(property);
                            }
                        }
                    }
                    
                    if (EditorGUI.EndChangeCheck())
                        PropertyUtils.CallOnFieldChangedCallbacks(property);
                }
              }
          }

        private bool TryDrawCatalogProperty(
            SerializedProperty property,
            InspectorPropertyMetadata metadata,
            LoogaCatalogAttribute catalogAttribute)
        {
            FieldInfo fieldInfo = metadata?.fieldInfo ?? ReflectionUtils.GetField(InspectedTarget.GetType(), property.name);
            Type entryType = LoogaCatalogDrawer.GetEntryType(fieldInfo?.FieldType);
            if (!LoogaCatalogDrawer.CanDraw(property, entryType))
            {
                EditorGUILayout.PropertyField(property, GetPropertyFieldLabel(property, metadata), true);
                return true;
            }

            float height = LoogaCatalogDrawer.GetHeight(property, catalogAttribute, entryType);
            Rect rect = EditorGUILayout.GetControlRect(false, height);
            LoogaCatalogDrawer.Draw(rect, property, catalogAttribute, entryType);
            return true;
        }
  
          private bool ShouldDrawNestedFoldout(SerializedProperty property, bool hasCustomDrawer)
        {
            return !hasCustomDrawer
                && property.propertyType == SerializedPropertyType.Generic
                && property.hasVisibleChildren;
        }

        private void DrawNestedFoldoutProperty(SerializedProperty property, InspectorPropertyMetadata metadata = null)
        {
            property.isExpanded = LoogaEditorFoldouts.LoogaFoldout(
                GetPropertyLabel(property, metadata),
                property.isExpanded,
                () =>
                {
                    EditorGUI.indentLevel++;
                    DrawNestedPropertyChildren(property);
                    EditorGUI.indentLevel--;
                },
                property);
        }

        private void DrawFoldoutProperty(SerializedProperty property, LoogaFoldoutAttribute foldoutAttribute, InspectorPropertyMetadata metadata = null)
        {
            string title = string.IsNullOrWhiteSpace(foldoutAttribute.Title)
                ? GetPropertyLabel(property, metadata).text
                : foldoutAttribute.Title;

            string stateKey = GetFoldoutStateKey(property.serializedObject.targetObject.GetType(), property.propertyPath, title);

            string initializedKey = $"{stateKey}_Initialized";
            if (!SessionState.GetBool(initializedKey, false))
            {
                property.isExpanded = foldoutAttribute.DefaultExpanded;
                SessionState.SetBool(initializedKey, true);
            }

            property.isExpanded = LoogaEditorFoldouts.LoogaFoldout(
                PropertyUtils.GetContent(title),
                property.isExpanded,
                () =>
                {
                    DrawFoldoutPropertyContent(property, metadata);
                },
                property);
        }

        private void DrawFoldoutPropertyContent(SerializedProperty property, InspectorPropertyMetadata metadata = null)
        {
            bool hasCustomDrawer = metadata?.hasCustomDrawer ?? CustomDrawerUtil.HasCustomDrawer(property);
            if (!hasCustomDrawer
                && property.propertyType == SerializedPropertyType.Generic
                && property.hasVisibleChildren
                && !property.isArray)
            {
                EditorGUI.indentLevel++;
                DrawNestedPropertyChildren(property);
                EditorGUI.indentLevel--;
                return;
            }

            EditorGUILayout.PropertyField(property, GetPropertyFieldLabel(property, metadata), true);
        }

        private void DrawToggleFoldoutProperty(SerializedProperty property, LoogaToggleFoldoutAttribute toggleFoldoutAttribute, InspectorPropertyMetadata metadata = null)
        {
            string title = string.IsNullOrWhiteSpace(toggleFoldoutAttribute.Title)
                ? GetPropertyLabel(property, metadata).text
                : toggleFoldoutAttribute.Title;

            SerializedProperty toggleProperty = ResolveToggleProperty(property, toggleFoldoutAttribute.TogglePropertyName);
            if (toggleProperty == null)
            {
                DrawFoldoutProperty(property, new LoogaFoldoutAttribute(title), metadata);
                return;
            }

            string stateKey = GetFoldoutStateKey(property.serializedObject.targetObject.GetType(), property.propertyPath, title);

            LoogaEditorFoldouts.LoogaToggleFoldout(title, toggleProperty, stateKey, () =>
            {
                DrawToggleFoldoutPropertyContent(property, toggleProperty, metadata);
            });
        }

        private void DrawToggleFoldoutPropertyContent(SerializedProperty property, SerializedProperty toggleProperty, InspectorPropertyMetadata metadata = null)
        {
            bool hasCustomDrawer = metadata?.hasCustomDrawer ?? CustomDrawerUtil.HasCustomDrawer(property);
            if (!hasCustomDrawer
                && property.propertyType == SerializedPropertyType.Generic
                && property.hasVisibleChildren
                && !property.isArray)
            {
                EditorGUI.indentLevel++;
                DrawNestedPropertyChildren(property, toggleProperty.propertyPath);
                EditorGUI.indentLevel--;
                return;
            }

            EditorGUILayout.PropertyField(property, GetPropertyFieldLabel(property, metadata), true);
        }

        private SerializedProperty ResolveToggleProperty(SerializedProperty property, string togglePropertyName)
        {
            if (property.propertyType == SerializedPropertyType.Boolean && string.IsNullOrWhiteSpace(togglePropertyName))
                return property;

            if (string.IsNullOrWhiteSpace(togglePropertyName))
                return null;

            SerializedProperty child = property.FindPropertyRelative(togglePropertyName);
            return child != null && child.propertyType == SerializedPropertyType.Boolean ? child : null;
        }
        private void DrawBoxProperty(SerializedProperty property, LoogaBoxAttribute boxAttribute, InspectorPropertyMetadata metadata = null)
        {
            string title = string.IsNullOrWhiteSpace(boxAttribute.Title)
                ? GetPropertyLabel(property, metadata).text
                : boxAttribute.Title;

            if (boxAttribute.Style == LoogaBoxStyle.Large)
            {
                LoogaEditorFoldouts.LoogaBoxLarge(title, () => DrawBoxPropertyContent(property, metadata));
                return;
            }

            LoogaEditorFoldouts.LoogaBoxSmall(PropertyUtils.GetContent(title), () => DrawBoxPropertyContent(property, metadata));
        }

        private void DrawBoxPropertyContent(SerializedProperty property, InspectorPropertyMetadata metadata = null)
        {
            bool hasCustomDrawer = metadata?.hasCustomDrawer ?? CustomDrawerUtil.HasCustomDrawer(property);
            if (!hasCustomDrawer
                && property.propertyType == SerializedPropertyType.Generic
                && property.hasVisibleChildren
                && !property.isArray)
            {
                EditorGUI.indentLevel++;
                DrawNestedPropertyChildren(property);
                EditorGUI.indentLevel--;
                return;
            }

            EditorGUILayout.PropertyField(property, GetPropertyFieldLabel(property, metadata), true);
        }

        private void DrawStyledGroup(
            InspectorElement groupStart,
            List<SerializedProperty> groupProperties,
            Type scopeType,
            string basePath)
        {
            if (groupStart.styledGroupIsToggleFoldout)
            {
                DrawToggleFoldoutGroup(groupStart, groupProperties, scopeType, basePath);
                return;
            }

            if (!groupStart.styledGroupIsFoldout)
            {
                DrawBoxGroup(groupStart, groupProperties, scopeType);
                return;
            }

            DrawFoldoutGroup(groupStart, groupProperties, scopeType, basePath);
        }

        private void DrawToggleFoldoutGroup(
            InspectorElement groupStart,
            List<SerializedProperty> groupProperties,
            Type scopeType,
            string basePath)
        {
            if (groupProperties.Count == 0)
                return;

            SerializedProperty toggleProperty = groupProperties[0];
            if (toggleProperty.propertyType != SerializedPropertyType.Boolean)
            {
                DrawFoldoutGroup(groupStart, groupProperties, scopeType, basePath);
                return;
            }

            string title = groupStart.styledGroupName;
            string stateKey = GetFoldoutStateKey(scopeType, $"{basePath}_{title}", title);
            List<SerializedProperty> contentProperties = CopyPropertiesFromIndex(groupProperties, 1);

            LoogaEditorFoldouts.LoogaToggleFoldout(title, toggleProperty, stateKey, () =>
            {
                DrawStyledGroupContent(contentProperties, scopeType);
            });
        }
        private void DrawFoldoutGroup(
            InspectorElement groupStart,
            List<SerializedProperty> groupProperties,
            Type scopeType,
            string basePath)
        {
            string title = groupStart.styledGroupName;
            string stateKey = GetFoldoutStateKey(scopeType, $"{basePath}_{title}", title);

            LoogaEditorFoldouts.LoogaFoldout(title, stateKey, groupStart.styledGroupDefaultExpanded, () =>
            {
                DrawStyledGroupContent(groupProperties, scopeType);
            });
        }

        private void DrawBoxGroup(
            InspectorElement groupStart,
            List<SerializedProperty> groupProperties,
            Type scopeType)
        {
            string title = groupStart.styledGroupName;

            if (groupStart.styledGroupBoxStyle == LoogaBoxStyle.Large)
            {
                LoogaEditorFoldouts.LoogaBoxLarge(title, () => DrawStyledGroupContent(groupProperties, scopeType));
                return;
            }

            LoogaEditorFoldouts.LoogaBoxSmall(PropertyUtils.GetContent(title), () => DrawStyledGroupContent(groupProperties, scopeType));
        }

        private void DrawStyledGroupContent(List<SerializedProperty> groupProperties, Type scopeType)
        {
            InspectorLayout layout = GetLayoutForType(scopeType);

            EditorGUI.indentLevel++;
            for (int i = 0; i < groupProperties.Count; i++)
            {
                SerializedProperty property = groupProperties[i];
                layout.TryGetMetadata(property.name, out InspectorPropertyMetadata metadata);

                if (TryDrawInlineRow(groupProperties, layout, ref i))
                    continue;

                DrawCustomPropertyField(property, metadata);
            }
            EditorGUI.indentLevel--;
        }

        private bool TryDrawInlineRow(List<InspectorElement> elements, List<SerializedProperty> properties, ref int index)
        {
            InspectorElement start = elements[index];
            string rowId = GetInlineRowId(start.metadata);
            if (string.IsNullOrWhiteSpace(rowId))
                return false;

            List<SerializedProperty> rowProperties = new();
            List<GUIContent> rowLabels = new();
            List<float> rowWeights = new();
            int scanIndex = index;

            while (scanIndex < elements.Count)
            {
                InspectorElement element = elements[scanIndex];
                if (element.inStyledGroup || GetInlineRowId(element.metadata) != rowId)
                    break;

                SerializedProperty property = FindSerializedPropertyByName(properties, element.propertyName);
                if (property != null)
                {
                    rowProperties.Add(property);
                    rowLabels.Add(GetPropertyLabel(property, element.metadata));
                    rowWeights.Add(element.metadata?.inlineRowAttribute?.Width ?? 1f);
                }

                scanIndex++;
            }

            if (!DrawInlineRow(rowProperties, rowLabels, rowWeights))
                return false;

            index = scanIndex - 1;
            return true;
        }

        private bool TryDrawInlineRow(List<SerializedProperty> properties, InspectorLayout layout, ref int index)
        {
            SerializedProperty start = properties[index];
            layout.TryGetMetadata(start.name, out InspectorPropertyMetadata startMetadata);
            string rowId = GetInlineRowId(startMetadata);
            if (string.IsNullOrWhiteSpace(rowId))
                return false;

            List<SerializedProperty> rowProperties = new();
            List<GUIContent> rowLabels = new();
            List<float> rowWeights = new();
            int scanIndex = index;

            while (scanIndex < properties.Count)
            {
                SerializedProperty property = properties[scanIndex];
                layout.TryGetMetadata(property.name, out InspectorPropertyMetadata metadata);
                if (GetInlineRowId(metadata) != rowId)
                    break;

                rowProperties.Add(property);
                rowLabels.Add(GetPropertyLabel(property, metadata));
                rowWeights.Add(metadata?.inlineRowAttribute?.Width ?? 1f);
                scanIndex++;
            }

            if (!DrawInlineRow(rowProperties, rowLabels, rowWeights))
                return false;

            index = scanIndex - 1;
            return true;
        }

        private bool DrawInlineRow(List<SerializedProperty> rowProperties, List<GUIContent> rowLabels, List<float> rowWeights)
        {
            if (rowProperties.Count == 0)
                return false;

            SerializedProperty onlyProperty = rowProperties.Count == 1 ? rowProperties[0] : null;
            if (onlyProperty != null
                && onlyProperty.propertyType == SerializedPropertyType.Generic
                && onlyProperty.hasVisibleChildren
                && !onlyProperty.isArray)
            {
                Rect rowRect = EditorGUILayout.GetControlRect(false, InlineRowEditorUtility.SingleLineHeight);
                Rect contentRect = EditorGUI.PrefixLabel(rowRect, rowLabels[0]);
                List<SerializedProperty> childProperties = InlineRowEditorUtility.GetVisibleChildren(onlyProperty);
                List<GUIContent> childLabels = new(childProperties.Count);

                for (int i = 0; i < childProperties.Count; i++)
                    childLabels.Add(PropertyUtils.GetContent(childProperties[i].displayName));

                InlineRowEditorUtility.DrawProperties(contentRect, childProperties, childLabels);
                return true;
            }

            if (rowProperties.Count == 1)
                return false;

            Rect rect = EditorGUILayout.GetControlRect(false, InlineRowEditorUtility.SingleLineHeight);
            InlineRowEditorUtility.DrawProperties(rect, rowProperties, rowLabels, rowWeights);
            return true;
        }

        private void DrawNestedPropertyChildren(SerializedProperty property, string hiddenPropertyPath = null)
        {
            var childProperties = GetNestedSerializedProperties(property);

            if (!string.IsNullOrWhiteSpace(hiddenPropertyPath))
                childProperties.RemoveAll(child => child.propertyPath == hiddenPropertyPath);

            if (TryGetInlineNestedTabType(property, childProperties, out Type nestedType))
            {
                DrawPropertiesScope(childProperties, nestedType, property.propertyPath);
                return;
            }

            foreach (var childProperty in childProperties)
                DrawCustomPropertyField(childProperty);
        }

        private bool TryGetInlineNestedTabType(SerializedProperty property, List<SerializedProperty> childProperties, out Type nestedType)
        {
            nestedType = CustomDrawerUtil.GetTargetType(property);

            if (nestedType == null)
                return false;

            InspectorLayout nestedLayout = GetLayoutForType(nestedType);
            return nestedLayout.HasTabs
                && childProperties.Count > 0
                && LayoutContainsAllProperties(nestedLayout, childProperties);
        }

        private void DrawButtons(InspectorLayout layout, bool drawTop)
        {
            bool hasMatchingButton = false;
            for (int i = 0; i < layout.buttons.Count; i++)
            {
                if (layout.buttons[i].drawAtTop == drawTop)
                {
                    hasMatchingButton = true;
                    break;
                }
            }

            if (!hasMatchingButton)
                return;

            EditorGUILayout.Space(2f);

            bool drewButton = false;
            for (int i = 0; i < layout.buttons.Count; i++)
            {
                InspectorButton button = layout.buttons[i];
                if (button.drawAtTop != drawTop)
                    continue;

                if (drewButton)
                    EditorGUILayout.Space(2f);

                DrawButton(button);
                drewButton = true;
            }

            if (drawTop)
                EditorGUILayout.Space(2f);
        }

        private void DrawButton(InspectorButton button)
        {
            bool enabled = IsButtonEnabled(button);

            using (new EditorGUI.DisabledScope(!enabled))
            {
                if (!GUILayout.Button(button.label, GUILayout.Height(button.height)))
                    return;

                if (!ShouldInvokeButton(button))
                    return;

                Object[] inspectedTargets = InspectedTargets;
                for (int i = 0; i < inspectedTargets.Length; i++)
                    button.method.Invoke(inspectedTargets[i], null);
            }
        }

        #endregion
        
        #region Getters
        private List<SerializedProperty> GetSerializedProperties()
        {
            if (_nestedSerializedObject != null)
                return CollectSerializedProperties(InspectedSerializedObject);

            _rootSerializedProperties.Clear();
            _rootPropertiesByName.Clear();

            using SerializedProperty iterator = InspectedSerializedObject.GetIterator();
            
            if (iterator.NextVisible(true))
            {
                do
                {
                    if (iterator.name != "m_Script")
                    {
                        SerializedProperty property = iterator.Copy();
                        _rootSerializedProperties.Add(property);
                        _rootPropertiesByName[property.name] = property;
                    }
                } while (iterator.NextVisible(false));
            }
            
            return _rootSerializedProperties;
        }

        private static List<SerializedProperty> CollectSerializedProperties(SerializedObject serializedObject)
        {
            List<SerializedProperty> properties = new();
            using SerializedProperty iterator = serializedObject.GetIterator();

            if (!iterator.NextVisible(true))
                return properties;

            do
            {
                if (iterator.name != "m_Script")
                    properties.Add(iterator.Copy());
            } while (iterator.NextVisible(false));

            return properties;
        }

        private List<SerializedProperty> GetNestedSerializedProperties(SerializedProperty property)
        {
            List<SerializedProperty> serializedProperties = new List<SerializedProperty>();
            
            SerializedProperty iterator = property.Copy();
            SerializedProperty endProperty = iterator.GetEndProperty();
            int parentDepth = iterator.depth;

            if (iterator.NextVisible(true))
            {
                do
                {
                    if (iterator.depth <= parentDepth || SerializedProperty.EqualContents(iterator, endProperty))
                        break;
                    
                    serializedProperties.Add(iterator.Copy());
                } while (iterator.NextVisible(false));
            }
            
            return serializedProperties;
        }

        private InspectorLayout GetLayoutForType(Type type)
        {
            if (_layoutCache.TryGetValue(type, out var layout))
                return layout;

            layout = new InspectorLayout();

            var bindingFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            FieldInfo[] fields = type.GetFields(bindingFlags);
            
            TabGroupDefinition currentGroup = null;
            bool inTabGroup = false;
            List<string> currentTabPath = new();
            string currentStyledGroupName = null;
            LoogaBoxStyle currentStyledGroupBoxStyle = LoogaBoxStyle.Small;
            bool currentStyledGroupDefaultExpanded = true;
            bool currentStyledGroupIsFoldout = true;
            bool currentStyledGroupIsToggleFoldout = false;

            foreach (var field in fields)
            {
                var tabAttributes = field.GetCustomAttributes<TabAttribute>()
                    .OrderBy(attribute => attribute.level)
                    .ToArray();
                var tabEndAttribute = field.GetCustomAttribute<TabEndAttribute>();
                var foldoutGroupAttribute = field.GetCustomAttribute<LoogaFoldoutGroupAttribute>();
                var foldoutGroupEndAttribute = field.GetCustomAttribute<LoogaFoldoutGroupEndAttribute>();
                var boxGroupAttribute = field.GetCustomAttribute<LoogaBoxGroupAttribute>();
                var boxGroupEndAttribute = field.GetCustomAttribute<LoogaBoxGroupEndAttribute>();
                var toggleFoldoutGroupAttribute = field.GetCustomAttribute<LoogaToggleFoldoutGroupAttribute>();
                var toggleFoldoutGroupEndAttribute = field.GetCustomAttribute<LoogaToggleFoldoutGroupEndAttribute>();

                if (tabAttributes.Length > 0)
                {
                    if (!inTabGroup)
                    {
                        inTabGroup = true;
                        currentGroup = new TabGroupDefinition();
                        layout.tabGroups.Add(currentGroup);
                    }

                    foreach (TabAttribute tabAttribute in tabAttributes)
                        ApplyTabAttribute(currentTabPath, tabAttribute);

                    currentGroup?.AddPath(currentTabPath);
                }
                else
                {
                    if (tabEndAttribute != null)
                    {
                        inTabGroup = false;
                        currentGroup = null;
                        currentTabPath.Clear();
                    }
                }

                InspectorElement currentElement = inTabGroup
                    ? new InspectorElement(field.Name, currentTabPath)
                    : new InspectorElement(field.Name);

                if (toggleFoldoutGroupAttribute != null)
                {
                    currentStyledGroupName = toggleFoldoutGroupAttribute.Title;
                    currentStyledGroupDefaultExpanded = false;
                    currentStyledGroupIsFoldout = true;
                    currentStyledGroupIsToggleFoldout = true;
                }
                else if (foldoutGroupAttribute != null)
                {
                    currentStyledGroupName = foldoutGroupAttribute.Title;
                    currentStyledGroupDefaultExpanded = foldoutGroupAttribute.DefaultExpanded;
                    currentStyledGroupIsFoldout = true;
                    currentStyledGroupIsToggleFoldout = false;
                }
                else if (boxGroupAttribute != null)
                {
                    currentStyledGroupName = boxGroupAttribute.Title;
                    currentStyledGroupBoxStyle = boxGroupAttribute.Style;
                    currentStyledGroupDefaultExpanded = true;
                    currentStyledGroupIsFoldout = false;
                    currentStyledGroupIsToggleFoldout = false;
                }

                bool inStyledGroup = !string.IsNullOrWhiteSpace(currentStyledGroupName);
                if (currentStyledGroupIsToggleFoldout)
                {
                    currentElement.SetToggleFoldoutGroup(
                        currentStyledGroupName,
                        toggleFoldoutGroupEndAttribute != null);
                }
                else if (currentStyledGroupIsFoldout)
                {
                    currentElement.SetFoldoutGroup(
                        currentStyledGroupName,
                        currentStyledGroupDefaultExpanded,
                        foldoutGroupEndAttribute != null);
                }
                else
                {
                    currentElement.SetBoxGroup(
                        currentStyledGroupName,
                        currentStyledGroupBoxStyle,
                        boxGroupEndAttribute != null);
                }

                InspectorPropertyMetadata metadata = InspectorPropertyMetadata.Create(field);
                currentElement.SetMetadata(metadata);

                layout.elements.Add(currentElement);
                layout.propertyNames.Add(currentElement.propertyName);
                layout.propertyMetadata[currentElement.propertyName] = metadata;

                if (inStyledGroup && (foldoutGroupEndAttribute != null || boxGroupEndAttribute != null || toggleFoldoutGroupEndAttribute != null))
                {
                    currentStyledGroupName = null;
                    currentStyledGroupBoxStyle = LoogaBoxStyle.Small;
                    currentStyledGroupDefaultExpanded = true;
                    currentStyledGroupIsFoldout = true;
                    currentStyledGroupIsToggleFoldout = false;
                }
            }
            
            var methodFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var methods = type.GetMethods(methodFlags);

            foreach (var m in methods)
            {
                var buttonAttribute = m.GetCustomAttribute<ButtonAttribute>();
                if (buttonAttribute == null)
                    continue;
                
                string buttonLabel = string.IsNullOrEmpty(buttonAttribute.label) ? ObjectNames.NicifyVariableName(m.Name) : buttonAttribute.label;
                
                layout.buttons.Add(new InspectorButton
                {
                    method = m,
                    label = buttonLabel,
                    drawAtTop = buttonAttribute.drawAtTop,
                    enableIf = buttonAttribute.enableIf,
                    confirmMessage = buttonAttribute.confirmMessage,
                    height = Mathf.Max(1f, buttonAttribute.height),
                    mode = buttonAttribute.mode
                });
            }
            
            _layoutCache[type] = layout;
            return layout;
        }
        
        #endregion
        
        #region Helpers
        private static GUIContent GetPropertyLabel(SerializedProperty property, InspectorPropertyMetadata metadata)
        {
            return metadata?.label ?? PropertyUtils.GetLabel(property);
        }

        private static GUIContent GetPropertyFieldLabel(SerializedProperty property, InspectorPropertyMetadata metadata)
        {
            return PropertyUtils.GetFittedLabel(GetPropertyLabel(property, metadata));
        }
        private static LoogaInspectorMessageAttribute[] GetInspectorMessages(Type inspectedType)
        {
            if (_messageCache.TryGetValue(inspectedType, out LoogaInspectorMessageAttribute[] messages))
                return messages;

            messages = inspectedType.GetCustomAttributes<LoogaInspectorMessageAttribute>(inherit: true).ToArray();
            _messageCache[inspectedType] = messages;
            return messages;
        }

        private static NoticeAttribute[] GetNotices(Type inspectedType)
        {
            if (_noticeCache.TryGetValue(inspectedType, out NoticeAttribute[] notices))
                return notices;

            notices = inspectedType.GetCustomAttributes<NoticeAttribute>(inherit: true).ToArray();
            _noticeCache[inspectedType] = notices;
            return notices;
        }

        private static OpenEditorWindowAttribute[] GetOpenEditorWindowAttributes(Type inspectedType)
        {
            if (_openWindowCache.TryGetValue(inspectedType, out OpenEditorWindowAttribute[] openWindows))
                return openWindows;

            openWindows = inspectedType.GetCustomAttributes<OpenEditorWindowAttribute>(inherit: true).ToArray();
            _openWindowCache[inspectedType] = openWindows;
            return openWindows;
        }

        private static string GetInlineRowId(InspectorPropertyMetadata metadata)
        {
            InlineRowAttribute inlineRow = metadata?.inlineRowAttribute;
            if (inlineRow == null)
                return null;

            return string.IsNullOrWhiteSpace(inlineRow.RowId)
                ? metadata.propertyName
                : inlineRow.RowId;
        }
        private bool IsButtonEnabled(InspectorButton button)
        {
            if (button.mode == LoogaButtonMode.EditModeOnly && EditorApplication.isPlayingOrWillChangePlaymode)
                return false;

            if (button.mode == LoogaButtonMode.PlayModeOnly && !EditorApplication.isPlayingOrWillChangePlaymode)
                return false;

            if (string.IsNullOrWhiteSpace(button.enableIf))
                return true;

            Object[] inspectedTargets = InspectedTargets;
            for (int i = 0; i < inspectedTargets.Length; i++)
            {
                if (PropertyUtils.GetConditionValue(inspectedTargets[i], button.enableIf))
                    return true;
            }

            return false;
        }

        private static bool ShouldInvokeButton(InspectorButton button)
        {
            if (string.IsNullOrWhiteSpace(button.confirmMessage))
                return true;

            return EditorUtility.DisplayDialog(
                button.label,
                button.confirmMessage,
                "Confirm",
                "Cancel");
        }

        private SerializedProperty FindSerializedPropertyByName(List<SerializedProperty> properties, string propertyName)
        {
            if (ReferenceEquals(properties, _rootSerializedProperties))
                return _rootPropertiesByName.TryGetValue(propertyName, out SerializedProperty property)
                    ? property
                    : null;

            for (int i = 0; i < properties.Count; i++)
            {
                if (properties[i].name == propertyName)
                    return properties[i];
            }

            return null;
        }

        private static List<SerializedProperty> CopyPropertiesFromIndex(List<SerializedProperty> properties, int startIndex)
        {
            List<SerializedProperty> copiedProperties = new();
            for (int i = startIndex; i < properties.Count; i++)
                copiedProperties.Add(properties[i]);

            return copiedProperties;
        }

        private static bool LayoutContainsAllProperties(InspectorLayout layout, List<SerializedProperty> properties)
        {
            for (int i = 0; i < properties.Count; i++)
            {
                if (!LayoutContainsProperty(layout, properties[i].name))
                    return false;
            }

            return true;
        }

        private static bool LayoutContainsProperty(InspectorLayout layout, string propertyName)
        {
            for (int i = 0; i < layout.elements.Count; i++)
            {
                if (layout.elements[i].propertyName == propertyName)
                    return true;
            }

            return false;
        }
        private static string GetTabStateKey(Type scopeType, string basePath, int tabGroupIndex)
        {
            string typeKey = scopeType != null ? scopeType.FullName : "UnknownType";
            return $"{typeKey}_{basePath}_{tabGroupIndex}_tab";
        }

        private static string GetFoldoutStateKey(Type scopeType, string basePath, string title)
        {
            string typeKey = scopeType != null ? scopeType.FullName : "UnknownType";
            return $"{typeKey}_{basePath}_{title}_foldout";
        }

        #endregion
    }
}









