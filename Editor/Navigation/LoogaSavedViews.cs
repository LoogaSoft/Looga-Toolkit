using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace LoogaSoft.Navigation.Editor
{
    /// <summary>
    /// Numbered Scene view cameras for each scene. A user saves them to point at one or more views in a request ("view 1
    /// shows ..."). Each scene has its own list, found by the scene asset GUID, so a scene keeps its views when it is
    /// renamed or moved. The lists are kept in the UserSettings folder of the project, so they are per user and not in
    /// version control. Tools read the views of the active scene from <see cref="Views"/> to render the same camera.
    /// </summary>
    [FilePath("UserSettings/LoogaSavedViews.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class LoogaSavedViews : ScriptableSingleton<LoogaSavedViews>
    {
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
        }

        [Serializable]
        private sealed class SceneViews
        {
            public string SceneGuid;
            // The name is not used to find the list. It makes the file easy to read.
            public string SceneName;
            public List<View> Views = new();
        }

        private static readonly List<View> NoViews = new();

        [SerializeField] private List<SceneViews> _scenes = new();

        /// <summary>Occurs after a view is added, a list is cleared, or the active scene changes.</summary>
        public static event Action Changed;

        /// <summary>The views of the active scene.</summary>
        public static IReadOnlyList<View> Views => ViewsOf(ActiveSceneGuid());

        /// <summary>False when the active scene is not saved as an asset. Such a scene has no GUID to keep views for.</summary>
        public static bool CanAdd => ActiveSceneGuid().Length > 0;

        /// <summary>The views of the scene with the asset GUID.</summary>
        public static IReadOnlyList<View> ViewsOf(string sceneGuid)
        {
            SceneViews scene = Find(sceneGuid);
            return scene != null ? scene.Views : NoViews;
        }

        /// <summary>Adds the camera of the Scene view to the end of the list of the active scene. The new view number is the list count.</summary>
        public static void Add(SceneView sceneView)
        {
            string guid = ActiveSceneGuid();
            if (guid.Length == 0) return;

            Scene active = SceneManager.GetActiveScene();
            SceneViews scene = Find(guid);
            if (scene == null)
            {
                scene = new SceneViews { SceneGuid = guid };
                instance._scenes.Add(scene);
            }
            scene.SceneName = active.name;

            Transform camera = sceneView.camera.transform;
            scene.Views.Add(new View
            {
                CameraPosition = camera.position,
                Rotation = sceneView.rotation,
                Pivot = sceneView.pivot,
                Size = sceneView.size,
                FieldOfView = sceneView.cameraSettings.fieldOfView,
                Orthographic = sceneView.orthographic,
                Scene = active.name,
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
            });
            instance.Save(true);
            Changed?.Invoke();
        }

        /// <summary>Moves the Scene view to the view of the active scene with the number (1 is the first view).</summary>
        public static void Show(SceneView sceneView, int number)
        {
            View view = Views[number - 1];
            sceneView.cameraSettings.fieldOfView = view.FieldOfView;
            sceneView.LookAt(view.Pivot, view.Rotation, view.Size, view.Orthographic, false);
        }

        /// <summary>Removes all views of the active scene. The views of other scenes stay.</summary>
        public static void Clear()
        {
            SceneViews scene = Find(ActiveSceneGuid());
            if (scene == null) return;
            instance._scenes.Remove(scene);
            instance.Save(true);
            Changed?.Invoke();
        }

        private static SceneViews Find(string sceneGuid)
        {
            if (string.IsNullOrEmpty(sceneGuid)) return null;
            foreach (SceneViews scene in instance._scenes)
            {
                if (scene.SceneGuid == sceneGuid) return scene;
            }
            return null;
        }

        // Empty for a scene that is not saved as an asset.
        private static string ActiveSceneGuid()
        {
            string path = SceneManager.GetActiveScene().path;
            return string.IsNullOrEmpty(path) ? string.Empty : AssetDatabase.AssetPathToGUID(path);
        }

        // The overlay shows the views of the active scene, so it must refresh when that scene changes. A new scene gets
        // its GUID when it is first saved.
        [InitializeOnLoadMethod]
        private static void WatchScenes()
        {
            EditorSceneManager.activeSceneChangedInEditMode += (_, _) => Changed?.Invoke();
            SceneManager.activeSceneChanged += (_, _) => Changed?.Invoke();
            EditorSceneManager.sceneSaved += _ => Changed?.Invoke();
        }
    }

    /// <summary>
    /// Scene view overlay "Saved Views": + saves the current view, a number button moves the Scene view to that view, and
    /// Clear removes all views. The overlay shows the views of the active scene only. Game moves the main camera with this
    /// Scene view (<see cref="LoogaGameViewFollow"/>), so the saved views also show in the Game view.
    /// </summary>
    [Overlay(typeof(SceneView), "looga-saved-views", "Saved Views", true)]
    public sealed class LoogaSavedViewsOverlay : Overlay
    {
        // Width and height of a view button, in pixels.
        private const float ButtonSize = 22f;

        private Button _add;
        private VisualElement _numbers;
        private Toggle _game;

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

            _add = new Button(() => LoogaSavedViews.Add(Target())) { text = "+" };
            _add.style.unityFontStyleAndWeight = FontStyle.Bold;
            root.Add(Sized(_add, ButtonSize));

            _numbers = new VisualElement();
            _numbers.style.flexDirection = FlexDirection.Row;
            _numbers.style.flexShrink = 0f;
            root.Add(_numbers);

            root.Add(Sized(new Button(ClearViews) { text = "Clear", tooltip = "Remove all saved views of this scene." }, 44f));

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
            _add.SetEnabled(canAdd);
            _game.SetValueWithoutNotify(LoogaGameViewFollow.Enabled);
            _add.tooltip = canAdd ? "Save the current view as the next number of this scene." : "Save the scene first.";

            _numbers.Clear();
            IReadOnlyList<LoogaSavedViews.View> views = LoogaSavedViews.Views;
            for (int index = 0; index < views.Count; index++)
            {
                int number = index + 1;
                var button = new Button(() => LoogaSavedViews.Show(Target(), number))
                {
                    text = number.ToString(),
                    tooltip = "Go to view " + number + " (" + views[index].Time + ")."
                };
                _numbers.Add(Sized(button, ButtonSize));
            }
        }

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

        private static void ClearViews()
        {
            int count = LoogaSavedViews.Views.Count;
            if (count == 0) return;
            string scene = SceneManager.GetActiveScene().name;
            if (EditorUtility.DisplayDialog("Saved Views", "Remove all " + count + " saved views of " + scene + "?",
                    "Clear", "Cancel"))
            {
                LoogaSavedViews.Clear();
            }
        }
    }
}
