using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT.CameraControl;
using HarmonyLib;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RestrictionRemover.Client;

/// <summary>Makes the reticle of every sight bigger or smaller. The sight itself and the picture in it stay the same.</summary>
internal static class ReticleSize
{
    private const int Normal = 100;

    private static readonly int MarkTex = Shader.PropertyToID("_MarkTex");
    private static readonly int MarkShift = Shader.PropertyToID("_MarkShift");

    // What was there before, by instance id. Sights of the same model share a material.
    private static readonly Dictionary<int, Change> Changes = new Dictionary<int, Change>();

    private static ManualLogSource _log;
    private static ConfigEntry<int> _percent;
    private static bool _patched;
    private static bool _reported;

    private static float Factor => _percent.Value / (float)Normal;

    public static void Start(ManualLogSource log, ConfigFile config)
    {
        _log = log;
        _percent = config.Bind("Sights", "Reticle size (%)", Normal, new ConfigDescription(
            "Further right makes the reticle bigger, further left smaller. Only the reticle changes, not the scope or what you see through it. " +
            "100 is the normal size and changes nothing. The center stays on target, but the range marks of a scope only match at 100. Works right away.",
            new AcceptableValueRange<int>(50, 300)));
        _percent.SettingChanged += (_, _) => Try(Refresh);
        if (_percent.Value != Normal)
        {
            Try(Patch);
        }
    }

    // Only hooks into the game once the slider is moved.
    private static void Patch()
    {
        if (_patched)
        {
            return;
        }

        _patched = true;
        var harmony = new Harmony("com.vipe-exx2.restrictionremover.reticlesize");
        foreach (var (type, hook) in new[] { (typeof(CollimatorSight), nameof(BeforeDotSight)), (typeof(OpticSight), nameof(BeforeScope)) })
        {
            var target = AccessTools.DeclaredMethod(type, "OnEnable") ?? throw new MissingMethodException(type.Name, "OnEnable");
            harmony.Patch(target, new HarmonyMethod(typeof(ReticleSize), hook));
        }
    }

    private static void Refresh()
    {
        if (_percent.Value == Normal)
        {
            foreach (var change in Changes.Values)
            {
                change.Undo();
            }

            Changes.Clear();
        }
        else
        {
            Patch();
            foreach (var change in Changes.Values)
            {
                change.Apply(Factor);
            }

            foreach (var sight in Object.FindObjectsOfType<CollimatorSight>())
            {
                Resize(sight);
            }
        }

        foreach (var scope in Object.FindObjectsOfType<OpticSight>())
        {
            if (_percent.Value != Normal)
            {
                Resize(scope);
            }

#if SPT5
            // The game only reads the size of a drawn reticle when you aim or zoom. 4.1.7 reads it all the time.
            var zoom = scope.GetComponentInParent<ScopeZoomHandler>();
            if (zoom != null)
            {
                try
                {
                    zoom.UpdateCrosshair();
                }
                catch (Exception)
                {
                    // Not the scope you are aiming through. It gets the new size when you do.
                }
            }
#endif
        }
    }

    // Each of these runs once, when a sight is switched on.
    private static void BeforeDotSight(CollimatorSight __instance)
    {
        if (_percent.Value != Normal)
        {
            Try(() => Resize(__instance));
        }
    }

    private static void BeforeScope(OpticSight __instance)
    {
        if (_percent.Value != Normal)
        {
            Try(() => Resize(__instance));
        }
    }

    private static void Resize(CollimatorSight sight)
    {
#if SPT5
        var material = sight.Material;
#else
        var material = sight.CollimatorMaterial;
#endif
        if (material != null && material.HasProperty(MarkShift) && material.GetVector(MarkShift).y != 0)
        {
            Remember(material, () => new DotChange(material));
        }
    }

    private static void Resize(OpticSight sight)
    {
#if SPT5
        var material = sight.Material;
#else
        var material = sight.LensRenderer == null ? null : sight.LensRenderer.sharedMaterial;
#endif
        if (material != null && material.HasProperty(MarkTex) && material.GetTexture(MarkTex) != null)
        {
            Remember(material, () => new PictureChange(material));
        }

#if SPT5
        var settings = sight._opticSettings;
        if (settings != null && settings._aimModule is { } aim && aim._mesh != null)
        {
            Remember(settings, () => new MeshChange(settings, aim._scale, scale => aim._scale = scale));
        }
#else
        var reticle = sight.ScopeData == null ? null : sight.ScopeData.Reticle;
        if (reticle != null && reticle.Mesh != null)
        {
            Remember(reticle, () => new MeshChange(reticle, reticle.Scale, scale => reticle.Scale = scale));
        }
#endif
    }

    private static void Remember(Object owner, Func<Change> create)
    {
        var id = owner.GetInstanceID();
        if (!Changes.TryGetValue(id, out var change) || change.Gone)
        {
            // The game unloads sights after a raid.
            foreach (var old in Changes.Where(c => c.Value.Gone).ToList())
            {
                old.Value.Undo();
                Changes.Remove(old.Key);
            }

            Changes[id] = change = create();
        }

        change.Apply(Factor);
    }

    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            if (!_reported)
            {
                _reported = true;
                _log?.LogWarning("Reticle size: " + e);
            }
        }
    }

    private abstract class Change
    {
        private readonly Object _owner;
        private float _applied = 1;

        protected Change(Object owner) => _owner = owner;

        public bool Gone => _owner == null;

        protected virtual bool Lost => false;

        public void Apply(float factor)
        {
            if (!Gone && (factor != _applied || Lost))
            {
                Set(factor);
                _applied = factor;
            }
        }

        public void Undo()
        {
            if (!Gone)
            {
                Reset();
            }

            Release();
        }

        protected abstract void Set(float factor);

        protected abstract void Reset();

        protected virtual void Release()
        {
        }
    }

    /// <summary>Red dots and holographic sights: the reticle floats in front of the glass, and closer means bigger.</summary>
    private sealed class DotChange : Change
    {
        private readonly Material _material;
        private readonly Vector4 _shift;

        public DotChange(Material material) : base(material)
        {
            _material = material;
            _shift = material.GetVector(MarkShift);
        }

        protected override void Set(float factor) => _material.SetVector(MarkShift, new Vector4(_shift.x, _shift.y / factor, _shift.z, _shift.w));

        protected override void Reset() => _material.SetVector(MarkShift, _shift);
    }

    /// <summary>Most scopes: the reticle is a picture. It is swapped for a resized copy, because its size setting also resizes the view.</summary>
    private sealed class PictureChange : Change
    {
        private readonly Material _material;
        private readonly Texture _picture;
        private RenderTexture _copy;

        public PictureChange(Material material) : base(material)
        {
            _material = material;
            _picture = material.GetTexture(MarkTex);
        }

        protected override bool Lost => _copy != null && !_copy.IsCreated();

        protected override void Set(float factor)
        {
            if (_copy == null)
            {
                _copy = new RenderTexture(_picture.width, _picture.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                {
                    name = "Resized reticle",
                    hideFlags = HideFlags.HideAndDontSave,
                    wrapMode = _picture.wrapMode,
                    filterMode = _picture.filterMode,
                    anisoLevel = _picture.anisoLevel,
                    useMipMap = _picture.mipmapCount > 1,
                };
            }

            var active = RenderTexture.active;
            Graphics.Blit(_picture, _copy, Vector2.one / factor, Vector2.one * ((1 - 1 / factor) / 2));
            RenderTexture.active = active;
            _material.SetTexture(MarkTex, _copy);
        }

        protected override void Reset() => _material.SetTexture(MarkTex, _picture);

        protected override void Release()
        {
            if (_copy != null)
            {
                _copy.Release();
                Object.Destroy(_copy);
                _copy = null;
            }
        }
    }

    /// <summary>Some variable scopes: the reticle is a drawn shape with its own size.</summary>
    private sealed class MeshChange : Change
    {
        private readonly float _scale;
        private readonly Action<float> _set;

        public MeshChange(Object owner, float scale, Action<float> set) : base(owner)
        {
            _scale = scale;
            _set = set;
        }

        protected override void Set(float factor) => _set(_scale * factor);

        protected override void Reset() => _set(_scale);
    }
}
