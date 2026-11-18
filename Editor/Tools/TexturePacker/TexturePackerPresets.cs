using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Tools.Editor
{
    /// <summary>
    /// A named channel layout for the Texture Packer. A preset does not store textures, rotations, or flips.
    /// </summary>
    [Serializable]
    public sealed class TexturePackPreset
    {
        [SerializeField] private string _name = "New Preset";
        [SerializeField] private string _fileSuffix = "_Packed";
        [SerializeField] private PackChannelSettings[] _channels = CreateChannels();

        public string Name { get => _name; set => _name = value; }
        public string FileSuffix { get => _fileSuffix; set => _fileSuffix = value ?? ""; }
        public IReadOnlyList<PackChannelSettings> Channels => _channels;

        public static PackChannelSettings[] CreateChannels()
        {
            return new[] { new PackChannelSettings(), new PackChannelSettings(), new PackChannelSettings(), new PackChannelSettings { Constant = 1f } };
        }

        /// <summary>Copies the channel settings into the preset. The preset does not keep textures or transforms.</summary>
        public void SetChannels(IReadOnlyList<PackChannelSettings> channels)
        {
            for (int i = 0; i < _channels.Length; i++)
            {
                _channels[i] = channels[i].Copy(false);
            }
        }
    }

    /// <summary>
    /// Project presets of the Texture Packer. The file is in ProjectSettings, so all users of the project share it.
    /// </summary>
    [FilePath("ProjectSettings/LoogaTexturePackerPresets.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class TexturePackerPresets : ScriptableSingleton<TexturePackerPresets>
    {
        [SerializeField] private List<TexturePackPreset> _presets = new();

        public IReadOnlyList<TexturePackPreset> Presets => _presets;

        public void Add(TexturePackPreset preset)
        {
            _presets.Add(preset);
            Save(true);
        }

        public void Remove(TexturePackPreset preset)
        {
            _presets.Remove(preset);
            Save(true);
        }

        public void SaveChanges()
        {
            Save(true);
        }
    }
}
