using RosMessageTypes.Geometry;
using Unity.Robotics.ROSTCPConnector;
using Unity.Robotics.ROSTCPConnector.ROSGeometry;
using UnityEngine;

public class DronePosePublisher : MonoBehaviour
{
    [Header("Orbit")]
    public Transform aircraft;
    [Min(0f)] public float radius = 20f;
    public float altitude = 4f;
    [Tooltip("Degrees per second")] public float angularSpeed = 10f;
    [Tooltip("Rotate the drone so its forward camera looks at the aircraft; otherwise it faces the direction of travel.")]
    public bool faceAircraft = true;

    [Header("ROS")]
    public string topicName = "/drone_pose";
    [Min(0.1f)] public float publishRateHz = 10f;

    ROSConnection ros;
    float angleDeg;
    float publishTimer;

    void Start()
    {
        ros = ROSConnection.GetOrCreateInstance();
        ros.RegisterPublisher<PoseMsg>(topicName);
    }

    void Update()
    {
        UpdateOrbit();

        float period = 1f / publishRateHz;
        publishTimer += Time.deltaTime;
        if (publishTimer >= period)
        {
            publishTimer = publishTimer >= 2f * period ? 0f : publishTimer - period;
            ros.Publish(topicName, new PoseMsg(transform.position.To<FLU>(), transform.rotation.To<FLU>()));
        }
    }

    void UpdateOrbit()
    {
        Vector3 center = aircraft != null ? aircraft.position : Vector3.zero;
        angleDeg = (angleDeg + angularSpeed * Time.deltaTime) % 360f;
        float rad = angleDeg * Mathf.Deg2Rad;

        transform.position = new Vector3(
            center.x + radius * Mathf.Cos(rad),
            center.y + altitude,
            center.z + radius * Mathf.Sin(rad));

        Vector3 look = faceAircraft
            ? new Vector3(center.x - transform.position.x, 0f, center.z - transform.position.z)
            : new Vector3(-Mathf.Sin(rad), 0f, Mathf.Cos(rad)) * Mathf.Sign(angularSpeed);
        if (look.sqrMagnitude > 1e-6f)
            transform.rotation = Quaternion.LookRotation(look, Vector3.up);
    }
}
