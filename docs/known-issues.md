# Known issues

The questions that are asked most, with their answers. Please read this before you open an issue or a discussion, and update the launcher first: most problems below are fixed in a newer release.

If your problem is here, add what you know to the linked thread instead of opening a new one.

## Saves

**Where are the Vodka saves?**
In `%LOCALAPPDATA%\larp\data`. The **Save** page shows the saves folder of every runner and can open it. ([#628](https://github.com/isaac-btw/AmericasLauncher/discussions/628))

**Can I use my saves with another runner?**
Each runner has its own saves folder. The **Save** page shows them: copy the files from the folder of the old runner into the folder of the new one. A request to do this from the launcher is in [#673](https://github.com/isaac-btw/AmericasLauncher/discussions/673).

## Mods

**Mods do not load in Vodka.**
Fixed after v3.0.1 ([#721](https://github.com/isaac-btw/AmericasLauncher/pull/721)). Update the launcher: the **Mods** page then has a Vodka Mods Folder row (`%LOCALAPPDATA%\larp\mods` by default) and World Smith can be installed for Vodka.

## Install and build

**Vodka: "Command failed with exit code 255" during the build.**
Fixed after v3.0.1. Update the launcher and build again. ([#693](https://github.com/isaac-btw/AmericasLauncher/issues/693))

**Vodka: the source cannot be downloaded although Git is installed.**
The launcher needs Git for Windows (winget package `Git.Git`). Another Git package, such as `Microsoft.Git`, is not enough. ([#665](https://github.com/isaac-btw/AmericasLauncher/discussions/665))

**"The SSL connection could not be established" when a runner is downloaded.**
Update the launcher to the newest release. ([#560](https://github.com/isaac-btw/AmericasLauncher/discussions/560))

**Larpcity: "Could not read the community releases", or the list keeps loading.**
Fixed in an update. Update the launcher. ([#546](https://github.com/isaac-btw/AmericasLauncher/discussions/546))

## In game

**Vodka crashes with error -2005270523.**
That number is Windows' "graphics device removed" error (`0x887A0005`): the graphics driver stopped or was reset while the game ran. There is no confirmed fix in the launcher yet. Please post your graphics card and driver version in [#699](https://github.com/isaac-btw/AmericasLauncher/discussions/699) instead of a new thread.

**Ultrawide and other aspect ratios in Vodka.**
Planned. ([#674](https://github.com/isaac-btw/AmericasLauncher/issues/674))

## Still stuck?

Ask in [Q&A](https://github.com/isaac-btw/AmericasLauncher/discussions/categories/q-a) or on [Discord](https://discord.gg/NSMRVUbHmJ). Say which launcher version and runner you use, and paste the text from the launcher's log box.
