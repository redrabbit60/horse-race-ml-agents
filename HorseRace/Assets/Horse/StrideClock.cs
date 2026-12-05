using UnityEngine;

// When each hoof of a galloping horse should be on the ground, worked out from how fast the horse moves.
// A hoof stays down while the body passes a fixed distance over it, and swings forward in a fixed time.
// So a faster horse has a shorter stance, a slightly quicker stride, and more of each stride in the air.
public class StrideClock
{
    // A Thoroughbred's stance distance and swing time, about 1.25 m and 0.35 s, scaled to this horse's 1 m legs.
    const float k_StanceDistance = 0.85f;
    const float k_SwingSeconds = 0.29f;
    const float k_ShortestStance = 0.06f;
    const float k_LongestStance = 0.35f;
    // The timing follows the speed averaged over about this long, not the speed within one stride.
    const float k_SpeedLag = 0.5f;

    // The fraction of the stride at which each hoof lands, in Leg order. A transverse gallop:
    // left hind, right hind, left fore, right fore, and then the horse is in the air.
    static readonly float[] k_Landing = { 0.40f, 0.60f, 0.00f, 0.15f };

    float m_Speed;
    float m_Phase;

    // The fraction of the stride each hoof spends on the ground.
    public float Duty { get; private set; }

    public void Restart(float phase)
    {
        m_Speed = 0f;
        m_Phase = phase;
        Advance(0f, 0f);
    }

    public void Advance(float speed, float seconds)
    {
        m_Speed += (speed - m_Speed) * Mathf.Min(1f, seconds / k_SpeedLag);
        var stance = Mathf.Clamp(k_StanceDistance / Mathf.Max(m_Speed, 0.01f), k_ShortestStance, k_LongestStance);
        var stride = stance + k_SwingSeconds;
        Duty = stance / stride;
        m_Phase = Mathf.Repeat(m_Phase + seconds / stride, 1f);
    }

    // 0 when the hoof is due to land, rising to 1 just before it is due to land again.
    public float LegPhase(Leg leg) => Mathf.Repeat(m_Phase - k_Landing[(int)leg], 1f);

    public bool ShouldBeDown(Leg leg) => LegPhase(leg) < Duty;
}
