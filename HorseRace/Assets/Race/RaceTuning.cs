using System;
using System.IO;
using UnityEngine;

// Every number the race rules use. A tuning file only needs the keys it changes.
// Per-style keys hold one value for each RunningStyle, in enum order.
[Serializable]
public sealed class RaceTuning
{
    public float abilityGain = 0.03f;
    public float conditionStep = 0.01f;
    public float weightPerKg = 0.0015f;
    public float weightRefKg = 55f;
    public float shortPenalty = 0.04f;
    public float formSd = 0.005f;
    public float cruiseBase = 9f;
    public float longPenalty = 0.8f;
    public float longFloor = 0.3f;
    public float reserveBase = 60f;
    public float reserveAbilityGain = 0.2f;

    public float reactionMin = 0.1f;
    public float reactionMax = 0.4f;
    public float lateStartChance = 0.03f;
    public float lateStartMin = 0.8f;
    public float lateStartMax = 1.6f;
    public float lateStartReaction = 0.6f;
    public float[] gapMin = { 0f, 2f, 8f, 16f };
    public float[] gapMax = { 0f, 7f, 15f, 26f };
    public float[] kickDistance = { 400f, 420f, 440f, 460f };
    public float kickJitter = 30f;
    public float kickShare = 0.5f;

    public float speedSmoothing = 0.3f;
    public float pressureRange = 6f;
    public int pressureRank = 3;
    public float pressureFrom = 0.6f;
    public float shelterSaving = 0.1f;
    public float shelterNear = 2f;
    public float shelterFar = 10f;
    public float recovery = 0.1f;
    public float breakDistance = 200f;
    public int contestRank = 3;
    public float contestEnter = 1.5f;
    public float contestExit = 4f;
    public float contestDistance = 400f;

    public float[] breakDelta = { 0.06f, 0.03f, 0f, -0.02f };
    public float contestDelta = 0.11f;
    public float[] minDelta = { -0.02f, -0.03f, -0.04f, -0.05f };
    public float[] capDelta = { 0f, 0.02f, 0.01f, 0f };
    public float gapGain = 0.15f;
    public float chaseSpend = 0.3f;
    public float chaseRange = 8f;
    public float defendRange = 4f;
    public float coolSpeed = 4f;
    public float capFull = 0.3f;
    public float bioSd = 0.004f;
    public float bioTau = 6f;
    public float flatOut = 10.5f;

    public float[] calibrationPace = { 3f, 5f, 7f, 8f, 9f, 10f, 11f, 12f };
    public float[] calibrationSpeed = { 2.78f, 4.82f, 7.79f, 8.99f, 9.68f, 10.18f, 10.54f, 10.77f };
    public float trimGain = 0.4f;
    public float trimLimit = 1.5f;
    public float trimBand = 1f;
    public float askMin = 2f;
    public float askMax = 11f;
    public float gateAsk = 2f;

    public static RaceTuning Load(string path)
    {
        var tuning = new RaceTuning();
        if (path != null) JsonUtility.FromJsonOverwrite(File.ReadAllText(path), tuning);
        tuning.Check();
        return tuning;
    }

    void Check()
    {
        CheckStyles(nameof(gapMin), gapMin);
        CheckStyles(nameof(gapMax), gapMax);
        CheckStyles(nameof(kickDistance), kickDistance);
        CheckStyles(nameof(breakDelta), breakDelta);
        CheckStyles(nameof(minDelta), minDelta);
        CheckStyles(nameof(capDelta), capDelta);
        CheckTable(nameof(calibrationPace), calibrationPace);
        CheckTable(nameof(calibrationSpeed), calibrationSpeed);
        if (calibrationPace.Length != calibrationSpeed.Length)
        {
            throw new FormatException($"{nameof(calibrationSpeed)} must have as many entries as {nameof(calibrationPace)}");
        }
    }

    static void CheckStyles(string key, float[] values)
    {
        var styles = Enum.GetValues(typeof(RunningStyle)).Length;
        if (values == null || values.Length != styles) throw new FormatException($"{key} needs exactly {styles} entries");
    }

    static void CheckTable(string key, float[] values)
    {
        if (values == null || values.Length < 2) throw new FormatException($"{key} needs at least 2 entries");
        for (var i = 1; i < values.Length; i++)
        {
            if (values[i] <= values[i - 1]) throw new FormatException($"{key} must be strictly increasing");
        }
    }
}
