using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
#if SPT5
using BepInEx.Unity.IL2CPP;
using SPTushonka.Common.Http;
#else
using SPT.Common.Http;
#endif

namespace RestrictionRemover.Client;

[BepInPlugin(Plugin.Guid, "Configurable restrictions", "2.0.1")]
#if SPT5
public class Plugin : BasePlugin
{
    internal const string Guid = "com.vipe-exx2.restrictionremover";

    public override void Load()
    {
        var settings = new SettingsSync(Config, Log);
        settings.Start();
        InventoryFixes.Start(Log, settings.IsOn("RemoveInsuranceRestrictions"));
        FreeLook.Start(Log, settings.Slider("RemoveFreeLookRestrictions"));
        SpecialSlotStacks.Start(Log, settings.Entry("RemoveSpecialSlotRestrictions"));
        RaidModding.Start(Log, settings.Entry("RemoveRaidModdingRestrictions"));
        EquippedModding.Start(Log, settings.Entry("RemoveEquippedModdingRestrictions"));
        EquippedPlates.Start(Log, settings.Entry("RemoveEquippedPlateRestrictions"));
        TabSearching.Start(Log, settings.Entry("RemoveTabSearchRestrictions"));
        RailAiming.Start(Log, settings.Entry("RemoveRailRestrictions"));
        AimZoom.Start(Log, settings.Entry("RemoveAimZoomRestrictions"));
        FieldOfView.Start(Log, settings.Entry("RemoveFieldOfViewRestrictions"));
        // The other mods are only known once all of them are loaded.
        IL2CPPChainloader.Instance.Finished += () =>
        {
            FieldOfView.MakeRoomFor(IL2CPPChainloader.Instance.Plugins.Values.Select(plugin => plugin.Metadata), Config);
            ClippingFix.TakeOver();
        };
        var runner = AddComponent<ClippingFixRunner>();
        var fixClipping = ClippingFix.Start(Config, Log, on => runner.enabled = on);
        GripHold.Start(Log, settings.Entry("RemoveRailRestrictions"), fixClipping);
    }
}

public class ClippingFixRunner : UnityEngine.MonoBehaviour
{
    public ClippingFixRunner(IntPtr pointer) : base(pointer)
    {
    }

    private void Update() => ClippingFix.Tick();
}
#else
public class Plugin : BaseUnityPlugin
{
    internal const string Guid = "com.vipe-exx2.restrictionremover";

    private void Awake()
    {
        var settings = new SettingsSync(Config, Logger);
        settings.Start();
        InventoryFixes.Start(Logger, settings.IsOn("RemoveInsuranceRestrictions"));
        FreeLook.Start(Logger, settings.Slider("RemoveFreeLookRestrictions"));
        SpecialSlotStacks.Start(Logger, settings.Entry("RemoveSpecialSlotRestrictions"));
        RaidModding.Start(Logger, settings.Entry("RemoveRaidModdingRestrictions"));
        EquippedModding.Start(Logger, settings.Entry("RemoveEquippedModdingRestrictions"));
        EquippedPlates.Start(Logger, settings.Entry("RemoveEquippedPlateRestrictions"));
        TabSearching.Start(Logger, settings.Entry("RemoveTabSearchRestrictions"));
        RailAiming.Start(Logger, settings.Entry("RemoveRailRestrictions"));
        AimZoom.Start(Logger, settings.Entry("RemoveAimZoomRestrictions"));
        FieldOfView.Start(Logger, settings.Entry("RemoveFieldOfViewRestrictions"));
        StartCoroutine(AfterLoading());
        var fixClipping = ClippingFix.Start(Config, Logger, on => enabled = on);
        GripHold.Start(Logger, settings.Entry("RemoveRailRestrictions"), fixClipping);
    }

    // The other mods are only known once all of them are loaded, which is before the next frame.
    private System.Collections.IEnumerator AfterLoading()
    {
        yield return null;
        FieldOfView.MakeRoomFor(BepInEx.Bootstrap.Chainloader.PluginInfos.Values.Select(plugin => plugin.Metadata), Config);
        ClippingFix.TakeOver();
    }

    private void Update() => ClippingFix.Tick();
}
#endif

/// <summary>Shows the server mod's settings in the F12 menu. The server's config.json stays the one real copy.</summary>
internal sealed class SettingsSync
{
    private const string Section = "Remove restrictions (restart the game after changing)";
    private const string LiveSection = "Remove restrictions (works right away)";
    private const string DeathSection = "Lose more on death (works right away)";

    private readonly ConfigFile _config;
    private readonly ManualLogSource _log;
    private readonly Dictionary<string, ConfigEntry<bool>> _entries = new Dictionary<string, ConfigEntry<bool>>();
    private readonly Dictionary<string, ConfigEntry<int>> _sliders = new Dictionary<string, ConfigEntry<int>>();
    private readonly object _lock = new object();
    // Dragging a slider changes it many times a second, so only where it ends up is sent.
    private const int SliderPause = 400;
    private Task _sending = Task.CompletedTask;
    private int _lastSend;

    public SettingsSync(ConfigFile config, ManualLogSource log)
    {
        _config = config;
        _log = log;
    }

    public void Start()
    {
        // Otherwise the file is written again for every single option.
        _config.SaveOnConfigSet = false;
        try
        {
            AddAll();
        }
        finally
        {
            _config.SaveOnConfigSet = true;
            _config.Save();
        }
    }

    private void AddAll()
    {
        Add("RemoveFaceCoverRestrictions", "Face covers", true, "Masks, balaclavas and gas masks go with any headwear, headset or glasses.");
        Add("RemoveEyewearRestrictions", "Eyewear", true, "Glasses and goggles go with any headwear, mask or face shield.");
        Add("RemoveHeadsetRestrictions", "Headsets", true, "Headsets go with any headwear or mask.");
        Add("RemoveHeadwearRestrictions", "Headwear", true, "Hats, helmets and helmet attachments go with any mask, headset or glasses.");
        Add("RemoveBodyArmorRestrictions", "Body armor", false, "Body armor can be worn together with an armored rig.");
        Add("RemoveWeaponPartRestrictions", "Weapon parts", false, "Weapon parts no longer conflict with each other or stop a stock from folding.");
        Add("RemoveRailRestrictions", "Picatinny rails", false, "Scopes, lasers, flashlights and foregrips go on any Picatinny rail, whichever of them it was made for. You can aim through a scope on the side or underneath too: the weapon turns to line it up.");
        Add("RemoveSecureContainerRestrictions", "Secure container", false, "Anything fits in a secure container.");
        Add("RemoveContainerInContainerRestrictions", "Containers in containers", false, "Any case goes in any other case or backpack, full or empty, for example a filled meds case in a money case.");
        Add("RemoveItemInContainerRestrictions", "Any item in containers", false, "Any item that isn't a container goes in any case, for example loose meds in a money case.");
        Add("RemoveBackpackRestrictions", "Backpacks", false, "Any backpack goes in any other backpack, up to 100 deep, as long as there is enough free space.");
        Add("RemoveSpecialSlotRestrictions", "Special slots", false, "Anything fits in the special slots, full stacks included.");
        Add("RemoveHolsterRestrictions", "Holster", false, "Any gun fits in the holster. Melee weapons don't.");
        Add("RemovePrimaryWeaponRestrictions", "Primary weapon slots", false, "Any gun fits in both primary weapon slots, pistols included. Melee weapons don't.");
        Add("RemoveDropRestrictions", "Undroppable items", false, "Everything can be dropped in a raid, including your secure container and armband.");
        Add("RemoveCarryLimitRestrictions", "Carry limits", false, "No limit on how many of an item you can carry, money included.");
        Add("RemoveInsuranceRestrictions", "Insurance", false, "Everything can be insured, except what is in your secure container.");
        Add("RemoveWeightRestrictions", "Weight", false, "Weight never slows you down, tires you out or makes you sluggish, however much you carry. You also gain no Strength from moving around overweight.");
        Add("RemoveInertiaRestrictions", "Inertia", false, "You start, stop, turn and lean right away, however much you carry, and landing after a jump doesn't slow you down.");
        Add("RemoveFoundInRaidRestrictions", "Found in raid quests", false, "Quests take any item, found in raid or not, daily and weekly quests included. For example the Salewas for Therapist can come from a trader or the flea market.");
        Add("RemovePurchaseLimitRestrictions", "Trader purchase limits", false, "Buy as much as you want of everything traders sell. Fence is the exception: he sells single used items.");
        Add("RemoveFleaItemRestrictions", "Flea market items", false, "Everything is for sale on the flea market, including what the game normally bans from it. You can sell all of it there too. Quest items, secure containers and items without a price are the exceptions.");
        Add("RemoveFleaLevelRestrictions", "Flea market level", false, "The flea market is open from level 1, for every item.");
        Add("RemoveRaidModdingRestrictions", "Strip weapons in raid", false, "Take any part off a weapon in a raid, pistol grips and barrels included, and put it back. Not on a weapon you are wearing or holding: move it to your backpack or the ground first. A weapon with vital parts missing can't be equipped.", LiveSection);
        Add("RemoveEquippedModdingRestrictions", "Mod equipped gear", false, "Modding, Edit build and Disassemble also work on a weapon or armor you are wearing, vital parts included. Only outside of raids. Put the vital parts back before a raid, or you can't use the weapon there.", LiveSection);
        Add("RemoveEquippedPlateRestrictions", "Swap plates on worn armor", true, "Take plates out of the armor or rig you are wearing and put others in during a raid, without taking it off first. Built-in armor stays in.", LiveSection);
        Add("RemoveTabSearchRestrictions", "Keep searching", true, "Searching a rig, body or container goes on when you switch to another tab of the inventory, such as Health. Closing the inventory still stops it.", LiveSection);
        AddSlider("RemoveFreeLookRestrictions", "Free look range", "How much further you can look around with free look. 0 is the normal game, 100 goes all the way around, and straight up and down.", LiveSection);
        Add("RemoveFieldOfViewRestrictions", "Field of view", true, "The field of view slider in the game settings goes from 20 to 150 instead of 50 to 75. Reopen the game settings to see it. Turns itself off when another field of view mod is installed.", LiveSection);
        Add("RemoveAimZoomRestrictions", "Zoom when aiming", false, "Your field of view stays the same when you aim. Scopes still magnify what you see through the lens, but the lens itself looks smaller.", LiveSection);
        Add("DropSecureContainerOnDeath", "Drop secure container", false, "You lose your secure container and everything in it when you die. It can't be insured, so it is gone for good.", DeathSection);
        Add("DropSpecialSlotsOnDeath", "Drop special slots", false, "You lose what is in your special slots when you die. The head-mounted camera always stays.", DeathSection);

        try
        {
            ReadFromServer(RequestHandler.GetJson("/restrictionremover/get"));
        }
        catch (Exception e)
        {
            _log.LogError("Could not get the settings from the server. Is the Configurable restrictions server mod installed? " + e.Message);
            return;
        }

        foreach (var entry in _entries.Values)
        {
            entry.SettingChanged += (_, _) => Send();
        }

        foreach (var slider in _sliders.Values)
        {
            slider.SettingChanged += (_, _) => Send(SliderPause);
        }
    }

    public bool IsOn(string id) => _entries[id].Value;

    public ConfigEntry<bool> Entry(string id) => _entries[id];

    public ConfigEntry<int> Slider(string id) => _sliders[id];

    private void Add(string id, string name, bool standard, string description, string section = Section) =>
        _entries[id] = _config.Bind(section, name, standard, section == Section ? description + " Restart the game for this to take effect." : description);

    private void AddSlider(string id, string name, string description, string section) =>
        _sliders[id] = _config.Bind(section, name, 0, new ConfigDescription(description, new AcceptableValueRange<int>(0, 100)));

    private void ReadFromServer(string json)
    {
        var values = _entries.Keys.ToDictionary(id => id, id => Regex.Match(json ?? "", "\"" + id + "\"\\s*:\\s*(true|false)", RegexOptions.IgnoreCase));
        var numbers = _sliders.Keys.ToDictionary(id => id, id => Regex.Match(json ?? "", "\"" + id + "\"\\s*:\\s*(\\d{1,3})\\b"));
        if (values.Values.Concat(numbers.Values).Any(v => !v.Success))
        {
            throw new FormatException("The server gave an unexpected answer.");
        }

        foreach (var value in values)
        {
            _entries[value.Key].Value = bool.Parse(value.Value.Groups[1].Value);
        }

        foreach (var number in numbers)
        {
            _sliders[number.Key].Value = int.Parse(number.Value.Groups[1].Value);
        }
    }

    // Sent in the background, one after another, so the menu never stalls and the last change always wins.
    private void Send(int pause = 0)
    {
        var json = "{" + string.Join(",", _entries.Select(e => "\"" + e.Key + "\":" + (e.Value.Value ? "true" : "false"))
            .Concat(_sliders.Select(s => "\"" + s.Key + "\":" + s.Value.Value))) + "}";
        lock (_lock)
        {
            var number = ++_lastSend;
            _sending = _sending.ContinueWith(_ =>
            {
                if (pause > 0 && Volatile.Read(ref _lastSend) == number)
                {
                    Thread.Sleep(pause);
                }

                // Everything is sent each time, so a newer change makes this one unnecessary.
                if (Volatile.Read(ref _lastSend) != number)
                {
                    return;
                }

                try
                {
                    var answer = RequestHandler.PostJson("/restrictionremover/set", json);
                    if (string.IsNullOrEmpty(answer) || !answer.Contains("RemoveHeadwearRestrictions"))
                    {
                        throw new FormatException("The server gave an unexpected answer.");
                    }

                    _log.LogInfo("Settings saved. Restart the game for changed restrictions to take effect.");
                }
                catch (Exception e)
                {
                    _log.LogError("Could not save the settings on the server: " + e.Message);
                }
            }, TaskScheduler.Default);
        }
    }
}
