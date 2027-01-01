# Script Memory Trace

The script heap of Unity gets smaller only when the editor closes. Each time it grows, that memory stays in use. The trace finds the code that
makes it grow.

It is on by default. `LoogaSoft > Toolkit > Trace Script Memory` switches it off and on. The choice is the same in all projects.

## Files

Each editor session has two files in `Logs/ScriptMemory`. The trace keeps the files of the last 10 sessions.

- `(editor start) growth.tsv`: one line each time the script heap grows.
- `(editor start) large objects.tsv`: one line for each script object of 1 MB or more. The file stops at 16 MB.

The cells of a line are: local time, growth in bytes, heap size in bytes, object size in bytes, object type, and the calling methods with the last
call first.

## Read The Growth In Code

```csharp
// "MapWriter.CopyMaps 118 MB, ..." or null without growth.
string text = LoogaScriptMemoryTrace.Describe(from, to);

foreach (ScriptMemoryGrowth growth in LoogaScriptMemoryTrace.Read(from, to))
{
    Debug.Log($"{growth.Code}: {growth.Bytes} bytes for a {growth.ObjectType}");
}
```

## How To Use A Line

- The object of a line is the one that did not fit. Other objects can have filled the heap before it. Look at the large objects of the same time.
- Keep data of more than 1 MB in native memory or in textures, read and write files in small parts, and reuse buffers.
- A line with the code "Unity (no script code)" has no calling script. Unity made the object itself.

## How It Works

`Plugins/LoogaScriptMemoryTrace.dll` uses two events of the Mono runtime: the growth of the heap, and each new script object. It writes the lines
itself, so the trace makes no script memory, and it also works on worker threads and during a script reload. The source is in `Source~`. To build the
library again, close the editors that use the package, and run `Source~/build.bat`.

## Limits

- The trace needs the 64-bit Windows editor with Mono. On other systems it does nothing.
- An open editor keeps the library file in use. Close it before you update the package to a version with a different library.
- It is for the editor only. A build contains no part of it.
