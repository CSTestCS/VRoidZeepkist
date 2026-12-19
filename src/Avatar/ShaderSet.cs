using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VRoidZeepkist.Formats;

namespace VRoidZeepkist.Avatar
{
    /// <summary>
    /// Picks shaders that actually exist inside the game build (mods cannot compile shaders at runtime)
    /// and turns VRM / MToon material settings into materials for them.
    /// </summary>
    public sealed class ShaderSet
    {
        Shader _opaque, _cutout, _blend;
        bool _isStandard;
        public bool Unlit;
        public string Description = "";

        public static Shader Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var s = Shader.Find(name);
            if (s != null && s.isSupported) return s;
            foreach (var x in Resources.FindObjectsOfTypeAll<Shader>())
                if (x != null && x.name == name && x.isSupported) return x;
            return null;
        }

        static Shader First(params string[] names)
        {
            foreach (var n in names) { var s = Find(n); if (s != null) return s; }
            return null;
        }

        public static ShaderSet Create(bool unlit, string overrideName, Shader gameFallback)
        {
            var set = new ShaderSet { Unlit = unlit };
            var ov = Find(overrideName);
            if (ov != null)
            {
                set._opaque = set._cutout = set._blend = ov;
                set._isStandard = ov.name == "Standard";
            }
            else if (unlit)
            {
                set._opaque = First("Unlit/Texture", "Legacy Shaders/Diffuse", "Standard");
                set._cutout = First("Unlit/Transparent Cutout", "Legacy Shaders/Transparent/Cutout/Diffuse") ?? set._opaque;
                set._blend = First("Unlit/Transparent", "Legacy Shaders/Transparent/Diffuse") ?? set._cutout;
            }
            if (set._opaque == null)
            {
                var std = Find("Standard");
                if (std != null) { set._opaque = set._cutout = set._blend = std; set._isStandard = true; }
                else
                {
                    set._opaque = First("Legacy Shaders/Diffuse", "Mobile/Diffuse", "Unlit/Texture");
                    set._cutout = First("Legacy Shaders/Transparent/Cutout/Diffuse", "Unlit/Transparent Cutout") ?? set._opaque;
                    set._blend = First("Legacy Shaders/Transparent/Diffuse", "Unlit/Transparent") ?? set._cutout;
                }
            }
            if (set._opaque == null && gameFallback != null) set._opaque = set._cutout = set._blend = gameFallback;
            if (set._opaque == null) set._opaque = set._cutout = set._blend = Shader.Find("Hidden/InternalErrorShader");
            set.Description = $"{set._opaque?.name} / {set._cutout?.name} / {set._blend?.name}";
            return set;
        }

        static void SetColor(Material m, string prop, Color c) { if (m.HasProperty(prop)) m.SetColor(prop, c); }
        static void SetFloat(Material m, string prop, float v) { if (m.HasProperty(prop)) m.SetFloat(prop, v); }

        public Material Create(VrmData.MaterialData md, Texture2D tex)
        {
            var shader = md.Alpha == VrmData.AlphaMode.Opaque ? _opaque : md.Alpha == VrmData.AlphaMode.Mask ? _cutout : _blend;
            var m = new Material(shader) { name = md.Name };
            // glTF colours are linear; material colour properties are authored in gamma space.
            var c = new Color(md.BaseColor[0], md.BaseColor[1], md.BaseColor[2], md.BaseColor[3]);
            var gc = c.gamma; gc.a = c.a;
            SetColor(m, "_Color", gc);
            SetColor(m, "_BaseColor", gc);
            if (tex != null)
            {
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
            }
            SetFloat(m, "_Cutoff", md.Cutoff);

            if (_isStandard)
            {
                SetFloat(m, "_Glossiness", 0f);
                SetFloat(m, "_Metallic", 0f);
                SetFloat(m, "_SpecularHighlights", 0f);
                SetFloat(m, "_GlossyReflections", 0f);
                m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF");
                m.EnableKeyword("_GLOSSYREFLECTIONS_OFF");
                switch (md.Alpha)
                {
                    case VrmData.AlphaMode.Mask:
                        SetFloat(m, "_Mode", 1);
                        m.SetOverrideTag("RenderType", "TransparentCutout");
                        m.SetInt("_SrcBlend", (int)BlendMode.One);
                        m.SetInt("_DstBlend", (int)BlendMode.Zero);
                        m.SetInt("_ZWrite", 1);
                        m.EnableKeyword("_ALPHATEST_ON");
                        m.renderQueue = (int)RenderQueue.AlphaTest;
                        break;
                    case VrmData.AlphaMode.Blend:
                        SetFloat(m, "_Mode", 2);
                        m.SetOverrideTag("RenderType", "Transparent");
                        m.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                        m.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                        m.SetInt("_ZWrite", 0);
                        m.EnableKeyword("_ALPHABLEND_ON");
                        m.renderQueue = (int)RenderQueue.Transparent;
                        break;
                }
                if (md.Emissive[0] + md.Emissive[1] + md.Emissive[2] > 0.001f)
                {
                    m.EnableKeyword("_EMISSION");
                    SetColor(m, "_EmissionColor", new Color(md.Emissive[0], md.Emissive[1], md.Emissive[2]));
                }
            }
            else if (md.Alpha == VrmData.AlphaMode.Blend) m.renderQueue = (int)RenderQueue.Transparent;
            else if (md.Alpha == VrmData.AlphaMode.Mask) m.renderQueue = (int)RenderQueue.AlphaTest;
            return m;
        }
    }
}
