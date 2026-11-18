# Tools

The Tools module provides small runtime utilities and focused editor workflows.

## Runtime Utilities

- `LoogaSingleton<T>` provides one scene-local component instance. A duplicate destroys its GameObject.
- `LoogaPersistentSingleton<T>` provides one optional cross-scene component instance.
- `LoogaExtensions` provides guarded collection, vector, numeric, color, enum, string, transform, distance, and hierarchy helpers.
- `CrossReference` stores an explicit link to another Unity object.

Singleton instances clear their static reference when Unity destroys the active component. Do not use these base classes as a replacement for dependency injection when a service needs an explicit lifetime or interface contract.

Collection helpers can shuffle, reverse, sort, remove null entries, and remove duplicates. Other helpers normalize vectors, round floating-point values, randomize colors, invert declared enum flags, and change string casing. Mutating collection methods operate on the supplied `IList<T>`.

## Editor Tools

- **Curve Sketcher** edits animation curves in a dedicated window.
- **Assembly Definition tools** create and inspect assembly definitions.
- **Cross Reference tools** create explicit references through drag-and-drop workflows.
- **Texture Packer** (`LoogaSoft > Toolkit > Texture Packer`) packs and unpacks texture channels.

## Texture Packer

The Texture Packer has no fixed channel layout. Configure each output channel for the shader that uses the texture.

### Pack

- Each output channel (R, G, B, A) has a label and an input.
- A Texture input reads one channel of a texture: R, G, B, A, or Gray (luminance). Invert writes 1 - value.
- A Constant input fills the channel with one value. A Texture input without a texture uses its Empty Value.
- Transform rotates a channel 90 degrees (CCW or CW) and flips it (Flip H, Flip V). The rotation applies first.
  A 90-degree rotation of a non-square texture swaps its width and height.
- Each channel shows a grayscale preview of the values that the bake writes.
- Fill Texture Channels assigns one texture to every channel with a Texture input.
- A preset stores the channel labels, inputs, source channels, invert flags, values, and file suffix.
  A preset does not store textures, rotations, or flips.
- Presets are in `ProjectSettings/LoogaTexturePackerPresets.asset`, so all users of a project share them.

### Unpack

- Assign a packed texture. One Bake writes the repacked texture and the separate textures together.
- Repack (optional) writes a new packed texture from the source. Each output channel can read any source channel or
  a constant, with invert, transform, and preview. Apply Preset copies the channel settings of a preset.
- Separate Textures writes the selected source channels to their own textures, each with invert, transform, and preview.
- Files are named `<texture name>_<label>`. Turn on Custom Prefix to name them `<prefix><label>`.
- Unused Channels Only selects the source channels that the repacked texture does not read.
- Labels From Preset copies the channel labels of a preset.
- Single Channel Import imports each separate texture as a Single Channel texture.

Example: a MOES texture (R metallic, G occlusion, B emission, A smoothness) must become R metallic, G smoothness,
B occlusion, and an emission texture. Turn on Repack. Set R to source R, G to source A, B to source G, and A to a
Constant input. Click Unused Channels Only, so only B (emission) is written as a separate texture. Then click Bake.

### Output

- Resolution sets the longest side. Largest Input keeps the size of the largest input texture.
- Use Source Folder saves next to the first input texture. Turn it off to select a project folder.
- The window sets the importer: sRGB, compression, mip maps, alpha source, and Max Size.
- Keep sRGB off for data such as metallic, occlusion, or smoothness.
- A replaced file keeps its asset GUID, so material references stay valid.

Inputs do not need Read/Write enabled. The packer reads the stored values of sRGB and linear inputs without change.
An input imported with a Max Size smaller than its source shows a notice. The packer can only read the imported size.

The editor tools do not run in player builds.
