using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace LoogaSoft.Navigation.Editor
{
    /// <summary>
    /// Numbered Scene view cameras for each scene. A user saves them to point at one or more views in a request ("view 1
    /// shows ..."). Each scene has its own list, found by the scene asset GUID, so a scene keeps its views when it is
    /// renamed or moved. A view number is unique in its scene. A removed number is not used again, so a number always
    /// points to the same camera. Each view is in one named group. The lists are kept in the UserSettings folder of the
    /// project, so they are per user and not in version control. Each edit can be undone. Tools find a view of the
    /// active scene with <see cref="TryFind"/>.
    /// </summary>
    [FilePath("UserSettings/LoogaSavedViews.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class LoogaSavedViews : ScriptableSingleton<LoogaSavedViews>
    {
        /// <summary>The group of a new scene, and of the views that were saved before groups existed.</summary>
        public const string DefaultGroup = "Views";

        // Each undo name starts with this text, so an undo or redo of a view edit writes the file again.
        private const string UndoPrefix = "Saved Views: ";

        [Serializable]
        public struct View
        {
            public Vector3 CameraPosition;
            public Quaternion Rotation;
            public Vector3 Pivot;
            public float Size;
            public float FieldOfView;
            public bool Orthographic;
            public string Scene;
            public string Time;
            // Unique in the scene. A file from before numbers were kept has 0 here.
            public int Number;
            // Optional.
            public string Name;
            public string Group;
        }

        [Serializable]
        private sealed class SceneViews
        {
            public string SceneGuid;
            // The name is not used to find the list. It makes the file easy to read.
            public string SceneName;
            // The order of the group menu. Each view group is in this list.
            public List<string> Groups = new();
            public string ShownGroup;
            // The number of the next new view.
            public int NextNumber;
            public List<View> Views = new();
        }

        private static readonly List<View> NoViews = new();
        private static readonly List<string> DefaultGroups = new() { DefaultGroup };

        [SerializeField] private List<SceneViews> _scenes = new();

        /// <summary>
        /// Occurs after an edit, an undo or redo of an edit, a group change, or an active scene change.
        /// </summary>
        public static event Action Changed;

        /// <summary>The views of the active scene in all groups, in number order.</summary>
        public static IReadOnlyList<View> Views => ViewsOf(ActiveSceneGuid());

        /// <summary>
        /// False when the active scene is not saved as an asset. Such a scene has no GUID to keep views for.
        /// </summary>
        public static bool CanAdd => ActiveSceneGuid().Length > 0;

        /// <summary>
        /// The groups of the active scene, in menu order. A scene without views has only the default group.
        /// </summary>
        public static IReadOnlyList<string> Groups
        {
            get
            {
                SceneViews scene = Find(ActiveSceneGuid());
                return scene != null ? scene.Groups : DefaultGroups;
            }
        }

        /// <summary>The group that the overlay shows. A new view goes into this group.</summary>
        public static string ShownGroup => Find(ActiveSceneGuid())?.ShownGroup ?? DefaultGroup;

        /// <summary>The views of the scene with the asset GUID, in all groups.</summary>
        public static IReadOnlyList<View> ViewsOf(string sceneGuid)
        {
            SceneViews scene = Find(sceneGuid);
            return scene != null ? scene.Views : NoViews;
        }

        /// <summary>Finds the view of the active scene with the number.</summary>
        public static bool TryFind(int number, out View view)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            int index = IndexOf(scene, number);
            view = index >= 0 ? scene.Views[index] : default;
            return index >= 0;
        }

        #region Views
        /// <summary>
        /// Adds the camera of the Scene view to the shown group of the active scene. The view gets the next number.
        /// </summary>
        public static void Add(SceneView sceneView)
        {
            string guid = ActiveSceneGuid();
            if (guid.Length == 0) return;

            Record("Add View");
            SceneViews scene = FindOrCreate(guid);
            View view = Capture(sceneView);
            view.Number = scene.NextNumber++;
            view.Group = scene.ShownGroup;
            scene.Views.Add(view);
            Commit();
        }

        /// <summary>Moves the Scene view to the view of the active scene with the number.</summary>
        public static void Show(SceneView sceneView, int number)
        {
            if (!TryFind(number, out View view)) return;
            sceneView.cameraSettings.fieldOfView = view.FieldOfView;
            sceneView.LookAt(view.Pivot, view.Rotation, view.Size, view.Orthographic, false);
        }

        /// <summary>
        /// Sets the view with the number to the current camera of the Scene view. The number, name, and group stay.
        /// </summary>
        public static void Replace(SceneView sceneView, int number)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            int index = IndexOf(scene, number);
            if (index < 0) return;

            Record("Update View " + number);
            View old = scene.Views[index];
            View view = Capture(sceneView);
            view.Number = old.Number;
            view.Name = old.Name;
            view.Group = old.Group;
            scene.Views[index] = view;
            Commit();
        }

        /// <summary>Sets the name of the view with the number. An empty name removes the name.</summary>
        public static void Rename(int number, string name)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            int index = IndexOf(scene, number);
            if (index < 0) return;

            Record("Rename View " + number);
            View view = scene.Views[index];
            view.Name = (name ?? string.Empty).Trim();
            scene.Views[index] = view;
            Commit();
        }

        /// <summary>Moves the view with the number to another group of the active scene. The number stays.</summary>
        public static void MoveToGroup(int number, string group)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            int index = IndexOf(scene, number);
            if (index < 0 || !scene.Groups.Contains(group)) return;

            Record("Move View " + number);
            View view = scene.Views[index];
            view.Group = group;
            scene.Views[index] = view;
            Commit();
        }

        /// <summary>
        /// Adds a copy of the view with the number to a group of the active scene. The copy gets the next number.
        /// </summary>
        public static void CopyToGroup(int number, string group)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            int index = IndexOf(scene, number);
            if (index < 0 || !scene.Groups.Contains(group)) return;

            Record("Copy View " + number);
            View view = scene.Views[index];
            view.Number = scene.NextNumber++;
            view.Group = group;
            scene.Views.Add(view);
            Commit();
        }

        /// <summary>Removes the view with the number. The number is not used again.</summary>
        public static void Remove(int number)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            int index = IndexOf(scene, number);
            if (index < 0) return;

            Record("Delete View " + number);
            scene.Views.RemoveAt(index);
            Commit();
        }

        /// <summary>Removes all views of the shown group. The views of other groups and other scenes stay.</summary>
        public static void Clear()
        {
            SceneViews scene = Find(ActiveSceneGuid());
            if (scene == null) return;

            Record("Clear " + scene.ShownGroup);
            string group = scene.ShownGroup;
            scene.Views.RemoveAll(view => view.Group == group);
            Commit();
        }
        #endregion

        #region Groups
        /// <summary>Sets the group that the overlay shows. This change is not recorded for undo.</summary>
        public static void ShowGroup(string group)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            if (scene == null || !scene.Groups.Contains(group) || scene.ShownGroup == group) return;

            scene.ShownGroup = group;
            Commit();
        }

        /// <summary>
        /// Adds an empty group to the active scene and shows it. False when the name is empty or used.
        /// </summary>
        public static bool AddGroup(string name)
        {
            string guid = ActiveSceneGuid();
            name = CleanGroupName(name);
            if (guid.Length == 0 || name.Length == 0) return false;
            if (Find(guid)?.Groups.Contains(name) ?? name == DefaultGroup) return false;

            Record("Add Group " + name);
            SceneViews scene = FindOrCreate(guid);
            scene.Groups.Add(name);
            scene.ShownGroup = name;
            Commit();
            return true;
        }

        /// <summary>
        /// Renames a group of the active scene. The views stay in the group. False when the new name is empty or used.
        /// </summary>
        public static bool RenameGroup(string group, string name)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            name = CleanGroupName(name);
            if (scene == null || name.Length == 0) return false;
            if (name == group) return true;
            int groupIndex = scene.Groups.IndexOf(group);
            if (groupIndex < 0 || scene.Groups.Contains(name)) return false;

            Record("Rename Group " + group);
            scene.Groups[groupIndex] = name;
            for (int index = 0; index < scene.Views.Count; index++)
            {
                View view = scene.Views[index];
                if (view.Group == group)
                {
                    view.Group = name;
                    scene.Views[index] = view;
                }
            }
            if (scene.ShownGroup == group)
            {
                scene.ShownGroup = name;
            }
            Commit();
            return true;
        }

        /// <summary>
        /// Removes a group of the active scene and all views in it. The last group cannot be removed.
        /// </summary>
        public static void RemoveGroup(string group)
        {
            SceneViews scene = Find(ActiveSceneGuid());
            if (scene == null || scene.Groups.Count <= 1 || !scene.Groups.Contains(group)) return;

            Record("Delete Group " + group);
            scene.Groups.Remove(group);
            scene.Views.RemoveAll(view => view.Group == group);
            if (scene.ShownGroup == group)
            {
                scene.ShownGroup = scene.Groups[0];
            }
            Commit();
        }
        #endregion

        #region Storage
        private static SceneViews Find(string sceneGuid)
        {
            if (string.IsNullOrEmpty(sceneGuid)) return null;
            foreach (SceneViews scene in instance._scenes)
            {
                if (scene.SceneGuid == sceneGuid)
                {
                    Upgrade(scene);
                    return scene;
                }
            }
            return null;
        }

        private static SceneViews FindOrCreate(string sceneGuid)
        {
            SceneViews scene = Find(sceneGuid);
            if (scene == null)
            {
                scene = new SceneViews { SceneGuid = sceneGuid };
                Upgrade(scene);
                instance._scenes.Add(scene);
            }
            scene.SceneName = SceneManager.GetActiveScene().name;
            return scene;
        }

        // Gives numbers and the default group to views from an older file. The numbers are 1 to n in list order, so they
        // agree with the numbers of the older overlay. This also repairs a file that was edited by hand.
        private static void Upgrade(SceneViews scene)
        {
            scene.Groups ??= new List<string>();
            scene.Views ??= new List<View>();

            int nextNumber = Mathf.Max(scene.NextNumber, 1);
            foreach (View view in scene.Views)
            {
                nextNumber = Mathf.Max(nextNumber, view.Number + 1);
            }

            for (int index = 0; index < scene.Views.Count; index++)
            {
                View view = scene.Views[index];
                if (view.Number <= 0 || string.IsNullOrEmpty(view.Group))
                {
                    if (view.Number <= 0)
                    {
                        view.Number = nextNumber++;
                    }
                    if (string.IsNullOrEmpty(view.Group))
                    {
                        view.Group = DefaultGroup;
                    }
                    scene.Views[index] = view;
                }
                if (!scene.Groups.Contains(view.Group))
                {
                    scene.Groups.Add(view.Group);
                }
            }

            scene.NextNumber = nextNumber;
            if (scene.Groups.Count == 0)
            {
                scene.Groups.Add(DefaultGroup);
            }
            if (!scene.Groups.Contains(scene.ShownGroup))
            {
                scene.ShownGroup = scene.Groups[0];
            }
        }

        private static int IndexOf(SceneViews scene, int number)
        {
            if (scene == null) return -1;
            for (int index = 0; index < scene.Views.Count; index++)
            {
                if (scene.Views[index].Number == number) return index;
            }
            return -1;
        }

        private static View Capture(SceneView sceneView)
        {
            Scene active = SceneManager.GetActiveScene();
            return new View
            {
                CameraPosition = sceneView.camera.transform.position,
                Rotation = sceneView.rotation,
                Pivot = sceneView.pivot,
                Size = sceneView.size,
                FieldOfView = sceneView.cameraSettings.fieldOfView,
                Orthographic = sceneView.orthographic,
                Scene = active.name,
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            };
        }

        // A slash makes a submenu in the menus of the overlay.
        private static string CleanGroupName(string name)
        {
            return (name ?? string.Empty).Trim().Replace('/', '-');
        }

        private static void Record(string action)
        {
            Undo.RecordObject(instance, UndoPrefix + action);
        }

        private static void Commit()
        {
            instance.Save(true);
            Changed?.Invoke();
        }

        // Undo changes the object in memory only. The file must be written again, and the overlay must refresh.
        private static void OnUndoRedo(in UndoRedoInfo undo)
        {
            if (undo.undoName == null || !undo.undoName.StartsWith(UndoPrefix, StringComparison.Ordinal)) return;
            Commit();
        }
        #endregion

        private static string ActiveSceneGuid()
        {
            // Empty for a scene that is not saved as an asset.
            string path = SceneManager.GetActiveScene().path;
            return string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path);
        }

        // The overlay shows the views of the active scene, so it must refresh when that scene changes. A new scene gets
        // its GUID when it is first saved.
        [InitializeOnLoadMethod]
        private static void Watch()
        {
            EditorSceneManager.activeSceneChangedInEditMode += (_, _) => Changed?.Invoke();
            SceneManager.activeSceneChanged += (_, _) => Changed?.Invoke();
            EditorSceneManager.sceneSaved += _ => Changed?.Invoke();
            Undo.undoRedoEvent += OnUndoRedo;
        }
    }

    /// <summary>
    /// Scene view overlay "Saved Views". The group menu chooses, adds, renames, or removes a group. + saves the current
    /// view in the shown group. A number button moves the Scene view to that view. A right-click on a number opens the
    /// view menu (update, rename, move, copy, delete). Clear removes all views of the shown group. Game moves the main
    /// camera with this Scene view (<see cref="LoogaGameViewFollow"/>), so the saved views also show in the Game view.
    /// </summary>
    [Overlay(typeof(SceneView), "looga-saved-views", "Saved Views", true)]
    public sealed class LoogaSavedViewsOverlay : Overlay
    {
        // Height of a button, and width of a view button with one or two digits, in pixels.
        private const float ButtonSize = 22f;
        private const float NameFieldWidth = 120f;
        private const DropdownMenuAction.Status CheckedStatus =
            DropdownMenuAction.Status.Normal | DropdownMenuAction.Status.Checked;

        private TextField _nameField;
        private ToolbarMenu _group;
        private Button _add;
        private VisualElement _numbers;
        private Button _clear;
        private Toggle _game;
        // Called with the text when the user pushes Enter in the name field. False keeps the field open.
        private Func<string, bool> _nameAccepted;

        #region Built-in
        public override void OnCreated()
        {
            LoogaSavedViews.Changed += Refresh;
            LoogaGameViewFollow.Changed += Refresh;
        }

        public override void OnWillBeDestroyed()
        {
            LoogaSavedViews.Changed -= Refresh;
            LoogaGameViewFollow.Changed -= Refresh;
        }
        #endregion

        public override VisualElement CreatePanelContent()
        {
            // One row that grows to the right. A wrapping row got a second line that the panel did not make room for,
            // so the buttons were squeezed and their labels were cut.
            var root = new VisualElement();
            root.style.flexDirection = FlexDirection.Row;
            root.style.alignItems = Align.Center;

            root.Add(CreateNameField());

            _group = new ToolbarMenu { tooltip = "Choose, add, rename, or remove a group of views." };
            _group.style.height = ButtonSize;
            _group.style.maxWidth = 140f;
            _group.style.flexShrink = 0f;
            _group.style.marginRight = 2f;
            root.Add(_group);

            _add = new Button(() => LoogaSavedViews.Add(Target())) { text = "+" };
            _add.style.unityFontStyleAndWeight = FontStyle.Bold;
            root.Add(Sized(_add, ButtonSize));

            _numbers = new VisualElement();
            _numbers.style.flexDirection = FlexDirection.Row;
            _numbers.style.flexShrink = 0f;
            root.Add(_numbers);

            _clear = new Button(ClearViews) { text = "Clear" };
            root.Add(Sized(_clear, 44f));

            _game = new Toggle
            {
                text = "Game",
                tooltip = "Move the main camera with this Scene view, so the Game view shows the same view. The camera " +
                    "goes back when this is off, before a save, and before play mode. Off in play mode."
            };
            _game.style.flexShrink = 0f;
            _game.style.marginLeft = 4f;
            _game.RegisterValueChangedCallback(change => LoogaGameViewFollow.SetEnabled(change.newValue, Target()));
            root.Add(_game);

            Refresh();
            return root;
        }

        private void Refresh()
        {
            if (_numbers == null) return;
            bool canAdd = LoogaSavedViews.CanAdd;
            string shown = LoogaSavedViews.ShownGroup;
            _add.SetEnabled(canAdd);
            _group.SetEnabled(canAdd);
            _game.SetValueWithoutNotify(LoogaGameViewFollow.Enabled);
            _add.tooltip = canAdd ? "Save the current view in the group " + shown + "." : "Save the scene first.";
            _clear.tooltip = "Remove all views of the group " + shown + ".";
            _group.text = shown;
            FillGroupMenu(_group.menu, shown);

            _numbers.Clear();
            int count = 0;
            foreach (LoogaSavedViews.View view in LoogaSavedViews.Views)
            {
                if (view.Group == shown)
                {
                    _numbers.Add(CreateViewButton(view));
                    count++;
                }
            }
            _clear.SetEnabled(count > 0);
        }

        #region View Buttons
        private Button CreateViewButton(LoogaSavedViews.View view)
        {
            int number = view.Number;
            string label = number.ToString();
            string name = string.IsNullOrEmpty(view.Name) ? string.Empty : " \"" + view.Name + "\"";
            var button = new Button(() => LoogaSavedViews.Show(Target(), number))
            {
                text = label,
                tooltip = "Go to view " + number + name + " (" + view.Time + "). Right-click for more."
            };
            button.AddManipulator(new ContextualMenuManipulator(evt => FillViewMenu(evt.menu, view)));
            // A number with three or more digits needs a wider button.
            return Sized(button, Mathf.Max(ButtonSize, 8f + 7f * label.Length));
        }

        private void FillViewMenu(DropdownMenu menu, LoogaSavedViews.View view)
        {
            int number = view.Number;
            menu.AppendAction("Go To View " + number, _ => LoogaSavedViews.Show(Target(), number));
            menu.AppendAction("Update To Current View", _ => LoogaSavedViews.Replace(Target(), number));
            menu.AppendAction("Rename...", _ => BeginName("Name of view " + number + ". Leave empty to remove the name.",
                view.Name, name =>
                {
                    LoogaSavedViews.Rename(number, name);
                    return true;
                }));
            menu.AppendSeparator();
            foreach (string group in LoogaSavedViews.Groups)
            {
                string target = group;
                menu.AppendAction("Move To Group/" + group, _ => LoogaSavedViews.MoveToGroup(number, target),
                    group == view.Group ? DropdownMenuAction.Status.Disabled : DropdownMenuAction.Status.Normal);
            }
            foreach (string group in LoogaSavedViews.Groups)
            {
                string target = group;
                menu.AppendAction("Copy To Group/" + group, _ => LoogaSavedViews.CopyToGroup(number, target));
            }
            menu.AppendSeparator();
            menu.AppendAction("Delete View " + number, _ => LoogaSavedViews.Remove(number));
        }
        #endregion

        #region Groups
        private void FillGroupMenu(DropdownMenu menu, string shown)
        {
            menu.ClearItems();
            IReadOnlyList<string> groups = LoogaSavedViews.Groups;
            foreach (string group in groups)
            {
                string target = group;
                menu.AppendAction(group, _ => LoogaSavedViews.ShowGroup(target),
                    group == shown ? CheckedStatus : DropdownMenuAction.Status.Normal);
            }
            menu.AppendSeparator();
            menu.AppendAction("New Group...", _ => BeginName("Name of the new group.", string.Empty,
                LoogaSavedViews.AddGroup));
            menu.AppendAction("Rename Group...", _ => BeginName("New name of the group " + shown + ".", shown,
                name => LoogaSavedViews.RenameGroup(shown, name)));
            menu.AppendAction("Delete Group...", _ => ConfirmRemoveGroup(shown),
                groups.Count > 1 ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
        }

        private static void ConfirmRemoveGroup(string group)
        {
            int count = CountViews(group);
            if (count > 0 && !EditorUtility.DisplayDialog("Saved Views",
                    "Delete the group " + group + " and its " + count + " views? Undo can restore them.", "Delete",
                    "Cancel"))
            {
                return;
            }
            LoogaSavedViews.RemoveGroup(group);
        }

        private static void ClearViews()
        {
            string group = LoogaSavedViews.ShownGroup;
            int count = CountViews(group);
            if (count == 0) return;
            string scene = SceneManager.GetActiveScene().name;
            if (EditorUtility.DisplayDialog("Saved Views",
                    "Remove all " + count + " views of the group " + group + " in " + scene + "? Undo can restore them.",
                    "Clear", "Cancel"))
            {
                LoogaSavedViews.Clear();
            }
        }

        private static int CountViews(string group)
        {
            int count = 0;
            foreach (LoogaSavedViews.View view in LoogaSavedViews.Views)
            {
                if (view.Group == group)
                {
                    count++;
                }
            }
            return count;
        }
        #endregion

        #region Name Field
        // The overlay has no room for a dialog, so names are typed in a field at the start of the row.
        private TextField CreateNameField()
        {
            _nameField = new TextField();
            _nameField.style.width = NameFieldWidth;
            _nameField.style.height = ButtonSize;
            _nameField.style.flexShrink = 0f;
            _nameField.style.marginLeft = 0f;
            _nameField.style.marginRight = 2f;
            _nameField.style.display = DisplayStyle.None;
            _nameField.RegisterCallback<KeyDownEvent>(OnNameKeyDown, TrickleDown.TrickleDown);
            // Focus can move inside the field, so the field closes only when the focus is still outside one update later.
            _nameField.RegisterCallback<FocusOutEvent>(_ => _nameField.schedule.Execute(EndNameIfUnfocused).ExecuteLater(0));
            return _nameField;
        }

        private void BeginName(string tooltip, string value, Func<string, bool> accepted)
        {
            _nameAccepted = accepted;
            _nameField.tooltip = tooltip + " Push Enter to accept or Escape to cancel.";
            _nameField.SetValueWithoutNotify(value ?? string.Empty);
            _nameField.style.display = DisplayStyle.Flex;
            _nameField.schedule.Execute(() =>
            {
                _nameField.Focus();
                _nameField.SelectAll();
            }).ExecuteLater(0);
        }

        private void OnNameKeyDown(KeyDownEvent evt)
        {
            if (evt.keyCode is KeyCode.Return or KeyCode.KeypadEnter)
            {
                // A used or empty group name keeps the field open, so the user can correct it.
                if (_nameAccepted == null || _nameAccepted(_nameField.value))
                {
                    EndName();
                }
                evt.StopImmediatePropagation();
            }
            else if (evt.keyCode == KeyCode.Escape)
            {
                EndName();
                evt.StopImmediatePropagation();
            }
        }

        private void EndNameIfUnfocused()
        {
            Focusable focused = _nameField.panel?.focusController.focusedElement;
            if (focused is VisualElement element && _nameField.Contains(element)) return;
            EndName();
        }

        private void EndName()
        {
            _nameAccepted = null;
            _nameField.style.display = DisplayStyle.None;
        }
        #endregion

        // A button with a fixed size that does not shrink, with the label in the middle.
        private static Button Sized(Button button, float width)
        {
            button.style.width = width;
            button.style.height = ButtonSize;
            button.style.flexShrink = 0f;
            button.style.marginLeft = 1f;
            button.style.marginRight = 1f;
            button.style.paddingLeft = 0f;
            button.style.paddingRight = 0f;
            button.style.unityTextAlign = TextAnchor.MiddleCenter;
            return button;
        }

        // The Scene view that shows this overlay.
        private SceneView Target()
        {
            return containerWindow as SceneView ?? SceneView.lastActiveSceneView;
        }
    }
}
