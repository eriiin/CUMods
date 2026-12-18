// Small helpers compiled into every mod of this repository (each mod keeps its own internal copy).
using System;
using System.Collections.Generic;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.EventSystems;

namespace YuCU.Shared
{
    internal static class Lang
    {
        internal static bool Chinese { get { return (Locale.currentLangName ?? "").StartsWith("zh", StringComparison.OrdinalIgnoreCase); } }
        internal static string Pick(string zh, string en) { return Chinese ? zh : en; }
    }

    internal static class Ids
    {
        internal static bool Has(string id, string part) { return id != null && id.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }
        internal static bool IsGravBag(string id) { return Has(id, "gravbag"); }
        internal static bool IsBandolier(string id) { return Has(id, "bandolier"); }
    }

    // Recolours sprites and textures at runtime, from art that is already installed (the game or another mod),
    // so no third-party artwork has to be shipped with these mods.
    internal static class Tint
    {
        internal static ManualLogSource Log;

        // Copies a region of a (possibly non-readable) texture into a new readable texture.
        private static Texture2D Copy(Texture src, Rect r, string name)
        {
            RenderTexture prev = RenderTexture.active, rt = null;
            try
            {
                rt = RenderTexture.GetTemporary(src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                Graphics.Blit(src, rt);
                RenderTexture.active = rt;
                var t = new Texture2D((int)r.width, (int)r.height, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = name };
                t.ReadPixels(new Rect(r.x, r.y, r.width, r.height), 0, 0);
                t.Apply();
                return t;
            }
            finally { RenderTexture.active = prev; if (rt != null) RenderTexture.ReleaseTemporary(rt); }
        }

        // Multiplies colours by `mul` and adds `add`; alpha is kept.
        private static void Apply(Texture2D t, Color mul, Color add)
        {
            Color[] px = t.GetPixels();
            for (int i = 0; i < px.Length; i++)
            {
                Color c = px[i];
                if (c.a <= 0f) continue;
                px[i] = new Color(Mathf.Clamp01(c.r * mul.r + add.r), Mathf.Clamp01(c.g * mul.g + add.g), Mathf.Clamp01(c.b * mul.b + add.b), c.a);
            }
            t.SetPixels(px); t.Apply();
        }

        internal static Sprite Sprite(Sprite s, Color mul, Color add, string name)
        {
            if (s == null) return null;
            try
            {
                Texture2D t = Copy(s.texture, s.textureRect, name);
                Apply(t, mul, add);
                Vector2 pivot = new Vector2(s.pivot.x / s.rect.width, s.pivot.y / s.rect.height);
                Sprite o = UnityEngine.Sprite.Create(t, new Rect(0, 0, t.width, t.height), pivot, s.pixelsPerUnit);
                o.name = name;
                return o;
            }
            catch (Exception e) { if (Log != null) Log.LogWarning("Recolour of '" + s.name + "' failed, using the original look: " + e.Message); return s; }
        }

        internal static Sprite Sprite(Sprite s, Color mul, string name) { return Sprite(s, mul, Color.clear, name); }

        internal static Texture2D Texture(Texture src, Color mul, Color add, string name)
        {
            if (src == null) return null;
            try
            {
                Texture2D t = Copy(src, new Rect(0, 0, src.width, src.height), name);
                Apply(t, mul, add);
                return t;
            }
            catch (Exception e) { if (Log != null) Log.LogWarning("Recolour of texture '" + src.name + "' failed: " + e.Message); return null; }
        }
    }

    internal static class TextInput
    {
        // True while the console or any text box has focus, so hotkeys don't fire while typing.
        internal static bool Typing()
        {
            try
            {
                if (ConsoleScript.instance != null && ConsoleScript.instance.active) return true;
                var es = EventSystem.current;
                GameObject sel = es != null ? es.currentSelectedGameObject : null;
                return sel != null && (sel.GetComponent("TMP_InputField") != null || sel.GetComponent<UnityEngine.UI.InputField>() != null);
            }
            catch { return false; }
        }
    }

    // Runs one-time hooks into other mods (e.g. QoL Unknown) a little after start-up, once all plugins are loaded.
    internal class LateHooks : MonoBehaviour
    {
        private readonly List<Action> pending = new List<Action>();
        internal static LateHooks Add(GameObject host, Action a)
        {
            LateHooks h = host.GetComponent<LateHooks>() ?? host.AddComponent<LateHooks>();
            h.pending.Add(a);
            return h;
        }
        private void Update()
        {
            if (pending.Count == 0 || Time.frameCount <= 60) return;
            var list = new List<Action>(pending); pending.Clear();
            foreach (var a in list) { try { a(); } catch (Exception e) { Debug.LogWarning(e); } }
        }
    }
}
