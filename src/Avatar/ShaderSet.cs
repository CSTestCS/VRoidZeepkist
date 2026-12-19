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

        public static VrmData.AlphaMode EffectiveAlpha(VrmData.MaterialData md, MaterialOverride o)
        {
            switch (o?.Mode ?? MatRenderMode.Auto)
            {
                case MatRenderMode.Opaque: return VrmData.AlphaMode.Opaque;
                case MatRenderMode.Cutout: return VrmData.AlphaMode.Mask;
                case MatRenderMode.Transparent: return VrmData.AlphaMode.Blend;
                default: return md.Alpha;
            }
        }

        public Material Create(VrmData.MaterialData md, Texture2D tex, Texture2D emissionTex = null, MaterialOverride o = null)
        {
            var m = new Material(_opaque) { name = md.Name };
            Configure(m, md, o, tex, emissionTex);
            return m;
        }

        /// <summary>(Re)applies the VRM material plus the user's overrides. Safe to call every time a setting changes.</summary>
        public void Configure(Material m, VrmData.MaterialData md, MaterialOverride o, Texture2D tex, Texture2D emissionTex)
        {
            o = o ?? new MaterialOverride();
            var alpha = EffectiveAlpha(md, o);
            var shader = alpha == VrmData.AlphaMode.Opaque ? _opaque : alpha == VrmData.AlphaMode.Mask ? _cutout : _blend;
            if (m.shader != shader) m.shader = shader;

            // glTF colours are linear; material colour properties are authored in gamma space.
            var c = new Color(md.BaseColor[0], md.BaseColor[1], md.BaseColor[2], md.BaseColor[3]);
            var gc = c.gamma;
            gc.r *= o.Tint.r * o.Brightness; gc.g *= o.Tint.g * o.Brightness; gc.b *= o.Tint.b * o.Brightness;
            gc.a = c.a;
            SetColor(m, "_Color", gc);
            SetColor(m, "_BaseColor", gc);
            if (tex != null)
            {
                if (m.HasProperty("_MainTex")) m.SetTexture("_MainTex", tex);
                if (m.HasProperty("_BaseMap")) m.SetTexture("_BaseMap", tex);
            }
            SetFloat(m, "_Cutoff", o.Cutoff >= 0 ? o.Cutoff : md.Cutoff);

            // Emission: VRoid hair has an emission colour that is meant to be masked by an emission texture.
            // Without the mask the whole material glows, so "Auto" only emits through the texture.
            var e = new Color(md.Emissive[0], md.Emissive[1], md.Emissive[2]) * (md.EmissiveStrength * o.EmissionStrength);
            bool emit;
            switch (o.Emission)
            {
                case EmissionMode.Off: emit = false; break;
                case EmissionMode.On: emit = true; if (e.maxColorComponent < 0.001f) e = Color.white * (0.5f * o.EmissionStrength); break;
                default: emit = emissionTex != null && e.maxColorComponent > 0.001f; break;
            }

            m.shaderKeywords = new string[0];
            if (_isStandard)
            {
                SetFloat(m, "_Glossiness", o.Smoothness);
                SetFloat(m, "_GlossMapScale", o.Smoothness);
                SetFloat(m, "_Metallic", 0f);
                bool spec = o.Smoothness > 0.01f;
                SetFloat(m, "_SpecularHighlights", spec ? 1f : 0f);
                SetFloat(m, "_GlossyReflections", spec ? 1f : 0f);
                if (!spec) { m.EnableKeyword("_SPECULARHIGHLIGHTS_OFF"); m.EnableKeyword("_GLOSSYREFLECTIONS_OFF"); }
                switch (alpha)
                {
                    case VrmData.AlphaMode.Opaque:
                        SetFloat(m, "_Mode", 0);
                        m.SetOverrideTag("RenderType", "");
                        m.SetInt("_SrcBlend", (int)BlendMode.One);
                        m.SetInt("_DstBlend", (int)BlendMode.Zero);
                        m.SetInt("_ZWrite", 1);
                        m.renderQueue = -1;
                        break;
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
                if (emit)
                {
                    m.EnableKeyword("_EMISSION");
                    m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                    SetColor(m, "_EmissionColor", e);
                    if (m.HasProperty("_EmissionMap")) m.SetTexture("_EmissionMap", o.Emission == EmissionMode.On && emissionTex == null ? Texture2D.whiteTexture : emissionTex);
                }
                else
                {
                    SetColor(m, "_EmissionColor", Color.black);
                    m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
                }
            }
            else
            {
                m.renderQueue = alpha == VrmData.AlphaMode.Blend ? (int)RenderQueue.Transparent : alpha == VrmData.AlphaMode.Mask ? (int)RenderQueue.AlphaTest : -1;
                if (m.HasProperty("_EmissionColor")) SetColor(m, "_EmissionColor", emit ? e : Color.black);
            }
        }
    }
}
