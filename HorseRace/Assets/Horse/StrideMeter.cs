using UnityEngine;

// Pools footfall timing over several horses: stride rate, the share of a stride each hoof
// spends on the ground, and when each hoof lands within the left hind's stride.
public class StrideMeter
{
    const Leg k_Reference = Leg.LeftHind;

    readonly float[,] m_Touchdown;
    readonly float[] m_ReferenceStride;
    readonly float[] m_StanceSeconds = new float[HorseBody.LegCount];
    readonly float[] m_StrideSeconds = new float[HorseBody.LegCount];
    readonly int[] m_Stances = new int[HorseBody.LegCount];
    readonly int[] m_Strides = new int[HorseBody.LegCount];
    readonly Vector2[] m_Phase = new Vector2[HorseBody.LegCount];

    public StrideMeter(int horses)
    {
        m_Touchdown = new float[horses, HorseBody.LegCount];
        m_ReferenceStride = new float[horses];
        for (var horse = 0; horse < horses; horse++)
        {
            m_ReferenceStride[horse] = float.NaN;
            for (var leg = 0; leg < HorseBody.LegCount; leg++)
            {
                m_Touchdown[horse, leg] = float.NaN;
            }
        }
    }

    public void Record(int horse, Leg leg, bool down, float time)
    {
        var i = (int)leg;
        var touchdown = m_Touchdown[horse, i];
        if (!down)
        {
            if (float.IsNaN(touchdown)) return;
            m_StanceSeconds[i] += time - touchdown;
            m_Stances[i]++;
            return;
        }

        if (!float.IsNaN(touchdown))
        {
            m_StrideSeconds[i] += time - touchdown;
            m_Strides[i]++;
            if (leg == k_Reference) m_ReferenceStride[horse] = time - touchdown;
        }
        m_Touchdown[horse, i] = time;

        var reference = m_Touchdown[horse, (int)k_Reference];
        if (float.IsNaN(reference) || float.IsNaN(m_ReferenceStride[horse])) return;
        var angle = 2f * Mathf.PI * (time - reference) / m_ReferenceStride[horse];
        m_Phase[i] += new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
    }

    public float StridesPerSecond
    {
        get
        {
            var i = (int)k_Reference;
            return m_Strides[i] == 0 ? 0f : m_Strides[i] / m_StrideSeconds[i];
        }
    }

    public float DutyFactor(Leg leg)
    {
        var i = (int)leg;
        if (m_Stances[i] == 0 || m_Strides[i] == 0) return 0f;
        return (m_StanceSeconds[i] / m_Stances[i]) / (m_StrideSeconds[i] / m_Strides[i]);
    }

    // 0 to 1: how far into the left hind's stride this hoof lands.
    public float Phase(Leg leg)
    {
        var sum = m_Phase[(int)leg];
        if (sum == Vector2.zero) return 0f;
        return Mathf.Repeat(Mathf.Atan2(sum.y, sum.x) / (2f * Mathf.PI), 1f);
    }
}
