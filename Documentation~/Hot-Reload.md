# Hot Reload

Hot Reload runs changed scripts in the open editor, without a script reload. Save a script, and the new code runs a few seconds later. The
scene, the static data, and Play mode stay as they are.

Turn it on with `LoogaSoft > Toolkit > Hot Reload`. The choice applies to all projects of the user. The default is off.

## What It Can Change

- The code of methods, properties, constructors, operators, lambdas, iterators, and async methods.
- New methods and new types, when Unity does not have to know them.
- Scripts in `Assets`, in embedded packages, and in local packages.

Hot Reload calls no method after a change. A method that runs once, for example `Awake`, runs its new code the next time that Unity calls it.
`LoogaHotReload.Patched` reports each change to other tools.

## What Needs A Script Reload

The editor does the normal script reload for these changes. The Console shows the reason.

- New, removed, or changed fields, automatic properties, and field start values.
- Changed generic methods, and methods of generic types.
- New Unity messages, new components, new `ScriptableObject` types, and new attributes.
- New overrides and new interface methods.
- Removed or renamed methods and types, and changed parameters.
- New or removed script files, and changes that connect more than one assembly.

Code that Burst compiled stays the same until the next script reload.

## Automatic Refresh

The automatic refresh of Unity would reload all scripts, so it is off while Hot Reload is on. Hot Reload imports the other changed files when the
editor gets the focus. `Assets > Refresh` always does the full refresh with the script reload. After a crash of the editor, or when changed files do
not import, turn Hot Reload off and on.

A tool that calls `AssetDatabase.Refresh` also starts the script reload.

## How It Works

- A helper program compiles the changed assembly. It uses the compiler of the Unity editor. The first use builds the helper program into
  `Library/LoogaHotReload`.
- The helper program compares the new assembly with the loaded one, and writes a small patch assembly with only the changed methods.
- The editor loads the patch. The first bytes of each old method become a jump to its new method.

The helper program is separate, so the compiler data does not stay in the script memory of the editor. It needs approximately 0.5 GB while Hot
Reload is on. The small patches stay in the editor until the next script reload.

## Limits

- Hot Reload needs the 64-bit Windows editor with Mono. In other editors the menu item is disabled.
- It is for the editor only. A build contains no part of it.
- Do not use it together with another hot reload tool.
