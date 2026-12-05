using System;
using System.Globalization;
using System.IO;
using Unity.MLAgents.Policies;
using UnityEngine;

// Measures how the horses in the scene run and quits. It only acts when the player is started with
//   -horseEval <seconds>     measure for this many simulated seconds
//   -horsePace <m/s>         ask every horse for this pace instead of the one set in the scene
//   -horseBaseline           use the open-loop trot instead of the trained model
//   -horseTrace <file.csv>   also write the side-view motion of one horse
public class HorseEvaluation : MonoBehaviour
{
    const string k_SecondsFlag = "-horseEval";
    const string k_PaceFlag = "-horsePace";
    const string k_BaselineFlag = "-horseBaseline";
    const string k_TraceFlag = "-horseTrace";
    const float k_TimeScale = 20f;
    // The standing start is left out so the numbers describe the gait itself.
    const float k_WarmUp = 5f;
    const float k_TraceSeconds = 2.5f;
    const float k_Gravity = 9.81f;

    HorseAgent[] m_Horses;
    StrideMeter m_Strides;
    StreamWriter m_Trace;
    float m_Seconds;
    float? m_Pace;
    bool m_Baseline;
    int m_Samples;
    float m_Work;
    float m_Footfall;
    float m_LaneError;
    float[] m_Travelled;
    float[] m_PitchSum;
    float[] m_PitchSquares;
    float[] m_HeightSum;
    float[] m_HeightSquares;

    void Awake()
    {
        var args = Environment.GetCommandLineArgs();
        var seconds = Argument(args, k_SecondsFlag);
        if (seconds == null)
        {
            enabled = false;
            return;
        }
        m_Seconds = float.Parse(seconds, CultureInfo.InvariantCulture);
        var pace = Argument(args, k_PaceFlag);
        if (pace != null) m_Pace = float.Parse(pace, CultureInfo.InvariantCulture);
        m_Baseline = Array.IndexOf(args, k_BaselineFlag) >= 0;
        var trace = Argument(args, k_TraceFlag);
        if (trace != null) m_Trace = OpenTrace(trace);
        Time.timeScale = k_TimeScale;
    }

    void Start()
    {
        m_Horses = FindObjectsByType<HorseAgent>(FindObjectsSortMode.None);
        m_Strides = new StrideMeter(m_Horses.Length);
        m_Travelled = new float[m_Horses.Length];
        m_PitchSum = new float[m_Horses.Length];
        m_PitchSquares = new float[m_Horses.Length];
        m_HeightSum = new float[m_Horses.Length];
        m_HeightSquares = new float[m_Horses.Length];
        for (var i = 0; i < m_Horses.Length; i++)
        {
            var horse = i;
            if (m_Pace.HasValue) m_Horses[i].Pace = m_Pace.Value;
            if (m_Baseline) m_Horses[i].GetComponent<BehaviorParameters>().BehaviorType = BehaviorType.HeuristicOnly;
            m_Horses[i].Body.HoofContactChanged += (leg, down) =>
            {
                if (Time.fixedTime >= k_WarmUp) m_Strides.Record(horse, leg, down, Time.fixedTime);
            };
        }
    }

    void FixedUpdate()
    {
        var time = Time.fixedTime;
        if (time < k_WarmUp) return;

        var step = Time.fixedDeltaTime;
        for (var i = 0; i < m_Horses.Length; i++)
        {
            var trunk = m_Horses[i].Body.Trunk.transform;
            var pitch = Mathf.Asin(Mathf.Clamp(trunk.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
            m_Travelled[i] += m_Horses[i].ForwardSpeed * step;
            m_Work += m_Horses[i].Body.JointPower() * step;
            m_Footfall += m_Horses[i].FootfallMatch;
            m_LaneError += Mathf.Abs(m_Horses[i].LaneError);
            m_PitchSum[i] += pitch;
            m_PitchSquares[i] += pitch * pitch;
            m_HeightSum[i] += trunk.position.y;
            m_HeightSquares[i] += trunk.position.y * trunk.position.y;
        }
        m_Samples++;

        if (m_Trace != null && time < k_WarmUp + k_TraceSeconds) WriteTrace(time, m_Horses[0].Body);
        if (time >= k_WarmUp + m_Seconds) Report();
    }

    void Report()
    {
        var horses = m_Horses.Length;
        var seconds = m_Samples * Time.fixedDeltaTime;
        var falls = 0;
        var pace = 0f;
        var distance = 0f;
        var offPace = 0f;
        var pitchSpread = 0f;
        var heightSpread = 0f;
        var mass = 0f;
        for (var i = 0; i < horses; i++)
        {
            falls += m_Horses[i].Falls;
            pace += m_Horses[i].Pace;
            distance += m_Travelled[i];
            offPace += Mathf.Abs(m_Travelled[i] / seconds - m_Horses[i].Pace) / m_Horses[i].Pace;
            mass += m_Horses[i].Body.Mass;
            pitchSpread += Spread(m_PitchSum[i], m_PitchSquares[i]);
            heightSpread += Spread(m_HeightSum[i], m_HeightSquares[i]);
        }
        var transportCost = distance > 1f ? m_Work / (mass / horses * k_Gravity * distance) : 0f;
        var horseSteps = horses * m_Samples;

        // "off" is how far a horse's average speed was from the asked pace, as a share of that pace.
        // "gait" is how well the hooves kept the gallop's timing: 1 is exact, 0.5 is no better than chance.
        // "lane" is the average distance in metres from the centre line of the lane.
        Debug.Log(FormattableString.Invariant(
            $"[Horse] eval mode={(m_Baseline ? "baseline" : "model")} horses={horses} seconds={m_Seconds:F0} step={Time.fixedDeltaTime:F3} pace={pace / horses:F1} speed={distance / (horses * seconds):F2} off={offPace / horses:F3} falls={falls} stride={m_Strides.StridesPerSecond:F2} duty={Legs(m_Strides.DutyFactor)} phase={Legs(m_Strides.Phase)} gait={m_Footfall / horseSteps:F2} lane={m_LaneError / horseSteps:F2} pitch={pitchSpread / horses:F1} bounce={heightSpread / horses:F3} cot={transportCost:F2}"));

        m_Trace?.Dispose();
        enabled = false;
        Application.Quit();
    }

    float Spread(float sum, float squares)
    {
        var mean = sum / m_Samples;
        return Mathf.Sqrt(Mathf.Max(0f, squares / m_Samples - mean * mean));
    }

    static string Argument(string[] args, string flag)
    {
        var at = Array.IndexOf(args, flag);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    static string Legs(Func<Leg, float> value)
    {
        return FormattableString.Invariant(
            $"{value(Leg.LeftFore):F2},{value(Leg.RightFore):F2},{value(Leg.LeftHind):F2},{value(Leg.RightHind):F2}");
    }

    static StreamWriter OpenTrace(string path)
    {
        var trace = new StreamWriter(path);
        trace.Write("t,trunk_z,trunk_y,pitch");
        foreach (var leg in new[] { "lf", "rf", "lh", "rh" })
        {
            trace.Write($",{leg}_hip_z,{leg}_hip_y,{leg}_knee_z,{leg}_knee_y,{leg}_hoof_z,{leg}_hoof_y,{leg}_down");
        }
        trace.WriteLine();
        return trace;
    }

    void WriteTrace(float time, HorseBody body)
    {
        var trunk = body.Trunk.transform;
        var pitch = Mathf.Asin(Mathf.Clamp(trunk.forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        m_Trace.Write(FormattableString.Invariant($"{time:F3},{trunk.position.z:F4},{trunk.position.y:F4},{pitch:F2}"));
        for (var i = 0; i < HorseBody.LegCount; i++)
        {
            var leg = (Leg)i;
            var hip = body.HipPosition(leg);
            var knee = body.KneePosition(leg);
            var hoof = body.HoofPosition(leg);
            m_Trace.Write(FormattableString.Invariant(
                $",{hip.z:F4},{hip.y:F4},{knee.z:F4},{knee.y:F4},{hoof.z:F4},{hoof.y:F4},{(body.IsHoofDown(leg) ? 1 : 0)}"));
        }
        m_Trace.WriteLine();
    }
}
