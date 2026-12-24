// DigitalTwinViewer.cs  -  HAVC497 digital twin and digital maintenance record
//
// Reads defects.json of an inspection flight (written by map_defects.py on the Raspberry Pi)
// and shows every defect on the aircraft in the hangar scene:
//   - a marker on the fuselage skin with its ID, coloured by its review decision,
//   - a panel with the location, size, confirmation and the inspection image with the box,
//   - a review form (reviewer, decision, category, the five checklist questions, notes).
// "Save record" writes maintenance_review.json and maintenance_record.csv next to defects.json.
//
// Use: put the flight folder into <project>/InspectionRuns/, add this component to an empty
// GameObject, press Play. Mouse: left click a marker or a list entry; right drag = turn the
// view; wheel = zoom; "Overview" = whole aircraft.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public class DigitalTwinViewer : MonoBehaviour
{
    [Tooltip("Folder with defects.json. Empty = the newest folder in <project>/InspectionRuns.")]
    public string runFolder = "";
    public Transform aircraft;
    public Camera viewCamera;
    [Tooltip("Hangar frame (x along the fuselage, y left, z up) to Unity: unity = (-y, z, x) + offset.")]
    public Vector3 offset = Vector3.zero;
    public float pinLength = 0.45f;
    [Tooltip("Size of the panels; 0 = automatic from the screen height.")]
    public float uiScale = 0f;

    // ---------------------------------------------------------------- defects.json (only the parts used here)

    [Serializable] public class Detector { public string @class; public float confidence; }
    [Serializable] public class Location
    {
        public string description, side, zone, clock_looking_forward;
        public float from_section_front_m, x_m, angle_from_top_deg;
        public float[] hangar_xyz_m;
    }
    [Serializable] public class SizeM { public float along_axis, around; }
    [Serializable] public class InspImage { public string file; public float[] box_px; public float view_angle_to_skin_normal_deg, pixel_on_skin_mm; }
    [Serializable] public class Confirmation { public string status; public int detected_in_images, images_showing_the_place; }
    [Serializable] public class Prelim { public string category, action, reason; }
    [Serializable] public class Srm { public string category, note; public Prelim preliminary; }
    [Serializable] public class SimCheck { public string placed_patch; public float error_m, error_with_exact_pose_m; }
    [Serializable] public class Defect
    {
        public string defect_id, damage_type, inspection_date, review_status;
        public Detector detector; public Location location; public SizeM size_m; public InspImage inspection_image;
        public string[] other_images; public Confirmation confirmation; public Srm srm_assessment; public SimCheck simulation_check;
    }
    [Serializable] public class AircraftInfo { public string model, identification, inspected_area; }
    [Serializable] public class Fuselage { public float axis_y, axis_z, radius, x_min, x_max; }
    [Serializable] public class Record
    {
        public string record, inspection_date, record_created, run, review_status, detections;
        public AircraftInfo aircraft; public Fuselage fuselage;
        public int images; public float skin_covered_share, skin_in_two_images_share;
        public Defect[] defects;
    }

    // ---------------------------------------------------------------- the review (maintenance record)

    [Serializable] public class ChecklistAnswer { public string item, question, answer = "", note = ""; }
    [Serializable] public class Review
    {
        public string defect_id, reviewer = "", date = "", decision = "", category = "pending", note = "";
        public ChecklistAnswer[] checklist;
    }
    [Serializable] public class ReviewFile { public string run, aircraft, inspection_date, saved; public Review[] reviews; }

    static readonly string[] Items = { "damage_type", "surface_condition", "surrounding_area", "false_detection", "further_inspection" };
    static readonly string[] Questions = {
        "Is the defect correctly identified (dent, scratch, lightning strike mark, paint damage)?",
        "Is there visible deformation, material loss or discoloration?",
        "Are there other marks or signs of damage nearby?",
        "Could the mark be a reflection, a panel joint or a normal surface feature?",
        "Is the visible information enough, or is a closer inspection needed?" };
    static readonly string[] Decisions = { "", "Confirmed damage", "False detection", "Closer inspection needed" };
    static readonly string[] DecisionLabels = { "Not reviewed", "Damage", "False det.", "Closer look" };
    static readonly string[] Categories = { "pending", "Low", "Medium", "High", "Critical" };
    static readonly string[] Answers = { "", "Yes", "No" };
    static readonly string[] AnswerLabels = { "-", "Yes", "No" };

    static string ActionFor(string category)
    {
        switch (category)
        {
            case "Low": return "record and monitor";
            case "Medium": return "detailed inspection recommended";
            case "High": return "engineering assessment";
            case "Critical": return "urgent maintenance assessment";
            default: return "";
        }
    }

    // ---------------------------------------------------------------- state

    class Marker
    {
        public Defect d; public Review r;
        public Vector3 pos, normal;
        public GameObject root; public Renderer disc, pin, head; public TextMesh label; public Collider hit;
    }

    Record rec;
    readonly List<Marker> markers = new List<Marker>();
    readonly Dictionary<string, Texture2D> images = new Dictionary<string, Texture2D>();
    string folder, status = "";
    int selected = -1;
    string shownImage = "";
    Vector2 listScroll, panelScroll;
    float axisX, axisY, zMin, zMax, radius;

    // camera orbit
    Vector3 camTarget, camTargetGoal;
    float yaw = 125f, pitch = 22f, dist = 16f, yawGoal = 125f, pitchGoal = 22f, distGoal = 16f;

    GUIStyle title, small, wrap, box;
    Texture2D white;
    Material spriteMat;

    void Start()
    {
        if (viewCamera == null) viewCamera = Camera.main;
        if (aircraft == null) { var a = GameObject.Find("Aircraft"); if (a != null) aircraft = a.transform; }

        folder = FindFolder();
        if (folder == null) { status = "No defects.json found. Copy the flight folder into <project>/InspectionRuns/."; Debug.LogError(status); return; }
        rec = JsonUtility.FromJson<Record>(File.ReadAllText(Path.Combine(folder, "defects.json")));
        if (rec == null || rec.defects == null) { status = "defects.json could not be read."; Debug.LogError(status); return; }

        var f = rec.fuselage;
        radius = f != null && f.radius > 0 ? f.radius : 1.345f;
        Vector3 axisPt = ToUnity(new float[] { 0f, f != null ? f.axis_y : 8f, f != null ? f.axis_z : 2.12f });
        axisX = axisPt.x; axisY = axisPt.y;
        zMin = ToUnity(new float[] { f != null ? f.x_min : -6f, 0f, 0f }).z;
        zMax = ToUnity(new float[] { f != null ? f.x_max : 6f, 0f, 0f }).z;

        if (aircraft != null)
        {
            foreach (var mf in aircraft.GetComponentsInChildren<MeshFilter>())
                if (mf.sharedMesh != null && mf.GetComponent<Collider>() == null)
                    mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
            Physics.SyncTransforms();
        }

        spriteMat = new Material(Shader.Find("Sprites/Default"));
        white = new Texture2D(1, 1); white.SetPixel(0, 0, Color.white); white.Apply();

        var reviews = LoadReviews();
        var parent = new GameObject("DigitalTwin_Markers").transform;
        DrawSectionRing(parent, zMin); DrawSectionRing(parent, zMax);
        foreach (var d in rec.defects)
        {
            Review r;
            if (!reviews.TryGetValue(d.defect_id, out r)) r = NewReview(d.defect_id);
            markers.Add(MakeMarker(d, r, parent));
        }

        camTarget = camTargetGoal = new Vector3(axisX, axisY, (zMin + zMax) / 2f);
        status = string.Format("{0} defects loaded from {1}", markers.Count, Path.GetFileName(folder));
        Debug.Log("[Digital twin] " + status);
    }

    string FindFolder()
    {
        if (!string.IsNullOrEmpty(runFolder))
            return File.Exists(Path.Combine(runFolder, "defects.json")) ? runFolder : null;
        string root = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "InspectionRuns");
        if (!Directory.Exists(root)) return null;
        string best = null; DateTime bestTime = DateTime.MinValue;
        foreach (var dir in Directory.GetDirectories(root))
        {
            string j = Path.Combine(dir, "defects.json");
            if (!File.Exists(j)) continue;
            var t = File.GetLastWriteTime(j);
            if (t > bestTime) { bestTime = t; best = dir; }
        }
        return best;
    }

    Vector3 ToUnity(float[] h)
    {
        return new Vector3(-h[1], h[2], h[0]) + offset;
    }

    // ---------------------------------------------------------------- markers

    Marker MakeMarker(Defect d, Review r, Transform parent)
    {
        var m = new Marker { d = d, r = r };
        Vector3 p = ToUnity(d.location.hangar_xyz_m);
        Vector3 n = new Vector3(p.x - axisX, p.y - axisY, 0f).normalized;
        if (n.sqrMagnitude < 0.01f) n = Vector3.up;
        // put it on the real skin of the model, if the model is there
        float bestD = float.MaxValue; Vector3 bp = p, bn = n;
        foreach (var h in Physics.RaycastAll(p + n * 1.0f, -n, 1.6f))
            if (aircraft != null && h.collider.transform.IsChildOf(aircraft) && h.distance < bestD)
            { bestD = h.distance; bp = h.point; bn = h.normal; }
        if (bestD < float.MaxValue && Vector3.Dot(bn, n) > 0.5f) { p = bp; n = bn; }
        m.pos = p; m.normal = n;

        m.root = new GameObject("Defect_" + d.defect_id);
        m.root.transform.SetParent(parent, false);
        m.root.transform.position = p;
        m.root.transform.rotation = Quaternion.LookRotation(n);   // +z = out of the skin

        float size = Mathf.Max(0.12f, Mathf.Max(d.size_m != null ? d.size_m.along_axis : 0.15f, d.size_m != null ? d.size_m.around : 0.15f) * 1.6f);
        var disc = GameObject.CreatePrimitive(PrimitiveType.Quad);
        DestroyImmediate(disc.GetComponent<Collider>());
        disc.name = "Ring";
        disc.transform.SetParent(m.root.transform, false);
        disc.transform.localPosition = new Vector3(0f, 0f, 0.01f);
        disc.transform.localRotation = Quaternion.identity;
        disc.transform.localScale = new Vector3(size, size, 1f);
        var dm = new Material(spriteMat); dm.mainTexture = RingTexture();
        m.disc = disc.GetComponent<Renderer>(); m.disc.sharedMaterial = dm;

        var pin = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        DestroyImmediate(pin.GetComponent<Collider>());
        pin.name = "Pin";
        pin.transform.SetParent(m.root.transform, false);
        pin.transform.localPosition = new Vector3(0f, 0f, pinLength / 2f);
        pin.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
        pin.transform.localScale = new Vector3(0.015f, pinLength / 2f, 0.015f);
        m.pin = pin.GetComponent<Renderer>(); m.pin.sharedMaterial = new Material(spriteMat);

        var head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        head.name = "Head";
        head.transform.SetParent(m.root.transform, false);
        head.transform.localPosition = new Vector3(0f, 0f, pinLength);
        head.transform.localScale = Vector3.one * 0.09f;
        m.head = head.GetComponent<Renderer>(); m.head.sharedMaterial = new Material(spriteMat);
        var sc = head.GetComponent<SphereCollider>(); sc.radius = 1.5f;   // easier to click
        m.hit = sc;

        var lab = new GameObject("Label");
        lab.transform.SetParent(m.root.transform, false);
        lab.transform.localPosition = new Vector3(0f, 0f, pinLength + 0.12f);
        m.label = lab.AddComponent<TextMesh>();
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        m.label.font = font; lab.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        m.label.text = d.defect_id; m.label.fontSize = 64; m.label.characterSize = 0.012f;
        m.label.anchor = TextAnchor.LowerCenter; m.label.alignment = TextAlignment.Center;
        Recolour(m);
        return m;
    }

    void DrawSectionRing(Transform parent, float z)
    {
        var go = new GameObject("SectionEnd");
        go.transform.SetParent(parent, false);
        var lr = go.AddComponent<LineRenderer>();
        lr.material = new Material(spriteMat);
        lr.startColor = lr.endColor = new Color(0.2f, 0.8f, 1f, 0.6f);
        lr.startWidth = lr.endWidth = 0.02f;
        lr.loop = true; lr.useWorldSpace = true;
        int n = 72; lr.positionCount = n;
        for (int i = 0; i < n; i++)
        {
            float a = i * Mathf.PI * 2f / n;
            lr.SetPosition(i, new Vector3(axisX + Mathf.Sin(a) * (radius + 0.03f), axisY + Mathf.Cos(a) * (radius + 0.03f), z));
        }
    }

    Texture2D ringTex;
    Texture2D RingTexture()
    {
        if (ringTex != null) return ringTex;
        int s = 128; ringTex = new Texture2D(s, s, TextureFormat.RGBA32, false);
        for (int y = 0; y < s; y++) for (int x = 0; x < s; x++)
        {
            float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(s / 2f, s / 2f)) / (s / 2f);
            float a = d > 1f ? 0f : d > 0.82f ? 1f : 0.18f;
            ringTex.SetPixel(x, y, new Color(1f, 1f, 1f, a));
        }
        ringTex.Apply();
        return ringTex;
    }

    static Color DecisionColour(string decision)
    {
        switch (decision)
        {
            case "Confirmed damage": return new Color(0.95f, 0.15f, 0.12f);
            case "False detection": return new Color(0.6f, 0.6f, 0.6f);
            case "Closer inspection needed": return new Color(1f, 0.85f, 0.1f);
            default: return new Color(1f, 0.55f, 0.05f);
        }
    }

    void Recolour(Marker m)
    {
        Color c = DecisionColour(m.r.decision);
        bool sel = selected >= 0 && markers.Count > selected && markers[selected] == m;
        m.disc.sharedMaterial.color = c;
        m.pin.sharedMaterial.color = c;
        m.head.sharedMaterial.color = sel ? Color.white : c;
        m.label.color = sel ? Color.white : c;
        m.head.transform.localScale = Vector3.one * (sel ? 0.13f : 0.09f);
    }

    // ---------------------------------------------------------------- reviews on disk

    Review NewReview(string id)
    {
        var r = new Review { defect_id = id, checklist = new ChecklistAnswer[Items.Length] };
        for (int i = 0; i < Items.Length; i++) r.checklist[i] = new ChecklistAnswer { item = Items[i], question = Questions[i] };
        return r;
    }

    Dictionary<string, Review> LoadReviews()
    {
        var map = new Dictionary<string, Review>();
        string p = Path.Combine(folder, "maintenance_review.json");
        if (!File.Exists(p)) return map;
        var rf = JsonUtility.FromJson<ReviewFile>(File.ReadAllText(p));
        if (rf != null && rf.reviews != null)
            foreach (var r in rf.reviews)
            {
                if (r.checklist == null || r.checklist.Length != Items.Length)
                {
                    var fresh = NewReview(r.defect_id); fresh.reviewer = r.reviewer; fresh.date = r.date;
                    fresh.decision = r.decision; fresh.category = r.category; fresh.note = r.note; map[r.defect_id] = fresh;
                }
                else map[r.defect_id] = r;
            }
        return map;
    }

    void SaveRecord()
    {
        string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var rf = new ReviewFile
        {
            run = rec.run, aircraft = rec.aircraft != null ? rec.aircraft.model : "",
            inspection_date = rec.inspection_date, saved = now, reviews = new Review[markers.Count]
        };
        for (int i = 0; i < markers.Count; i++) rf.reviews[i] = markers[i].r;
        File.WriteAllText(Path.Combine(folder, "maintenance_review.json"), JsonUtility.ToJson(rf, true));

        var ci = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("record,aircraft,run,inspection_date,defect_id,location,zone,clock_looking_forward,x_m,angle_from_top_deg," +
                      "size_along_mm,size_around_mm,confirmation,images_detected,best_image,decision,category,action," +
                      "reviewer,review_date,damage_type_ok,surface_condition,surrounding_area,false_detection,further_inspection,note");
        foreach (var m in markers)
        {
            var d = m.d; var r = m.r; var L = d.location;
            sb.Append(Csv("drone-based general visual inspection (simulation)")).Append(',')
              .Append(Csv(rec.aircraft != null ? rec.aircraft.model : "")).Append(',')
              .Append(Csv(rec.run)).Append(',').Append(Csv(rec.inspection_date)).Append(',')
              .Append(Csv(d.defect_id)).Append(',').Append(Csv(L.description)).Append(',')
              .Append(Csv(L.zone)).Append(',').Append(Csv(L.clock_looking_forward)).Append(',')
              .Append(L.x_m.ToString("0.000", ci)).Append(',').Append(L.angle_from_top_deg.ToString("0.0", ci)).Append(',')
              .Append((d.size_m.along_axis * 1000f).ToString("0", ci)).Append(',').Append((d.size_m.around * 1000f).ToString("0", ci)).Append(',')
              .Append(Csv(d.confirmation != null ? d.confirmation.status : "")).Append(',')
              .Append(d.confirmation != null ? d.confirmation.detected_in_images : 0).Append(',')
              .Append(Csv(d.inspection_image != null ? d.inspection_image.file : "")).Append(',')
              .Append(Csv(r.decision == "" ? "not reviewed" : r.decision)).Append(',')
              .Append(Csv(r.category)).Append(',').Append(Csv(ActionFor(r.category))).Append(',')
              .Append(Csv(r.reviewer)).Append(',').Append(Csv(r.date));
            for (int i = 0; i < Items.Length; i++)
            {
                string a = r.checklist[i].answer;
                if (!string.IsNullOrEmpty(r.checklist[i].note)) a += (a == "" ? "" : ": ") + r.checklist[i].note;
                sb.Append(',').Append(Csv(a));
            }
            sb.Append(',').Append(Csv(r.note)).AppendLine();
        }
        File.WriteAllText(Path.Combine(folder, "maintenance_record.csv"), sb.ToString(), new UTF8Encoding(true));
        status = "Saved " + now + ": maintenance_review.json and maintenance_record.csv in " + Path.GetFileName(folder);
        Debug.Log("[Digital twin] " + status + "  (" + folder + ")");
    }

    static string Csv(string s)
    {
        if (s == null) return "";
        if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    // ---------------------------------------------------------------- camera

    void Select(int i)
    {
        selected = i;
        foreach (var m in markers) Recolour(m);
        if (i < 0)
        {
            camTargetGoal = new Vector3(axisX, axisY, (zMin + zMax) / 2f);
            yawGoal = 125f; pitchGoal = 22f; distGoal = 16f;
            return;
        }
        var mk = markers[i];
        Vector3 look = (mk.normal + Vector3.up * 0.25f).normalized;
        camTargetGoal = mk.pos;
        yawGoal = Mathf.Atan2(look.x, look.z) * Mathf.Rad2Deg;
        pitchGoal = Mathf.Clamp(Mathf.Asin(Mathf.Clamp(look.y, -1f, 1f)) * Mathf.Rad2Deg, -10f, 80f);
        distGoal = 2.6f;
        yaw = Mathf.Repeat(yaw - yawGoal + 180f, 360f) - 180f + yawGoal;   // turn the short way
        shownImage = mk.d.inspection_image != null ? mk.d.inspection_image.file : "";
    }

    void LateUpdate()
    {
        if (viewCamera == null || rec == null) return;
        float k = 1f - Mathf.Exp(-6f * Time.unscaledDeltaTime);
        camTarget = Vector3.Lerp(camTarget, camTargetGoal, k);
        yaw = Mathf.Lerp(yaw, yawGoal, k); pitch = Mathf.Lerp(pitch, pitchGoal, k); dist = Mathf.Lerp(dist, distGoal, k);
        float py = pitch * Mathf.Deg2Rad, yy = yaw * Mathf.Deg2Rad;
        Vector3 dir = new Vector3(Mathf.Cos(py) * Mathf.Sin(yy), Mathf.Sin(py), Mathf.Cos(py) * Mathf.Cos(yy));
        Vector3 pos = camTarget + dir * dist;
        if (pos.y < 0.3f) pos.y = 0.3f;
        viewCamera.transform.position = pos;
        viewCamera.transform.rotation = Quaternion.LookRotation(camTarget - pos, Vector3.up);
        foreach (var m in markers)
            m.label.transform.rotation = Quaternion.LookRotation(m.label.transform.position - viewCamera.transform.position, Vector3.up);
    }

    // ---------------------------------------------------------------- panels

    Rect listRect, panelRect;

    void Styles()
    {
        if (title != null) return;
        title = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, wordWrap = true };
        small = new GUIStyle(GUI.skin.label) { fontSize = 12, wordWrap = true };
        wrap = new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = true };
        box = new GUIStyle(GUI.skin.box);
    }

    void OnGUI()
    {
        Styles();
        float s = uiScale > 0f ? uiScale : Mathf.Clamp(Screen.height / 900f, 1f, 2.5f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(s, s, 1f));
        float W = Screen.width / s, H = Screen.height / s;

        if (rec == null) { GUI.Label(new Rect(12, 12, W - 24, 60), status, title); return; }

        listRect = new Rect(8, 8, 330, H - 16);
        panelRect = new Rect(W - 448, 8, 440, H - 16);
        HandleMouse(s);

        // ---- list
        GUILayout.BeginArea(listRect, box);
        GUILayout.Label("Digital twin - inspection record", title);
        GUILayout.Label((rec.aircraft != null ? rec.aircraft.model : "") + "\nRun " + rec.run + "   " + rec.inspection_date, small);
        GUILayout.Label(string.Format("{0} images, skin covered {1:0}% ({2:0}% in two images)", rec.images,
                        rec.skin_covered_share * 100f, rec.skin_in_two_images_share * 100f), small);
        GUILayout.Space(4);
        listScroll = GUILayout.BeginScrollView(listScroll);
        for (int i = 0; i < markers.Count; i++)
        {
            var m = markers[i];
            var old = GUI.color;
            GUI.color = Color.Lerp(DecisionColour(m.r.decision), Color.white, 0.45f);
            string txt = string.Format("{0}   {1} {2}   x {3:0.00} m\n{4}{5}", m.d.defect_id, m.d.location.zone,
                         m.d.location.clock_looking_forward, m.d.location.x_m,
                         m.r.decision == "" ? "not reviewed" : m.r.decision,
                         m.r.category != "pending" ? "  -  " + m.r.category : "");
            if (GUILayout.Toggle(selected == i, txt, "Button", GUILayout.Height(40)) && selected != i) Select(i);
            GUI.color = old;
        }
        GUILayout.EndScrollView();
        if (GUILayout.Button("Overview", GUILayout.Height(28))) Select(-1);
        if (GUILayout.Button("Save record", GUILayout.Height(28))) SaveRecord();
        GUILayout.Label(status, small);
        GUILayout.Label("Click a marker or a line. Right drag: turn. Wheel: zoom.", small);
        GUILayout.EndArea();

        if (selected >= 0) DetailPanel(markers[selected]);
    }

    void DetailPanel(Marker m)
    {
        var d = m.d; var r = m.r; var L = d.location;
        GUILayout.BeginArea(panelRect, box);
        panelScroll = GUILayout.BeginScrollView(panelScroll);
        GUILayout.Label(d.defect_id + "  -  " + L.description, title);
        GUILayout.Label(string.Format("Zone: {0}, {1} o'clock looking forward. x = {2:0.00} m, {3:0.0} deg from the top.",
                        L.zone, L.clock_looking_forward, L.x_m, L.angle_from_top_deg), wrap);
        GUILayout.Label(string.Format("Size: {0:0} x {1:0} mm (along x around).  Detector: {2}  ({3})",
                        d.size_m.along_axis * 1000f, d.size_m.around * 1000f,
                        d.detector != null ? d.detector.@class : "", d.damage_type), wrap);
        if (d.confirmation != null)
            GUILayout.Label(string.Format("Confirmation: {0} - detected in {1} images.", d.confirmation.status, d.confirmation.detected_in_images), wrap);
        if (d.simulation_check != null && !string.IsNullOrEmpty(d.simulation_check.placed_patch))
            GUILayout.Label(string.Format("Simulation check: patch {0}, position error {1:0} mm (UWB), {2:0} mm (exact pose).",
                            d.simulation_check.placed_patch, d.simulation_check.error_m * 1000f, d.simulation_check.error_with_exact_pose_m * 1000f), small);
        if (d.srm_assessment != null && d.srm_assessment.preliminary != null)
            GUILayout.Label("Preliminary category: " + d.srm_assessment.preliminary.category +
                            (string.IsNullOrEmpty(d.srm_assessment.preliminary.reason) ? "" : " (" + d.srm_assessment.preliminary.reason + ")"), small);

        // ---- images
        GUILayout.Space(6);
        var names = new List<string>();
        if (d.inspection_image != null && !string.IsNullOrEmpty(d.inspection_image.file)) names.Add(d.inspection_image.file);
        if (d.other_images != null) foreach (var o in d.other_images) if (!names.Contains(o)) names.Add(o);
        if (names.Count > 0)
        {
            GUILayout.BeginHorizontal();
            foreach (var n in names)
                if (GUILayout.Toggle(shownImage == n, Path.GetFileNameWithoutExtension(n).Replace("IMG_0000", "#"), "Button")) shownImage = n;
            GUILayout.EndHorizontal();
            var tex = LoadImage(shownImage);
            if (tex != null)
            {
                float w = 400f, h = w * tex.height / tex.width;
                Rect ir = GUILayoutUtility.GetRect(w, h, GUILayout.Width(w), GUILayout.Height(h));
                GUI.DrawTexture(ir, tex, ScaleMode.StretchToFill);
                if (d.inspection_image != null && shownImage == d.inspection_image.file && d.inspection_image.box_px != null && d.inspection_image.box_px.Length == 4)
                {
                    var b = d.inspection_image.box_px; float sx = w / tex.width, sy = h / tex.height;
                    Frame(new Rect(ir.x + b[0] * sx - 3, ir.y + b[1] * sy - 3, (b[2] - b[0]) * sx + 6, (b[3] - b[1]) * sy + 6), Color.red);
                }
                GUILayout.Label(shownImage == (d.inspection_image != null ? d.inspection_image.file : "") ?
                                "Best image (red box = detection)." : "Other image showing the defect.", small);
            }
            else GUILayout.Label("Image not found: " + shownImage, small);
        }

        // ---- review
        GUILayout.Space(8);
        GUILayout.Label("Review (engineer)", title);
        GUILayout.BeginHorizontal(); GUILayout.Label("Reviewer", GUILayout.Width(70)); r.reviewer = GUILayout.TextField(r.reviewer ?? ""); GUILayout.EndHorizontal();
        int di = Mathf.Max(0, Array.IndexOf(Decisions, r.decision));
        int ndi = GUILayout.Toolbar(di, DecisionLabels);
        int ci = Mathf.Max(0, Array.IndexOf(Categories, r.category));
        GUILayout.Label("Category (SRM limits; the engineer decides)", small);
        int nci = GUILayout.Toolbar(ci, Categories);
        if (ndi != di || nci != ci)
        {
            r.decision = Decisions[ndi]; r.category = Categories[nci];
            r.date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            Recolour(m);
        }
        if (ActionFor(r.category) != "") GUILayout.Label("Action: " + ActionFor(r.category), small);
        for (int i = 0; i < r.checklist.Length; i++)
        {
            var c = r.checklist[i];
            GUILayout.Label((i + 1) + ". " + c.question, wrap);
            GUILayout.BeginHorizontal();
            int ai = Mathf.Max(0, Array.IndexOf(Answers, c.answer));
            int nai = GUILayout.Toolbar(ai, AnswerLabels, GUILayout.Width(150));
            if (nai != ai) c.answer = Answers[nai];
            c.note = GUILayout.TextField(c.note ?? "");
            GUILayout.EndHorizontal();
        }
        GUILayout.Label("Note", small);
        r.note = GUILayout.TextArea(r.note ?? "", GUILayout.Height(48));
        if (GUILayout.Button("Save record", GUILayout.Height(28))) SaveRecord();
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    void Frame(Rect r, Color c)
    {
        var old = GUI.color; GUI.color = c;
        GUI.DrawTexture(new Rect(r.x, r.y, r.width, 2), white);
        GUI.DrawTexture(new Rect(r.x, r.yMax - 2, r.width, 2), white);
        GUI.DrawTexture(new Rect(r.x, r.y, 2, r.height), white);
        GUI.DrawTexture(new Rect(r.xMax - 2, r.y, 2, r.height), white);
        GUI.color = old;
    }

    Texture2D LoadImage(string rel)
    {
        if (string.IsNullOrEmpty(rel)) return null;
        Texture2D t;
        if (images.TryGetValue(rel, out t)) return t;
        string p = Path.Combine(folder, rel);
        t = null;
        if (File.Exists(p)) { t = new Texture2D(2, 2); t.LoadImage(File.ReadAllBytes(p)); }
        images[rel] = t;
        return t;
    }

    // mouse through OnGUI events, so it works with either input system
    void HandleMouse(float s)
    {
        var e = Event.current;
        Vector2 mp = e.mousePosition;
        bool overPanel = listRect.Contains(mp) || (selected >= 0 && panelRect.Contains(mp));
        if (e.type == EventType.MouseDown && e.button == 0 && !overPanel)
        {
            Vector3 screen = new Vector3(mp.x * s, Screen.height - mp.y * s, 0f);
            Ray ray = viewCamera.ScreenPointToRay(screen);
            int best = -1; float bestD = float.MaxValue;
            foreach (var h in Physics.RaycastAll(ray, 100f))
                for (int i = 0; i < markers.Count; i++)
                    if (h.collider == markers[i].hit && h.distance < bestD) { bestD = h.distance; best = i; }
            if (best >= 0) { Select(best); e.Use(); }
        }
        else if (e.type == EventType.MouseDrag && e.button == 1 && !overPanel)
        {
            yawGoal += e.delta.x * 0.4f; pitchGoal = Mathf.Clamp(pitchGoal + e.delta.y * 0.3f, -10f, 85f);
            e.Use();
        }
        else if (e.type == EventType.ScrollWheel && !overPanel)
        {
            distGoal = Mathf.Clamp(distGoal * (1f + e.delta.y * 0.05f), 1.2f, 40f);
            e.Use();
        }
    }
}
