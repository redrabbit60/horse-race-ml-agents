using System;
using UnityEngine;

public enum RunnerState
{
    Gate,
    Break,
    Cruise,
    Contest,
    Kick,
    Finished,
    Down,
}

// What every horse sees of the field in one physics step. It is built once, before any horse decides,
// so the order in which horses decide does not matter.
public sealed class FieldView
{
    public readonly int Count;
    public readonly Runner[] Runners;
    public readonly float[] Progress;
    public readonly float[] Speed;
    public readonly float[] GapAhead;
    public readonly float[] GapToLeader;
    public readonly int[] Rank;
    public readonly bool[] Active;
    public readonly bool[] ChallengerBehind;
    public readonly RunnerState[] State;
    public readonly RunningStyle[] Style;
    // Indices of the active horses, the one furthest on first.
    public readonly int[] Order;
    public int ActiveCount;
    public float LeaderSpeed;

    public FieldView(Runner[] runners)
    {
        var count = runners.Length;
        Runners = runners;
        Count = count;
        Progress = new float[count];
        Speed = new float[count];
        GapAhead = new float[count];
        GapToLeader = new float[count];
        Rank = new int[count];
        Active = new bool[count];
        ChallengerBehind = new bool[count];
        State = new RunnerState[count];
        Style = new RunningStyle[count];
        Order = new int[count];
    }

    public void Update(RaceTuning tuning)
    {
        ActiveCount = 0;
        for (var i = 0; i < Count; i++)
        {
            var runner = Runners[i];
            Progress[i] = runner.Progress;
            Speed[i] = runner.Speed;
            State[i] = runner.State;
            Style[i] = runner.Entry.Style;
            Active[i] = runner.State != RunnerState.Down && runner.State != RunnerState.Finished;
            Rank[i] = 0;
            ChallengerBehind[i] = false;
            if (!Active[i]) continue;

            var at = ActiveCount++;
            while (at > 0 && Ahead(i, Order[at - 1]))
            {
                Order[at] = Order[at - 1];
                at--;
            }
            Order[at] = i;
        }

        for (var r = 0; r < ActiveCount; r++)
        {
            var i = Order[r];
            Rank[i] = r + 1;
            GapAhead[i] = r == 0 ? float.PositiveInfinity : Progress[Order[r - 1]] - Progress[i];
            GapToLeader[i] = Progress[Order[0]] - Progress[i];
        }
        LeaderSpeed = ActiveCount > 0 ? Speed[Order[0]] : 0f;

        for (var i = 0; i < Count; i++)
        {
            if (!Active[i]) continue;
            for (var j = 0; j < Count; j++)
            {
                if (!Active[j] || (Style[j] != RunningStyle.Sashi && Style[j] != RunningStyle.Oikomi)) continue;
                var lead = Progress[i] - Progress[j];
                if (lead >= 0f && lead <= tuning.pressureRange)
                {
                    ChallengerBehind[i] = true;
                    break;
                }
            }
        }
    }

    // True when horse a is further on than horse b, a lower number winning a tie.
    bool Ahead(int a, int b)
    {
        return Progress[a] > Progress[b] || (Progress[a] == Progress[b] && a < b);
    }
}

// One horse's race. It turns the attributes and the field into a target speed and keeps no reference to physics.
public sealed class Runner
{
    readonly RaceTuning m_Tuning;
    readonly float m_Distance;
    readonly System.Random m_Rng;
    readonly Action<RaceEventKind, Runner> m_Raise;
    float m_Bio;
    bool m_Faded;
    bool m_Fallen;

    public readonly Entry Entry;
    public readonly float Vs;
    public readonly float R0;
    public readonly float Reaction;
    public readonly float TargetGap;
    public readonly float KickAtToGo;

    public RunnerState State { get; private set; }
    public int Index => Entry.Number - 1;
    public float Reserve { get; private set; }
    public float Progress { get; private set; }
    public float Speed { get; private set; }
    public float Target { get; private set; }
    public float KickAtMetres { get; private set; } = float.NaN;
    public float KickReserve { get; private set; } = float.NaN;
    public float DownAtMetres { get; private set; } = float.NaN;
    public double TrackErrorSum { get; private set; }
    public int TrackSteps { get; private set; }

    public Runner(Entry entry, RaceTuning tuning, float distance, System.Random rng,
        Action<RaceEventKind, Runner> raise)
    {
        Entry = entry;
        m_Tuning = tuning;
        m_Distance = distance;
        m_Rng = rng;
        m_Raise = raise;

        var style = (int)entry.Style;
        var ability = 1f + tuning.abilityGain * (entry.Ability - 50f) / 50f;
        var condition = 1f + tuning.conditionStep * entry.Condition;
        var weight = 1f - tuning.weightPerKg * (entry.Weight - tuning.weightRefKg);
        var tooShort = distance < entry.BestDistance
            ? 1f - tuning.shortPenalty * (entry.BestDistance - distance) / entry.BestDistance
            : 1f;
        var form = 1f + tuning.formSd * Gaussian(rng);
        Vs = tuning.cruiseBase * ability * condition * weight * tooShort * form;

        var tooLong = distance > entry.BestDistance
            ? Mathf.Max(tuning.longFloor, 1f - tuning.longPenalty * (distance - entry.BestDistance) / entry.BestDistance)
            : 1f;
        R0 = tuning.reserveBase * (1f + tuning.reserveAbilityGain * (entry.Ability - 50f) / 50f) * tooLong;
        Reserve = R0;

        var reaction = Uniform(tuning.reactionMin, tuning.reactionMax);
        if (Uniform(0f, 1f) < tuning.lateStartChance) reaction += Uniform(tuning.lateStartMin, tuning.lateStartMax);
        Reaction = reaction;
        TargetGap = Uniform(tuning.gapMin[style], tuning.gapMax[style]);
        KickAtToGo = tuning.kickDistance[style] + Uniform(-tuning.kickJitter, tuning.kickJitter);
    }

    public void Sense(float progress, float forwardSpeed, bool fallen, float step)
    {
        Progress = progress;
        Speed += (forwardSpeed - Speed) * (1f - Mathf.Exp(-step / m_Tuning.speedSmoothing));
        m_Fallen = fallen;
    }

    public void Step(float step, float raceTime, FieldView field)
    {
        UpdateBio(step);
        UpdateReserve(step, field);
        Advance(raceTime, field);
        Target = TargetSpeed(field);
        if (State == RunnerState.Cruise)
        {
            TrackErrorSum += Mathf.Abs(Speed - Target) / Target;
            TrackSteps++;
        }
    }

    void UpdateBio(float step)
    {
        var tau = m_Tuning.bioTau;
        m_Bio += -m_Bio / tau * step + m_Tuning.bioSd * Mathf.Sqrt(2f * step / tau) * Gaussian(m_Rng);
    }

    void UpdateReserve(float step, FieldView field)
    {
        if (State == RunnerState.Finished || State == RunnerState.Down) return;

        var shelter = Sheltered(field) ? 1f - m_Tuning.shelterSaving : 1f;
        var before = Reserve;
        Reserve = Mathf.Clamp(
            Reserve - shelter * Mathf.Max(0f, Speed - Vs) * step + m_Tuning.recovery * Mathf.Max(0f, Vs - Speed) * step,
            0f, R0);
        if (!m_Faded && before > 0f && Reserve <= 0f && field.Rank[Index] * 2 <= field.ActiveCount)
        {
            m_Faded = true;
            m_Raise(RaceEventKind.Fade, this);
        }
    }

    bool Sheltered(FieldView field)
    {
        for (var j = 0; j < field.Count; j++)
        {
            if (j == Index || !field.Active[j]) continue;
            var ahead = field.Progress[j] - Progress;
            if (ahead >= m_Tuning.shelterNear && ahead <= m_Tuning.shelterFar && Mathf.Abs(j - Index) <= 1) return true;
        }
        return false;
    }

    void Advance(float raceTime, FieldView field)
    {
        if (State == RunnerState.Down || State == RunnerState.Finished) return;
        if (m_Fallen)
        {
            DownAtMetres = Progress;
            Enter(RunnerState.Down);
            return;
        }
        if (Progress >= m_Distance)
        {
            Enter(RunnerState.Finished);
            return;
        }
        if (State == RunnerState.Gate)
        {
            if (raceTime >= Reaction) Enter(RunnerState.Break);
            return;
        }
        if (State == RunnerState.Kick) return;

        var rank = field.Rank[Index];
        var style = Entry.Style;
        var early = (style == RunningStyle.Nige || style == RunningStyle.Senko)
            && rank <= m_Tuning.pressureRank
            && Progress >= m_Tuning.pressureFrom * m_Distance
            && field.ChallengerBehind[Index];
        if (m_Distance - Progress <= KickAtToGo || early)
        {
            Enter(RunnerState.Kick);
            return;
        }
        if (State == RunnerState.Break)
        {
            if (Progress >= m_Tuning.breakDistance) Enter(RunnerState.Cruise);
            return;
        }

        if (style != RunningStyle.Nige) return;
        var rival = NearestNige(field, out var gap);
        var contesting = Progress < m_Tuning.contestDistance;
        if (State == RunnerState.Cruise)
        {
            if (rank <= m_Tuning.contestRank && rival >= 0 && gap <= m_Tuning.contestEnter && contesting)
            {
                Enter(RunnerState.Contest);
            }
        }
        else if (State == RunnerState.Contest && (rival < 0 || gap > m_Tuning.contestExit || !contesting))
        {
            Enter(RunnerState.Cruise);
        }
    }

    int NearestNige(FieldView field, out float gap)
    {
        var nearest = -1;
        gap = float.PositiveInfinity;
        for (var j = 0; j < field.Count; j++)
        {
            if (j == Index || !field.Active[j] || field.Style[j] != RunningStyle.Nige) continue;
            var apart = Mathf.Abs(field.Progress[j] - Progress);
            if (apart >= gap) continue;
            gap = apart;
            nearest = j;
        }
        return nearest;
    }

    void Enter(RunnerState next)
    {
        State = next;
        switch (next)
        {
            case RunnerState.Break:
                if (Reaction > m_Tuning.lateStartReaction) m_Raise(RaceEventKind.LateStart, this);
                break;
            case RunnerState.Kick:
                KickAtMetres = Progress;
                KickReserve = Reserve / R0;
                m_Raise(RaceEventKind.Move, this);
                break;
            case RunnerState.Down:
                m_Raise(RaceEventKind.Down, this);
                break;
        }
    }

    float TargetSpeed(FieldView field)
    {
        switch (State)
        {
            case RunnerState.Gate:
            case RunnerState.Down:
                return 0f;
            case RunnerState.Finished:
                return m_Tuning.coolSpeed;
        }

        var style = (int)Entry.Style;
        float wanted;
        switch (State)
        {
            case RunnerState.Break:
                // Asked for more than this out of the gate, a horse can stumble and fall.
                wanted = Vs * (1f + m_Tuning.breakDelta[style]);
                break;
            case RunnerState.Contest:
                wanted = PlannedSpeed() * (1f + m_Tuning.contestDelta);
                break;
            case RunnerState.Cruise:
                wanted = CruiseSpeed(field, style);
                break;
            default:
                wanted = KickSpeed(field);
                break;
        }

        var cap = Vs * (1f + m_Tuning.capFull * Reserve / R0);
        return Mathf.Min(wanted * (1f + m_Bio), cap, m_Tuning.flatOut);
    }

    float CruiseSpeed(FieldView field, int style)
    {
        var planned = PlannedSpeed();
        if (Entry.Style == RunningStyle.Nige) return planned;
        var chase = field.LeaderSpeed + m_Tuning.gapGain * (field.GapToLeader[Index] - TargetGap);
        return Mathf.Clamp(chase, Vs * (1f + m_Tuning.minDelta[style]), planned * (1f + m_Tuning.capDelta[style]));
    }

    // Up to its kick point a horse spends only the reserve above its kick share. One that has spent more holds Vs
    // rather than slowing down, since reserve comes back only at the recovery rate.
    float PlannedSpeed()
    {
        return SpendOver(Mathf.Max(0f, Reserve - m_Tuning.kickShare * R0), m_Distance - Progress - KickAtToGo);
    }

    float KickSpeed(FieldView field)
    {
        var spend = 1f;
        if (field.GapAhead[Index] <= m_Tuning.chaseRange || Pressed(field)) spend += m_Tuning.chaseSpend;
        return SpendOver(spend * Reserve, m_Distance - Progress);
    }

    // The steady speed that uses up this much reserve over this distance.
    float SpendOver(float reserve, float distance)
    {
        return Vs / Mathf.Max(0.05f, 1f - reserve / Mathf.Max(1f, distance));
    }

    // A leader with a faster horse close behind spends as hard as a horse chasing.
    bool Pressed(FieldView field)
    {
        if (field.Rank[Index] != 1 || field.ActiveCount < 2) return false;
        var second = field.Order[1];
        return Progress - field.Progress[second] <= m_Tuning.defendRange && field.Speed[second] > Speed;
    }

    float Uniform(float low, float high)
    {
        return low + (high - low) * (float)m_Rng.NextDouble();
    }

    public static float Gaussian(System.Random rng)
    {
        var u = 1.0 - rng.NextDouble();
        var v = rng.NextDouble();
        return (float)(Math.Sqrt(-2.0 * Math.Log(u)) * Math.Cos(2.0 * Math.PI * v));
    }
}
