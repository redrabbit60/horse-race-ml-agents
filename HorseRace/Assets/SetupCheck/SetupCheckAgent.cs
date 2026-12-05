using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Sensors;
using UnityEngine;

public class SetupCheckAgent : Agent
{
    const float k_StepSize = 0.1f;
    const float k_SuccessRadius = 0.05f;
    const int k_EvaluationEpisodes = 400;

    static int s_EvaluatedEpisodes;
    static int s_Successes;

    float m_Position;
    float m_Target;
    bool m_EpisodeStarted;
    bool m_Succeeded;

    public override void OnEpisodeBegin()
    {
        if (m_EpisodeStarted && !Academy.Instance.IsCommunicatorOn)
        {
            RecordEvaluation(m_Succeeded);
        }
        m_EpisodeStarted = true;
        m_Succeeded = false;
        m_Position = Random.Range(-1f, 1f);
        m_Target = Random.Range(-1f, 1f);
    }

    public override void CollectObservations(VectorSensor sensor)
    {
        sensor.AddObservation(m_Position);
        sensor.AddObservation(m_Target);
    }

    public override void OnActionReceived(ActionBuffers actions)
    {
        var move = Mathf.Clamp(actions.ContinuousActions[0], -1f, 1f) * k_StepSize;
        m_Position = Mathf.Clamp(m_Position + move, -1f, 1f);
        if (Mathf.Abs(m_Target - m_Position) < k_SuccessRadius)
        {
            m_Succeeded = true;
            SetReward(1f);
            EndEpisode();
            return;
        }
        AddReward(-0.01f);
    }

    static void RecordEvaluation(bool succeeded)
    {
        s_EvaluatedEpisodes++;
        if (succeeded) s_Successes++;
        if (s_EvaluatedEpisodes == k_EvaluationEpisodes)
        {
            Debug.Log($"[SetupCheck] inference success {s_Successes}/{s_EvaluatedEpisodes}");
            Application.Quit();
        }
    }
}
