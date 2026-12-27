# Smeltio

![The launcher](art/launcher.png)

A factory modpack for Minecraft 1.21.1. You land on **Verrin** with a pistol, a steam drill and a furnace. Build a factory, run trains between its mines, fight the bugs your smoke wakes, launch rockets, and fly platforms to four more worlds.

126 subjects of research, 111 quests, two-lane belts and arms, oil, drones, railways with signals, and one dying town to relight.

## Play

You need Windows and your own Minecraft: Java Edition.

1. **[Download Smeltio.exe](https://github.com/rebell0w/smeltio/releases/latest/download/Smeltio.exe)** and put it where you like.
2. Open it and press **Install**. It gets the mods and sets up Minecraft for you. That is about 75 MB, and the NeoForge mod loader on top.
3. Minecraft's own launcher opens with *Smeltio* selected. Press **Play** there.
4. Create a **new world**. Minecraft shows a notice about experimental settings: press **Yes**, that is normal for packs with their own worlds.

Windows may say it does not know this program, because it is not signed. Choose *More info*, then *Run anyway*.

After that, just open the launcher. It updates the game and itself.

Your other Minecraft worlds and settings are not touched. The game has its own folder, which you can open from *Settings*. Mods you add there yourself stay. Give the game 6 GB of memory if you can; that is also in *Settings*.

## In the game

**K** quest book · **Y** research · **O** make things by hand · **I** what your works makes, and how far its smoke reaches · hold **Z** to look closer

The [guide](GUIDE.md) has the rest.

| | |
|---|---|
| ![The works](art/factory.jpg) | ![The railway](art/railway.jpg) |
| ![Belts and arms](art/lines.jpg) | ![The Chirr](art/chirr.jpg) |

This is an early release. Tell us what is too hard, too slow or broken.

## Mods it installs

These come straight from their own pages on Modrinth. Thanks to everyone who makes them.

[Create](https://modrinth.com/mod/create), [Create Crafts & Additions](https://modrinth.com/mod/createaddition), [Immersive Engineering](https://modrinth.com/mod/immersiveengineering), [Mekanism](https://modrinth.com/mod/mekanism), [Mekanism Generators](https://modrinth.com/mod/mekanism-generators), [Ad Astra](https://modrinth.com/mod/ad-astra), [JEI](https://modrinth.com/mod/jei), [Jade](https://modrinth.com/mod/jade), [JourneyMap](https://modrinth.com/mod/journeymap), [Sodium](https://modrinth.com/mod/sodium), [FerriteCore](https://modrinth.com/mod/ferrite-core), [ModernFix](https://modrinth.com/mod/modernfix), [Curios](https://modrinth.com/mod/curios), [Mouse Tweaks](https://modrinth.com/mod/mouse-tweaks), [AppleSkin](https://modrinth.com/mod/appleskin), [Resourceful Lib](https://modrinth.com/mod/resourceful-lib), [Resourceful Config](https://modrinth.com/mod/resourceful-config), [Common Storage Lib](https://modrinth.com/mod/common-storage-lib), [Athena](https://modrinth.com/mod/athena-ctm), [Just Zoom](https://modrinth.com/mod/just-zoom), [Konkrete](https://modrinth.com/mod/konkrete).

The machines, worlds, creatures and story of Smeltio are original.

**Not an official Minecraft product. Not approved by or associated with Mojang or Microsoft**, and not connected to the makers of any other game.

## For the person who runs it

- `Publish update.bat` sends the newest build of the pack to everybody and to the server. It shows what will change and asks before it does anything.
- `Host server.bat` runs the server on this PC, opens its port on the router (UPnP) and tells every launcher the address, also when it changes. Type `stop` to end it, and the port is closed again.
- `publish.json` says where the pack and the server folder are. `server_address` is only for a server that runs somewhere else.
- `python test.py` checks installing and updating from start to finish without touching GitHub or Minecraft.
- Keep the old releases. Files that did not change are still downloaded from them.
