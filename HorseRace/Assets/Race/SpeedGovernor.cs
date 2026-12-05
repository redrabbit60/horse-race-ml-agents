using UnityEngine;

// Turns a target speed into the pace to ask the horse for. The measured pace to speed table gives the first guess
// and an integral trim removes what is left.
public sealed class SpeedGovernor
{
    readonly RaceTuning m_Tuning;
    float m_Trim;

    public SpeedGovernor(RaceTuning tuning)
    {
        m_Tuning = tuning;
    }

    public float Pace(RunnerState state, float target, float speed, float step)
    {
        if (state == RunnerState.Gate) return m_Tuning.gateAsk;
        if (state == RunnerState.Down) return m_Tuning.askMin;

        var table = m_Tuning.calibrationSpeed;
        var ask = AskFor(target);
        // Far from the target, as when leaving the gate or starting the kick, the trim would wind up to its limit and
        // keep asking for more than the table's guess for seconds after the horse got there.
        var near = Mathf.Abs(target - speed) <= m_Tuning.trimBand;
        var trim = Mathf.Clamp(m_Trim + m_Tuning.trimGain * (target - speed) * step, -m_Tuning.trimLimit, m_Tuning.trimLimit);
        var pace = ask + trim;
        var clamped = target < table[0] || target > table[table.Length - 1]
            || pace < m_Tuning.askMin || pace > m_Tuning.askMax;
        if (near && !clamped) m_Trim = trim;
        return Mathf.Clamp(ask + m_Trim, m_Tuning.askMin, m_Tuning.askMax);
    }

    // The pace that gave this speed in the measurements, between the nearest two rows.
    float AskFor(float speed)
    {
        var paces = m_Tuning.calibrationPace;
        var speeds = m_Tuning.calibrationSpeed;
        if (speed <= speeds[0]) return paces[0];
        for (var i = 1; i < speeds.Length; i++)
        {
            if (speed > speeds[i]) continue;
            return Mathf.Lerp(paces[i - 1], paces[i], (speed - speeds[i - 1]) / (speeds[i] - speeds[i - 1]));
        }
        return paces[paces.Length - 1];
    }
}
