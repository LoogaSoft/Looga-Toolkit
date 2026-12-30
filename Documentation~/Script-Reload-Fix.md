# Script Reload Fix

In a long editor session, each script reload takes more time than the one before. This fix keeps the time almost constant.

The fix is always on and has no settings. To remove it for a test, delete the call of `MonoListSearch.SetFast` in `LoogaReloadFix.cs` and restart the
editor.

## Cause

The Mono runtime of Unity keeps lists for generic code. The runtime assemblies, for example `System.Core`, stay loaded during a script reload. Each
reload adds entries to their lists, and Mono never removes the entries.

When Mono uses a new class, it copies the lists of the parent class. It finds each entry by its index, and each search starts at the first entry.
Thus the time grows with the square of the number of entries. In a large project, this part took 31 of 64 seconds at reload 285.

## How It Works

- The fix changes one call in the memory of the running editor. It does not change files of Unity.
- The call goes to a small step. The step remembers the last entry and returns the next one. In all other cases it calls the search of Mono.
- The results are the same as before. Only the time changes.
- The lists still grow, so a small part of the growth stays. In a test with 150 reloads, 0.5 of 4.4 seconds were left.

## Garbage Collection During A Load

A script load makes many new objects that stay. The incremental garbage collection does a part of its work at many of these allocations, but it
finds almost nothing to free. `LoadCollectionPause` pauses the automatic collection until the load settles (`LoogaActivity.LoadSettled`).

- The script heap never gets smaller. Thus the pause starts only with more than 2 GB of free space in the heap, and it ends when less than 1 GB is
  left. It also ends after 60 seconds, before the next script reload, and before play mode.
- A direct call of `GC.Collect` works during the pause.
- Unity does not support this mode in the editor through `GarbageCollector.GCMode`. The pause sets the same mode in the Mono runtime directly. When the
  runtime does not have the function, the load works without the pause.

## Limits

- The fix needs the 64-bit Windows editor. Before it changes the call, it compares the code of the loop and the search with the code that it knows.
  When a part is different, it does nothing and writes a warning to the Console. The code is known for Unity 6000.3.21f1 and 6000.7.1f1.
- It is for the editor only. A build contains no part of it.
