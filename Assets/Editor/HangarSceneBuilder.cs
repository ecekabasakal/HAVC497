using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class HangarSceneBuilder
{
    const string ScenePath = "Assets/Scenes/HangarScene.unity";

    [MenuItem("HAVC497/Build Hangar Scene")]
    public static void Build()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            return;

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // Ground: Plane primitive is 10x10 m
        var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
        ground.name = "Ground";
        ground.transform.localScale = new Vector3(5f, 1f, 5f);

        // Aircraft root (real FBX goes under this later). Nose points +Z.
        var aircraft = new GameObject("Aircraft").transform;
        var placeholder = new GameObject("Q400_Placeholder").transform;
        placeholder.SetParent(aircraft, false);

        // Fuselage: 32.8 m long, 2.7 m diameter (Cylinder primitive is 2 m tall along Y)
        Part(PrimitiveType.Cylinder, "Fuselage", placeholder,
            new Vector3(0f, 2.4f, 0f), new Vector3(90f, 0f, 0f), new Vector3(2.7f, 16.4f, 2.7f));

        // High wing: 28.4 m span
        Part(PrimitiveType.Cube, "Wing", placeholder,
            new Vector3(0f, 4.0f, 1.0f), Vector3.zero, new Vector3(28.4f, 0.4f, 2.8f));

        // Engines under the wing
        foreach (float x in new[] { -4.1f, 4.1f })
            Part(PrimitiveType.Cylinder, x < 0 ? "Engine_L" : "Engine_R", placeholder,
                new Vector3(x, 3.5f, 2.5f), new Vector3(90f, 0f, 0f), new Vector3(1.3f, 2.5f, 1.3f));

        // T-tail: vertical fin + horizontal stabilizer on top (top at 8.3 m)
        Part(PrimitiveType.Cube, "VerticalStabilizer", placeholder,
            new Vector3(0f, 5.75f, -14.5f), Vector3.zero, new Vector3(0.4f, 4.0f, 3.0f));
        Part(PrimitiveType.Cube, "HorizontalStabilizer", placeholder,
            new Vector3(0f, 8.15f, -15.0f), Vector3.zero, new Vector3(9.6f, 0.3f, 2.2f));

        // Drone with forward-facing camera
        var drone = GameObject.CreatePrimitive(PrimitiveType.Cube);
        drone.name = "Drone";
        drone.transform.position = new Vector3(20f, 4f, 0f);
        drone.transform.localScale = Vector3.one * 0.5f;

        var droneCam = new GameObject("DroneCamera", typeof(Camera)).transform;
        droneCam.SetParent(drone.transform, false);
        droneCam.localPosition = new Vector3(0f, 0f, 0.6f);
        droneCam.GetComponent<Camera>().nearClipPlane = 0.05f;

        var publisher = drone.AddComponent<DronePosePublisher>();
        publisher.aircraft = aircraft;

        // Main camera: elevated, diagonal view
        var mainCam = new GameObject("Main Camera", typeof(Camera), typeof(AudioListener));
        mainCam.tag = "MainCamera";
        mainCam.transform.position = new Vector3(-32f, 28f, -32f);
        mainCam.transform.LookAt(new Vector3(0f, 3f, 0f));

        var light = new GameObject("Directional Light", typeof(Light));
        light.GetComponent<Light>().type = LightType.Directional;
        light.GetComponent<Light>().shadows = LightShadows.Soft;
        light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

        Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
        if (EditorSceneManager.SaveScene(scene, ScenePath))
            Debug.Log($"Hangar scene saved to {ScenePath}");
        else
            Debug.LogError($"Failed to save hangar scene to {ScenePath}");
    }

    static void Part(PrimitiveType type, string name, Transform parent, Vector3 pos, Vector3 euler, Vector3 scale)
    {
        var t = GameObject.CreatePrimitive(type).transform;
        t.name = name;
        t.SetParent(parent, false);
        t.localPosition = pos;
        t.localEulerAngles = euler;
        t.localScale = scale;
    }
}
