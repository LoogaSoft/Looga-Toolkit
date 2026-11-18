using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace LoogaSoft.Tools.Editor
{
    /// <summary>Channel of a source texture that a packed channel reads.</summary>
    public enum TextureSourceChannel
    {
        Red,
        Green,
        Blue,
        Alpha,
        Grayscale
    }

    /// <summary>Data that fills one packed channel.</summary>
    public enum PackChannelInput
    {
        Texture,
        Constant
    }

    public enum PackedTextureFormat
    {
        Png,
        Tga
    }

    /// <summary>
    /// Rotation and flips that the baker applies to a channel. The rotation applies first, then the flips.
    /// </summary>
    [Serializable]
    public sealed class TextureTransform
    {
        [SerializeField] private int _quarterTurns;
        [SerializeField] private bool _flipHorizontal;
        [SerializeField] private bool _flipVertical;

        /// <summary>Clockwise rotation in steps of 90 degrees (0 to 3).</summary>
        public int QuarterTurns => _quarterTurns;
        public bool FlipHorizontal { get => _flipHorizontal; set => _flipHorizontal = value; }
        public bool FlipVertical { get => _flipVertical; set => _flipVertical = value; }
        public bool SwapsSize => (_quarterTurns & 1) == 1;
        public bool IsIdentity => _quarterTurns == 0 && !_flipHorizontal && !_flipVertical;

        public void RotateClockwise()
        {
            _quarterTurns = (_quarterTurns + 1) & 3;
        }

        public void RotateCounterClockwise()
        {
            _quarterTurns = (_quarterTurns + 3) & 3;
        }

        public void Reset()
        {
            _quarterTurns = 0;
            _flipHorizontal = false;
            _flipVertical = false;
        }

        /// <summary>Returns the size of the image after the transform.</summary>
        public Vector2Int GetOutputSize(Vector2Int sourceSize)
        {
            return SwapsSize ? new Vector2Int(sourceSize.y, sourceSize.x) : sourceSize;
        }

        /// <summary>Returns the source pixel that fills the output pixel (x, y). Row 0 is the bottom row.</summary>
        public Vector2Int MapToSource(int x, int y, int width, int height)
        {
            if (_flipHorizontal)
            {
                x = width - 1 - x;
            }
            if (_flipVertical)
            {
                y = height - 1 - y;
            }

            return _quarterTurns switch
            {
                1 => new Vector2Int(height - 1 - y, x),
                2 => new Vector2Int(width - 1 - x, height - 1 - y),
                3 => new Vector2Int(y, width - 1 - x),
                _ => new Vector2Int(x, y)
            };
        }

        public TextureTransform Copy()
        {
            return new TextureTransform { _quarterTurns = _quarterTurns, _flipHorizontal = _flipHorizontal, _flipVertical = _flipVertical };
        }
    }

    /// <summary>
    /// Settings of one channel in a packed texture. A preset stores the same data without the texture and the transform.
    /// </summary>
    [Serializable]
    public sealed class PackChannelSettings
    {
        [SerializeField] private string _label = "";
        [SerializeField] private PackChannelInput _input = PackChannelInput.Texture;
        [SerializeField] private Texture2D _texture;
        [SerializeField] private TextureSourceChannel _sourceChannel = TextureSourceChannel.Red;
        [SerializeField] private bool _invert;
        [SerializeField] private float _constant;
        [SerializeField] private TextureTransform _transform = new();

        public string Label { get => _label; set => _label = value ?? ""; }
        public PackChannelInput Input { get => _input; set => _input = value; }
        public Texture2D Texture { get => _texture; set => _texture = value; }
        public TextureSourceChannel SourceChannel { get => _sourceChannel; set => _sourceChannel = value; }
        public bool Invert { get => _invert; set => _invert = value; }
        public float Constant { get => _constant; set => _constant = Mathf.Clamp01(value); }
        public TextureTransform Transform => _transform ??= new TextureTransform();
        public bool UsesTexture => _input == PackChannelInput.Texture && _texture;

        /// <summary>
        /// Returns a copy. The texture and the transform belong to one texture, so the copy keeps them only when
        /// <paramref name="keepTexture"/> is true.
        /// </summary>
        public PackChannelSettings Copy(bool keepTexture)
        {
            return new PackChannelSettings
            {
                _label = _label,
                _input = _input,
                _texture = keepTexture ? _texture : null,
                _sourceChannel = _sourceChannel,
                _invert = _invert,
                _constant = _constant,
                _transform = keepTexture ? Transform.Copy() : new TextureTransform()
            };
        }

        /// <summary>Copies the texture and the transform of another channel into this channel.</summary>
        public void TakeTexture(PackChannelSettings other)
        {
            _texture = other._texture;
            _transform = other.Transform.Copy();
        }
    }

    /// <summary>File and importer settings of a baked texture.</summary>
    [Serializable]
    public sealed class TextureBakeSettings
    {
        [SerializeField] private int _resolution;
        [SerializeField] private bool _useSourceFolder = true;
        [SerializeField] private string _folder = "Assets";
        [SerializeField] private PackedTextureFormat _format = PackedTextureFormat.Png;
        [SerializeField] private TextureImporterCompression _compression = TextureImporterCompression.Compressed;
        [SerializeField] private bool _srgb;
        [SerializeField] private bool _mipMaps = true;

        /// <summary>Longest side of the output in pixels. 0 uses the size of the largest input texture.</summary>
        public int Resolution { get => _resolution; set => _resolution = Mathf.Max(0, value); }
        public bool UseSourceFolder { get => _useSourceFolder; set => _useSourceFolder = value; }
        public string Folder { get => _folder; set => _folder = value; }
        public PackedTextureFormat Format { get => _format; set => _format = value; }
        public TextureImporterCompression Compression { get => _compression; set => _compression = value; }
        public bool Srgb { get => _srgb; set => _srgb = value; }
        public bool MipMaps { get => _mipMaps; set => _mipMaps = value; }
        public string Extension => _format == PackedTextureFormat.Png ? ".png" : ".tga";
    }

    /// <summary>
    /// Reads texture channels on the GPU and writes packed or single-channel texture assets.
    /// Inputs do not need Read/Write enabled. The baker reads the stored values, so sRGB inputs keep their data.
    /// </summary>
    public static class TextureChannelBaker
    {
        private const int DefaultSize = 1024;

        /// <summary>Packs four channel settings (R, G, B, A) into one texture asset.</summary>
        /// <returns>The asset path of the new texture.</returns>
        public static string Pack(IReadOnlyList<PackChannelSettings> channels, string assetPath, TextureBakeSettings settings)
        {
            if (channels == null || channels.Count != 4)
                throw new ArgumentException("A packed texture needs exactly four channel settings.", nameof(channels));

            var inputSizes = new List<Vector2Int>();
            foreach (PackChannelSettings channel in channels)
            {
                if (channel.UsesTexture)
                {
                    inputSizes.Add(channel.Transform.GetOutputSize(GetSize(channel.Texture)));
                }
            }

            Vector2Int size = GetOutputSize(inputSizes, settings.Resolution);
            var pixels = new Color32[size.x * size.y];
            var cache = new Dictionary<(Texture2D, Vector2Int), Color32[]>();
            for (int channelIndex = 0; channelIndex < 4; channelIndex++)
            {
                byte[] values = GetChannelValues(channels[channelIndex], size, cache);
                for (int i = 0; i < pixels.Length; i++)
                {
                    SetChannel(ref pixels[i], channelIndex, values[i]);
                }
            }

            return Write(pixels, size, assetPath, settings, true, false);
        }

        /// <summary>Writes one channel of a texture to its own grayscale texture asset.</summary>
        /// <param name="singleChannel">Imports the result as a Single Channel texture (red component).</param>
        /// <returns>The asset path of the new texture.</returns>
        public static string Extract(Texture2D source, TextureSourceChannel channel, bool invert, TextureTransform transform,
            string assetPath, TextureBakeSettings settings, bool singleChannel)
        {
            if (!source)
                throw new ArgumentNullException(nameof(source));

            transform ??= new TextureTransform();
            Vector2Int size = GetOutputSize(new[] { transform.GetOutputSize(GetSize(source)) }, settings.Resolution);
            byte[] values = ReadChannel(source, channel, invert, transform, size);
            var pixels = new Color32[values.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                pixels[i] = new Color32(values[i], values[i], values[i], 255);
            }

            return Write(pixels, size, assetPath, settings, false, singleChannel);
        }

        /// <summary>
        /// Returns the values of one texture channel at the output size, after the invert and the transform.
        /// Row 0 is the bottom row.
        /// </summary>
        public static byte[] ReadChannel(Texture2D texture, TextureSourceChannel channel, bool invert, TextureTransform transform,
            Vector2Int size)
        {
            return ReadChannel(texture, channel, invert, transform, size, null);
        }

        /// <summary>Returns the values that a packed channel writes at the output size.</summary>
        public static byte[] GetChannelValues(PackChannelSettings channel, Vector2Int size)
        {
            return GetChannelValues(channel, size, null);
        }

        /// <summary>Returns the output size for input sizes (after transforms) and the requested longest side.</summary>
        public static Vector2Int GetOutputSize(IEnumerable<Vector2Int> inputSizes, int resolution)
        {
            Vector2Int largest = Vector2Int.zero;
            foreach (Vector2Int inputSize in inputSizes)
            {
                if ((long)inputSize.x * inputSize.y > (long)largest.x * largest.y)
                {
                    largest = inputSize;
                }
            }

            if (largest == Vector2Int.zero)
                return Vector2Int.one * (resolution > 0 ? resolution : DefaultSize);
            if (resolution <= 0)
                return largest;

            // Keep the aspect ratio of the largest input.
            float scale = resolution / (float)Mathf.Max(largest.x, largest.y);
            return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(largest.x * scale)), Mathf.Max(1, Mathf.RoundToInt(largest.y * scale)));
        }

        public static Vector2Int GetSize(Texture2D texture)
        {
            return texture ? new Vector2Int(texture.width, texture.height) : Vector2Int.zero;
        }

        #region Pixels
        private static byte[] GetChannelValues(PackChannelSettings channel, Vector2Int size,
            Dictionary<(Texture2D, Vector2Int), Color32[]> cache)
        {
            if (channel.UsesTexture)
                return ReadChannel(channel.Texture, channel.SourceChannel, channel.Invert, channel.Transform, size, cache);

            var values = new byte[size.x * size.y];
            byte constant = (byte)Mathf.RoundToInt(channel.Constant * 255f);
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = constant;
            }
            return values;
        }

        private static byte[] ReadChannel(Texture2D texture, TextureSourceChannel channel, bool invert, TextureTransform transform,
            Vector2Int size, Dictionary<(Texture2D, Vector2Int), Color32[]> cache)
        {
            transform ??= new TextureTransform();
            // Read the source at the size that becomes the output size after the rotation.
            Vector2Int sourceSize = transform.SwapsSize ? new Vector2Int(size.y, size.x) : size;
            if (cache == null || !cache.TryGetValue((texture, sourceSize), out Color32[] source))
            {
                source = ReadPixels(texture, sourceSize);
                cache?.Add((texture, sourceSize), source);
            }

            var values = new byte[size.x * size.y];
            for (int y = 0; y < size.y; y++)
            {
                for (int x = 0; x < size.x; x++)
                {
                    Vector2Int sourcePixel = transform.IsIdentity ? new Vector2Int(x, y) : transform.MapToSource(x, y, size.x, size.y);
                    byte value = GetChannel(source[sourcePixel.y * sourceSize.x + sourcePixel.x], channel);
                    values[y * size.x + x] = invert ? (byte)(255 - value) : value;
                }
            }
            return values;
        }

        // The render target uses the sRGB state of the source, so the GPU writes back the stored bytes unchanged.
        private static Color32[] ReadPixels(Texture2D texture, Vector2Int size)
        {
            bool srgb = GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat);
            GraphicsFormat format = srgb ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;
            RenderTexture target = RenderTexture.GetTemporary(new RenderTextureDescriptor(size.x, size.y, format, 0));
            RenderTexture previous = RenderTexture.active;
            var readback = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false, !srgb);
            try
            {
                Graphics.Blit(texture, target);
                RenderTexture.active = target;
                readback.ReadPixels(new Rect(0, 0, size.x, size.y), 0, 0, false);
                readback.Apply(false);
                return readback.GetPixels32();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
                Object.DestroyImmediate(readback);
            }
        }

        private static byte GetChannel(Color32 color, TextureSourceChannel channel)
        {
            return channel switch
            {
                TextureSourceChannel.Red => color.r,
                TextureSourceChannel.Green => color.g,
                TextureSourceChannel.Blue => color.b,
                TextureSourceChannel.Alpha => color.a,
                _ => (byte)Mathf.RoundToInt(color.r * 0.299f + color.g * 0.587f + color.b * 0.114f)
            };
        }

        private static void SetChannel(ref Color32 color, int channelIndex, byte value)
        {
            switch (channelIndex)
            {
                case 0:
                    color.r = value;
                    break;
                case 1:
                    color.g = value;
                    break;
                case 2:
                    color.b = value;
                    break;
                default:
                    color.a = value;
                    break;
            }
        }
        #endregion

        #region Output
        private static string Write(Color32[] pixels, Vector2Int size, string assetPath, TextureBakeSettings settings,
            bool hasAlpha, bool singleChannel)
        {
            var texture = new Texture2D(size.x, size.y, TextureFormat.RGBA32, false, true);
            byte[] bytes;
            try
            {
                texture.SetPixels32(pixels);
                texture.Apply(false);
                bytes = settings.Format == PackedTextureFormat.Png ? texture.EncodeToPNG() : texture.EncodeToTGA();
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }

            string fullPath = Path.GetFullPath(assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            File.WriteAllBytes(fullPath, bytes);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            ConfigureImporter(assetPath, size, settings, hasAlpha, singleChannel);
            return assetPath;
        }

        // An existing asset keeps its GUID because the baker writes the file in place.
        private static void ConfigureImporter(string assetPath, Vector2Int size, TextureBakeSettings settings, bool hasAlpha,
            bool singleChannel)
        {
            if (AssetImporter.GetAtPath(assetPath) is not TextureImporter importer)
                return;

            importer.textureType = singleChannel ? TextureImporterType.SingleChannel : TextureImporterType.Default;
            if (singleChannel)
            {
                var textureSettings = new TextureImporterSettings();
                importer.ReadTextureSettings(textureSettings);
                textureSettings.singleChannelComponent = TextureImporterSingleChannelComponent.Red;
                importer.SetTextureSettings(textureSettings);
            }

            importer.sRGBTexture = settings.Srgb;
            importer.alphaSource = hasAlpha && !singleChannel ? TextureImporterAlphaSource.FromInput : TextureImporterAlphaSource.None;
            importer.alphaIsTransparency = false;
            importer.mipmapEnabled = settings.MipMaps;
            importer.textureCompression = settings.Compression;
            importer.maxTextureSize = Mathf.Clamp(Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y)), 32, 16384);
            importer.SaveAndReimport();
        }
        #endregion
    }
}
