using System;
using UnityEngine;

// Side view from the stand. It looks at the point between the leader and the middle of the field.
public class RaceCamera : MonoBehaviour
{
    const float k_Height = 25f;
    const float k_BeyondOuterLane = 45f;
    const float k_LaneWidth = 3f;
    const float k_SmoothSeconds = 0.6f;
    const float k_FieldOfView = 35f;
    // Looks this far behind the field so it sits left of the board on the right.
    const float k_BehindShift = 10f;

    RaceDirector m_Director;
    float m_Z;
    float m_Velocity;
    bool m_Placed;

    void Start()
    {
        if (Application.isBatchMode)
        {
            enabled = false;
            return;
        }
        m_Director = FindFirstObjectByType<RaceDirector>();
        GetComponent<Camera>().fieldOfView = k_FieldOfView;
    }

    void LateUpdate()
    {
        var runners = m_Director != null ? m_Director.Runners : null;
        if (runners == null) return;

        var alive = new float[runners.Length];
        var count = 0;
        foreach (var runner in runners)
        {
            if (runner.State != RunnerState.Down) alive[count++] = runner.Progress;
        }
        if (count == 0) return;
        Array.Sort(alive, 0, count);
        var focus = (alive[count - 1] + alive[count / 2]) / 2f - k_BehindShift;
        m_Z = m_Placed ? Mathf.SmoothDamp(m_Z, focus, ref m_Velocity, k_SmoothSeconds) : focus;
        m_Placed = true;

        var outerLane = (runners.Length - 1) / 2f * k_LaneWidth;
        transform.position = new Vector3(outerLane + k_BeyondOuterLane, k_Height, m_Z);
        transform.LookAt(new Vector3(0f, 0f, m_Z));
    }
}
