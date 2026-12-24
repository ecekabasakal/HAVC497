using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.Rendering;

// Synthetic damage dataset for the YOLO damage model (HAVC497 / FENG 497).
//
// Put this component on an empty GameObject in HangarScene, untick the Drone object (so the
// inspection flight and its red test patches do not run), and press Play. For every image it
//   1. puts a camera 1–3 m from the fuselage at a random angle and position along it,
//   2. changes the sun direction and brightness,
//   3. places 1–4 damage marks (crack, dent, scratch, corrosion, paint damage, lightning strike)
//      drawn in code, on the aircraft surface where the camera sees them,
//   4. saves the picture (PNG) and a YOLO label file: "class x_centre y_centre width height",
//      all as fractions of the image, y from the top.
// About 10 % of the images have no damage (background images, as in Ege's training set).
// Output: <project folder>/SyntheticDamage/<date_time>/images, labels, previews, data.yaml.
// The first images are also saved in previews/ with their boxes drawn, to check the labels.
public class SyntheticDamageGenerator : MonoBehaviour
{
    [Header("Dataset")]
    public int imageCount = 300;
    public int imageSize = 1024;
    [Range(0f, 0.5f)] public float backgroundShare = 0.1f;
    public int maxDamagesPerImage = 4;
    public int previewCount = 12;
    public int randomSeed = 497;
    [Tooltip("YOLO class index of each damage type. Change to match the damage model's data.yaml.")]
    public string[] classNames = { "crack", "dent", "scratch", "corrosion", "paint_damage", "lightning_strike" };
    [Tooltip("How often each class is chosen (same order as classNames).")]
    public float[] classWeights = { 1f, 1f, 1f, 1f, 1f, 1.5f };

    [Header("Scene (Unity axes; defaults fit HangarScene)")]
    public Transform aircraft;              // empty: the object named "Aircraft"
    public Light sun;                       // empty: the first directional light
    public float fuselageAxisX = -8f;
    public float fuselageAxisY = 2.12f;
    public float fuselageRadius = 1.345f;
    public float sectionZMin = -16f;        // cabin part of the fuselage (no nose cone, no tail cone)
    public float sectionZMax = 2f;
    public float minDistance = 0.9f;        // camera distance from the skin (m)
    public float maxDistance = 2.2f;
    public float maxAngleFromTop = 105f;    // 0 = above the fuselage, 90 = side
    public float fieldOfView = 60f;
    [Tooltip("A mark is kept only if this many pixels in its box change by at least minVisibleDiff (0-255).")]
    [Range(0f, 0.2f)] public float minVisibleShare = 0.015f;
    public int minVisibleDiff = 14;

    enum Kind { Crack, Dent, Scratch, Corrosion, Paint, Lightning }

    class DamageTex
    {
        public Kind kind;
        public Material mat;
        public Rect uvBox;                  // part of the texture that is drawn (alpha > 0.15)
        public float aspect;                // quad height / width
    }

    struct Label { public int cls; public float x0, y0, x1, y1; }   // viewport, y up

    Camera cam;
    RenderTexture rt;
    Texture2D readTex;
    readonly List<DamageTex>[] library = new List<DamageTex>[6];
    readonly List<GameObject> placed = new List<GameObject>();
    readonly List<Label> labels = new List<Label>();
    System.Random rng;
    string outDir, imgDir, lblDir, prvDir;
    int done, labelled, boxes;
    readonly int[] perClass = new int[6];
    string status = "starting";
    Quaternion sunStart; float sunIntensityStart;

    void Start()
    {
        rng = new System.Random(randomSeed);
        if (aircraft == null) { var a = GameObject.Find("Aircraft"); if (a != null) aircraft = a.transform; }
        if (aircraft == null) { status = "No object named Aircraft in the scene."; Debug.LogError(status); return; }
        if (sun == null)
            foreach (var l in FindObjectsByType<Light>())
                if (l.type == LightType.Directional) { sun = l; break; }
        if (sun != null) { sunStart = sun.transform.rotation; sunIntensityStart = sun.intensity; }

        // colliders on the aircraft, so the damage can be put on its surface
        foreach (var mf in aircraft.GetComponentsInChildren<MeshFilter>())
            if (mf.sharedMesh != null && mf.GetComponent<Collider>() == null)
                mf.gameObject.AddComponent<MeshCollider>().sharedMesh = mf.sharedMesh;
        Physics.SyncTransforms();

        var go = new GameObject("SyntheticCamera");
        cam = go.AddComponent<Camera>();
        cam.fieldOfView = fieldOfView;
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 200f;
        rt = new RenderTexture(imageSize, imageSize, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        rt.antiAliasing = 4;
        cam.targetTexture = rt;
        readTex = new Texture2D(imageSize, imageSize, TextureFormat.RGB24, false);

        BuildLibrary();

        outDir = Path.Combine(Directory.GetParent(Application.dataPath).FullName, "SyntheticDamage",
                              DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        imgDir = Path.Combine(outDir, "images"); lblDir = Path.Combine(outDir, "labels");
        prvDir = Path.Combine(outDir, "previews");
        Directory.CreateDirectory(imgDir); Directory.CreateDirectory(lblDir); Directory.CreateDirectory(prvDir);
        WriteDataYaml();
        StartCoroutine(Run());
    }

    IEnumerator Run()
    {
        for (int i = 0; i < imageCount; i++)
        {
            bool ok = false;
            for (int tries = 0; tries < 20 && !ok; tries++)
            {
                bool wantDamage = SetUpShot(i);
                ok = wantDamage && (labels.Count == 0 || KeepVisibleDamage());
            }
            yield return new WaitForEndOfFrame();
            Save(i);
            done = i + 1;
            status = string.Format("Synthetic images: {0} / {1}  ({2} damage boxes)", done, imageCount, boxes);
        }
        Clear();
        if (sun != null) { sun.transform.rotation = sunStart; sun.intensity = sunIntensityStart; }
        var sb = new StringBuilder();
        for (int c = 0; c < 6; c++) sb.AppendFormat("{0} {1}, ", classNames[c], perClass[c]);
        status = string.Format("Done: {0} images ({1} with damage), {2} boxes: {3}\n{4}",
                               done, labelled, boxes, sb.ToString().TrimEnd(',', ' '), outDir);
        Debug.Log("[Synthetic damage] " + status);
    }

    // ---------------------------------------------------------------- one picture

    bool SetUpShot(int index)
    {
        Clear();
        // camera around the fuselage
        float z = Rand(sectionZMin, sectionZMax);
        float ang = Rand(-maxAngleFromTop, maxAngleFromTop) * Mathf.Deg2Rad;
        Vector3 dir = new Vector3(Mathf.Sin(ang), Mathf.Cos(ang), 0f);
        Vector3 axisPt = new Vector3(fuselageAxisX, fuselageAxisY, z);
        float dist = Rand(minDistance, maxDistance);
        Vector3 pos = axisPt + dir * (fuselageRadius + dist) + new Vector3(0f, 0f, Rand(-1f, 1f));
        if (pos.y < 0.5f) return false;
        if (Physics.CheckSphere(pos, 0.3f)) return false;           // inside a wing or engine
        Vector3 target = axisPt + dir * fuselageRadius + new Vector3(Rand(-0.4f, 0.4f), Rand(-0.4f, 0.4f), Rand(-0.6f, 0.6f));
        cam.transform.position = pos;
        cam.transform.rotation = Quaternion.LookRotation(target - pos, Vector3.up) * Quaternion.Euler(0f, 0f, Rand(-12f, 12f));
        RaycastHit h;
        if (!Physics.Raycast(pos, target - pos, out h, 10f) || !h.collider.transform.IsChildOf(aircraft)) return false;

        // light
        if (sun != null)
        {
            sun.transform.rotation = Quaternion.Euler(Rand(20f, 85f), Rand(0f, 360f), 0f);
            sun.intensity = sunIntensityStart * Rand(0.5f, 1.5f);
        }

        // damage
        if (rng.NextDouble() < backgroundShare) return true;
        int want = 1 + rng.Next(Mathf.Max(1, maxDamagesPerImage));
        for (int k = 0, tries = 0; k < want && tries < 40; tries++)
            if (PlaceDamage()) k++;
        return labels.Count > 0;
    }

    bool PlaceDamage()
    {
        Vector3 vp = new Vector3(Rand(0.12f, 0.88f), Rand(0.12f, 0.88f), 0f);
        Ray ray = cam.ViewportPointToRay(vp);
        RaycastHit hit;
        if (!Physics.Raycast(ray, out hit, 15f) || !hit.collider.transform.IsChildOf(aircraft)) return false;
        if (Vector3.Dot(hit.normal, -ray.direction) < 0.5f) return false;      // too oblique
        // only on the outer skin of the fuselage cabin: not in windows, on wings, engines or the nose
        Vector3 radial = new Vector3(hit.point.x - fuselageAxisX, hit.point.y - fuselageAxisY, 0f);
        if (radial.magnitude < fuselageRadius - 0.12f || radial.magnitude > fuselageRadius + 0.25f) return false;
        if (hit.point.z < sectionZMin - 1f || hit.point.z > sectionZMax + 1f) return false;
        if (Vector3.Dot(hit.normal, radial.normalized) < 0.8f) return false;
        if (radial.magnitude > fuselageRadius + 0.15f) return false;
        // nothing over this bit of skin (wing, wing-root fairing, engine): open skin only
        if (Physics.Raycast(hit.point + hit.normal * 0.05f, radial.normalized, 6f)) return false;
        foreach (var p in placed)
            if (Vector3.Distance(p.transform.position, hit.point) < 0.25f) return false;

        int cls = PickClass();
        var lib = library[cls];
        var dt = lib[rng.Next(lib.Count)];
        float size = DamageSize(dt.kind);
        var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
        DestroyImmediate(quad.GetComponent<Collider>());
        quad.name = "SynthDamage_" + classNames[cls];
        quad.GetComponent<MeshRenderer>().sharedMaterial = dt.mat;
        quad.GetComponent<MeshRenderer>().shadowCastingMode = ShadowCastingMode.Off;
        // along the fuselage, turned at random around the surface normal
        Vector3 along = Vector3.ProjectOnPlane(Vector3.forward, hit.normal).normalized;
        if (along.sqrMagnitude < 0.01f) along = Vector3.ProjectOnPlane(Vector3.up, hit.normal).normalized;
        // long marks (crack, scratch) run roughly along the fuselage, where the skin is straight,
        // so the flat quad stays on the curved surface; round marks can turn any way
        bool longMark = dt.kind == Kind.Crack || dt.kind == Kind.Scratch;
        along = Quaternion.AngleAxis(longMark ? Rand(-25f, 25f) : Rand(0f, 360f), hit.normal) * along;
        quad.transform.position = hit.point + hit.normal * 0.004f;
        quad.transform.rotation = Quaternion.LookRotation(-hit.normal, Vector3.Cross(-hit.normal, along));
        quad.transform.localScale = new Vector3(size, size * dt.aspect, 1f);

        // every corner of the drawn part must sit on the skin, not over a window hole or an edge
        {
            Rect r = dt.uvBox;
            var cs = new List<Vector2>();                          // a 7 x 4 grid over the mark
            for (int gy = 0; gy < 4; gy++) for (int gx = 0; gx < 7; gx++)
                cs.Add(new Vector2(Mathf.Lerp(r.xMin, r.xMax, gx / 6f), Mathf.Lerp(r.yMin, r.yMax, gy / 3f)));
            foreach (var c in cs)
            {
                Vector3 w = quad.transform.TransformPoint(new Vector3(c.x - 0.5f, c.y - 0.5f, 0f));
                RaycastHit sh;
                if (!Physics.Raycast(w + hit.normal * 0.08f, -hit.normal, out sh, 0.16f) ||
                    !sh.collider.transform.IsChildOf(aircraft) || Vector3.Dot(sh.normal, hit.normal) < 0.9f ||
                    Mathf.Abs(sh.distance - 0.08f) > 0.045f)
                { Destroy(quad); return false; }
            }
        }
        // box: corners of the drawn part of the texture, seen by the camera
        Rect u = dt.uvBox;
        Vector2[] uv = { new Vector2(u.xMin, u.yMin), new Vector2(u.xMax, u.yMin), new Vector2(u.xMin, u.yMax), new Vector2(u.xMax, u.yMax) };
        float x0 = 9, y0 = 9, x1 = -9, y1 = -9;
        foreach (var c in uv)
        {
            Vector3 w = quad.transform.TransformPoint(new Vector3(c.x - 0.5f, c.y - 0.5f, 0f));
            Vector3 v = cam.WorldToViewportPoint(w);
            if (v.z <= 0f) { Destroy(quad); return false; }
            x0 = Mathf.Min(x0, v.x); x1 = Mathf.Max(x1, v.x); y0 = Mathf.Min(y0, v.y); y1 = Mathf.Max(y1, v.y);
        }
        // must be whole in the picture, big enough, and not hidden
        if (x0 < 0.01f || y0 < 0.01f || x1 > 0.99f || y1 > 0.99f) { Destroy(quad); return false; }
        if ((x1 - x0) * imageSize < 24 && (y1 - y0) * imageSize < 24) { Destroy(quad); return false; }
        if ((x1 - x0) * imageSize < 12 || (y1 - y0) * imageSize < 12) { Destroy(quad); return false; }   // a sliver seen edge-on
        Vector3 centre = quad.transform.position;
        float d = Vector3.Distance(cam.transform.position, centre);
        RaycastHit occ;
        if (Physics.Raycast(cam.transform.position, centre - cam.transform.position, out occ, d + 0.05f) && occ.distance < d - 0.05f)
        { Destroy(quad); return false; }
        foreach (var l in labels)                                   // boxes should not cover each other
            if (x0 < l.x1 && x1 > l.x0 && y0 < l.y1 && y1 > l.y0) { Destroy(quad); return false; }

        placed.Add(quad);
        labels.Add(new Label { cls = cls, x0 = x0, y0 = y0, x1 = x1, y1 = y1 });
        return true;
    }

    Color32[] Grab()
    {
        cam.Render();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        readTex.ReadPixels(new Rect(0, 0, imageSize, imageSize), 0, 0);
        readTex.Apply();
        RenderTexture.active = prev;
        return readTex.GetPixels32();
    }

    // Renders the shot without and with the damage and drops any mark that cannot really be seen
    // (in deep shadow, washed out by a highlight, hidden). Returns false if none is left.
    bool KeepVisibleDamage()
    {
        foreach (var p in placed) p.SetActive(false);
        Color32[] clean = Grab();
        foreach (var p in placed) p.SetActive(true);
        Color32[] dmg = Grab();
        for (int k = labels.Count - 1; k >= 0; k--)
        {
            var l = labels[k];
            int x0 = Mathf.Clamp((int)(l.x0 * imageSize), 0, imageSize - 1), x1 = Mathf.Clamp((int)(l.x1 * imageSize), 0, imageSize - 1);
            int y0 = Mathf.Clamp((int)(l.y0 * imageSize), 0, imageSize - 1), y1 = Mathf.Clamp((int)(l.y1 * imageSize), 0, imageSize - 1);
            int seen = 0, area = Mathf.Max(1, (x1 - x0 + 1) * (y1 - y0 + 1));
            for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                Color32 a = clean[y * imageSize + x], b = dmg[y * imageSize + x];
                int d = Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
                if (d > 3 * minVisibleDiff) seen++;
            }
            if (seen < Mathf.Max(40, (int)(minVisibleShare * area)))
            {
                Destroy(placed[k]); placed.RemoveAt(k); labels.RemoveAt(k);
            }
        }
        return labels.Count > 0;
    }

    void Save(int index)
    {
        cam.Render();
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        readTex.ReadPixels(new Rect(0, 0, imageSize, imageSize), 0, 0);
        readTex.Apply();
        RenderTexture.active = prev;
        string name = string.Format("synth_{0:D5}", index + 1);
        File.WriteAllBytes(Path.Combine(imgDir, name + ".png"), readTex.EncodeToPNG());

        var sb = new StringBuilder();
        foreach (var l in labels)
        {
            float cx = (l.x0 + l.x1) / 2f, cy = 1f - (l.y0 + l.y1) / 2f;    // YOLO: y from the top
            sb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture,
                            "{0} {1:F6} {2:F6} {3:F6} {4:F6}\n", l.cls, cx, cy, l.x1 - l.x0, l.y1 - l.y0);
            perClass[l.cls]++; boxes++;
        }
        File.WriteAllText(Path.Combine(lblDir, name + ".txt"), sb.ToString());   // empty file = background image
        if (labels.Count > 0) labelled++;

        if (index < previewCount)
        {
            var p = new Texture2D(imageSize, imageSize, TextureFormat.RGB24, false);
            p.SetPixels32(readTex.GetPixels32());
            foreach (var l in labels) DrawBox(p, l, BoxColour(l.cls));
            p.Apply();
            File.WriteAllBytes(Path.Combine(prvDir, name + "_boxes.png"), p.EncodeToPNG());
            Destroy(p);
        }
    }

    void Clear()
    {
        foreach (var p in placed) if (p != null) Destroy(p);
        placed.Clear(); labels.Clear();
    }

    void WriteDataYaml()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Synthetic damage images from the Unity hangar scene (HAVC497).");
        sb.AppendLine("path: .");
        sb.AppendLine("train: images");
        sb.AppendLine("val: images");
        sb.AppendLine("names:");
        for (int i = 0; i < classNames.Length; i++) sb.AppendLine("  " + i + ": " + classNames[i]);
        File.WriteAllText(Path.Combine(outDir, "data.yaml"), sb.ToString());
    }

    void OnGUI()
    {
        GUI.Label(new Rect(12, 12, 900, 60), status, new GUIStyle(GUI.skin.label) { fontSize = 18, normal = { textColor = Color.yellow } });
    }

    // ---------------------------------------------------------------- choices

    float Rand(float a, float b) { return a + (float)rng.NextDouble() * (b - a); }

    int PickClass()
    {
        float sum = 0; for (int i = 0; i < 6; i++) sum += i < classWeights.Length ? classWeights[i] : 1f;
        float r = Rand(0f, sum);
        for (int i = 0; i < 6; i++) { r -= i < classWeights.Length ? classWeights[i] : 1f; if (r <= 0) return i; }
        return 5;
    }

    float DamageSize(Kind k)
    {
        switch (k)
        {
            case Kind.Crack: return Rand(0.20f, 0.50f);
            case Kind.Dent: return Rand(0.25f, 0.55f);
            case Kind.Scratch: return Rand(0.30f, 0.60f);
            case Kind.Corrosion: return Rand(0.15f, 0.40f);
            case Kind.Paint: return Rand(0.15f, 0.45f);
            default: return Rand(0.18f, 0.40f);
        }
    }

    Color32 BoxColour(int cls)
    {
        Color32[] c = { new Color32(255, 60, 60, 255), new Color32(60, 160, 255, 255), new Color32(255, 220, 0, 255),
                        new Color32(255, 130, 0, 255), new Color32(0, 220, 120, 255), new Color32(220, 0, 255, 255) };
        return c[cls % c.Length];
    }

    void DrawBox(Texture2D t, Label l, Color32 col)
    {
        int x0 = Mathf.Clamp((int)(l.x0 * imageSize), 0, imageSize - 1), x1 = Mathf.Clamp((int)(l.x1 * imageSize), 0, imageSize - 1);
        int y0 = Mathf.Clamp((int)(l.y0 * imageSize), 0, imageSize - 1), y1 = Mathf.Clamp((int)(l.y1 * imageSize), 0, imageSize - 1);
        for (int w = 0; w < 2; w++)
        {
            for (int x = x0; x <= x1; x++) { t.SetPixel(x, Mathf.Clamp(y0 + w, 0, imageSize - 1), col); t.SetPixel(x, Mathf.Clamp(y1 - w, 0, imageSize - 1), col); }
            for (int y = y0; y <= y1; y++) { t.SetPixel(Mathf.Clamp(x0 + w, 0, imageSize - 1), y, col); t.SetPixel(Mathf.Clamp(x1 - w, 0, imageSize - 1), y, col); }
        }
    }

    // ---------------------------------------------------------------- damage drawn in code

    const int S = 256;

    void BuildLibrary()
    {
        Shader lit = Shader.Find("Universal Render Pipeline/Lit");
        for (int c = 0; c < 6; c++)
        {
            library[c] = new List<DamageTex>();
            for (int v = 0; v < 10; v++)
            {
                var col = new Color[S * S];
                float aspect = 1f;
                Kind k = (Kind)c;
                switch (k)
                {
                    case Kind.Crack: DrawCrack(col); aspect = Rand(0.25f, 0.45f); break;
                    case Kind.Dent: DrawDent(col); aspect = Rand(0.7f, 1.1f); break;
                    case Kind.Scratch: DrawScratch(col); aspect = Rand(0.15f, 0.3f); break;
                    case Kind.Corrosion: DrawBlob(col, true); aspect = Rand(0.7f, 1.3f); break;
                    case Kind.Paint: DrawBlob(col, false); aspect = Rand(0.6f, 1.4f); break;
                    default: DrawLightning(col); aspect = Rand(0.7f, 1.2f); break;
                }
                var tex = new Texture2D(S, S, TextureFormat.RGBA32, true);
                tex.wrapMode = TextureWrapMode.Clamp;
                tex.SetPixels(col); tex.Apply();
                var mat = new Material(lit);
                mat.SetTexture("_BaseMap", tex);
                mat.SetColor("_BaseColor", Color.white);
                mat.SetFloat("_Smoothness", k == Kind.Scratch ? 0.6f : 0.25f);
                mat.SetFloat("_Metallic", 0f);
                mat.SetFloat("_Surface", 1f); mat.SetFloat("_Blend", 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Transparent;
                library[c].Add(new DamageTex { kind = k, mat = mat, uvBox = AlphaBox(col), aspect = aspect });
            }
        }
    }

    static Rect AlphaBox(Color[] col)
    {
        int x0 = S, y0 = S, x1 = -1, y1 = -1;
        for (int y = 0; y < S; y++) for (int x = 0; x < S; x++)
            if (col[y * S + x].a > 0.15f) { x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y); }
        if (x1 < 0) return new Rect(0, 0, 1, 1);
        return Rect.MinMaxRect(x0 / (float)S, y0 / (float)S, (x1 + 1) / (float)S, (y1 + 1) / (float)S);
    }

    float Fbm(float x, float y, float seed)
    {
        float v = 0, a = 0.5f, f = 1f;
        for (int o = 0; o < 4; o++) { v += a * Mathf.PerlinNoise(x * f + seed, y * f + seed * 1.7f); a *= 0.5f; f *= 2f; }
        return v / 0.9375f;
    }

    static void Put(Color[] col, int x, int y, Color c)
    {
        if (x < 0 || y < 0 || x >= S || y >= S) return;
        int i = y * S + x;
        if (c.a >= col[i].a) col[i] = c;
    }

    static void Disk(Color[] col, float cx, float cy, float r, Color c)
    {
        int ir = Mathf.CeilToInt(r);
        for (int dy = -ir; dy <= ir; dy++) for (int dx = -ir; dx <= ir; dx++)
            if (dx * dx + dy * dy <= r * r) Put(col, (int)cx + dx, (int)cy + dy, c);
    }

    static void Line(Color[] col, Vector2 a, Vector2 b, float r, Color c)
    {
        int n = Mathf.CeilToInt(Vector2.Distance(a, b) * 2f) + 1;
        for (int i = 0; i <= n; i++) { Vector2 p = Vector2.Lerp(a, b, i / (float)n); Disk(col, p.x, p.y, r, c); }
    }

    void DrawCrack(Color[] col)
    {
        Color dark = new Color(0.05f, 0.05f, 0.06f, 1f);
        var p = new Vector2(S * 0.04f, S * Rand(0.4f, 0.6f));
        float dirY = 0;
        while (p.x < S * 0.96f)
        {
            dirY = Mathf.Clamp(dirY + Rand(-0.6f, 0.6f), -1.2f, 1.2f);
            var q = p + new Vector2(Rand(3f, 6f), dirY * 3f);
            q.y = Mathf.Clamp(q.y, S * 0.1f, S * 0.9f);
            Line(col, p, q, Rand(1.6f, 2.8f), dark);
            if (rng.NextDouble() < 0.06)                              // a branch
            {
                var b = p; float by = Rand(-1f, 1f) > 0 ? 1f : -1f;
                for (int s = 0; s < rng.Next(4, 12); s++)
                {
                    var bq = b + new Vector2(Rand(2f, 5f), by * Rand(1f, 4f));
                    Line(col, b, bq, 0.8f, dark); b = bq;
                }
            }
            p = q;
        }
    }

    void DrawDent(Color[] col)
    {
        float cx = S / 2f, cy = S / 2f, r = S * 0.45f, e = Rand(0.7f, 1f);
        float la = Rand(0f, Mathf.PI * 2f); float lx = Mathf.Cos(la), ly = Mathf.Sin(la);
        for (int y = 0; y < S; y++) for (int x = 0; x < S; x++)
        {
            float dx = (x - cx) / r, dy = (y - cy) / (r * e), d = Mathf.Sqrt(dx * dx + dy * dy);
            if (d >= 1f) continue;
            // a shallow bowl: the side facing the light is dark, the far side bright
            float slope = (dx * lx + dy * ly) * (1f - d * d);
            float shade = Mathf.Clamp01(0.5f - 2.8f * slope);
            float a = 0.95f * (1f - Mathf.SmoothStep(0.55f, 1f, d)) * Mathf.Clamp01(Mathf.Abs(slope) * 5f + 0.3f);
            col[y * S + x] = new Color(shade, shade, shade, a);
        }
    }

    void DrawScratch(Color[] col)
    {
        int n = rng.Next(2, 7);
        float baseY = S * Rand(0.35f, 0.65f), slope = Rand(-0.08f, 0.08f), seed = Rand(0f, 100f);
        bool bright = rng.NextDouble() < 0.1;
        for (int i = 0; i < n; i++)
        {
            float y0 = baseY + Rand(-S * 0.2f, S * 0.2f), x0 = S * Rand(0.02f, 0.2f), x1 = S * Rand(0.8f, 0.98f);
            float w = Rand(1.8f, 3.2f), g = bright ? Rand(0.8f, 0.9f) : Rand(0.1f, 0.32f);
            for (float x = x0; x < x1; x += 0.5f)
            {
                if (Fbm(x * 0.05f, i * 3f, seed) < 0.3f) continue;      // gaps along the scratch
                float y = y0 + (x - x0) * slope;
                Disk(col, x, y, w, new Color(g, g, g * 1.02f, 0.95f));
            }
        }
    }

    void DrawBlob(Color[] col, bool corrosion)
    {
        float seed = Rand(0f, 100f), sc = corrosion ? 0.035f : 0.02f;
        Color primer = rng.NextDouble() < 0.5 ? new Color(0.55f, 0.6f, 0.36f) : new Color(0.72f, 0.72f, 0.75f);
        for (int y = 0; y < S; y++) for (int x = 0; x < S; x++)
        {
            float dx = (x - S / 2f) / (S * 0.45f), dy = (y - S / 2f) / (S * 0.45f);
            float d = Mathf.Sqrt(dx * dx + dy * dy);
            float n = Fbm(x * sc, y * sc, seed);
            float v = n * 0.75f + (1f - d) * 0.75f;
            float edge = corrosion ? 0.78f : 0.82f;
            if (v < edge) continue;
            float inside = Mathf.Clamp01((v - edge) / 0.08f);
            Color c;
            if (corrosion)
            {
                float t = Fbm(x * 0.12f, y * 0.12f, seed + 40f);
                c = Color.Lerp(new Color(0.22f, 0.1f, 0.04f), new Color(0.7f, 0.38f, 0.12f), t);
                if (Fbm(x * 0.5f, y * 0.5f, seed + 9f) > 0.68f) c *= 0.5f;          // pits
                c.a = 0.95f * inside;
            }
            else
            {
                float t = Fbm(x * 0.2f, y * 0.2f, seed + 20f) * 0.15f;
                c = inside < 0.6f ? new Color(0.3f, 0.3f, 0.3f) : primer * (0.92f + t);   // dark rim, then primer/metal
                c.a = 0.97f * Mathf.Clamp01(inside * 1.5f);
            }
            col[y * S + x] = c;
        }
    }

    void DrawLightning(Color[] col)
    {
        int pits = rng.Next(5, 17);
        for (int i = 0; i < pits; i++)
        {
            float a = Rand(0f, Mathf.PI * 2f), rr = Rand(0f, S * 0.3f);
            float cx = S / 2f + Mathf.Cos(a) * rr, cy = S / 2f + Mathf.Sin(a) * rr, r = Rand(5f, 13f);
            for (float h = r * 3f; h > r; h -= 0.5f)                 // brown-black burn round each pit
            {
                float t = (h - r) / (2f * r);
                Disk(col, cx, cy, h, new Color(0.18f, 0.12f, 0.08f, 0.6f * (1f - t)));
            }
            Disk(col, cx, cy, r, new Color(0.04f, 0.04f, 0.04f, 1f));
            Disk(col, cx - r * 0.3f, cy + r * 0.3f, r * 0.35f, new Color(0.55f, 0.5f, 0.45f, 1f));   // molten rim highlight
        }
    }
}
