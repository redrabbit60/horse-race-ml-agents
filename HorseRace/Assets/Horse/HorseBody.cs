using System;
using UnityEngine;

public enum Leg
{
    LeftFore,
    RightFore,
    LeftHind,
    RightHind,
}

public class HorseBody : MonoBehaviour
{
    public const int LegCount = 4;
    public const int JointCount = 2 * LegCount;
    public const int Layer = 6;

    const float k_ContactSlack = 0.02f;
    const float k_FallenHeight = 0.6f;
    const float k_FallenUpright = 0.5f;

    [SerializeField] ArticulationBody m_Trunk;
    [SerializeField] ArticulationBody[] m_Joints;
    [SerializeField] Transform[] m_Hooves;
    [SerializeField] float m_HoofRadius;
    [SerializeField] float[] m_RestAngles;
    [SerializeField] float[] m_ActionRanges;
    [SerializeField] float m_StandingHeight;

    readonly bool[] m_HoofDown = new bool[LegCount];
    readonly float[] m_LowerLimits = new float[JointCount];
    readonly float[] m_UpperLimits = new float[JointCount];

    public event Action<Leg, bool> HoofContactChanged;

    public ArticulationBody Trunk => m_Trunk;
    public float StandingHeight => m_StandingHeight;
    public float Mass { get; private set; }

    public bool HasFallen =>
        m_Trunk.transform.position.y < k_FallenHeight * m_StandingHeight
        || m_Trunk.transform.up.y < k_FallenUpright;

    // Joints come as hip then knee for each leg, in Leg order. Angles are in degrees.
    // A negative action range makes a positive action fold that joint the other way,
    // so "positive knee action" means flexing for fore and hind legs alike.
    public void Assemble(ArticulationBody trunk, ArticulationBody[] joints, Transform[] hooves, float hoofRadius,
        float[] restAngles, float[] actionRanges, float standingHeight)
    {
        m_Trunk = trunk;
        m_Joints = joints;
        m_Hooves = hooves;
        m_HoofRadius = hoofRadius;
        m_RestAngles = restAngles;
        m_ActionRanges = actionRanges;
        m_StandingHeight = standingHeight;
    }

    public void ResetTo(Vector3 groundPoint, Quaternion heading)
    {
        m_Trunk.TeleportRoot(groundPoint + Vector3.up * m_StandingHeight, heading);
        m_Trunk.linearVelocity = Vector3.zero;
        m_Trunk.angularVelocity = Vector3.zero;
        for (var i = 0; i < JointCount; i++)
        {
            var joint = m_Joints[i];
            joint.jointPosition = new ArticulationReducedSpace(m_RestAngles[i] * Mathf.Deg2Rad);
            joint.jointVelocity = new ArticulationReducedSpace(0f);
            joint.jointForce = new ArticulationReducedSpace(0f);
            joint.SetDriveTarget(ArticulationDriveAxis.X, m_RestAngles[i]);
        }
    }

    public void SetJointTargets(float[] actions)
    {
        for (var i = 0; i < JointCount; i++)
        {
            var target = m_RestAngles[i] + actions[i] * m_ActionRanges[i];
            m_Joints[i].SetDriveTarget(ArticulationDriveAxis.X,
                Mathf.Clamp(target, m_LowerLimits[i], m_UpperLimits[i]));
        }
    }

    // -1 at the lower joint limit, +1 at the upper one.
    public float JointAngle(int joint)
    {
        var degrees = m_Joints[joint].jointPosition[0] * Mathf.Rad2Deg;
        return 2f * Mathf.InverseLerp(m_LowerLimits[joint], m_UpperLimits[joint], degrees) - 1f;
    }

    public float JointSpeed(int joint) => m_Joints[joint].jointVelocity[0];

    public float JointPower()
    {
        var power = 0f;
        foreach (var joint in m_Joints)
        {
            power += Mathf.Abs(joint.driveForce[0] * joint.jointVelocity[0]);
        }
        return power;
    }

    public bool IsHoofDown(Leg leg) => m_HoofDown[(int)leg];
    public Vector3 HipPosition(Leg leg) => m_Joints[2 * (int)leg].transform.position;
    public Vector3 KneePosition(Leg leg) => m_Joints[2 * (int)leg + 1].transform.position;
    public Vector3 HoofPosition(Leg leg) => m_Hooves[(int)leg].position;

    void Awake()
    {
        // Horses share one track but learn as if alone, so they pass through each other.
        // The same switch keeps a horse's own legs from catching on one another.
        Physics.IgnoreLayerCollision(Layer, Layer, true);
        Mass = m_Trunk.mass;
        for (var i = 0; i < JointCount; i++)
        {
            var drive = m_Joints[i].xDrive;
            m_LowerLimits[i] = drive.lowerLimit;
            m_UpperLimits[i] = drive.upperLimit;
            Mass += m_Joints[i].mass;
        }
    }

    void FixedUpdate()
    {
        for (var leg = 0; leg < LegCount; leg++)
        {
            // The track is flat at height zero, so hoof height alone tells contact.
            var down = m_Hooves[leg].position.y - m_HoofRadius < k_ContactSlack;
            if (down == m_HoofDown[leg]) continue;
            m_HoofDown[leg] = down;
            HoofContactChanged?.Invoke((Leg)leg, down);
        }
    }
}
