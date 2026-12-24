using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// HAVC497 > Fit Q400 Model To Reference
// Scales and places the selected aircraft model so that its fuselage matches the reference
// fuselage that hangar_inspection (InspectionFlight.cs) expects:
//   fuselage diameter 2.69 m, axis along +Z (nose towards +Z), axis at x = -8 m, height 2.12 m,
//   inspected section centred on z = 0 (the RosWorld / world origin).
public static class FitQ400ToReference
{
    const float FuselageDiameter = 2.69f;     // Q400 fuselage width (m), from params.yaml
    const float AxisX = -8f;                  // fuselage axis is 8 m to the left of the drone start
    const float AxisHeight = 2.12f;           // fuselage axis height above the floor (m)
    const float SectionCentreFromNose = 8.5f; // centre of the inspected 12 m section, metres behind the nose

    [MenuItem("HAVC497/Fit Q400 Model To Reference")]
    static void Fit()
    {
        GameObject root = Selection.activeGameObject;
        if (root == null)
        {
            EditorUtility.DisplayDialog("Fit Q400", "Önce Hierarchy'de Q400 modelini (export l) seç.", "Tamam");
            return;
        }
        Undo.RegisterFullObjectHierarchyUndo(root, "Fit Q400");
        Transform tr = root.transform;

        List<Vector3> v = Collect(root);
        if (v.Count == 0)
        {
            EditorUtility.DisplayDialog("Fit Q400", "Seçili objede mesh bulunamadı. Q400 modelini (export l) seç.", "Tamam");
            return;
        }
        Bounds b = BoundsOf(v);

        // 1. Long axis (fuselage length) along world Z.
        if (b.size.x > b.size.z)
        {
            tr.RotateAround(b.center, Vector3.up, 90f);
            v = Collect(root); b = BoundsOf(v);
        }

        // 2. Nose towards +Z. The T-tail fin is the highest part of a Q400, so the end with the
        //    highest vertices is the tail.
        float L = b.size.z;
        float frontTop = float.MinValue, backTop = float.MinValue;
        foreach (Vector3 p in v)
        {
            if (p.z > b.max.z - 0.2f * L) frontTop = Mathf.Max(frontTop, p.y);
            if (p.z < b.min.z + 0.2f * L) backTop = Mathf.Max(backTop, p.y);
        }
        if (frontTop > backTop)
        {
            tr.RotateAround(b.center, Vector3.up, 180f);
            v = Collect(root); b = BoundsOf(v);
        }

        // 3. Scale so that the cabin width equals the real fuselage diameter.
        Vector3 c; float width, height;
        if (!Cabin(v, b, out c, out width, out height))
        {
            EditorUtility.DisplayDialog("Fit Q400", "Gövde kesiti ölçülemedi.", "Tamam");
            return;
        }
        tr.localScale *= FuselageDiameter / width;
        v = Collect(root); b = BoundsOf(v);
        Cabin(v, b, out c, out width, out height);

        // 4. Move: fuselage axis to (AxisX, AxisHeight), nose SectionCentreFromNose metres in front of z = 0.
        tr.position += new Vector3(AxisX - c.x, AxisHeight - c.y, SectionCentreFromNose - b.max.z);
        v = Collect(root); b = BoundsOf(v);
        Cabin(v, b, out c, out width, out height);

        // 5. Hide the primitive placeholder next to the model.
        if (tr.parent != null)
        {
            foreach (Transform t in tr.parent)
            {
                if (t != tr && t.name.Contains("Placeholder"))
                {
                    Undo.RecordObject(t.gameObject, "Hide placeholder");
                    t.gameObject.SetActive(false);
                }
            }
        }

        EditorSceneManager.MarkSceneDirty(root.scene);
        Debug.Log(string.Format(
            "[Fit Q400] done. Length {0:F2} m (real Q400 32.81), wingspan {1:F2} m (real 28.40), height {2:F2} m (real 8.30). " +
            "Cabin width {3:F2} m, cabin height {4:F2} m, fuselage axis at x {5:F2}, y {6:F2}. Lowest point (wheels) y {7:F2} m (0 = on the floor). " +
            "Nose at z {8:F2}, tail at z {9:F2}.",
            b.size.z, b.size.x, b.size.y, width, height, c.x, c.y, b.min.y, b.max.z, b.min.z));
    }

    // World-space vertices of every active mesh under root.
    static List<Vector3> Collect(GameObject root)
    {
        var list = new List<Vector3>();
        foreach (MeshFilter mf in root.GetComponentsInChildren<MeshFilter>())
        {
            Mesh m = mf.sharedMesh;
            if (m == null) continue;
            Matrix4x4 w = mf.transform.localToWorldMatrix;
            foreach (Vector3 p in m.vertices) list.Add(w.MultiplyPoint3x4(p));
        }
        foreach (SkinnedMeshRenderer sm in root.GetComponentsInChildren<SkinnedMeshRenderer>())
        {
            Mesh m = sm.sharedMesh;
            if (m == null) continue;
            Matrix4x4 w = sm.transform.localToWorldMatrix;
            foreach (Vector3 p in m.vertices) list.Add(w.MultiplyPoint3x4(p));
        }
        return list;
    }

    static Bounds BoundsOf(List<Vector3> v)
    {
        var b = new Bounds(v[0], Vector3.zero);
        foreach (Vector3 p in v) b.Encapsulate(p);
        return b;
    }

    // Measures the cabin in a slice 18-30 % of the length behind the nose (ahead of the wing and
    // propellers); vertices far from the slice's median are ignored.
    static bool Cabin(List<Vector3> v, Bounds b, out Vector3 centre, out float width, out float height)
    {
        float L = b.size.z;
        float zHi = b.max.z - 0.18f * L, zLo = b.max.z - 0.30f * L;
        var xs = new List<float>(); var ys = new List<float>();
        foreach (Vector3 p in v)
            if (p.z >= zLo && p.z <= zHi) { xs.Add(p.x); ys.Add(p.y); }
        centre = Vector3.zero; width = height = 0f;
        if (xs.Count < 10) return false;
        float mx = Median(xs), my = Median(ys), lim = 0.1f * L;
        float xmin = float.MaxValue, xmax = float.MinValue, ymin = float.MaxValue, ymax = float.MinValue;
        for (int i = 0; i < xs.Count; i++)
        {
            if (Mathf.Abs(xs[i] - mx) > lim || Mathf.Abs(ys[i] - my) > lim) continue;
            xmin = Mathf.Min(xmin, xs[i]); xmax = Mathf.Max(xmax, xs[i]);
            ymin = Mathf.Min(ymin, ys[i]); ymax = Mathf.Max(ymax, ys[i]);
        }
        width = xmax - xmin; height = ymax - ymin;
        centre = new Vector3((xmin + xmax) / 2f, (ymin + ymax) / 2f, (zLo + zHi) / 2f);
        return width > 0f;
    }

    static float Median(List<float> a)
    {
        var s = new List<float>(a); s.Sort();
        return s[s.Count / 2];
    }
}
