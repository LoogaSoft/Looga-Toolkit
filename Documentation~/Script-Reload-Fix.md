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

## Limits

- The fix needs the 64-bit Windows editor. Before it changes the call, it compares the code of the loop and the search with the code that it knows.
  When a part is different, it does nothing and writes a warning to the Console. The code is known for Unity 6000.3.21f1 and 6000.7.1f1.
- It is for the editor only. A build contains no part of it.
