using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

// HAVC497 > Place Hangar Around Aircraft
// Takes the selected hangar root (Level from HQ Hangar Free), turns it 90 degrees so that the
// hangar's long side runs along the aircraft (world Z), scales it up so that the Q400 wings fit
// inside, and centres the first hangar building on the aircraft. Also hides the old 50 x 50 m
// Ground plane (the hangar has its own floor) and lets sunlight through the hangar roof so the
// inspection images are not dark.
public static class PlaceHangarAroundAircraft
{
    const float Scale = 1.8f;   // 20.3 m wide hangar -> 36.6 m; Q400 wingspan is 27.3 m

    [MenuItem("HAVC497/Place Hangar Around Aircraft")]
    static void Place()
    {
        GameObject level = Selection.activeGameObject;
        GameObject aircraft = GameObject.Find("Aircraft");
        if (level == null || aircraft == null)
        {
            EditorUtility.DisplayDialog("Place Hangar", "Önce Hierarchy'de Level'ı seç (sahnede Aircraft da olmalı).", "Tamam");
            return;
        }
        Bounds air;
        if (!Measure(aircraft, out air))
        {
            EditorUtility.DisplayDialog("Place Hangar", "Uçak ölçülemedi.", "Tamam");
            return;
        }
        Undo.RegisterFullObjectHierarchyUndo(level, "Place hangar");
        Transform t = level.transform;

        // 1. Pick the first building: the children lying around z = 0 in the original layout.
        t.position = Vector3.zero; t.rotation = Quaternion.identity; t.localScale = Vector3.one;
        var building = new List<GameObject>();
        foreach (Transform c in t)
        {
            Bounds cb;
            if (Measure(c.gameObject, out cb) && cb.center.z > -15f) building.Add(c.gameObject);
        }

        // 2. Turn and scale.
        t.rotation = Quaternion.Euler(0f, 90f, 0f);
        t.localScale = Vector3.one * Scale;

        // 3. Centre that building on the aircraft (floor stays at y = 0).
        Bounds bb = new Bounds(); bool any = false;
        foreach (GameObject g in building)
        {
            Bounds cb;
            if (!Measure(g, out cb)) continue;
            if (!any) { bb = cb; any = true; } else bb.Encapsulate(cb);
        }
        t.position = new Vector3(air.center.x - bb.center.x, 0f, air.center.z - bb.center.z);

        // 4. Hide the old ground plane (the hangar floor replaces it).
        GameObject ground = GameObject.Find("Ground");
        if (ground != null && !ground.transform.IsChildOf(t))
        {
            Undo.RecordObject(ground, "Hide ground");
            ground.SetActive(false);
        }

        // 5. Let the directional light through the roof so the interior is not in shadow.
        foreach (Renderer r in level.GetComponentsInChildren<Renderer>())
        {
            Undo.RecordObject(r, "No hangar shadows");
            r.shadowCastingMode = ShadowCastingMode.Off;
        }

        EditorSceneManager.MarkSceneDirty(level.scene);

        Bounds after; any = false; after = new Bounds();
        foreach (GameObject g in building)
        {
            Bounds cb;
            if (!Measure(g, out cb)) continue;
            if (!any) { after = cb; any = true; } else after.Encapsulate(cb);
        }
        Debug.Log(string.Format(
            "[Place Hangar] done. Hangar {0:F1} m wide (x {1:F1}..{2:F1}), {3:F1} m long (z {4:F1}..{5:F1}), {6:F1} m high. " +
            "Aircraft x {7:F1}..{8:F1}, z {9:F1}..{10:F1}, top {11:F1}. Side clearance: {12:F1} m left, {13:F1} m right; " +
            "{14:F1} m in front of the nose, {15:F1} m behind the tail.",
            after.size.x, after.min.x, after.max.x, after.size.z, after.min.z, after.max.z, after.max.y,
            air.min.x, air.max.x, air.min.z, air.max.z, air.max.y,
            air.min.x - after.min.x, after.max.x - air.max.x, after.max.z - air.max.z, air.min.z - after.min.z));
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
