using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LoogaSoft.Navigation.Editor
{
    /// <summary>
    /// Moves the main camera to the camera of a Scene view, so the Game view shows the same view with the game look.
    /// The pose is set from code without undo, so the scene is not marked as changed. The original pose comes back when
    /// follow stops, before a scene save, before play mode, and before a script reload. Follow is off in play mode,
    /// where the game owns the camera.
    /// </summary>
    [InitializeOnLoad]
    public static class LoogaGameViewFollow
    {
        // Session state keeps follow on through a script reload. A new editor session starts with follow off.
        private const string EnabledKey = "LoogaSoft.Navigation.GameViewFollow";

        private static SceneView _source;
        private static Camera _camera;
        private static Vector3 _originalPosition;
        private static Quaternion _originalRotation;
        private static float _originalFieldOfView;
        private static float _originalFocalLength;

        /// <summary>Occurs after follow is turned on or off.</summary>
        public static event Action Changed;

        public static bool Enabled => SessionState.GetBool(EnabledKey, false);

        static LoogaGameViewFollow()
        {
            EditorApplication.update += Follow;
            EditorSceneManager.sceneSaving += (scene, _) =>
            {
                if (_camera != null && _camera.gameObject.scene == scene) Release();
            };
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode) Release();
            };
            AssemblyReloadEvents.beforeAssemblyReload += Release;
            EditorApplication.quitting += Release;
        }

        /// <summary>Turns follow on or off. The main camera follows the camera of the source Scene view.</summary>
        public static void SetEnabled(bool enabled, SceneView source)
        {
            _source = source;
            SessionState.SetBool(EnabledKey, enabled);
            if (!enabled) Release();
            Changed?.Invoke();
        }

        // After a release the next update captures the camera again, so follow continues after a save.
        private static void Follow()
        {
            if (!Enabled || EditorApplication.isPlayingOrWillChangePlaymode) return;

            Camera target = Camera.main;
            if (target != _camera)
            {
                Release();
                Capture(target);
            }

            SceneView view = _source != null ? _source : SceneView.lastActiveSceneView;
            if (_camera == null || view == null || view.camera == null) return;

            Transform source = view.camera.transform;
            Transform transform = _camera.transform;
            float fieldOfView = view.orthographic ? _originalFieldOfView : view.camera.fieldOfView;
            if (transform.position == source.position && transform.rotation == source.rotation &&
                Mathf.Approximately(_camera.fieldOfView, fieldOfView))
            {
                return;
            }

            transform.SetPositionAndRotation(source.position, source.rotation);
            _camera.fieldOfView = fieldOfView;
            RepaintGameView();
        }

        private static void Capture(Camera camera)
        {
            if (camera == null) return;
            _camera = camera;
            camera.transform.GetLocalPositionAndRotation(out _originalPosition, out _originalRotation);
            _originalFieldOfView = camera.fieldOfView;
            _originalFocalLength = camera.focalLength;
        }

        // Puts the original pose back. A physical camera gets its focal length back, because the field of view setter
        // changes the focal length.
        private static void Release()
        {
            if (_camera != null)
            {
                _camera.transform.SetLocalPositionAndRotation(_originalPosition, _originalRotation);
                if (_camera.usePhysicalProperties) _camera.focalLength = _originalFocalLength;
                else _camera.fieldOfView = _originalFieldOfView;
                RepaintGameView();
            }
            _camera = null;
        }

        // In edit mode the Game view draws again only after a player loop update.
        private static void RepaintGameView()
        {
            EditorApplication.QueuePlayerLoopUpdate();
        }
    }
}
