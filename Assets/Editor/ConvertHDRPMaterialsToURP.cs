using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// HAVC497 > Convert HDRP Materials To URP
// Turns the HDRP/Lit materials of an imported HDRP-only package (HQ Hangar Free) into URP/Lit
// materials, keeping their textures and colours:
//   HDRP _BaseColorMap/_BaseColor -> URP _BaseMap/_BaseColor
//   HDRP _NormalMap/_NormalScale  -> URP _BumpMap/_BumpScale
//   HDRP _MaskMap (R metallic, G occlusion, A smoothness) -> URP _MetallicGlossMap and _OcclusionMap
//   HDRP emission, transparency and alpha clipping -> their URP equivalents
// The HDRP values are read from the material's saved properties, so this works even though
// HDRP is not installed and the materials show the pink error shader.
public static class ConvertHDRPMaterialsToURP
{
    const string Folder = "Assets/HQ Hangar Free";

    [MenuItem("HAVC497/Convert HDRP Materials To URP")]
    static void Convert()
    {
        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
        if (urpLit == null)
        {
            EditorUtility.DisplayDialog("Convert", "URP Lit shader bulunamadı. Proje URP kullanıyor mu?", "Tamam");
            return;
        }
        string[] guids = AssetDatabase.FindAssets("t:Material", new[] { Folder });
        int converted = 0, skipped = 0;
        foreach (string guid in guids)
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            Material m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (m == null) continue;
            string sn = m.shader != null ? m.shader.name : "";
            bool needs = m.shader == null || sn == "Hidden/InternalErrorShader" || sn.StartsWith("HDRP")
                         || sn.StartsWith("HDRenderPipeline");
            if (!needs) { skipped++; continue; }

            // Read the saved HDRP properties before the shader changes.
            var so = new SerializedObject(m);
            var tex = ReadTextures(so);
            var col = ReadColors(so);
            var flt = ReadFloats(so);

            Undo.RecordObject(m, "Convert HDRP material");
            m.shader = urpLit;
            m.shaderKeywords = new string[0];

            // Base colour
            Texture baseMap = Get(tex, "_BaseColorMap", "_MainTex");
            if (baseMap != null) m.SetTexture("_BaseMap", baseMap);
            Color baseColor = col.ContainsKey("_BaseColor") ? col["_BaseColor"]
                             : col.ContainsKey("_Color") ? col["_Color"] : Color.white;
            m.SetColor("_BaseColor", baseColor);

            // Normal map
            Texture normal = Get(tex, "_NormalMap", "_BumpMap");
            if (normal != null)
            {
                m.SetTexture("_BumpMap", normal);
                m.SetFloat("_BumpScale", flt.ContainsKey("_NormalScale") ? flt["_NormalScale"] : 1f);
                m.EnableKeyword("_NORMALMAP");
            }

            // Mask map: URP reads metallic from R and smoothness from A, occlusion from G
            Texture mask = Get(tex, "_MaskMap");
            if (mask != null)
            {
                m.SetTexture("_MetallicGlossMap", mask);
                m.EnableKeyword("_METALLICSPECGLOSSMAP");
                m.SetTexture("_OcclusionMap", mask);
                m.EnableKeyword("_OCCLUSIONMAP");
                m.SetFloat("_OcclusionStrength", 1f);
                float smax = flt.ContainsKey("_SmoothnessRemapMax") ? flt["_SmoothnessRemapMax"] : 1f;
                m.SetFloat("_Smoothness", Mathf.Clamp01(smax));
                m.SetFloat("_Metallic", 1f);
                m.SetFloat("_SmoothnessTextureChannel", 0f); // metallic map alpha
            }
            else
            {
                m.SetFloat("_Metallic", flt.ContainsKey("_Metallic") ? flt["_Metallic"] : 0f);
                m.SetFloat("_Smoothness", flt.ContainsKey("_Smoothness") ? flt["_Smoothness"] : 0.5f);
            }

            // Emission (HDRP stores it in physical units, so use the LDR colour)
            Texture emiMap = Get(tex, "_EmissiveColorMap");
            Color emi = col.ContainsKey("_EmissiveColorLDR") ? col["_EmissiveColorLDR"]
                       : col.ContainsKey("_EmissiveColor") ? Clamp(col["_EmissiveColor"]) : Color.black;
            if (emiMap != null || emi.maxColorComponent > 0.001f)
            {
                if (emiMap != null) m.SetTexture("_EmissionMap", emiMap);
                m.SetColor("_EmissionColor", emi.maxColorComponent > 0.001f ? emi : Color.white);
                m.EnableKeyword("_EMISSION");
                m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
            }

            // Alpha clipping
            if (flt.ContainsKey("_AlphaCutoffEnable") && flt["_AlphaCutoffEnable"] > 0.5f)
            {
                m.SetFloat("_AlphaClip", 1f);
                m.SetFloat("_Cutoff", flt.ContainsKey("_AlphaCutoff") ? flt["_AlphaCutoff"] : 0.5f);
                m.EnableKeyword("_ALPHATEST_ON");
                m.renderQueue = (int)RenderQueue.AlphaTest;
            }

            // Transparent surface
            if (flt.ContainsKey("_SurfaceType") && flt["_SurfaceType"] > 0.5f)
            {
                m.SetFloat("_Surface", 1f);
                m.SetFloat("_Blend", 0f);
                m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                m.SetFloat("_ZWrite", 0f);
                m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                m.renderQueue = (int)RenderQueue.Transparent;
            }

            // Double sided
            if (flt.ContainsKey("_DoubleSidedEnable") && flt["_DoubleSidedEnable"] > 0.5f)
                m.SetFloat("_Cull", 0f);

            EditorUtility.SetDirty(m);
            converted++;
        }
        AssetDatabase.SaveAssets();
        Debug.Log(string.Format("[Convert HDRP] {0} materials converted to URP/Lit, {1} already fine, in {2}.",
                                converted, skipped, Folder));
    }

    static Texture Get(Dictionary<string, Texture> d, params string[] names)
    {
        foreach (string n in names)
            if (d.ContainsKey(n) && d[n] != null) return d[n];
        return null;
    }

    static Color Clamp(Color c)
    {
        float m = c.maxColorComponent;
        return m > 1f ? new Color(c.r / m, c.g / m, c.b / m, 1f) : c;
    }

    static Dictionary<string, Texture> ReadTextures(SerializedObject so)
    {
        var d = new Dictionary<string, Texture>();
        SerializedProperty arr = so.FindProperty("m_SavedProperties.m_TexEnvs");
        if (arr == null) return d;
        for (int i = 0; i < arr.arraySize; i++)
        {
            SerializedProperty e = arr.GetArrayElementAtIndex(i);
            string name = e.FindPropertyRelative("first").stringValue;
            SerializedProperty t = e.FindPropertyRelative("second.m_Texture");
            if (t != null) d[name] = t.objectReferenceValue as Texture;
        }
        return d;
    }

    static Dictionary<string, Color> ReadColors(SerializedObject so)
    {
        var d = new Dictionary<string, Color>();
        SerializedProperty arr = so.FindProperty("m_SavedProperties.m_Colors");
        if (arr == null) return d;
        for (int i = 0; i < arr.arraySize; i++)
        {
            SerializedProperty e = arr.GetArrayElementAtIndex(i);
            d[e.FindPropertyRelative("first").stringValue] = e.FindPropertyRelative("second").colorValue;
        }
        return d;
    }

    static Dictionary<string, float> ReadFloats(SerializedObject so)
    {
        var d = new Dictionary<string, float>();
        SerializedProperty arr = so.FindProperty("m_SavedProperties.m_Floats");
        if (arr == null) return d;
        for (int i = 0; i < arr.arraySize; i++)
        {
            SerializedProperty e = arr.GetArrayElementAtIndex(i);
            d[e.FindPropertyRelative("first").stringValue] = e.FindPropertyRelative("second").floatValue;
        }
        return d;
    }
}
