using System.Text;
using UnityEditor;
using UnityEngine;

// HAVC497 > Report Sizes
// Logs the world-space size and position of the selected object and of each of its direct
// children (from their renderers), plus the aircraft model, so the hangar can be fitted around it.
public static class ReportSizes
{
    [MenuItem("HAVC497/Report Sizes")]
    static void Report()
    {
        GameObject sel = Selection.activeGameObject;
        if (sel == null)
        {
            EditorUtility.DisplayDialog("Report Sizes", "Önce Hierarchy'de Level'ı seç.", "Tamam");
            return;
        }
        var sb = new StringBuilder("[Sizes] (x = width, y = height, z = length; metres)\n");
        Line(sb, sel.name + " (all)", sel);
        foreach (Transform c in sel.transform) Line(sb, "  " + c.name, c.gameObject);
        GameObject aircraft = GameObject.Find("Aircraft");
        if (aircraft != null) Line(sb, "Aircraft", aircraft);
        Debug.Log(sb.ToString());
    }

    static void Line(StringBuilder sb, string label, GameObject go)
    {
        Bounds b;
        if (!Measure(go, out b)) { sb.AppendLine(label + ": no renderer"); return; }
        sb.AppendLine(string.Format("{0}: size {1:F1} x {2:F1} x {3:F1}, centre ({4:F1}, {5:F1}, {6:F1}), x {7:F1}..{8:F1}, z {9:F1}..{10:F1}, top {11:F1}",
            label, b.size.x, b.size.y, b.size.z, b.center.x, b.center.y, b.center.z,
            b.min.x, b.max.x, b.min.z, b.max.z, b.max.y));
    }

    static bool Measure(GameObject go, out Bounds b)
    {
        b = new Bounds();
        bool any = false;
        foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
        {
            if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
            if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
        }
        return any;
    }
}
