# Changelog

## Unreleased

- Tabs that wrap to more rows have no gap between the rows.
- All lists have one look and one control (`LoogaListControl`), which fits into the Looga boxes. Before, lists in list rows, in settings groups
  and in custom inspectors had the Unity look. `LoogaGUILayout.PropertyField` and the new `LoogaGUI.PropertyField` with
  `LoogaGUI.GetPropertyHeight` use it for lists at each depth. Fields with their own drawer keep it.
- Fixed: in the Looga boxes and lists, the triangle of a settings group was on the edge of the box. It is now inside, before the name.
- Added `LoogaGUILayout.PropertyFields`: it draws all fields of an object, in place of `DrawDefaultInspector` and `DrawPropertiesExcluding`.
- Lists show prefab changes and the Unity right-click menu with the Looga list commands. A read-only list can open and close.
- Fixed: Unity did not use the drawers of `LoogaList`, `TableList` and `LoogaCatalog`, because it gave these attributes to the elements and not
  to the list.
- Added the Script Memory Trace (`LoogaSoft > Toolkit > Trace Script Memory`, on by default): it writes the code that makes the script heap of the
  editor grow, and each script object of 1 MB or more, into `Logs/ScriptMemory`. `LoogaScriptMemoryTrace.Describe` names the code for a time
  range. See `Documentation~/Script-Memory-Trace.md`.
- Added a part to the script reload fix: Mono frees the signature text of each compiled method (`MonoSignatureText`). Before, each script reload
  left these texts in the memory while a program on the PC listened to the .NET events of Windows. See `Documentation~/Script-Reload-Fix.md`.
- Fixed: the package did not compile in a project without Unity's Animation module. It now lists the module.
- Added a pause of the automatic garbage collection from each script load until the load settles (`LoadCollectionPause`). It is always on, and
  works only while the script heap has more than 2 GB of free space. See `Documentation~/Script-Reload-Fix.md`.
- Added a script reload fix, which is always on: script reloads do not get slower during a long editor session. It makes one slow loop of the
  Mono runtime fast, in memory only. See `Documentation~/Script-Reload-Fix.md`.
- Added Hot Reload (`LoogaSoft > Toolkit > Hot Reload`, off by default): saved scripts run in the open editor without a
  script reload. Changes that need a reload, for example new fields, still get one. See `Documentation~/Hot-Reload.md`.
- Transform inspector: one arrow button for each row opens a Copy, Paste, and Reset menu. It replaces the three row
  buttons, so the value fields are wider.
- The add-window button in the dock tabs stays to the left of Unity's tab scroll arrow when the tabs do not fit.
- `LoogaActivity.RegisterWork`: a source that also returns true while its work waits to start or runs.
  `LoogaActivity.LoadSettled` is raised once after each script load, at the second read in a row without pending work
  (not during compilation or asset imports). New `PendingWork` and `IsLoadSettled`.
- Added the Texture Packer window (`LoogaSoft > Toolkit > Texture Packer`). The Pack tab packs a channel of any
  texture (R, G, B, A, or gray), or a constant, into each RGBA channel, with invert. The Unpack tab can repack the
  source into a new channel order and write any channels to separate textures (custom file prefix, Unused Channels
  Only). Every channel has a grayscale preview, 90-degree rotations, and horizontal and vertical flips. Layouts are not fixed: project presets (`ProjectSettings/LoogaTexturePackerPresets.asset`) store
  channel setups. Output resolution, folder (default: the source folder), PNG or TGA, compression, sRGB, and mip maps
  are configurable. `LoogaSoft.Tools.Editor` now references `LoogaSoft.Inspector.Editor` and `LoogaSoft.Inspector.Runtime`.
- Added the Scene view overlay "Saved Views" (`LoogaSavedViews`): + saves the current Scene view camera as the next
  number, a number button moves the Scene view back to that view, and Clear removes all views. Each scene has its own
  views (found by the scene asset GUID); the overlay shows the views of the active scene. The views are kept in
  `UserSettings/LoogaSavedViews.asset` (per user), so a request can refer to "view 1" and "view 2" and tools can
  render the same cameras.
- "Saved Views" groups and single-view edits. A view number is unique in its scene and is not used again after a
  delete, so "view 3" always means the same camera (`LoogaSavedViews.TryFind`). Each view is in one named group. The
  group menu at the start of the overlay chooses, adds, renames, or deletes a group. + and Clear act on the shown
  group. A right-click on a number opens the view menu: Go To, Update To Current View, Rename, Move To Group, Copy To
  Group, and Delete. Each edit can be undone. Views from an older file keep their numbers and go into the group
  "Views".
- Added the Game toggle to the "Saved Views" overlay (`LoogaGameViewFollow`): the main camera follows the Scene view, so
  the Game view shows the same view and the saved views. The pose is set without undo and does not mark the scene as
  changed; the original pose comes back when the toggle is off, before a scene save, before play mode, and before a
  script reload.
- Window tab menu: the project category replaces the hard-coded "Kubera" category. Windows from Assembly-CSharp and from
  assembly definitions with sources in the Assets folder sort under the product name (Player Settings, "Project"
  without one), after LoogaSoft. Their names drop the first word of the product name, as they dropped "Kubera ".
- Added `LoogaActivity` (editor): packages register cheap status sources for the editor work that runs now. Each source
  with entries shows as an indefinite task in the editor progress bar (bottom right; Background Tasks lists them). The
  Scene view overlay "Looga Activity" is removed.
- Removed per-frame editor garbage: Project window folder rows cache their path (cleared on a project change), the
  hierarchy row state caches the focused window type check, hierarchy guide sets compare and copy without boxing,
  delay callbacks are cached, and dock tab buttons read the tab layout fields through compiled getters.
- Preserved Project history label padding and ellipsized long folder names without clipping partial glyphs.
- Added a searchable creator-grouped dock-tab menu for Unity, package, and project editor windows.
- Added a fill-layout mode that sizes Looga sidebars from the remaining host layout space.
- Kept the final embedded inspector controls reachable in Looga sidebar scroll views.
- Added nested-property drawer support with smooth drag reordering for `LoogaList` collections.
- Unified expanded `LoogaList` headers and elements inside one shared container.
- Added resizable, session-persistent navigation panes to Looga sidebar inspectors and editor workspaces.
- Changed the Hierarchy component summary to the light-gray Remix menu-unfold-2-line icon.
- Showed the Hierarchy component summary only while its object row is hovered.
- Replaced the Hierarchy summary glyph with component icons during its hover reveal.
- Added measured name ellipses when Hierarchy component summaries need the remaining row space.
- Removed inline Hierarchy favorite buttons and kept favorite actions in the Alt-right-click menu.
- Improved Hierarchy component reveals with immediate mouse tracking and earlier name clipping.
- Consolidated Hierarchy component indicators into one hover-revealed summary and removed static indicators.
- Preserved the stock Project Create and search controls around a toolbar-height navigation overlay.
- Removed navigation control dividers and increased the history and arrow icon weight.
- Added bounded back, forward, and direct history navigation bars to Inspector and Project windows.
- Added the Alt-left-click color and semantic-icon palette to Project-window folders with GUID-backed metadata and live previews.
- Replaced the palette clear slash with a pixel-aligned outlined X glyph.
- Restricted Hierarchy palette style and glyph rendering to repaint events.
- Simplified the Hierarchy presentation palette with borderless options, native selection fills, and clear or add glyphs.
- Drew stored and previewed object icons directly in Hierarchy rows instead of relying on Unity's stale row cache.
- Matched colored Hierarchy content to Unity's native row styles and stabilized the custom color picker.
- Replaced Hierarchy row gradients with solid group headers and lighter descendant fills.
- Refreshed Unity's Hierarchy item cache immediately after native object icon changes.
- Stabilized Alt-right-click actions and native icon previews outside Unity's context-menu lifecycle.
- Kept Alt-right-click Hierarchy actions open and added live palette hover previews.
- Added an Alt-left-click Hierarchy palette for row colors and semantic object icons.
- Moved Looga Hierarchy operations to an Alt-right-click menu outside Unity's standard context menu.
- Kept foldout hover fills aligned inside their rounded outlines with DPI-aware bounds and a tighter corner radius.
- Replaced size-specific foldout controls and attributes with one `LoogaFoldout` presentation based on the former large foldout style.
- Renamed the box-only size selector to `LoogaBoxStyle`.
- Kept optional-integration status labels readable across all Unity Editor themes and IMGUI states.

## 2.0.0

- Merged Looga Logger into Looga Toolkit while preserving all `LoogaSoft.Logger.*` assembly names, `LoogaSoft.Logging` namespaces, and Unity asset GUIDs.
- Grouped logging integration controls with the other Looga Toolkit integrations in Package Support.
- Added logging and migration documentation.

## 1.1.0

- Added cached update checks for direct `com.loogasoft.*` Git dependencies.
- Added release, source, local-development, and unavailable package statuses.
- Added safe single-package and ordered all-package update workflows.
- Added direct links that compare installed and available revisions.
- Extended optional ZLinq support to Prefab Browser drag results, asset-label results, and Looga Tags selection filtering.
- Kept allocation-conscious loop fallbacks in all search modules so ZLinq remains optional.
- Removed the remaining ordinary LINQ calls from Prefab Browser and Looga Tags editor workflows.
- Added a Transform inspector with local and world editing modes.
- Added copy, paste, and reset actions for position, rotation, and scale.
- Added calculated world size and Scene view bounds measurements for selected objects.
- Added transactional Edit Mode physics placement with pause, step, reset, apply, cancel, and automatic settling.
- Added temporary collider generation with performance, balanced, and precision strategies.
- Added Undo-aware native collider baking and a project-local collider descriptor cache.
- Added recovery journals that restore interrupted placement sessions after reloads, scene saves, shutdowns, and crashes.
- Renamed the tag assemblies, namespaces, files, types, and database asset from the retired API to Looga Tags.
- Added serialized type and database-path migration for existing projects.
- Restricted Prefab Browser data assemblies to the Editor platform.
- Reduced tag and prefab browser allocations during editor repaint and filtering.
- Added deterministic hierarchy metadata cleanup and scene-aware legacy migration.
- Hardened singleton, extension, and cross-reference runtime APIs.
- Added API documentation and serialization-safe private fields.

## 1.0.0

- Combined Looga Inspector, Looga Hierarchy, and Looga Tools into Looga Toolkit.
- Preserved existing public namespaces, assembly names, and assembly GUIDs.
- Organized each feature as a separate runtime or editor assembly module.
- Updated package-relative editor resources for the Toolkit package layout.
- Added Looga Tags as an isolated module while preserving serialized GUIDs from the previous package.
- Added Prefab Browser as an isolated module with project-owned configuration and database assets.
