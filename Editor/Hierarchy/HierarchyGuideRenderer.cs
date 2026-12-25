using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Hierarchy.Editor
{
    /// <summary>
    /// Coordinates all lightweight row decorations in every Hierarchy window.
    /// </summary>
    [InitializeOnLoad]
    internal static class HierarchyGuideRenderer
    {
        // Unity 6 Hierarchy rows advance one tree level by 14 points.
        private const float IndentWidth = 14f;
        private const float ParentElbowLength = IndentWidth * 0.5f;

        private static readonly HashSet<EntityId> SelectedInstanceIds = new();
        private static readonly List<BranchTarget> SelectedBranches = new();
        private static readonly HashSet<EntityId> VisibleRowIds = new();
        private static readonly HashSet<EntityId> PendingVisibleRowIds = new();
        private static readonly HashSet<EntityId> VisibleParentIds = new();
        private static readonly HashSet<EntityId> PendingVisibleParentIds = new();
        private static readonly HashSet<EntityId> ExpandedParentIds = new();
        private static readonly HashSet<EntityId> PendingExpandedParentIds = new();
        // Cached callbacks. A method group allocates a new delegate on each repaint.
        private static readonly EditorApplication.CallbackFunction CommitVisibleParentsCallback = CommitVisibleParents;
        private static readonly EditorApplication.CallbackFunction CommitHoveredBranchCallback = CommitHoveredBranch;

        private static readonly PropertyInfo LastInteractedHierarchyProperty;
        private static readonly PropertyInfo SceneHierarchyProperty;
        private static readonly MethodInfo GetExpandedGameObjectsMethod;

        private static BranchTarget _hoveredBranch;
        private static BranchTarget _pendingHoveredBranch;
        private static Vector2 _lastHierarchyMousePosition = new(float.NaN, float.NaN);
        private static bool _hoverCommitScheduled;
        private static bool _visibleParentsCommitScheduled;
        private static bool _expandedStateInitialized;

        static HierarchyGuideRenderer()
        {
#if UNITY_6000_7_OR_NEWER
            EditorApplication.hierarchyWindowItemByEntityIdOnGUI -= DrawRow;
            EditorApplication.hierarchyWindowItemByEntityIdOnGUI += DrawRow;
#else
            EditorApplication.hierarchyWindowItemOnGUI -= DrawRowByInstanceId;
            EditorApplication.hierarchyWindowItemOnGUI += DrawRowByInstanceId;
#endif
            Selection.selectionChanged -= CacheSelection;
            Selection.selectionChanged += CacheSelection;
            EditorApplication.hierarchyChanged -= CacheSelection;
            EditorApplication.hierarchyChanged += CacheSelection;
            EditorApplication.update -= PollExpandedParents;
            EditorApplication.update += PollExpandedParents;

            System.Type hierarchyWindowType = typeof(EditorWindow).Assembly.GetType(
                "UnityEditor.SceneHierarchyWindow");
            System.Type sceneHierarchyType = typeof(EditorWindow).Assembly.GetType(
                "UnityEditor.SceneHierarchy");
            LastInteractedHierarchyProperty = hierarchyWindowType?.GetProperty(
                "lastInteractedHierarchyWindow",
                BindingFlags.Public | BindingFlags.Static);
            SceneHierarchyProperty = hierarchyWindowType?.GetProperty(
                "sceneHierarchy",
                BindingFlags.Public | BindingFlags.Instance);
            GetExpandedGameObjectsMethod = sceneHierarchyType?.GetMethod(
                "GetExpandedGameObjects",
                BindingFlags.Public | BindingFlags.Instance);
            CacheSelection();
        }

#if !UNITY_6000_7_OR_NEWER
        // The hierarchy callback supplies an instance ID before Unity 6.7.
        private static void DrawRowByInstanceId(int instanceId, Rect rowRect)
        {
            DrawRow(EditorUtility.EntityIdToObject(instanceId), rowRect);
        }
#endif

        private static void DrawRow(EntityId entityId, Rect rowRect)
        {
            DrawRow(EditorUtility.EntityIdToObject(entityId), rowRect);
        }

        private static void DrawRow(Object hierarchyObject, Rect rowRect)
        {
            HierarchyGuideSettings settings = HierarchyGuideSettings.instance;
            if (hierarchyObject is not GameObject gameObject)
            {
                return;
            }

            HierarchyInteractionHandler.Handle(gameObject, rowRect);

            TrackHoveredRow(gameObject, rowRect, settings);
            TrackVisibleRow(gameObject);

            if (settings.ShowPresentation && HierarchyPresentationRenderer.Draw(gameObject, rowRect))
            {
                return;
            }

            if (Event.current.type == EventType.Repaint)
            {
                if (settings.Enabled)
                {
                    DrawGuides(gameObject, rowRect, settings);
                }

            }

            if (settings.ShowComponentIcons)
            {
                HierarchyComponentRenderer.Draw(gameObject, rowRect, settings.MaximumComponentIcons);
            }

        }

        private static void DrawGuides(
            GameObject gameObject,
            Rect rowRect,
            HierarchyGuideSettings settings)
        {

            Transform item = gameObject.transform;
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            float thickness = settings.Thickness / pixelsPerPoint;
            float currentGuideX = ResolveGuideX(rowRect.x);
            float centerY = SnapToPixel(rowRect.center.y, pixelsPerPoint);
            Color color = settings.ResolveColor();

            if (item.parent != null)
            {
                DrawAncestorContinuations(item, rowRect, thickness, color, pixelsPerPoint);
                DrawParentConnector(
                    item,
                    rowRect,
                    centerY,
                    thickness,
                    color,
                    pixelsPerPoint);
            }

            EntityId gameObjectId = gameObject.GetEntityId();
            if (VisibleParentIds.Contains(gameObjectId) && IsExpandedParent(gameObjectId))
            {
                DrawVertical(currentGuideX, centerY, rowRect.yMax, thickness, color, pixelsPerPoint);
                DrawHorizontal(
                    currentGuideX,
                    currentGuideX + ParentElbowLength,
                    centerY,
                    thickness,
                    color,
                    pixelsPerPoint);
            }

            if (!settings.HighlightInteractiveBranches)
            {
                return;
            }

            int itemDepth = GetDepth(item);
            EntityId hoveredId = _hoveredBranch.InstanceId;
            if (IsBranchVisible(_hoveredBranch) && !SelectedInstanceIds.Contains(hoveredId))
            {
                DrawInteractiveBranchSegment(
                    item,
                    itemDepth,
                    rowRect,
                    _hoveredBranch,
                    thickness + (1f / pixelsPerPoint),
                    settings.ResolveHoverColor(),
                    pixelsPerPoint);
            }

            for (int i = 0; i < SelectedBranches.Count; i++)
            {
                if (!IsBranchVisible(SelectedBranches[i]))
                {
                    continue;
                }

                DrawInteractiveBranchSegment(
                    item,
                    itemDepth,
                    rowRect,
                    SelectedBranches[i],
                    thickness + (1f / pixelsPerPoint),
                    settings.ResolveSelectedColor(),
                    pixelsPerPoint);
            }
        }

        private static void CacheSelection()
        {
            SelectedInstanceIds.Clear();
            SelectedBranches.Clear();
            GameObject[] selectedObjects = Selection.gameObjects;
            for (int i = 0; i < selectedObjects.Length; i++)
            {
                GameObject selectedObject = selectedObjects[i];
                SelectedInstanceIds.Add(selectedObject.GetEntityId());
                SelectedBranches.Add(new BranchTarget(selectedObject.transform));
            }

            EditorApplication.RepaintHierarchyWindow();
        }

        private static void TrackHoveredRow(
            GameObject gameObject,
            Rect rowRect,
            HierarchyGuideSettings settings)
        {
            if (!settings.HighlightInteractiveBranches)
            {
                return;
            }

            Event currentEvent = Event.current;
            if (currentEvent.type == EventType.MouseLeaveWindow)
            {
                _pendingHoveredBranch = default;
                SetHoveredBranch(default);
                return;
            }

            if (currentEvent.type != EventType.MouseMove && currentEvent.type != EventType.Repaint)
            {
                return;
            }

            Vector2 mousePosition = currentEvent.mousePosition;
            if (float.IsNaN(_lastHierarchyMousePosition.x) ||
                (mousePosition - _lastHierarchyMousePosition).sqrMagnitude > 0.01f)
            {
                _lastHierarchyMousePosition = mousePosition;
                _pendingHoveredBranch = default;
                ScheduleHoverCommit();
            }

            if (rowRect.Contains(mousePosition))
            {
                BranchTarget hoveredBranch = new(gameObject.transform);
                _pendingHoveredBranch = hoveredBranch;
                SetHoveredBranch(hoveredBranch);
            }
        }

        private static void TrackVisibleRow(GameObject gameObject)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            PendingVisibleRowIds.Add(gameObject.GetEntityId());
            Transform parent = gameObject.transform.parent;
            if (parent != null)
            {
                PendingVisibleParentIds.Add(parent.gameObject.GetEntityId());
            }

            if (_visibleParentsCommitScheduled)
            {
                return;
            }

            _visibleParentsCommitScheduled = true;
            EditorApplication.delayCall += CommitVisibleParentsCallback;
        }

        private static void PollExpandedParents()
        {
            if (LastInteractedHierarchyProperty == null ||
                SceneHierarchyProperty == null ||
                GetExpandedGameObjectsMethod == null)
            {
                return;
            }

            object hierarchyWindow = LastInteractedHierarchyProperty.GetValue(null);
            object sceneHierarchy = hierarchyWindow != null
                ? SceneHierarchyProperty.GetValue(hierarchyWindow)
                : null;
            if (sceneHierarchy == null ||
                GetExpandedGameObjectsMethod.Invoke(sceneHierarchy, null) is not
                    List<GameObject> expandedObjects)
            {
                return;
            }

            PendingExpandedParentIds.Clear();
            for (int i = 0; i < expandedObjects.Count; i++)
            {
                GameObject expandedObject = expandedObjects[i];
                if (expandedObject != null)
                {
                    PendingExpandedParentIds.Add(expandedObject.GetEntityId());
                }
            }

            bool changed = !_expandedStateInitialized ||
                           !SameIds(ExpandedParentIds, PendingExpandedParentIds);
            if (!changed)
            {
                return;
            }

            _expandedStateInitialized = true;
            CopyIds(PendingExpandedParentIds, ExpandedParentIds);
            VisibleParentIds.IntersectWith(ExpandedParentIds);
            PendingVisibleParentIds.IntersectWith(ExpandedParentIds);
            EditorApplication.RepaintHierarchyWindow();
        }

        // HashSet.SetEquals and UnionWith take IEnumerable and box the enumerator. These loops make no garbage.
        private static bool SameIds(HashSet<EntityId> current, HashSet<EntityId> pending)
        {
            if (current.Count != pending.Count)
            {
                return false;
            }

            foreach (EntityId id in pending)
            {
                if (!current.Contains(id))
                {
                    return false;
                }
            }

            return true;
        }

        private static void CopyIds(HashSet<EntityId> source, HashSet<EntityId> target)
        {
            target.Clear();
            foreach (EntityId id in source)
            {
                target.Add(id);
            }
        }

        internal static bool IsExpanded(GameObject gameObject)
        {
            return gameObject != null && IsExpandedParent(gameObject.GetEntityId());
        }

        private static bool IsExpandedParent(EntityId instanceId)
        {
            return !_expandedStateInitialized || ExpandedParentIds.Contains(instanceId);
        }

        private static bool AreAncestorsExpanded(Transform item)
        {
            if (!_expandedStateInitialized)
            {
                return true;
            }

            Transform ancestor = item.parent;
            while (ancestor != null)
            {
                if (!ExpandedParentIds.Contains(ancestor.gameObject.GetEntityId()))
                {
                    return false;
                }

                ancestor = ancestor.parent;
            }

            return true;
        }

        private static void CommitVisibleParents()
        {
            _visibleParentsCommitScheduled = false;
            bool changed = !SameIds(VisibleRowIds, PendingVisibleRowIds) ||
                           !SameIds(VisibleParentIds, PendingVisibleParentIds);

            CopyIds(PendingVisibleRowIds, VisibleRowIds);
            PendingVisibleRowIds.Clear();

            CopyIds(PendingVisibleParentIds, VisibleParentIds);
            PendingVisibleParentIds.Clear();

            if (changed)
            {
                EditorApplication.RepaintHierarchyWindow();
            }
        }

        private static bool IsBranchVisible(BranchTarget branch)
        {
            return branch.IsValid &&
                   VisibleRowIds.Contains(branch.InstanceId) &&
                   AreAncestorsExpanded(branch.Item);
        }

        private static void ScheduleHoverCommit()
        {
            if (_hoverCommitScheduled)
            {
                return;
            }

            _hoverCommitScheduled = true;
            EditorApplication.delayCall += CommitHoveredBranchCallback;
        }

        private static void CommitHoveredBranch()
        {
            _hoverCommitScheduled = false;
            SetHoveredBranch(_pendingHoveredBranch);
        }

        private static void SetHoveredBranch(BranchTarget branch)
        {
            if (_hoveredBranch.InstanceId == branch.InstanceId)
            {
                return;
            }

            _hoveredBranch = branch;
            EditorApplication.RepaintHierarchyWindow();
        }

        private static void DrawInteractiveBranchSegment(
            Transform item,
            int itemDepth,
            Rect rowRect,
            BranchTarget target,
            float thickness,
            Color color,
            float pixelsPerPoint)
        {
            if (!target.IsValid)
            {
                return;
            }

            int levelsUp = itemDepth - target.Depth + 1;
            float parentGuideX = ResolveGuideX(rowRect.x, levelsUp);
            float centerY = rowRect.center.y;

            if (item == target.Parent)
            {
                DrawVertical(parentGuideX, centerY, rowRect.yMax, thickness, color, pixelsPerPoint);
                DrawHorizontal(
                    parentGuideX,
                    parentGuideX + ParentElbowLength,
                    centerY,
                    thickness,
                    color,
                    pixelsPerPoint);
                return;
            }

            if (item == target.Item)
            {
                float currentGuideX = ResolveObjectConnectorEnd(item, rowRect);
                DrawVertical(parentGuideX, rowRect.yMin, centerY, thickness, color, pixelsPerPoint);
                DrawHorizontal(parentGuideX, currentGuideX, centerY, thickness, color, pixelsPerPoint);
                return;
            }

            if (IsInPrecedingSiblingSubtree(item, target.Parent, target.SiblingIndex))
            {
                DrawVertical(parentGuideX, rowRect.yMin, rowRect.yMax, thickness, color, pixelsPerPoint);
            }
        }

        private static bool IsInPrecedingSiblingSubtree(
            Transform item,
            Transform targetParent,
            int targetSiblingIndex)
        {
            Transform branch = item;
            while (branch != null && branch.parent != targetParent)
            {
                branch = branch.parent;
            }

            return branch != null &&
                   branch.parent == targetParent &&
                   branch.GetSiblingIndex() < targetSiblingIndex;
        }

        private static int GetDepth(Transform item)
        {
            int depth = 0;
            while (item.parent != null)
            {
                depth++;
                item = item.parent;
            }

            return depth;
        }

        private static void DrawAncestorContinuations(
            Transform item,
            Rect rowRect,
            float thickness,
            Color color,
            float pixelsPerPoint)
        {
            Transform branch = item.parent;
            int levelsUp = 2;

            while (branch.parent != null)
            {
                if (HasFollowingSibling(branch))
                {
                    float guideX = ResolveGuideX(rowRect.x, levelsUp);
                    DrawVertical(guideX, rowRect.yMin, rowRect.yMax, thickness, color, pixelsPerPoint);
                }

                branch = branch.parent;
                levelsUp++;
            }
        }

        private static void DrawParentConnector(
            Transform item,
            Rect rowRect,
            float centerY,
            float thickness,
            Color color,
            float pixelsPerPoint)
        {
            float parentGuideX = ResolveGuideX(rowRect.x, 1);
            float top = rowRect.yMin;

            float bottom = HasFollowingSibling(item) ? rowRect.yMax : centerY;
            DrawVertical(parentGuideX, top, bottom, thickness, color, pixelsPerPoint);
            DrawHorizontal(
                parentGuideX,
                ResolveObjectConnectorEnd(item, rowRect),
                centerY,
                thickness,
                color,
                pixelsPerPoint);
        }

        private static float ResolveObjectConnectorEnd(Transform item, Rect rowRect)
        {
            // Unity reserves a foldout column for every row. Leaf objects have no triangle, so use
            // half of that empty column while keeping branch rows clear of their foldout control.
            float reservedFoldoutSpace = item.childCount > 0
                ? IndentWidth
                : ParentElbowLength;
            return rowRect.x - reservedFoldoutSpace;
        }

        private static float ResolveGuideX(float rowX, int levelsUp = 0)
        {
            return rowX - IndentWidth - ParentElbowLength - IndentWidth * levelsUp;
        }

        private static bool HasFollowingSibling(Transform item)
        {
            return item.parent != null && item.GetSiblingIndex() < item.parent.childCount - 1;
        }

        private static void DrawVertical(
            float x,
            float yMin,
            float yMax,
            float thickness,
            Color color,
            float pixelsPerPoint)
        {
            float snappedX = SnapToPixel(x, pixelsPerPoint);
            float snappedYMin = SnapToPixel(yMin, pixelsPerPoint);
            float snappedYMax = SnapToPixel(yMax, pixelsPerPoint);
            EditorGUI.DrawRect(new Rect(snappedX, snappedYMin, thickness, snappedYMax - snappedYMin), color);
        }

        private static void DrawHorizontal(
            float xMin,
            float xMax,
            float y,
            float thickness,
            Color color,
            float pixelsPerPoint)
        {
            float snappedXMin = SnapToPixel(xMin, pixelsPerPoint);
            float snappedXMax = SnapToPixel(xMax, pixelsPerPoint);
            float snappedY = SnapToPixel(y, pixelsPerPoint);
            EditorGUI.DrawRect(new Rect(snappedXMin, snappedY, snappedXMax - snappedXMin, thickness), color);
        }

        private static float SnapToPixel(float value, float pixelsPerPoint)
        {
            return Mathf.Round(value * pixelsPerPoint) / pixelsPerPoint;
        }

        private readonly struct BranchTarget
        {
            public BranchTarget(Transform item)
            {
                Item = item;
                Parent = item != null ? item.parent : null;
                SiblingIndex = item != null ? item.GetSiblingIndex() : -1;
                Depth = item != null ? GetDepth(item) : 0;
                InstanceId = item != null ? item.gameObject.GetEntityId() : EntityId.None;
            }

            public Transform Item { get; }

            public Transform Parent { get; }

            public int SiblingIndex { get; }

            public int Depth { get; }

            public EntityId InstanceId { get; }

            public bool IsValid => Item != null && Parent != null;
        }
    }
}
