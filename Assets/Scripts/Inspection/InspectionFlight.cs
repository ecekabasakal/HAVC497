// InspectionFlight.cs
// Flies the inspection plan around the fuselage section and sends the drone pose, the
// camera pose and the camera images to ROS 2 through ROS-TCP-Connector.
//
// Set-up (details in README_UNITY.md):
//   1. Copy InspectionFlight.cs and InspectionData.cs into the project's Assets folder.
//   2. Add the InspectionFlight component to the drone (or to an empty GameObject).
//   3. Robotics > ROS Settings: protocol ROS2, the IP address and port of ROS-TCP-Endpoint.
//   4. On the ROS computer: ros2 launch hangar_inspection unity.launch.py, then press Play.
//
// Topics (all poses in the ROS hangar frame, ROS axes: x forward, y left, z up):
//   /inspection/drone_pose         geometry_msgs/PoseStamped, about 20 times a second
//   /inspection/camera_pose        geometry_msgs/PoseStamped, once per image
//   /inspection/image/compressed   sensor_msgs/CompressedImage (PNG), once per image
// The drone pose, the camera pose and the image of one capture carry the same time stamp.
//
// Axes: Unity is x right, y up, z forward. The ROS hangar frame is x forward, y left,
// z up, so Unity (x, y, z) = ROS (-y, z, x). InspectionData.cs holds the plan in Unity
// axes; To<FLU>() turns the poses into ROS axes when they are sent.

using System.Collections;
using UnityEngine;
using Unity.Robotics.ROSTCPConnector;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using RosMessageTypes.BuiltinInterfaces;
using RosMessageTypes.Geometry;
using RosMessageTypes.Sensor;

namespace HangarInspection
{
    public class InspectionFlight : MonoBehaviour
    {
        [Header("Scene")]
        [Tooltip("The drone to move. Empty: the object this component is on.")]
        public Transform drone;
        [Tooltip("Origin of the ROS hangar frame: the drone's start point on the floor, with " +
                 "its z axis along the fuselage towards the nose. Empty: the Unity world origin.")]
        public Transform rosWorld;
        [Tooltip("Show the fuselage section the ROS nodes use (a cylinder). Switch off once " +
                 "the aircraft model is in the same place.")]
        public bool createReferenceFuselage = true;
        [Tooltip("Put the five test patches on the skin; the ROS side finds them in the images.")]
        public bool createDefectPatches = true;
        [Tooltip("Show the eight UWB anchors as blue cubes.")]
        public bool createAnchorMarkers = true;

        [Header("ROS")]
        public string dronePoseTopic = "/inspection/drone_pose";
        public string cameraPoseTopic = "/inspection/camera_pose";
        public string imageTopic = "/inspection/image/compressed";
        public string frameId = "world";
        [Tooltip("Drone poses sent per second.")]
        public float posePublishRate = 20f;
        [Tooltip("Do not take off before ROS-TCP-Endpoint answers, so that no image is lost.")]
        public bool waitForRosConnection = true;

        [Header("Flight")]
        public bool startAutomatically = true;
        [Tooltip("Seconds between Play and take-off.")]
        public float startDelay = 3f;
        [Tooltip("1 = the speed limits of params.yaml. Larger values fly faster for a quick " +
                 "test; keep 1 for runs whose times are analysed.")]
        public float speedScale = 1f;
        [Tooltip("Seconds the drone stays in place after an image.")]
        public float afterCaptureTime = 0.5f;

        [Header("Camera")]
        [Tooltip("Nearer than this the camera shows nothing, so the drone's own body stays " +
                 "out of the images.")]
        public float nearClipPlane = 0.5f;
        public float farClipPlane = 200f;
        [Tooltip("Tick only if the images arrive upside down on the ROS side.")]
        public bool flipVertical = false;
        [Tooltip("Show the state of the flight and the camera image on the screen.")]
        public bool showOverlay = true;

        ROSConnection m_Ros;
        Camera m_Camera;
        Transform m_CameraTransform;
        RenderTexture m_Target;
        Texture2D m_Readback;
        Shader m_UnlitShader;
        bool m_UnlitShaderSearched;

        // Pose of the drone in the ROS hangar frame, in Unity axes.
        Vector3 m_Position = Vector3.zero;
        float m_YawDeg;
        float m_PitchDownDeg;

        bool m_Running;
        int m_Images;
        float m_NextPoseTime;
        float m_NextPreviewTime;
        string m_Status = "not started";

        static readonly Vector3 k_Gimbal = new Vector3(
            InspectionData.GimbalX, InspectionData.GimbalY, InspectionData.GimbalZ);

        // ------------------------------------------------------------------ set-up

        void Start()
        {
            if (drone == null)
                drone = transform;

            // Queues long enough that nothing is dropped while an image is on its way over a
            // slow link: five seconds of drone poses, and every capture of the flight.
            m_Ros = ROSConnection.GetOrCreateInstance();
            m_Ros.RegisterPublisher<PoseStampedMsg>(dronePoseTopic, 100);
            m_Ros.RegisterPublisher<PoseStampedMsg>(cameraPoseTopic, InspectionData.CaptureCount + 4);
            m_Ros.RegisterPublisher<CompressedImageMsg>(imageTopic, InspectionData.CaptureCount + 4);

            PrepareDrone();
            CreateCamera();
            BuildReferenceScene();
            ApplyPose();

            if (startAutomatically)
                StartMission();
        }

        void OnDestroy()
        {
            if (m_Camera != null)
                m_Camera.targetTexture = null;
            if (m_Target != null)
            {
                m_Target.Release();
                Destroy(m_Target);
            }
            if (m_Readback != null)
                Destroy(m_Readback);
        }

        void PrepareDrone()
        {
            // The drone is moved by setting its transform; physics must not move it as well.
            Rigidbody body = drone.GetComponent<Rigidbody>();
            if (body != null && !body.isKinematic)
            {
                body.isKinematic = true;
                Debug.Log("InspectionFlight: the drone's Rigidbody was set to kinematic.");
            }

            // Nothing to see on the drone object: add a simple marker.
            if (drone.GetComponentInChildren<Renderer>() == null)
            {
                GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = "DroneMarker";
                RemoveCollider(marker);
                marker.transform.SetParent(drone, false);
                marker.transform.localScale = new Vector3(0.45f, 0.1f, 0.45f);
                Paint(marker, new Color(0.15f, 0.15f, 0.18f), true);
            }
        }

        void CreateCamera()
        {
            int width = InspectionData.ImageWidth;
            int height = InspectionData.ImageHeight;

            GameObject cameraObject = new GameObject("InspectionCamera");
            m_CameraTransform = cameraObject.transform;
            m_Camera = cameraObject.AddComponent<Camera>();
            // Rendered on demand with Render(), into its own texture, not to the screen.
            m_Camera.enabled = false;
            m_Target = new RenderTexture(width, height, 24);
            m_Target.name = "InspectionImage";
            m_Camera.targetTexture = m_Target;
            m_Camera.aspect = (float)width / height;
            m_Camera.allowHDR = false;
            m_Camera.allowMSAA = false;
            m_Camera.nearClipPlane = nearClipPlane;
            m_Camera.farClipPlane = farClipPlane;
            m_Camera.fieldOfView = VerticalFovDeg(InspectionData.HorizontalFovDeg, width, height);
            m_Readback = new Texture2D(width, height, TextureFormat.RGB24, false);
        }

        // Unity's Camera.fieldOfView is the vertical field of view.
        public static float VerticalFovDeg(float horizontalFovDeg, int width, int height)
        {
            float halfWidth = Mathf.Tan(0.5f * horizontalFovDeg * Mathf.Deg2Rad);
            return 2f * Mathf.Atan(halfWidth * height / width) * Mathf.Rad2Deg;
        }

        void BuildReferenceScene()
        {
            if (!createReferenceFuselage && !createDefectPatches && !createAnchorMarkers)
                return;

            Transform root = new GameObject("InspectionReference").transform;
            root.SetPositionAndRotation(FrameOrigin(), FrameRotation());

            if (createReferenceFuselage)
            {
                // Unity's cylinder is 2 high along its y axis and 1 wide.
                GameObject fuselage = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                fuselage.name = "FuselageSection";
                RemoveCollider(fuselage);
                fuselage.transform.SetParent(root, false);
                fuselage.transform.localPosition = new Vector3(InspectionData.FuselageCentreX,
                    InspectionData.FuselageCentreY, InspectionData.FuselageCentreZ);
                fuselage.transform.localRotation = Quaternion.AngleAxis(90f, Vector3.right);
                fuselage.transform.localScale = new Vector3(2f * InspectionData.FuselageRadius,
                    0.5f * InspectionData.FuselageLength, 2f * InspectionData.FuselageRadius);
                Paint(fuselage, ToColor(InspectionData.SkinColor), true);
            }

            if (createDefectPatches)
            {
                for (int i = 0; i < InspectionData.Patches.GetLength(0); i++)
                {
                    float side = InspectionData.Patches[i, 4];
                    GameObject patch = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    patch.name = "DefectPatch" + (i + 1);
                    RemoveCollider(patch);
                    patch.transform.SetParent(root, false);
                    patch.transform.localPosition = new Vector3(InspectionData.Patches[i, 0],
                        InspectionData.Patches[i, 1], InspectionData.Patches[i, 2]);
                    // The cube's y axis becomes the skin's normal at the patch.
                    patch.transform.localRotation =
                        Quaternion.AngleAxis(InspectionData.Patches[i, 3], Vector3.forward);
                    patch.transform.localScale =
                        new Vector3(side, InspectionData.PatchThickness, side);
                    Paint(patch, ToColor(InspectionData.PatchColor), false);
                }
            }

            if (createAnchorMarkers)
            {
                for (int i = 0; i < InspectionData.Anchors.GetLength(0); i++)
                {
                    GameObject anchor = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    anchor.name = "UwbAnchor" + i;
                    RemoveCollider(anchor);
                    anchor.transform.SetParent(root, false);
                    anchor.transform.localPosition = new Vector3(InspectionData.Anchors[i, 0],
                        InspectionData.Anchors[i, 1], InspectionData.Anchors[i, 2]);
                    anchor.transform.localScale = Vector3.one * InspectionData.AnchorSize;
                    Paint(anchor, ToColor(InspectionData.AnchorColor), false);
                }
            }
        }

        static Color ToColor(float[] rgb)
        {
            return new Color(rgb[0], rgb[1], rgb[2], 1f);
        }

        static void RemoveCollider(GameObject primitive)
        {
            Collider collider = primitive.GetComponent<Collider>();
            if (collider != null)
                Destroy(collider);
        }

        // Unlit colours come out in the images exactly as given, whatever the lighting;
        // the ROS side finds the patches by their colour.
        void Paint(GameObject target, Color color, bool lit)
        {
            Renderer targetRenderer = target.GetComponent<Renderer>();
            if (targetRenderer == null)
                return;

            Material material = null;
            if (!lit)
            {
                Shader unlit = UnlitShader();
                if (unlit != null)
                    material = new Material(unlit);
            }
            if (material == null)
                material = new Material(targetRenderer.sharedMaterial);

            if (material.HasProperty("_BaseColor"))
                material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color"))
                material.SetColor("_Color", color);
            if (material.HasProperty("_UnlitColor"))
                material.SetColor("_UnlitColor", color);
            targetRenderer.sharedMaterial = material;
        }

        Shader UnlitShader()
        {
            if (m_UnlitShaderSearched)
                return m_UnlitShader;
            m_UnlitShaderSearched = true;

            // The shader has to belong to the render pipeline the project uses.
            string pipeline = "";
            if (UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline != null)
                pipeline = UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.GetType().Name;

            string[] names;
            if (pipeline.Length == 0)
                names = new string[] { "Unlit/Color" };
            else if (pipeline.Contains("Universal"))
                names = new string[] { "Universal Render Pipeline/Unlit", "Unlit/Color" };
            else if (pipeline.Contains("HD"))
                names = new string[] { "HDRP/Unlit" };
            else
                names = new string[] { "Universal Render Pipeline/Unlit", "HDRP/Unlit", "Unlit/Color" };

            for (int i = 0; i < names.Length && m_UnlitShader == null; i++)
                m_UnlitShader = Shader.Find(names[i]);
            if (m_UnlitShader == null)
                Debug.LogWarning("InspectionFlight: no unlit shader found; patches and anchors " +
                                 "use the default material, so their colour depends on the light.");
            return m_UnlitShader;
        }

        // ------------------------------------------------------------------ frames

        Vector3 FrameOrigin()
        {
            return rosWorld != null ? rosWorld.position : Vector3.zero;
        }

        Quaternion FrameRotation()
        {
            return rosWorld != null ? rosWorld.rotation : Quaternion.identity;
        }

        // Camera position and rotation in the ROS hangar frame (Unity axes) for a drone pose.
        public static Vector3 CameraPosition(Vector3 dronePosition, float yawDeg)
        {
            return dronePosition + Quaternion.AngleAxis(yawDeg, Vector3.up) * k_Gimbal;
        }

        public static Quaternion CameraRotation(float yawDeg, float pitchDownDeg)
        {
            return Quaternion.AngleAxis(yawDeg, Vector3.up) *
                   Quaternion.AngleAxis(pitchDownDeg, Vector3.right);
        }

        void ApplyPose()
        {
            Vector3 origin = FrameOrigin();
            Quaternion frame = FrameRotation();
            drone.SetPositionAndRotation(origin + frame * m_Position,
                frame * Quaternion.AngleAxis(m_YawDeg, Vector3.up));
            if (m_CameraTransform != null)
                m_CameraTransform.SetPositionAndRotation(
                    origin + frame * CameraPosition(m_Position, m_YawDeg),
                    frame * CameraRotation(m_YawDeg, m_PitchDownDeg));
        }

        // ------------------------------------------------------------------ flight

        [ContextMenu("Start mission")]
        public void StartMission()
        {
            if (!Application.isPlaying || m_Running)
                return;
            m_Running = true;
            StartCoroutine(Fly());
        }

        IEnumerator Fly()
        {
            float scale = Mathf.Max(0.01f, speedScale);
            if (Mathf.Abs(scale - 1f) > 0.001f)
                Debug.LogWarning("InspectionFlight: speedScale is " + scale.ToString("0.##") +
                                 "; the flight times are not those of params.yaml.");

            m_Status = "starting";
            yield return new WaitForSeconds(startDelay);

            if (waitForRosConnection)
            {
                // The connector reports no error until its first attempt has started, so
                // the connection counts only once it has been up for half a second.
                float connectedFor = 0f;
                while (connectedFor < 0.5f)
                {
                    bool connected = m_Ros.HasConnectionThread && !m_Ros.HasConnectionError;
                    connectedFor = connected ? connectedFor + Time.deltaTime : 0f;
                    if (!connected)
                        m_Status = "waiting for ROS-TCP-Endpoint (Robotics > ROS Settings)";
                    yield return null;
                }
            }

            int count = InspectionData.Waypoints.GetLength(0);
            for (int i = 0; i < count; i++)
            {
                Vector3 target = new Vector3(InspectionData.Waypoints[i, 0],
                    InspectionData.Waypoints[i, 1], InspectionData.Waypoints[i, 2]);
                float yawDeg = InspectionData.Waypoints[i, 3];
                m_PitchDownDeg = InspectionData.Waypoints[i, 4];
                bool capture = InspectionData.Waypoints[i, 5] > 0.5f;

                m_Status = "waypoint " + (i + 1) + " of " + count + ", " + m_Images +
                           " of " + InspectionData.CaptureCount + " images";
                while (!StepTowards(target, yawDeg, Time.deltaTime * scale))
                    yield return null;

                if (capture)
                {
                    yield return new WaitForSeconds(InspectionData.HoldTime / scale);
                    Capture();
                    yield return new WaitForSeconds(afterCaptureTime / scale);
                }
            }

            // Land: straight down to the floor of the ROS hangar frame.
            m_Status = "landing";
            Vector3 ground = new Vector3(m_Position.x, 0f, m_Position.z);
            while (!StepTowards(ground, m_YawDeg, Time.deltaTime * scale))
                yield return null;
            m_Status = "landed, " + m_Images + " images sent";
            Debug.Log("InspectionFlight: " + m_Status + ".");
        }

        // One frame of motion: a straight line to the target within the horizontal and
        // vertical speed limits, turning at most MaxYawRateDeg per second. True on arrival.
        bool StepTowards(Vector3 target, float targetYawDeg, float dt)
        {
            Vector3 d = target - m_Position;
            float horizontal = Mathf.Sqrt(d.x * d.x + d.z * d.z);
            float timeLeft = Mathf.Max(horizontal / InspectionData.MaxSpeedHorizontal,
                                       Mathf.Abs(d.y) / InspectionData.MaxSpeedVertical);
            bool atTarget = timeLeft <= dt;
            m_Position = atTarget ? target : m_Position + d * (dt / timeLeft);

            float error = Mathf.DeltaAngle(m_YawDeg, targetYawDeg);
            float maxTurn = InspectionData.MaxYawRateDeg * dt;
            bool turned = Mathf.Abs(error) <= maxTurn;
            m_YawDeg = turned ? targetYawDeg : m_YawDeg + Mathf.Sign(error) * maxTurn;

            ApplyPose();
            return atTarget && turned;
        }

        void Update()
        {
            if (m_Ros == null)
                return;
            if (Time.time >= m_NextPoseTime)
            {
                // Counted from the last due time, so that the average rate is the one asked
                // for although a pose can only leave with a frame.
                float period = 1f / Mathf.Max(1f, posePublishRate);
                m_NextPoseTime = m_NextPoseTime + period > Time.time
                    ? m_NextPoseTime + period : Time.time + period;
                m_Ros.Publish(dronePoseTopic, PoseMessage(m_Position,
                    Quaternion.AngleAxis(m_YawDeg, Vector3.up), UnixTime(), frameId));
            }
            // Keep the picture on the screen up to date.
            if (showOverlay && m_Camera != null && Time.time >= m_NextPreviewTime)
            {
                m_NextPreviewTime = Time.time + 0.2f;
                m_Camera.Render();
            }
        }

        // ------------------------------------------------------------------ capture

        void Capture()
        {
            double stamp = UnixTime();

            // Render the camera now, with the drone where it is, and read the picture back.
            m_Camera.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = m_Target;
            m_Readback.ReadPixels(new Rect(0, 0, m_Target.width, m_Target.height), 0, 0, false);
            RenderTexture.active = previous;
            if (flipVertical)
                FlipRows(m_Readback);
            byte[] png = m_Readback.EncodeToPNG();

            Quaternion droneRotation = Quaternion.AngleAxis(m_YawDeg, Vector3.up);
            m_Ros.Publish(dronePoseTopic, PoseMessage(m_Position, droneRotation, stamp, frameId));
            m_Ros.Publish(cameraPoseTopic, PoseMessage(CameraPosition(m_Position, m_YawDeg),
                CameraRotation(m_YawDeg, m_PitchDownDeg), stamp, frameId));

            CompressedImageMsg image = new CompressedImageMsg();
            image.header.frame_id = "inspection_camera";
            SetStamp(image.header.stamp, stamp);
            image.format = "png";
            image.data = png;
            m_Ros.Publish(imageTopic, image);

            m_Images++;
            Debug.Log("InspectionFlight: image " + m_Images + " of " +
                      InspectionData.CaptureCount + " sent (" + png.Length / 1024 + " kB).");
        }

        static void FlipRows(Texture2D texture)
        {
            int width = texture.width;
            int height = texture.height;
            Color32[] pixels = texture.GetPixels32();
            for (int y = 0; y < height / 2; y++)
            {
                int top = (height - 1 - y) * width;
                int bottom = y * width;
                for (int x = 0; x < width; x++)
                {
                    Color32 swap = pixels[bottom + x];
                    pixels[bottom + x] = pixels[top + x];
                    pixels[top + x] = swap;
                }
            }
            texture.SetPixels32(pixels);
        }

        // ------------------------------------------------------------------ messages

        // A pose given in the ROS hangar frame with Unity axes, as a ROS message in ROS axes.
        public static PoseStampedMsg PoseMessage(Vector3 position, Quaternion rotation,
            double stamp, string frame)
        {
            PoseStampedMsg message = new PoseStampedMsg();
            message.header.frame_id = frame;
            SetStamp(message.header.stamp, stamp);
            message.pose.position = position.To<FLU>();

            // q and -q are the same rotation; send the one with w >= 0.
            Quaternion<FLU> q = rotation.To<FLU>();
            double sign = q.w < 0f ? -1.0 : 1.0;
            message.pose.orientation = new QuaternionMsg(sign * q.x, sign * q.y, sign * q.z,
                                                         sign * q.w);
            return message;
        }

        static void SetStamp(TimeMsg stamp, double unixSeconds)
        {
            double whole = System.Math.Floor(unixSeconds);
            double nanoseconds = System.Math.Floor((unixSeconds - whole) * 1e9);
#if ROS2
            stamp.sec = (int)whole;
#else
            stamp.sec = (uint)whole;
#endif
            stamp.nanosec = (uint)System.Math.Max(0.0, System.Math.Min(999999999.0, nanoseconds));
        }

        static readonly System.DateTime k_UnixEpoch =
            new System.DateTime(1970, 1, 1, 0, 0, 0, System.DateTimeKind.Utc);

        static double UnixTime()
        {
            return (System.DateTime.UtcNow - k_UnixEpoch).TotalSeconds;
        }

        // ------------------------------------------------------------------ screen

        void OnGUI()
        {
            if (!showOverlay)
                return;
            float top = Screen.height - 176f;
            GUI.Label(new Rect(12f, top, 900f, 24f), "Inspection flight: " + m_Status);
            if (m_Target != null)
                GUI.DrawTexture(new Rect(12f, top + 26f, 256f, 135f), m_Target);
        }
    }
}
