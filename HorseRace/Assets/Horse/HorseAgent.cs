using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

[RequireComponent(typeof(HorseBody))]
public class HorseAgent : Agent
{
    public const int ObservationSize = 16 + 3 * HorseBody.JointCount + 3 * HorseBody.LegCount;

    const string k_PaceParameter = "pace";
    const string k_GaitWeightParameter = "gait_weight";

    // In metres of progress, the unit of the reward.
    const float k_FallPenalty = 5f;
    // The share of the reward that depends on the hooves keeping the gallop's timing.
    const float k_GaitWeight = 0.8f;
    // While training, a new pace is drawn this often, so the horse also learns to change speed mid-run.
    const float k_PaceHoldSeconds = 7f;
    // Metres off the centre line of the lane at which the reward has halved.
    const float k_LaneSlack = 1f;
    // Trunk pitch and roll rates near this size start to cost reward.
    const float k_CalmSpin = 4f;
    const float k_SpeedScale = 10f;
    const float k_SpinScale = 5f;
    const float k_JointSpeedScale = 10f;
    const float k_LaneScale = 2f;
    const float k_TrotFrequency = 1.5f;
    const float k_TrotSwing = 0.3f;
    const float k_TrotLift = 0.45f;

    [SerializeField] float m_Pace = 6f;
    [SerializeField] bool m_Racing;

    readonly float[] m_Actions = new float[HorseBody.JointCount];
    readonly StrideClock m_Stride = new StrideClock();
    HorseBody m_Body;
    Vector3 m_Start;
    Quaternion m_Heading;
    Vector3 m_TrackForward;
    Vector3 m_TrackRight;
    int m_PaceHoldSteps;
    float m_GaitWeight;

    public HorseBody Body => m_Body;
    public int Falls { get; private set; }
    public bool Down { get; private set; }
    public float ForwardSpeed => Vector3.Dot(m_Body.Trunk.linearVelocity, m_TrackForward);

    // In a race a fallen horse stays where it fell instead of starting over at its gate.
    public bool Racing
    {
        get => m_Racing;
        set => m_Racing = value;
    }

    // Metres per second the horse is asked to run at. Asking for more than it can do means flat out.
    public float Pace
    {
        get => m_Pace;
        set => m_Pace = value;
    }

    // Metres the horse is to the right of the centre line of its lane.
    public float LaneError => Vector3.Dot(m_Body.Trunk.transform.position - m_Start, m_TrackRight);

    // How well the hooves keep the gallop's timing right now. Over a stride it averages to 1 when every hoof
    // is down exactly while it should be, and to one half when contact has nothing to do with the clock.
    // Time due on the ground and time due in the air count equally, however short the stance is, so
    // a horse cannot score well just by keeping its hooves up.
    public float FootfallMatch
    {
        get
        {
            var duty = m_Stride.Duty;
            var score = 0f;
            for (var i = 0; i < HorseBody.LegCount; i++)
            {
                var leg = (Leg)i;
                var down = m_Body.IsHoofDown(leg);
                if (m_Stride.ShouldBeDown(leg))
                {
                    if (down) score += 0.5f / duty;
                }
                else if (!down)
                {
                    score += 0.5f / (1f - duty);
                }
            }
            return score / HorseBody.LegCount;
        }
    }

    public override void Initialize()
    {
        m_Body = GetComponent<HorseBody>();
        m_Start = new Vector3(transform.position.x, 0f, transform.position.z);
        m_Heading = transform.rotation;
        m_TrackForward = m_Heading * Vector3.forward;
        m_TrackRight = m_Heading * Vector3.right;
        m_PaceHoldSteps = Mathf.RoundToInt(k_PaceHoldSeconds / Time.fixedDeltaTime);
    }

    public override void OnEpisodeBegin()
    {
        m_Body.ResetTo(m_Start, m_Heading);
        System.Array.Clear(m_Actions, 0, m_Actions.Length);
        // A different starting point in the stride each time keeps the horse from learning the clock by heart.
        m_Stride.Restart(Random.value);
        m_GaitWeight = Academy.Instance.EnvironmentParameters.GetWithDefault(k_GaitWeightParameter, k_GaitWeight);
        DrawPace();
    }

    public override void CollectObservations(VectorSensor sensor)
    {
        var trunk = m_Body.Trunk;
        var frame = trunk.transform;
        sensor.AddObservation(frame.InverseTransformDirection(Vector3.up));
        sensor.AddObservation(frame.InverseTransformDirection(m_TrackForward));
        sensor.AddObservation(frame.InverseTransformDirection(trunk.linearVelocity) / k_SpeedScale);
        sensor.AddObservation(frame.InverseTransformDirection(trunk.angularVelocity) / k_SpinScale);
        sensor.AddObservation(frame.position.y / m_Body.StandingHeight);
        sensor.AddObservation(LaneError / k_LaneScale);
        sensor.AddObservation(m_Pace / k_SpeedScale);
        sensor.AddObservation(m_Stride.Duty);
        for (var i = 0; i < HorseBody.JointCount; i++)
        {
            sensor.AddObservation(m_Body.JointAngle(i));
            sensor.AddObservation(m_Body.JointSpeed(i) / k_JointSpeedScale);
        }
        sensor.AddObservation(m_Actions);
        for (var i = 0; i < HorseBody.LegCount; i++)
        {
            var leg = (Leg)i;
            var angle = 2f * Mathf.PI * m_Stride.LegPhase(leg);
            sensor.AddObservation(m_Body.IsHoofDown(leg));
            sensor.AddObservation(Mathf.Sin(angle));
            sensor.AddObservation(Mathf.Cos(angle));
        }
    }

    public override void OnActionReceived(ActionBuffers actions)
    {
        var requested = actions.ContinuousActions;
        for (var i = 0; i < HorseBody.JointCount; i++)
        {
            m_Actions[i] = Mathf.Clamp(requested[i], -1f, 1f);
        }
        m_Body.SetJointTargets(m_Actions);
        m_Stride.Advance(ForwardSpeed, Time.fixedDeltaTime);
        if (StepCount % m_PaceHoldSteps == 0) DrawPace();

        if (m_Body.HasFallen)
        {
            if (m_Racing)
            {
                if (!Down)
                {
                    Down = true;
                    Falls++;
                }
                return;
            }
            Falls++;
            SetReward(-k_FallPenalty);
            EndEpisode();
            return;
        }
        AddReward(PacedProgress());
    }

    // Open-loop trot. It is what a horse does with no trained model, and the baseline a model has to beat.
    public override void Heuristic(in ActionBuffers actionsOut)
    {
        var actions = actionsOut.ContinuousActions;
        var cycle = Time.fixedTime * k_TrotFrequency;
        for (var leg = 0; leg < HorseBody.LegCount; leg++)
        {
            var diagonal = leg == (int)Leg.LeftFore || leg == (int)Leg.RightHind;
            var phase = 2f * Mathf.PI * (cycle + (diagonal ? 0f : 0.5f));
            actions[2 * leg] = -k_TrotSwing * Mathf.Cos(phase);
            actions[2 * leg + 1] = k_TrotLift * Mathf.Max(0f, -Mathf.Sin(phase));
        }
    }

    // A trainer that randomises the pace hands out a new one here. With no trainer the pace stays as it was set.
    void DrawPace()
    {
        m_Pace = Academy.Instance.EnvironmentParameters.GetWithDefault(k_PaceParameter, m_Pace);
    }

    // Metres advanced along the track this physics step, for a horse no faster than asked. Metres gained by
    // running faster than asked are taken off twice, so the asked pace is the speed that earns the most.
    // Progress counts in metres and not as a share of the pace. As a share, the first slow steps towards
    // a fast pace are worth almost nothing, and the horse learns to stand still instead.
    // The result shrinks when the trunk tilts, turns away from the track, pitches and rolls fast or leaves
    // its lane, and when the hooves miss the gallop's timing. A loss counts in full, so no posture makes
    // it cheaper.
    float PacedProgress()
    {
        var progress = (m_Pace - Mathf.Abs(ForwardSpeed - m_Pace)) * Time.fixedDeltaTime;
        if (progress <= 0f) return progress;

        var trunk = m_Body.Trunk;
        var upright = Mathf.Clamp01(trunk.transform.up.y);
        var straight = Mathf.Clamp01(Vector3.Dot(trunk.transform.forward, m_TrackForward));
        var spin = trunk.transform.InverseTransformDirection(trunk.angularVelocity);
        var calm = Mathf.Exp(-(spin.x * spin.x + spin.z * spin.z) / (2f * k_CalmSpin * k_CalmSpin));
        var lane = LaneError;
        // This falls off slowly, so a horse far from its lane still earns more for coming back.
        var inLane = 1f / (1f + lane * lane / (k_LaneSlack * k_LaneSlack));
        var footfall = Mathf.Lerp(1f, FootfallMatch, m_GaitWeight);
        return progress * upright * upright * straight * calm * inLane * footfall;
    }
}
