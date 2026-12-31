# Configurable restrictions

An SPT mod that lets you switch off Tarkov's restrictions one by one. It works with SPT 4.1.7 and SPT 5.0, and covers items added by other mods too.

Every option is a simple switch, except free look, which is a slider. `false` keeps the normal Tarkov rules, `true` removes that restriction.

## Screenshots

An AK-102 in the holster, a pistol on the sling, an armored rig in a special slot, and a helmet, mask, headset and glasses worn together:

![Gear screen in a raid](images/gear.webp)

Head gear that normally can't be worn together:

| | | |
| --- | --- | --- |
| <img src="images/head-gear.png" alt="Skull mask under a padded helmet" height="320"> | <img src="images/helmet-and-mask.webp" alt="Helmet with its visor up over a skull mask and glasses" height="320"> | <img src="images/welding-mask.webp" alt="Welding mask" height="320"> |

The field of view slider, set low and set high:

| | |
| --- | --- |
| ![Narrow field of view](images/fov-narrow.webp) | ![Wide field of view](images/fov-wide.webp) |

Scopes, lasers and foregrips on whichever Picatinny rail you like, and still aiming through a sight at the far end of the gun:

| | |
| --- | --- |
| ![A scope and a laser on side rails](images/rails-scope.webp) | ![A foregrip and a laser on the top rail, with a red dot out front](images/rails-mixed.webp) |

![Aiming through a red dot on the handguard](images/rail-aiming.webp)

An M4A1 stripped in the backpack during a raid, down to its lower half:

![Weapon without its pistol grip and receiver](images/stripped-weapon.webp)

## Options

| Option in `config.json` | What it does when `true` | Default |
| --- | --- | --- |
| `RemoveHeadwearRestrictions` | Hats, helmets and helmet attachments go with any mask, headset or glasses | on |
| `RemoveFaceCoverRestrictions` | Masks go with any headwear, headset or glasses | on |
| `RemoveEyewearRestrictions` | Glasses go with any headwear, mask or face shield | on |
| `RemoveHeadsetRestrictions` | Headsets go with any headwear or mask | on |
| `RemoveBodyArmorRestrictions` | Body armor can be worn with an armored rig | off |
| `RemoveWeaponPartRestrictions` | Weapon parts no longer conflict with each other | off |
| `RemoveRailRestrictions` | Scopes, lasers, flashlights and foregrips go on any Picatinny rail, and you can aim through a scope on the side or underneath | off |
| `RemoveSecureContainerRestrictions` | Anything fits in a secure container | off |
| `RemoveContainerInContainerRestrictions` | Any case goes in any other case or backpack | off |
| `RemoveItemInContainerRestrictions` | Any loose item goes in any case | off |
| `RemoveBackpackRestrictions` | Backpacks go in backpacks, up to 100 deep | off |
| `RemoveSpecialSlotRestrictions` | Anything fits in the special slots, full stacks included | off |
| `RemoveHolsterRestrictions` | Any gun fits in the holster | off |
| `RemovePrimaryWeaponRestrictions` | Any gun fits in the primary weapon slots | off |
| `RemoveDropRestrictions` | Everything except pockets can be dropped in a raid | off |
| `RemoveCarryLimitRestrictions` | No limit on how many of an item you can carry | off |
| `RemoveInsuranceRestrictions` | Everything can be insured, except your secure container and what is in it | off |
| `RemoveWeightRestrictions` | Weight never slows you down or tires you out | off |
| `RemoveInertiaRestrictions` | You start, stop, turn and lean right away, however much you carry | off |
| `RemoveFoundInRaidRestrictions` | Quests take any item, found in raid or not, daily and weekly quests included | off |
| `RemoveRaidModdingRestrictions` | Any part comes off a weapon in a raid, vital parts included, unless you are wearing or holding that weapon | off |
| `RemoveEquippedModdingRestrictions` | Modding, Edit build and Disassemble also work on a weapon or armor you are wearing, outside of raids | off |
| `RemoveEquippedPlateRestrictions` | Armor plates can be swapped in a raid while you are wearing the armor or rig | on |
| `RemoveTabSearchRestrictions` | Searching a rig, body or container goes on when you switch to another tab of the inventory, such as Health. Closing the inventory still stops it | on |
| `RemoveFreeLookRestrictions` | A slider from 0 to 100 for how much further you can look around with free look. 0 is the normal game, 100 goes all the way around, and straight up and down | 0 |
| `RemoveFieldOfViewRestrictions` | The field of view slider goes from 20 to 150 instead of 50 to 75. Turns itself off when another field of view mod is installed, such as Fontaine's FOV Fix | on |
| `RemoveAimZoomRestrictions` | Your field of view stays the same when you aim. Scopes still magnify through the lens | off |
| `RemovePurchaseLimitRestrictions` | Buy as much as you want from every trader except Fence | off |
| `RemoveFleaItemRestrictions` | Everything is for sale on the flea market, except quest items, secure containers and items without a price | off |
| `RemoveFleaLevelRestrictions` | The flea market is open from level 1, for every item | off |

Two options work the other way around, and make you lose more when you die:

| Option in `config.json` | What it does when `true` | Default |
| --- | --- | --- |
| `DropSecureContainerOnDeath` | You lose your secure container and everything in it | off |
| `DropSpecialSlotsOnDeath` | You lose what is in your special slots, except the head-mounted camera | off |

The mod also reduces clipping: head gear worn together fits under each other, and your left arm no longer goes through the weapon when a foregrip is on its top or side. That has its own switch in the F12 menu, and a slider from 1 to 8 for how many processor cores may work on it. Expect bugs with more than 4. With Dual Face Cover installed, the switch and the slider of both mods change together.

## Install

1. Get the zip for your SPT version. The two are not interchangeable.
2. Close the game and the server.
3. Extract the zip into your SPT folder, the one with `EscapeFromTarkov.exe` in it.

## Change the options

- **In game:** press F12 and open Configurable restrictions. Restart the game afterwards. Stripping weapons, swapping plates, searching, free look, field of view and zoom when aiming work right away.
- **By hand:** edit `SPT_Runtime/user/mods/ConfigurableRestrictions/config.json`, then restart the server and the game.

## Build

You need the .NET 10 SDK and an SPT install that has been started at least once. The projects look for SPT 5.0 in `C:\SPT` and SPT 4.1.7 in `C:\SPT 4.1.7`. Change `Game` and `SptDir` in the two `.csproj` files if yours are somewhere else.

Use `-p:Spt=5` for SPT 5.0 or `-p:Spt=4` for SPT 4.1.7:

```
dotnet build src/Server/RestrictionRemover.csproj -c Release -p:Spt=5 -o build/server5
dotnet build src/Client/RestrictionRemover.Client.csproj -c Release -p:Spt=5 -o build/client5
```

## License

[MIT](LICENSE)
