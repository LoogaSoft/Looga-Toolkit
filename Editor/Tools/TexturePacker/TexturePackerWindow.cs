using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Inspector.Runtime;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LoogaSoft.Tools.Editor
{
    /// <summary>
    /// Packs channels of several textures into one texture, or writes the channels of one texture to separate textures.
    /// The window has no fixed layout. Users configure each channel and can save layouts as project presets.
    /// </summary>
    public sealed class TexturePackerWindow : EditorWindow
    {
        private const string MenuPath = "LoogaSoft/Toolkit/Texture Packer";
        private const float ThumbnailSize = 64f;
        private const float PreviewDisplaySize = 80f;
        private const int PreviewResolution = 128;
        private const float ChannelLabelWidth = 105f;
        private static readonly string[] TabNames = { "Pack", "Unpack" };
        private static readonly string[] ChannelNames = { "Red", "Green", "Blue", "Alpha" };
        private static readonly string[] ChannelLetters = { "R", "G", "B", "A" };
        private static readonly string[] SourceChannelNames = { "R", "G", "B", "A", "Gray" };
        private static readonly int[] ResolutionValues = { 0, 256, 512, 1024, 2048, 4096, 8192 };
        private static readonly string[] ResolutionNames = { "Largest Input", "256", "512", "1024", "2048", "4096", "8192" };

        [Serializable]
        private sealed class UnpackChannelSettings
        {
            [SerializeField] private bool _export = true;
            [SerializeField] private string _label = "";
            [SerializeField] private bool _invert;
            [SerializeField] private TextureTransform _transform = new();

            public bool Export { get => _export; set => _export = value; }
            public string Label { get => _label; set => _label = value ?? ""; }
            public bool Invert { get => _invert; set => _invert = value; }
            public TextureTransform Transform => _transform ??= new TextureTransform();
        }

        private sealed class ChannelPreview
        {
            public Texture2D Texture;
            public int Hash;
        }

        [SerializeField] private int _tab;
        [SerializeField] private PackChannelSettings[] _packChannels = TexturePackPreset.CreateChannels();
        [SerializeField] private string _packFileSuffix = "_Packed";
        [SerializeField] private string _packFileName = "";
        [SerializeField] private TextureBakeSettings _packOutput = new();
        [SerializeField] private int _presetIndex = -1;
        [SerializeField] private string _newPresetName = "";
        [SerializeField] private Texture2D _unpackSource;
        [SerializeField] private bool _unpackCustomPrefix;
        [SerializeField] private string _unpackPrefix = "";
        [SerializeField] private UnpackChannelSettings[] _unpackChannels = { new(), new(), new(), new() };
        [SerializeField] private TextureBakeSettings _unpackOutput = new();
        [SerializeField] private bool _unpackSingleChannel = true;
        [SerializeField] private bool _repackEnabled;
        [SerializeField] private PackChannelSettings[] _repackChannels = CreateRepackChannels();
        [SerializeField] private string _repackFileSuffix = "_Repacked";
        [SerializeField] private string _repackFileName = "";

        private readonly Dictionary<string, ChannelPreview> _previews = new();
        private Vector2 _scroll;

        [MenuItem(MenuPath, priority = 25)]
        public static void ShowWindow()
        {
            GetWindow<TexturePackerWindow>("Texture Packer");
        }

        #region Built-in
        private void OnDisable()
        {
            foreach (ChannelPreview preview in _previews.Values)
            {
                DestroyImmediate(preview.Texture);
            }
            _previews.Clear();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(4f);
            _tab = LoogaGUILayout.Tabs(_tab, TabNames, "LoogaSoft.TexturePacker.Tabs");
            EditorGUILayout.Space(4f);
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            if (_tab == 0)
            {
                DrawPackTab();
            }
            else
            {
                DrawUnpackTab();
            }
            EditorGUILayout.EndScrollView();
        }
        #endregion

        #region Pack
        private void DrawPackTab()
        {
            DrawPresets();
            LoogaGUILayout.BoxLarge("Channels", () =>
            {
                var fillContent = new GUIContent("Fill Texture Channels",
                    "Assigns one texture to every channel with the Texture input. Use it to repack an existing packed texture.");
                var fill = (Texture2D)EditorGUILayout.ObjectField(fillContent, null, typeof(Texture2D), false);
                if (fill)
                {
                    foreach (PackChannelSettings channel in _packChannels.Where(channel => channel.Input == PackChannelInput.Texture))
                    {
                        channel.Texture = fill;
                    }
                }

                for (int i = 0; i < _packChannels.Length; i++)
                {
                    DrawPackChannel(_packChannels[i], i, "Pack", true);
                }
            });

            LoogaGUILayout.BoxLarge("Output", () =>
            {
                _packFileName = EditorGUILayout.TextField(new GUIContent("File Name", "Empty uses the automatic name."), _packFileName);
                if (string.IsNullOrWhiteSpace(_packFileName))
                {
                    EditorGUILayout.LabelField(" ", "Automatic: " + GetPackFileName(), EditorStyles.miniLabel);
                }
                DrawOutputSettings(_packOutput, GetFirstPackTexture());
            });

            if (GUILayout.Button("Bake Packed Texture", GUILayout.Height(30f)))
            {
                BakePack();
            }
        }

        // The Repack section hides the texture field because all its channels read the unpack source.
        private void DrawPackChannel(PackChannelSettings channel, int index, string previewKey, bool showTextureField)
        {
            string title = string.IsNullOrWhiteSpace(channel.Label) ? ChannelNames[index] : ChannelNames[index] + " - " + channel.Label;
            LoogaGUILayout.BoxSmall(title, () =>
            {
                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = ChannelLabelWidth;
                EditorGUILayout.BeginHorizontal();
                if (showTextureField && channel.Input == PackChannelInput.Texture)
                {
                    channel.Texture = (Texture2D)EditorGUILayout.ObjectField(channel.Texture, typeof(Texture2D), false,
                        GUILayout.Width(ThumbnailSize), GUILayout.Height(ThumbnailSize));
                }

                EditorGUILayout.BeginVertical();
                channel.Label = EditorGUILayout.TextField(new GUIContent("Label", "Name of the data in this channel."), channel.Label);
                channel.Input = (PackChannelInput)EditorGUILayout.EnumPopup(
                    new GUIContent("Input", "Texture reads a channel of a texture. Constant fills the channel with one value."), channel.Input);
                if (channel.Input == PackChannelInput.Texture)
                {
                    channel.SourceChannel = DrawSourceChannel(channel.SourceChannel);
                    channel.Invert = EditorGUILayout.Toggle(new GUIContent("Invert", "Writes 1 - value. Use it to convert roughness to smoothness."),
                        channel.Invert);
                    DrawTransform(channel.Transform);
                    if (showTextureField && !channel.Texture)
                    {
                        channel.Constant = EditorGUILayout.Slider(new GUIContent("Empty Value", "Value of this channel while no texture is assigned."),
                            channel.Constant, 0f, 1f);
                    }
                }
                else
                {
                    channel.Constant = EditorGUILayout.Slider("Value", channel.Constant, 0f, 1f);
                }
                EditorGUILayout.EndVertical();

                DrawPreview(GetPackPreview(channel, previewKey + index));
                EditorGUILayout.EndHorizontal();
                EditorGUIUtility.labelWidth = labelWidth;

                if (showTextureField && channel.Input == PackChannelInput.Texture)
                {
                    DrawTextureNotices(channel.Texture);
                }
            });
        }

        private Texture2D GetPackPreview(PackChannelSettings channel, string key)
        {
            TextureTransform transform = channel.Transform;
            Texture2D texture = channel.UsesTexture ? channel.Texture : null;
            int hash = HashCode.Combine(GetTextureHash(texture), channel.SourceChannel, channel.Invert, channel.Constant,
                transform.QuarterTurns, transform.FlipHorizontal, transform.FlipVertical);
            Vector2Int size = GetPreviewSize(texture ? transform.GetOutputSize(TextureChannelBaker.GetSize(texture)) : Vector2Int.one);
            return GetPreview(key, hash, size, previewSize => TextureChannelBaker.GetChannelValues(channel, previewSize));
        }

        private void BakePack()
        {
            string fileName = GetPackFileName();
            if (!IsValidFileName(fileName))
                return;

            string path = ResolveFolder(_packOutput, GetFirstPackTexture()) + "/" + fileName + _packOutput.Extension;
            if (!ConfirmOverwrite(new[] { path }))
                return;

            try
            {
                EditorUtility.DisplayProgressBar("Texture Packer", "Packing " + path, 0.5f);
                PingAsset(TextureChannelBaker.Pack(_packChannels, path, _packOutput));
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorUtility.DisplayDialog("Texture Packer", "The texture could not be packed. " + exception.Message, "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        private string GetPackFileName()
        {
            if (!string.IsNullOrWhiteSpace(_packFileName))
                return _packFileName.Trim();

            Texture2D first = GetFirstPackTexture();
            return (first ? TrimLastNameSegment(first.name) : "Packed") + _packFileSuffix;
        }

        private Texture2D GetFirstPackTexture()
        {
            return _packChannels.Where(channel => channel.UsesTexture).Select(channel => channel.Texture).FirstOrDefault();
        }
        #endregion

        #region Presets
        private void DrawPresets()
        {
            TexturePackerPresets presets = TexturePackerPresets.instance;
            LoogaGUILayout.BoxLarge("Preset", () =>
            {
                string[] names = new[] { "None" }.Concat(presets.Presets.Select(preset => preset.Name)).ToArray();
                _presetIndex = Mathf.Clamp(_presetIndex, -1, presets.Presets.Count - 1);
                int selected = EditorGUILayout.Popup(new GUIContent("Preset",
                    "Applies the channel settings of a project preset. Textures, rotations, and flips stay as they are."), _presetIndex + 1, names) - 1;
                if (selected != _presetIndex)
                {
                    _presetIndex = selected;
                    if (_presetIndex >= 0)
                    {
                        ApplyPreset(presets.Presets[_presetIndex], _packChannels);
                        _packFileSuffix = presets.Presets[_presetIndex].FileSuffix;
                    }
                }

                _packFileSuffix = EditorGUILayout.TextField(new GUIContent("File Suffix", "Added to the automatic file name."), _packFileSuffix);

                EditorGUILayout.BeginHorizontal();
                _newPresetName = EditorGUILayout.TextField(new GUIContent("New Preset Name"), _newPresetName);
                using (new EditorGUI.DisabledScope(string.IsNullOrWhiteSpace(_newPresetName)))
                {
                    if (GUILayout.Button("Save New", GUILayout.Width(80f)))
                    {
                        var preset = new TexturePackPreset { Name = _newPresetName.Trim() };
                        StorePreset(preset);
                        presets.Add(preset);
                        _presetIndex = presets.Presets.Count - 1;
                        _newPresetName = "";
                    }
                }
                EditorGUILayout.EndHorizontal();

                using (new EditorGUI.DisabledScope(_presetIndex < 0))
                {
                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button(new GUIContent("Update Preset", "Saves the current channel settings into the selected preset.")))
                    {
                        StorePreset(presets.Presets[_presetIndex]);
                        presets.SaveChanges();
                    }

                    if (GUILayout.Button("Delete Preset") && EditorUtility.DisplayDialog("Texture Packer",
                            "Delete the preset '" + presets.Presets[_presetIndex].Name + "'?", "Delete", "Cancel"))
                    {
                        presets.Remove(presets.Presets[_presetIndex]);
                        _presetIndex = -1;
                    }
                    EditorGUILayout.EndHorizontal();
                }
            });
        }

        private static void ApplyPreset(TexturePackPreset preset, PackChannelSettings[] channels)
        {
            for (int i = 0; i < channels.Length; i++)
            {
                PackChannelSettings channel = preset.Channels[i].Copy(false);
                channel.TakeTexture(channels[i]);
                channels[i] = channel;
            }
        }

        // Returns the index of the selected preset, or -1. The popup always shows its first entry.
        private static int DrawPresetPicker(GUIContent label, string firstEntry)
        {
            TexturePackerPresets presets = TexturePackerPresets.instance;
            using (new EditorGUI.DisabledScope(presets.Presets.Count == 0))
            {
                string[] names = new[] { firstEntry }.Concat(presets.Presets.Select(preset => preset.Name)).ToArray();
                return EditorGUILayout.Popup(label, 0, names) - 1;
            }
        }

        private void StorePreset(TexturePackPreset preset)
        {
            preset.SetChannels(_packChannels);
            preset.FileSuffix = _packFileSuffix;
        }
        #endregion

        #region Unpack
        private void DrawUnpackTab()
        {
            LoogaGUILayout.BoxLarge("Source", () =>
            {
                _unpackSource = (Texture2D)EditorGUILayout.ObjectField(new GUIContent("Packed Texture"), _unpackSource, typeof(Texture2D), false);
                DrawTextureNotices(_unpackSource);
            });

            SyncRepackSource();
            LoogaGUILayout.BoxLarge("Repack", DrawRepack);
            LoogaGUILayout.BoxLarge("Separate Textures", DrawSeparateTextures);
            LoogaGUILayout.BoxLarge("Output", () => DrawOutputSettings(_unpackOutput, _unpackSource));

            bool hasOutput = _repackEnabled || _unpackChannels.Any(channel => channel.Export);
            using (new EditorGUI.DisabledScope(!_unpackSource || !hasOutput))
            {
                if (GUILayout.Button("Bake Textures", GUILayout.Height(30f)))
                {
                    BakeUnpack();
                }
            }
        }

        private void DrawRepack()
        {
            _repackEnabled = EditorGUILayout.Toggle(new GUIContent("Create Repacked Texture",
                "Writes a new packed texture. Each channel can read any source channel or a constant."), _repackEnabled);
            if (!_repackEnabled)
                return;

            int preset = DrawPresetPicker(new GUIContent("Apply Preset", "Copies the channel settings of a preset."), "Select");
            if (preset >= 0)
            {
                ApplyPreset(TexturePackerPresets.instance.Presets[preset], _repackChannels);
                _repackFileSuffix = TexturePackerPresets.instance.Presets[preset].FileSuffix;
                SyncRepackSource();
            }

            _repackFileSuffix = EditorGUILayout.TextField(new GUIContent("File Suffix", "Added to the automatic file name."), _repackFileSuffix);
            _repackFileName = EditorGUILayout.TextField(new GUIContent("File Name", "Empty uses the automatic name."), _repackFileName);
            if (string.IsNullOrWhiteSpace(_repackFileName) && _unpackSource)
            {
                EditorGUILayout.LabelField(" ", "Automatic: " + GetRepackFileName(), EditorStyles.miniLabel);
            }

            for (int i = 0; i < _repackChannels.Length; i++)
            {
                DrawPackChannel(_repackChannels[i], i, "Repack", false);
            }
        }

        private void DrawSeparateTextures()
        {
            _unpackCustomPrefix = EditorGUILayout.Toggle(new GUIContent("Custom Prefix",
                "Off: files are named <texture name>_<label>. On: files are named <prefix><label>."), _unpackCustomPrefix);
            if (_unpackCustomPrefix)
            {
                _unpackPrefix = EditorGUILayout.TextField(new GUIContent("Prefix", "Text before each channel label. Can be empty."), _unpackPrefix);
            }

            int preset = DrawPresetPicker(new GUIContent("Labels From Preset", "Copies the channel labels of a preset."), "Select");
            if (preset >= 0)
            {
                for (int i = 0; i < _unpackChannels.Length; i++)
                {
                    _unpackChannels[i].Label = TexturePackerPresets.instance.Presets[preset].Channels[i].Label;
                }
            }

            _unpackSingleChannel = EditorGUILayout.Toggle(
                new GUIContent("Single Channel Import", "Imports each result as a Single Channel texture to save memory."), _unpackSingleChannel);

            if (_repackEnabled && GUILayout.Button(new GUIContent("Unused Channels Only",
                    "Selects only the source channels that the repacked texture does not read.")))
            {
                bool[] used = GetRepackUsedChannels();
                for (int i = 0; i < _unpackChannels.Length; i++)
                {
                    _unpackChannels[i].Export = !used[i];
                }
            }

            bool[] usedChannels = _repackEnabled ? GetRepackUsedChannels() : new bool[4];
            for (int i = 0; i < _unpackChannels.Length; i++)
            {
                DrawUnpackChannel(i, usedChannels[i]);
            }
        }

        private void DrawUnpackChannel(int index, bool usedByRepack)
        {
            UnpackChannelSettings channel = _unpackChannels[index];
            string title = string.IsNullOrWhiteSpace(channel.Label) ? ChannelNames[index] : ChannelNames[index] + " - " + channel.Label;
            if (usedByRepack)
            {
                title += " (in repack)";
            }

            LoogaGUILayout.BoxSmall(title, () =>
            {
                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = ChannelLabelWidth;
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.BeginVertical();
                channel.Export = EditorGUILayout.Toggle(new GUIContent("Export", "Writes this channel to its own texture."), channel.Export);
                using (new EditorGUI.DisabledScope(!channel.Export))
                {
                    channel.Label = EditorGUILayout.TextField(new GUIContent("Label", "Text after the prefix in the file name."), channel.Label);
                    channel.Invert = EditorGUILayout.Toggle(new GUIContent("Invert", "Writes 1 - value."), channel.Invert);
                    DrawTransform(channel.Transform);
                    if (_unpackSource)
                    {
                        EditorGUILayout.LabelField(" ", GetUnpackFileName(index) + _unpackOutput.Extension, EditorStyles.miniLabel);
                    }
                }
                EditorGUILayout.EndVertical();

                DrawPreview(_unpackSource ? GetUnpackPreview(index) : null);
                EditorGUILayout.EndHorizontal();
                EditorGUIUtility.labelWidth = labelWidth;
            });
        }

        private Texture2D GetUnpackPreview(int index)
        {
            UnpackChannelSettings channel = _unpackChannels[index];
            TextureTransform transform = channel.Transform;
            int hash = HashCode.Combine(GetTextureHash(_unpackSource), index, channel.Invert, transform.QuarterTurns,
                transform.FlipHorizontal, transform.FlipVertical);
            Vector2Int size = GetPreviewSize(transform.GetOutputSize(TextureChannelBaker.GetSize(_unpackSource)));
            return GetPreview("Unpack" + index, hash, size, previewSize =>
                TextureChannelBaker.ReadChannel(_unpackSource, (TextureSourceChannel)index, channel.Invert, transform, previewSize));
        }

        private void BakeUnpack()
        {
            SyncRepackSource();
            var paths = new List<string>();
            string repackPath = null;
            if (_repackEnabled)
            {
                string repackName = GetRepackFileName();
                if (!IsValidFileName(repackName))
                    return;

                repackPath = ResolveFolder(_unpackOutput, _unpackSource) + "/" + repackName + _unpackOutput.Extension;
                paths.Add(repackPath);
            }

            List<(int Channel, string Path)> entries = GetUnpackPaths();
            if (entries.Any(entry => !IsValidFileName(Path.GetFileNameWithoutExtension(entry.Path))))
                return;

            paths.AddRange(entries.Select(entry => entry.Path));
            if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Count)
            {
                EditorUtility.DisplayDialog("Texture Packer", "Two outputs use the same file name. Change a label, the prefix, or the file name.", "OK");
                return;
            }
            if (!ConfirmOverwrite(paths))
                return;

            string lastPath = null;
            try
            {
                if (repackPath != null)
                {
                    EditorUtility.DisplayProgressBar("Texture Packer", "Packing " + repackPath, 0.5f / paths.Count);
                    lastPath = TextureChannelBaker.Pack(_repackChannels, repackPath, _unpackOutput);
                }

                for (int i = 0; i < entries.Count; i++)
                {
                    (int channelIndex, string path) = entries[i];
                    UnpackChannelSettings channel = _unpackChannels[channelIndex];
                    EditorUtility.DisplayProgressBar("Texture Packer", "Writing " + path, (paths.Count - entries.Count + i + 0.5f) / paths.Count);
                    lastPath = TextureChannelBaker.Extract(_unpackSource, (TextureSourceChannel)channelIndex, channel.Invert, channel.Transform,
                        path, _unpackOutput, _unpackSingleChannel);
                }
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                EditorUtility.DisplayDialog("Texture Packer", "The textures could not be written. " + exception.Message, "OK");
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
            PingAsset(lastPath);
        }

        private List<(int Channel, string Path)> GetUnpackPaths()
        {
            var entries = new List<(int, string)>();
            if (!_unpackSource)
                return entries;

            string folder = ResolveFolder(_unpackOutput, _unpackSource);
            for (int i = 0; i < _unpackChannels.Length; i++)
            {
                if (_unpackChannels[i].Export)
                {
                    entries.Add((i, folder + "/" + GetUnpackFileName(i) + _unpackOutput.Extension));
                }
            }
            return entries;
        }

        private string GetUnpackFileName(int index)
        {
            string label = string.IsNullOrWhiteSpace(_unpackChannels[index].Label) ? ChannelLetters[index] : _unpackChannels[index].Label.Trim();
            string prefix = _unpackCustomPrefix ? _unpackPrefix ?? "" : _unpackSource.name + "_";
            return prefix + label;
        }

        private string GetRepackFileName()
        {
            if (!string.IsNullOrWhiteSpace(_repackFileName))
                return _repackFileName.Trim();

            return TrimLastNameSegment(_unpackSource.name) + _repackFileSuffix;
        }

        // All repack channels read the unpack source.
        private void SyncRepackSource()
        {
            foreach (PackChannelSettings channel in _repackChannels)
            {
                channel.Texture = _unpackSource;
            }
        }

        // Gray reads R, G, and B, so it marks all three channels as used.
        private bool[] GetRepackUsedChannels()
        {
            var used = new bool[4];
            foreach (PackChannelSettings channel in _repackChannels.Where(channel => channel.Input == PackChannelInput.Texture))
            {
                if (channel.SourceChannel == TextureSourceChannel.Grayscale)
                {
                    used[0] = used[1] = used[2] = true;
                }
                else
                {
                    used[(int)channel.SourceChannel] = true;
                }
            }
            return used;
        }

        private static PackChannelSettings[] CreateRepackChannels()
        {
            PackChannelSettings[] channels = TexturePackPreset.CreateChannels();
            for (int i = 0; i < channels.Length; i++)
            {
                channels[i].SourceChannel = (TextureSourceChannel)i;
            }
            return channels;
        }
        #endregion

        #region Previews
        private static void DrawPreview(Texture2D preview)
        {
            Rect rect = GUILayoutUtility.GetRect(PreviewDisplaySize, PreviewDisplaySize, GUILayout.Width(PreviewDisplaySize),
                GUILayout.Height(PreviewDisplaySize));
            EditorGUI.DrawRect(rect, new Color(0.1f, 0.1f, 0.1f));
            if (preview)
            {
                GUI.DrawTexture(rect, preview, ScaleMode.ScaleToFit, false);
            }
        }

        // Builds the preview again only when its inputs change.
        private Texture2D GetPreview(string key, int hash, Vector2Int size, Func<Vector2Int, byte[]> buildValues)
        {
            if (!_previews.TryGetValue(key, out ChannelPreview preview))
            {
                preview = new ChannelPreview();
                _previews.Add(key, preview);
            }
            if (preview.Texture && preview.Hash == hash && preview.Texture.width == size.x && preview.Texture.height == size.y)
                return preview.Texture;

            byte[] values = buildValues(size);
            if (!preview.Texture)
            {
                preview.Texture = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
            }
            else if (preview.Texture.width != size.x || preview.Texture.height != size.y)
            {
                preview.Texture.Reinitialize(size.x, size.y);
            }

            var pixels = new Color32[values.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = new Color32(values[i], values[i], values[i], 255);
            }
            preview.Texture.SetPixels32(pixels);
            preview.Texture.Apply(false);
            preview.Hash = hash;
            return preview.Texture;
        }

        private static Vector2Int GetPreviewSize(Vector2Int sourceSize)
        {
            if (sourceSize.x <= 0 || sourceSize.y <= 0)
                return new Vector2Int(PreviewResolution, PreviewResolution);

            float scale = PreviewResolution / (float)Mathf.Max(sourceSize.x, sourceSize.y);
            return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(sourceSize.x * scale)), Mathf.Max(1, Mathf.RoundToInt(sourceSize.y * scale)));
        }

        // A reimport changes the image hash, so the preview follows texture edits.
        private static int GetTextureHash(Texture2D texture)
        {
            return texture ? HashCode.Combine(texture.GetInstanceID(), texture.imageContentsHash) : 0;
        }
        #endregion

        #region Shared
        private static TextureSourceChannel DrawSourceChannel(TextureSourceChannel value)
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.PrefixLabel(new GUIContent("Source Channel", "Channel of the texture that fills this channel. Gray uses luminance."));
            var result = (TextureSourceChannel)GUILayout.Toolbar((int)value, SourceChannelNames);
            EditorGUILayout.EndHorizontal();
            return result;
        }

        private static void DrawTransform(TextureTransform transform)
        {
            EditorGUILayout.BeginHorizontal();
            string rotation = transform.QuarterTurns == 0 ? "Transform" : "Transform (" + transform.QuarterTurns * 90 + "°)";
            EditorGUILayout.PrefixLabel(new GUIContent(rotation, "Rotation and flips of this channel. The rotation applies before the flips."));
            if (GUILayout.Button(new GUIContent("CCW", "Rotate 90 degrees counterclockwise."), EditorStyles.miniButtonLeft))
            {
                transform.RotateCounterClockwise();
            }
            if (GUILayout.Button(new GUIContent("CW", "Rotate 90 degrees clockwise."), EditorStyles.miniButtonMid))
            {
                transform.RotateClockwise();
            }
            transform.FlipHorizontal = GUILayout.Toggle(transform.FlipHorizontal, new GUIContent("Flip H", "Mirror left and right."),
                EditorStyles.miniButtonMid);
            transform.FlipVertical = GUILayout.Toggle(transform.FlipVertical, new GUIContent("Flip V", "Mirror top and bottom."),
                EditorStyles.miniButtonMid);
            using (new EditorGUI.DisabledScope(transform.IsIdentity))
            {
                if (GUILayout.Button(new GUIContent("Reset", "Remove the rotation and the flips."), EditorStyles.miniButtonRight))
                {
                    transform.Reset();
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private static void DrawOutputSettings(TextureBakeSettings output, Texture2D source)
        {
            output.Resolution = EditorGUILayout.IntPopup(new GUIContent("Resolution", "Longest side of the output. The aspect ratio stays the same."),
                output.Resolution, ResolutionNames.Select(name => new GUIContent(name)).ToArray(), ResolutionValues);
            output.UseSourceFolder = EditorGUILayout.Toggle(new GUIContent("Use Source Folder", "Saves next to the first input texture."),
                output.UseSourceFolder);
            if (!output.UseSourceFolder)
            {
                EditorGUILayout.BeginHorizontal();
                output.Folder = EditorGUILayout.TextField("Folder", output.Folder);
                if (GUILayout.Button("Browse", GUILayout.Width(60f)))
                {
                    string selected = EditorUtility.OpenFolderPanel("Output Folder", Path.GetFullPath(ResolveFolder(output, null)), "");
                    string relative = string.IsNullOrEmpty(selected) ? "" : FileUtil.GetProjectRelativePath(selected);
                    if (!string.IsNullOrEmpty(relative))
                    {
                        output.Folder = relative;
                    }
                    else if (!string.IsNullOrEmpty(selected))
                    {
                        EditorUtility.DisplayDialog("Texture Packer", "Select a folder inside the project.", "OK");
                    }
                    GUIUtility.ExitGUI();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.LabelField(" ", "Saves to: " + ResolveFolder(output, source), EditorStyles.miniLabel);

            output.Format = (PackedTextureFormat)EditorGUILayout.EnumPopup("Format", output.Format);
            output.Compression = (TextureImporterCompression)EditorGUILayout.EnumPopup("Compression", output.Compression);
            output.Srgb = EditorGUILayout.Toggle(new GUIContent("sRGB (Color Texture)", "Keep off for data such as metallic, occlusion or smoothness."),
                output.Srgb);
            output.MipMaps = EditorGUILayout.Toggle("Generate Mip Maps", output.MipMaps);
        }

        private static void DrawTextureNotices(Texture2D texture)
        {
            if (!texture)
                return;
            if (AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(texture)) is not TextureImporter importer)
                return;

            if (importer.textureType == TextureImporterType.NormalMap)
            {
                LoogaGUILayout.Notice("This texture is imported as a normal map. The baker reads the encoded normal data.", LoogaNoticeType.Warning);
            }

            importer.GetSourceTextureWidthAndHeight(out int sourceWidth, out int sourceHeight);
            if (sourceWidth > texture.width || sourceHeight > texture.height)
            {
                LoogaGUILayout.Notice("The import Max Size (" + texture.width + ") is smaller than the source (" + sourceWidth +
                    "). Increase Max Size to bake at full resolution.", LoogaNoticeType.Info);
            }
        }

        private static string ResolveFolder(TextureBakeSettings output, Texture2D source)
        {
            if (output.UseSourceFolder && source)
            {
                string sourcePath = AssetDatabase.GetAssetPath(source);
                if (!string.IsNullOrEmpty(sourcePath))
                    return Path.GetDirectoryName(sourcePath)?.Replace('\\', '/');
            }
            return string.IsNullOrWhiteSpace(output.Folder) ? "Assets" : output.Folder.Trim().TrimEnd('/');
        }

        private static bool ConfirmOverwrite(IEnumerable<string> paths)
        {
            string[] existing = paths.Where(path => File.Exists(Path.GetFullPath(path))).ToArray();
            if (existing.Length == 0)
                return true;

            return EditorUtility.DisplayDialog("Texture Packer", "Replace these textures?\n\n" + string.Join("\n", existing) +
                "\n\nThe assets keep their GUIDs, so material references stay valid.", "Replace", "Cancel");
        }

        private static bool IsValidFileName(string fileName)
        {
            if (!string.IsNullOrWhiteSpace(fileName) && fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                return true;

            EditorUtility.DisplayDialog("Texture Packer", "'" + fileName + "' is not a valid file name.", "OK");
            return false;
        }

        // Removes the last "_Part" of a name, so "T_Rock_Metallic" becomes "T_Rock".
        private static string TrimLastNameSegment(string name)
        {
            int index = name.LastIndexOf('_');
            return index > 0 ? name.Substring(0, index) : name;
        }

        private static void PingAsset(string path)
        {
            if (string.IsNullOrEmpty(path))
                return;

            Object asset = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (asset)
            {
                EditorGUIUtility.PingObject(asset);
            }
        }
        #endregion
    }
}
