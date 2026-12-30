using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using RestrictionRemover.Client.Core;
using UnityEngine;
#if SPT5
using SPTushonka.Custom.Utils;
#else
using SPT.Custom.Utils;
#endif
using Numerics = System.Numerics;
using SlotView = EFT.PlayerBody.SlotView;

namespace RestrictionRemover.Client;

/// <summary>
/// Watches what everyone wears on their head and swaps in reshaped meshes, so that each item sits neatly under the next one.
/// The game reuses its models, so the original meshes are always put back before a model is handed back.
/// </summary>
internal static class ClippingFix
{
    private const float CheckInterval = 0.25f;
    private const float BusyInterval = 0.05f;
    // For characters nobody can see right now.
    private const float UnseenInterval = 1f;
    private const int ResultsKept = 60;

    private static readonly List<Outfit> Outfits = new List<Outfit>();
    private static readonly Dictionary<string, Task<Result>> Results = new Dictionary<string, Task<Result>>();
    private static readonly Queue<string> ResultAges = new Queue<string>();
    private static readonly SemaphoreSlim Workers = new SemaphoreSlim(1);
    private static readonly HashSet<string> Reported = new HashSet<string>();

    private static Harmony _harmony;
    private static ManualLogSource _log;
    private static ConfigEntry<bool> _enabled;
    private static ConfigEntry<int> _speed;
    private static int _next;
    private static Action<bool> _setRunning;

    public static ConfigEntry<bool> Start(ConfigFile config, ManualLogSource log, Action<bool> setRunning)
    {
        _log = log;
        _setRunning = setRunning;
        _enabled = config.Bind("Clipping", "Fix clipping", true,
            "Tucks headsets, masks and glasses under whatever is worn over them, and keeps your left arm from going through the weapon when a foregrip is on its top or side. Works right away, no restart needed. With Dual Face Cover installed, its Fix Clipping switch changes along with this one.");
        _speed = config.Bind("Clipping", "Clipping fix speed", 1, new ConfigDescription("How many processor cores may work on an outfit you have not worn since the game started. Higher shows the fix a little sooner. Don't expect 8 to be 8x faster, because part of the work can't be split up. Warning: expect bugs with more than 4 cores. 1 is the gentlest for your frame rate. Works right away.", new AcceptableValueRange<int>(1, 8)));
        SurfaceReach.Threads = _speed.Value;
        _speed.SettingChanged += (_, _) => SurfaceReach.Threads = _speed.Value;
        _harmony = new Harmony("com.vipe-exx2.restrictionremover");
        _enabled.SettingChanged += (_, _) => Try(() => Switch(_enabled.Value));
        Try(() =>
        {
            _harmony.Patch(AccessTools.Method(typeof(SlotView), nameof(SlotView.CreateAndParent)), postfix: Hook(nameof(AfterCreate)));
            _harmony.Patch(AccessTools.Method(typeof(SlotView), nameof(SlotView.DestroyCurrentModel)), prefix: Hook(nameof(BeforeDestroy)));
            Switch(_enabled.Value);
        });
        return _enabled;
    }

    // While it is off there is no work per frame. What everyone wears is still noted, because the slots other mods add, such as
    // the second one of DualFaceCover, could not be found again afterwards.
    private static void Switch(bool on)
    {
        _setRunning(on);
        foreach (var outfit in Outfits)
        {
            outfit.NextCheck = 0f;
            if (!on)
            {
                Try(outfit.Restore);
            }
        }
    }

    private static HarmonyMethod Hook(string name) => new HarmonyMethod(typeof(ClippingFix), name);

    // Called every frame while the fix is on. Looks at one character per frame at most, so more characters never means a slower frame.
    public static void Tick()
    {
        var now = Time.unscaledTime;
        for (var tries = Outfits.Count; tries > 0; tries--)
        {
            _next = _next + 1 < Outfits.Count ? _next + 1 : 0;
            var outfit = Outfits[_next];
            if (now < outfit.NextCheck)
            {
                continue;
            }

            if (outfit.Hidden)
            {
                // Looked at often, so that the fix is there soon after the character appears. This costs next to nothing.
                outfit.NextCheck = now + BusyInterval;
                continue;
            }

            Check(_next, now);
            return;
        }
    }

    private static void Check(int index, float now)
    {
        var outfit = Outfits[index];
        try
        {
            if (outfit.Body == null || outfit.Items.Count == 0)
            {
                Outfits.RemoveAt(index);
                outfit.Restore();
                return;
            }

            outfit.NextCheck = now + outfit.Check();
        }
        catch (Exception e)
        {
            Report("Leaving one character's gear as it is: " + e);
            Try(outfit.Restore);
            outfit.NextCheck = now + 5f;
        }
    }

    /// <summary>
    /// DualFaceCover has the same fix with a switch of its own. Two fixes on the same meshes would fight, so only this one runs,
    /// and the two switches always change together. Called once every mod is loaded.
    /// </summary>
    public static void TakeOver()
    {
        Try(() =>
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name.StartsWith("DualFaceCover", StringComparison.Ordinal)))
            {
                var refresh = assembly.GetType("DualFaceCover.Client.ClippingFix", false)?
                    .GetMethod("Refresh", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (refresh != null)
                {
                    _harmony.Patch(refresh, prefix: Hook(nameof(InsteadOfDualFaceCover)));
                    Link(assembly);
                    _log.LogInfo("DualFaceCover found. The Fix clipping switches of both mods now change together.");
                }
            }
        });
    }

    private static void Link(Assembly dualFaceCover)
    {
        var plugin = dualFaceCover.GetType("DualFaceCover.Client.Plugin", false);
        Link(_enabled, Setting<bool>(plugin, "FixClipping"));
        Link(_speed, Setting<int>(plugin, "FixSpeed"));
    }

    private static ConfigEntry<T> Setting<T>(Type plugin, string name) =>
        plugin?.GetProperty(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(null) as ConfigEntry<T>;

    private static void Link<T>(ConfigEntry<T> own, ConfigEntry<T> other)
    {
        if (other == null)
        {
            return;
        }

        // Setting the value it already has does nothing, so the two can't keep answering each other.
        other.Value = own.Value;
        other.SettingChanged += (_, _) => own.Value = other.Value;
        own.SettingChanged += (_, _) => other.Value = own.Value;
    }

    private static bool InsteadOfDualFaceCover() => false;

    private static void AfterCreate(SlotView __instance)
    {
        Try(() => Track(__instance));
    }

    private static void Track(SlotView view)
    {
        var slot = view.EquipmentSlot;
        var body = view._playerBody;
        if (body == null || view._model == null
            || (slot != EquipmentSlot.Headwear && slot != EquipmentSlot.FaceCover && slot != EquipmentSlot.Eyewear && slot != EquipmentSlot.Earpiece))
        {
            return;
        }

        var outfit = Outfits.FirstOrDefault(o => o.Body == body);
        if (outfit == null)
        {
            if (!_enabled.Value)
            {
                Outfits.RemoveAll(o => o.Body == null || o.Items.Count == 0);
            }

            Outfits.Add(outfit = new Outfit(body));
        }

        outfit.Remove(view);
        outfit.Items.Add(new Item(view, slot));
        outfit.NextCheck = 0f;
    }

    private static void BeforeDestroy(SlotView __instance)
    {
        if (Outfits.Count > 0)
        {
            Try(() => Outfits.ForEach(o => o.Remove(__instance)));
        }
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            Report(e.ToString());
        }
    }

    private static void Report(string problem)
    {
        if (Reported.Count < 20 && Reported.Add(problem))
        {
            _log.LogWarning("Clipping fix: " + problem);
        }
    }

    private static Task<Result> Request(string key, List<WornItem> items)
    {
        if (Results.TryGetValue(key, out var known))
        {
            return known;
        }

        var task = Task.Run(async () =>
        {
            await Workers.WaitAsync().ConfigureAwait(false);
            var thread = Thread.CurrentThread;
            var priority = thread.Priority;
            try
            {
                // The game itself always comes first.
                thread.Priority = System.Threading.ThreadPriority.BelowNormal;
                var fitted = OutfitFitter.Fit(items, out var missing);
                return new Result
                {
                    Meshes = items.SelectMany(i => i.Meshes).Select(m => fitted.TryGetValue(m, out var f) ? f : null).ToArray(),
                    Missing = missing,
                };
            }
            finally
            {
                thread.Priority = priority;
                Workers.Release();
            }
        });
        Results[key] = task;
        ResultAges.Enqueue(key);
        if (ResultAges.Count > ResultsKept)
        {
            Results.Remove(ResultAges.Dequeue());
        }

        return task;
    }

    private static string FileOf(string path)
    {
        // Files added by server mods are kept elsewhere.
        if (BundleManager.Bundles.TryGetValue(path, out var added))
        {
            return Path.GetFullPath(BundleManager.GetBundleFilePath(added));
        }

        return Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, "Windows", path));
    }

    private static Numerics.Matrix4x4 Convert(Matrix4x4 m) => new Numerics.Matrix4x4(
        m.m00, m.m10, m.m20, m.m30,
        m.m01, m.m11, m.m21, m.m31,
        m.m02, m.m12, m.m22, m.m32,
        m.m03, m.m13, m.m23, m.m33);

    private static bool Same(SlotView a, SlotView b) =>
#if SPT5
        a.Pointer == b.Pointer;
#else
        ReferenceEquals(a, b);
#endif

    private sealed class Result
    {
        public FittedMesh[] Meshes;
        public List<string> Missing;
    }

    private sealed class Outfit
    {
        public readonly PlayerBody Body;
        public readonly List<Item> Items = new List<Item>();
        public float NextCheck;

        private readonly Transform _head;
        private bool _settled;
        private Task<Result> _work;
        private Part[] _workParts;
        private FittedMesh[] _toShow;
        private int _shown;

        public bool Hidden => Body != null && Items.Count > 0 && !Body.gameObject.activeInHierarchy;

        public Outfit(PlayerBody body)
        {
            Body = body;
            _head = body.PlayerBones.Head.Original;
        }

        public void Remove(SlotView view)
        {
            for (var i = Items.Count - 1; i >= 0; i--)
            {
                if (Same(Items[i].View, view))
                {
                    Items[i].Restore();
                    Items.RemoveAt(i);
                    _settled = false;
                    // What is being worked out still includes this item.
                    _work = null;
                    _toShow = null;
                    NextCheck = 0f;
                }
            }
        }

        public void Restore()
        {
            _settled = false;
            _work = null;
            _toShow = null;
            Items.ForEach(i => i.Restore());
        }

        /// <summary>Returns how long to wait until the next call.</summary>
        public float Check()
        {
            // One item can't clip with anything, so there is nothing to follow.
            if (Items.Count < 2)
            {
                if (!_settled)
                {
                    Restore();
                    _settled = true;
                }

                return UnseenInterval;
            }

            // A face shield being lowered, or an item switching to another shape, needs a new fit once it stands still.
            var toHead = _head.worldToLocalMatrix;
            var changed = false;
            foreach (var item in Items)
            {
                changed |= item.Update(toHead, _head);
            }

            if (changed)
            {
                _settled = false;
                _work = null;
                _toShow = null;
                return BusyInterval;
            }

            if (_settled)
            {
                return Items.Any(i => i.Visible) ? CheckInterval : UnseenInterval;
            }

            if (_toShow != null)
            {
                return ShowNext();
            }

            if (_work == null)
            {
                _workParts = Items.SelectMany(i => i.Parts.Where(p => p.Active)).ToArray();
                _work = Request(Describe(out var worn), worn);
            }

            if (!_work.IsCompleted)
            {
                return BusyInterval;
            }

            var work = _work;
            _work = null;
            if (work.IsFaulted)
            {
                Report("Could not work out a fit: " + work.Exception?.GetBaseException());
                Restore();
                _settled = true;
                return CheckInterval;
            }

            if (work.Result.Missing.Count > 0)
            {
                Report("No model file found for " + string.Join(", ", work.Result.Missing.Distinct()) + ", leaving it as it is.");
            }

            _toShow = work.Result.Meshes;
            _shown = 0;
            return ShowNext();
        }

        // One new shape per frame, because making one takes the game a moment.
        private float ShowNext()
        {
            while (_shown < _toShow.Length)
            {
                var i = _shown++;
                if (_workParts[i].Show(_toShow[i]))
                {
                    return 0f;
                }
            }

            _toShow = null;
            _settled = true;
            return CheckInterval;
        }

        private string Describe(out List<WornItem> worn)
        {
            worn = Items.Select(i => i.Describe()).ToList();
            var key = new StringBuilder();
            foreach (var item in worn)
            {
                key.Append(item.IsHelmet ? 'H' : 'I').Append(item.IsFaceCover ? 'F' : item.IsHeadset ? 'E' : ' ').Append(string.Join("|", item.Files));
                foreach (var mesh in item.Meshes)
                {
                    var m = mesh.ToHead;
                    key.Append('\n').Append(mesh.Name).Append(mesh.VertexCount).Append(' ').Append(mesh.Bone);
                    foreach (var value in new[] { m.M11, m.M12, m.M13, m.M21, m.M22, m.M23, m.M31, m.M32, m.M33, m.M41, m.M42, m.M43 })
                    {
                        key.Append(' ').Append((int)Math.Round(value * 500f));
                    }
                }

                key.Append('\n');
            }

            return key.ToString();
        }
    }

    private sealed class Item
    {
        public readonly SlotView View;
        public Part[] Parts = Array.Empty<Part>();

        private readonly EquipmentSlot _slot;
        private readonly GameObject _model;
        private int _childCount = -1;

        public Item(SlotView view, EquipmentSlot slot)
        {
            View = view;
            _slot = slot;
            _model = view._model;
        }

        public bool Visible => Parts.Any(p => p.Visible);

        public void Restore()
        {
            foreach (var part in Parts)
            {
                part.Show(null);
            }
        }

        public bool Update(Matrix4x4 worldToHead, Transform head)
        {
            if (_model == null)
            {
                return false;
            }

            var renderers = _model.GetComponentsInChildren<Renderer>(true);
            var changed = false;
            if (renderers.Length != _childCount)
            {
                // Something was attached or removed, for example a face shield.
                Restore();
                _childCount = renderers.Length;
                var parts = new List<Part>();
                foreach (var renderer in renderers)
                {
                    var part = Part.Create(renderer, head);
                    if (part != null)
                    {
                        parts.Add(part);
                    }
                }

                Parts = parts.ToArray();
                changed = true;
            }

            foreach (var part in Parts)
            {
                changed |= part.Update(worldToHead);
            }

            return changed;
        }

        public WornItem Describe()
        {
            var item = View._item ?? View.ContainedItem.Value;
            var paths = new List<string>();
#if SPT5
            var all = new Il2CppSystem.Collections.Generic.List<EFT.InventoryLogic.Item>(ItemExtensions.GetAllItems(item));
#else
            var all = new List<EFT.InventoryLogic.Item>(ItemExtensions.GetAllItems(item));
#endif
            for (var i = 0; i < all.Count; i++)
            {
                var path = all[i].Prefab?.path;
                if (!string.IsNullOrEmpty(path))
                {
                    paths.Add(path);
                }
            }

            return new WornItem
            {
                Name = _slot.ToString(),
                IsFaceCover = _slot == EquipmentSlot.FaceCover,
                IsHeadset = _slot == EquipmentSlot.Earpiece,
                IsHelmet = _slot == EquipmentSlot.Headwear && IsHelmet(item),
                Files = paths.Distinct().Select(FileOf).ToArray(),
                Meshes = Parts.Where(p => p.Active).Select(p => p.Describe()).ToList(),
            };
        }

        // Hats have neither armor of their own nor slots for armor and attachments.
        private static bool IsHelmet(EFT.InventoryLogic.Item item)
        {
#if SPT5
            var template = item.Template?.TryCast<ArmoredEquipmentTemplate>();
            var compound = item.TryCast<CompoundItem>();
#else
            var template = item.Template as ArmoredEquipmentTemplate;
            var compound = item as CompoundItem;
#endif
            return (template != null && template.armorClass > 0) || (compound?.Slots != null && compound.Slots.Length > 0);
        }
    }

    private sealed class Part
    {
        private readonly Renderer _renderer;
        private readonly GameObject _object;
        private readonly Transform _transform;
        private readonly MeshFilter _filter;
        private readonly SkinnedMeshRenderer _skinned;
        private readonly int _bone = -1;
        private readonly Transform _boneTransform;

        private Mesh _original;
        private Mesh _fitted;
        private Matrix4x4 _toHead;

        public bool Active { get; private set; }

        public bool Visible => _renderer != null && _renderer.isVisible;

        private Part(Renderer renderer, MeshFilter filter, SkinnedMeshRenderer skinned, Transform head)
        {
            _renderer = renderer;
            _object = renderer.gameObject;
            _transform = renderer.transform;
            _filter = filter;
            _skinned = skinned;
            if (skinned == null)
            {
                return;
            }

            var bones = skinned.bones;
            for (var i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null)
                {
                    continue;
                }

                if (_bone < 0 || bones[i] == head)
                {
                    _bone = i;
                    _boneTransform = bones[i];
                }

                if (bones[i] == head)
                {
                    break;
                }
            }
        }

        private Mesh Current
        {
            get => _skinned != null ? _skinned.sharedMesh : _filter != null ? _filter.sharedMesh : null;
            set
            {
                if (_skinned != null)
                {
                    _skinned.sharedMesh = value;
                }
                else if (_filter != null)
                {
                    _filter.sharedMesh = value;
                }
            }
        }

        public static Part Create(Renderer renderer, Transform head)
        {
            if (renderer == null)
            {
                return null;
            }

#if SPT5
            var skinned = renderer.TryCast<SkinnedMeshRenderer>();
#else
            var skinned = renderer as SkinnedMeshRenderer;
#endif
            var filter = skinned == null ? renderer.GetComponent<MeshFilter>() : null;
            return skinned == null && filter == null ? null : new Part(renderer, filter, skinned, head);
        }

        /// <summary>Returns true if the part looks different from the last time.</summary>
        public bool Update(Matrix4x4 worldToHead)
        {
            var mesh = _object == null ? null : Current;
            var active = mesh != null && _object.activeInHierarchy && (_skinned == null || _bone >= 0);
            var changed = active != Active;
            Active = active;
            if (!active)
            {
                return changed;
            }

            if (_fitted != null && mesh != _fitted)
            {
                // The game switched to another shape by itself.
                UnityEngine.Object.Destroy(_fitted);
                _fitted = null;
            }

            if (_fitted == null && mesh != _original)
            {
                _original = mesh;
                changed = true;
            }

            var toHead = _skinned == null ? worldToHead * _transform.localToWorldMatrix : worldToHead * _boneTransform.localToWorldMatrix;
            // Other bones move with every breath, so only parts that hang on the head itself are followed.
            if (changed || (_skinned == null && !Near(toHead, _toHead)))
            {
                _toHead = toHead;
                changed = true;
            }

            return changed;
        }

        public WornMesh Describe()
        {
            var center = _original.bounds.center;
            return new WornMesh
            {
                Name = _original.name,
                VertexCount = _original.vertexCount,
                Center = new Numerics.Vector3(center.x, center.y, center.z),
                Bone = _bone,
                ToHead = Convert(_toHead),
            };
        }

        /// <summary>Shows the new shape, or the original if there is none. Returns true if that took building a mesh.</summary>
        public bool Show(FittedMesh shape)
        {
            if (shape == null && _fitted == null)
            {
                return false;
            }

            var old = _fitted;
            _fitted = shape == null || _object == null ? null : MeshBuilder.Build(shape);
            if (_object != null && (_fitted != null || (old != null && Current == old)))
            {
                Current = _fitted != null ? _fitted : _original;
            }

            if (_original != null)
            {
                // While it is swapped out nothing in the game uses the original, and it must not be cleaned up.
                _original.hideFlags = _fitted != null
                    ? _original.hideFlags | HideFlags.DontUnloadUnusedAsset
                    : _original.hideFlags & ~HideFlags.DontUnloadUnusedAsset;
            }

            if (old != null)
            {
                UnityEngine.Object.Destroy(old);
            }

            return _fitted != null;
        }

        private static bool Near(Matrix4x4 a, Matrix4x4 b)
        {
            const float turn = 0.01f;
            const float shift = 0.0015f;
            return Math.Abs(a.m00 - b.m00) < turn && Math.Abs(a.m01 - b.m01) < turn && Math.Abs(a.m02 - b.m02) < turn
                && Math.Abs(a.m10 - b.m10) < turn && Math.Abs(a.m11 - b.m11) < turn && Math.Abs(a.m12 - b.m12) < turn
                && Math.Abs(a.m20 - b.m20) < turn && Math.Abs(a.m21 - b.m21) < turn && Math.Abs(a.m22 - b.m22) < turn
                && Math.Abs(a.m03 - b.m03) < shift && Math.Abs(a.m13 - b.m13) < shift && Math.Abs(a.m23 - b.m23) < shift;
        }
    }
}
