using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

public enum RaceEventKind
{
    Start,
    LateStart,
    Lead,
    LeadChange,
    Contest,
    ContestEnd,
    Pace,
    Mark,
    Move,
    Fade,
    Final200,
    Pass,
    Finish,
    Photo,
    Result,
    Down,
}

public sealed class RaceEvent
{
    public float Time;
    public int Stage;
    public RaceEventKind Kind;
    public int[] Numbers;
    public string Text;
}

// Watches the race and keeps what a commentary needs: crossing times at every mark, ranks, margins and events.
public sealed class RaceRecorder
{
    const float k_SectionMetres = 200f;
    const float k_BodyLength = 2.5f;
    const float k_SampleSeconds = 0.1f;
    const float k_LeadFrom = 50f;
    const float k_LeadChangeMetres = 1f;
    const float k_LeadChangeSeconds = 1f;
    const float k_ContestSeconds = 1f;
    const float k_PassWindow = 0.7f;
    const float k_PassRepeatSeconds = 3f;
    const float k_PhotoMetres = 0.4f;
    const int k_PassTopRanks = 3;
    const string k_NoChange = "隊列変わらず";
    const int k_SummaryEvents = 4;
    // Front-half and back-half mean laps within this many seconds count as an even pace. tools/lap_shape.py uses the same rule.
    const double k_EvenPaceLap = 0.25;

    static readonly float[] k_LengthSteps = { 1f, 1.25f, 1.5f, 1.75f, 2f, 2.5f, 3f, 3.5f, 4f, 5f, 6f, 7f, 8f, 9f };
    static readonly string[] k_LengthWords = { "1", "1 1/4", "1 1/2", "1 3/4", "2", "2 1/2", "3", "3 1/2", "4", "5", "6", "7", "8", "9" };

    struct Crossing
    {
        public int Mark;
        public int Runner;
        public float Time;
    }

    readonly Runner[] m_Runners;
    readonly RaceTuning m_Tuning;
    readonly float m_Distance;
    readonly int m_Seed;
    readonly string m_FieldName;
    readonly string m_OutDir;
    readonly float[] m_Marks;
    readonly int m_HalfMark;
    readonly int m_FinalMark;
    readonly float[][] m_Cross;
    readonly int[][] m_CrossRank;
    readonly int[] m_MarkCount;
    readonly int[] m_FirstRunner;
    readonly float[] m_FirstTime;
    readonly int[] m_NextMark;
    readonly float[] m_Previous;
    readonly List<Crossing> m_Pending = new List<Crossing>();
    readonly List<int> m_FinishOrder = new List<int>();
    readonly float[] m_FinishSpeed;
    readonly string[] m_Margin;
    readonly List<RaceEvent> m_Events = new List<RaceEvent>();
    readonly StringBuilder m_Positions = new StringBuilder();
    readonly int[] m_Standing;
    readonly Dictionary<int, float> m_PassSeen = new Dictionary<int, float>();
    readonly HashSet<Runner> m_ContestRunners = new HashSet<Runner>();
    readonly int m_SampleEvery;

    float m_Now;
    float m_LeaderShare;
    float m_LastFinish;
    int m_Step;
    int m_Leader = -1;
    int m_Challenger = -1;
    float m_ChallengeSeconds;
    bool m_ContestOpen;
    float m_ContestHold;

    public RaceRecorder(Runner[] runners, RaceTuning tuning, float distance, int seed, string fieldName, string outDir)
    {
        m_Runners = runners;
        m_Tuning = tuning;
        m_Distance = distance;
        m_Seed = seed;
        m_FieldName = fieldName;
        m_OutDir = outDir;

        var marks = new SortedSet<float>();
        for (var d = k_SectionMetres; d <= distance; d += k_SectionMetres) marks.Add(d);
        marks.Add(distance / 2f);
        m_Marks = marks.ToArray();
        m_HalfMark = Array.IndexOf(m_Marks, distance / 2f);
        m_FinalMark = Array.IndexOf(m_Marks, distance - k_SectionMetres);
        m_Cross = new float[runners.Length][];
        m_CrossRank = new int[runners.Length][];
        for (var i = 0; i < runners.Length; i++)
        {
            m_Cross[i] = new float[m_Marks.Length];
            m_CrossRank[i] = new int[m_Marks.Length];
        }
        m_MarkCount = new int[m_Marks.Length];
        m_FirstRunner = new int[m_Marks.Length];
        m_FirstTime = new float[m_Marks.Length];
        m_NextMark = new int[runners.Length];
        m_Previous = new float[runners.Length];
        m_FinishSpeed = new float[runners.Length];
        m_Margin = new string[runners.Length];
        m_Standing = new int[runners.Length];
        m_SampleEvery = Mathf.RoundToInt(k_SampleSeconds / Time.fixedDeltaTime);

        m_Positions.Append("t_s");
        for (var i = 0; i < runners.Length; i++) m_Positions.Append(",h").Append(i + 1);
        m_Positions.Append('\n');
    }

    public bool Complete { get; private set; }
    public RaceTuning Tuning => m_Tuning;
    public int FinishedCount => m_FinishOrder.Count;
    public IReadOnlyList<RaceEvent> Events => m_Events;
    public float WinnerTime => m_FinishOrder.Count > 0 ? m_Cross[m_FinishOrder[0]][m_Marks.Length - 1] : float.NaN;
    public int FinishRank(int index) => m_FinishOrder.IndexOf(index) + 1;
    public float FinishTime(int index) => m_Cross[index][m_Marks.Length - 1];
    public string Margin(int index) => m_Margin[index];
    public float LeaderProgress => m_LeaderShare * m_Distance;

    // Called at the top of each step, before any runner decides, so events raised by runners carry this time.
    public void Begin(float time)
    {
        m_Now = time;
        if (m_Step == 0) Add(RaceEventKind.Start, 0f, 1, "スタート");
    }

    public void Raise(RaceEventKind kind, Runner runner)
    {
        var number = runner.Entry.Number;
        switch (kind)
        {
            case RaceEventKind.LateStart:
                Add(kind, m_Now, Stage(), $"{number}番 出遅れ", number);
                break;
            case RaceEventKind.Move:
                var share = Mathf.RoundToInt(100f * runner.Reserve / runner.R0);
                Add(kind, m_Now, Stage(), $"{number}番 仕掛ける 余力{share}%", number);
                break;
            case RaceEventKind.Fade:
                Add(kind, m_Now, Stage(), $"{number}番 失速", number);
                break;
            case RaceEventKind.Down:
                Add(kind, m_Now, Stage(), $"{number}番 落馬", number);
                break;
        }
    }

    public void Step(float time, float step, FieldView field)
    {
        m_Pending.Clear();
        var furthest = 0f;
        for (var i = 0; i < m_Runners.Length; i++)
        {
            var runner = m_Runners[i];
            var progress = runner.Progress;
            if (runner.State != RunnerState.Down)
            {
                furthest = Mathf.Max(furthest, progress);
                while (m_NextMark[i] < m_Marks.Length && progress >= m_Marks[m_NextMark[i]])
                {
                    var mark = m_NextMark[i]++;
                    var between = progress > m_Previous[i] ? (m_Marks[mark] - m_Previous[i]) / (progress - m_Previous[i]) : 1f;
                    m_Pending.Add(new Crossing { Mark = mark, Runner = i, Time = time - step + step * between });
                }
            }
            m_Previous[i] = progress;
        }
        m_LeaderShare = furthest / m_Distance;

        m_Pending.Sort((a, b) =>
        {
            var byMark = a.Mark.CompareTo(b.Mark);
            if (byMark != 0) return byMark;
            var byTime = a.Time.CompareTo(b.Time);
            return byTime != 0 ? byTime : a.Runner.CompareTo(b.Runner);
        });
        foreach (var crossing in m_Pending) Cross(crossing);

        var winnerHome = m_FinishOrder.Count > 0;
        if (!winnerHome)
        {
            TrackLead(step);
            TrackContest(step);
            TrackPasses(time);
        }
        if (m_Step % m_SampleEvery == 0) SamplePositions(time);
        m_Step++;

        if (Complete) return;
        foreach (var runner in m_Runners)
        {
            if (runner.State != RunnerState.Finished && runner.State != RunnerState.Down) return;
        }
        Complete = true;
        AddResult();
    }

    void Cross(Crossing crossing)
    {
        var mark = crossing.Mark;
        var i = crossing.Runner;
        var rank = ++m_MarkCount[mark];
        m_Cross[i][mark] = crossing.Time;
        m_CrossRank[i][mark] = rank;
        var share = m_Marks[mark] / m_Distance;
        var number = i + 1;
        if (rank == 1)
        {
            m_FirstRunner[mark] = i;
            m_FirstTime[mark] = crossing.Time;
            if (mark == m_FinalMark)
            {
                Add(RaceEventKind.Final200, crossing.Time, StageAt(share), $"残り200m 先頭{number}番", number);
            }
        }
        else if (rank == 2)
        {
            var first = m_FirstRunner[mark] + 1;
            Add(RaceEventKind.Mark, m_FirstTime[mark], StageAt(share),
                $"{m_Marks[mark]:F0}m 先頭{first}番 2番手{number}番", first, number);
        }
        if (mark == m_Marks.Length - 1) Finish(i, rank, crossing.Time);
    }

    void Finish(int index, int rank, float time)
    {
        m_FinishOrder.Add(index);
        m_LastFinish = time;
        m_FinishSpeed[index] = m_Runners[index].Speed;
        var number = index + 1;
        if (rank == 1)
        {
            m_Margin[index] = "";
            Add(RaceEventKind.Finish, time, 6, $"{number}番 1着でゴール", number);
            return;
        }
        var ahead = m_FinishOrder[rank - 2];
        var metres = (time - FinishTime(ahead)) * m_FinishSpeed[index];
        m_Margin[index] = MarginWord(metres);
        if (rank == 2 && metres < k_PhotoMetres)
        {
            Add(RaceEventKind.Photo, time, 6, $"{ahead + 1}番と{number}番 接戦", ahead + 1, number);
        }
    }

    void AddResult()
    {
        var text = new StringBuilder("確定");
        var numbers = new List<int>();
        for (var place = 0; place < Math.Min(3, m_FinishOrder.Count); place++)
        {
            var number = m_FinishOrder[place] + 1;
            text.Append($" {place + 1}着{number}番");
            numbers.Add(number);
        }
        Add(RaceEventKind.Result, m_LastFinish, 6, text.ToString(), numbers.ToArray());
    }

    void TrackLead(float step)
    {
        var best = -1;
        for (var i = 0; i < m_Runners.Length; i++)
        {
            if (m_Runners[i].State == RunnerState.Down) continue;
            if (best < 0 || m_Runners[i].Progress > m_Runners[best].Progress) best = i;
        }
        if (best < 0) return;

        if (m_Leader < 0)
        {
            if (m_Runners[best].Progress < k_LeadFrom) return;
            m_Leader = best;
            Add(RaceEventKind.Lead, m_Now, Stage(), $"{best + 1}番が先頭", best + 1);
            return;
        }
        var ahead = m_Runners[best].Progress - m_Runners[m_Leader].Progress;
        if (best == m_Leader || ahead < k_LeadChangeMetres)
        {
            m_Challenger = -1;
            return;
        }
        m_ChallengeSeconds = m_Challenger == best ? m_ChallengeSeconds + step : 0f;
        m_Challenger = best;
        if (m_ChallengeSeconds < k_LeadChangeSeconds) return;
        Add(RaceEventKind.LeadChange, m_Now, Stage(), $"先頭が{m_Leader + 1}番から{best + 1}番に替わる", m_Leader + 1, best + 1);
        m_Leader = best;
        m_Challenger = -1;
    }

    // Horses drop in and out of Contest as gaps open and close, so the field's contest is told only after at least two
    // horses have contested for a second, and its end only after fewer than two have for a second.
    void TrackContest(float step)
    {
        var contesting = m_Runners.Where(r => r.State == RunnerState.Contest).ToList();
        if ((contesting.Count >= 2) == m_ContestOpen)
        {
            m_ContestHold = 0f;
            if (m_ContestOpen) m_ContestRunners.UnionWith(contesting);
            return;
        }
        m_ContestHold += step;
        if (m_ContestHold < k_ContestSeconds) return;
        m_ContestHold = 0f;
        m_ContestOpen = !m_ContestOpen;
        if (m_ContestOpen)
        {
            m_ContestRunners.Clear();
            m_ContestRunners.UnionWith(contesting);
            var numbers = contesting.Select(r => r.Entry.Number).OrderBy(n => n).ToArray();
            Add(RaceEventKind.Contest, m_Now, Stage(), $"{Joined(numbers)}番が先頭を争う", numbers);
            return;
        }
        // Most contests stop at the distance where horses give up contesting, often with the leaders still level.
        var order = m_ContestRunners.OrderByDescending(r => r.State == RunnerState.Down ? -1f : r.Progress).ToList();
        var level = order.Where(r => r.State != RunnerState.Down && order[0].Progress - r.Progress < k_BodyLength)
            .Select(r => r.Entry.Number).ToArray();
        if (level.Length <= 1)
        {
            Add(RaceEventKind.ContestEnd, m_Now, Stage(), $"{order[0].Entry.Number}番が競り合いを制す", order[0].Entry.Number);
            return;
        }
        var toGo = Mathf.Round((m_Distance - order[0].Progress) / 100f) * 100f;
        Add(RaceEventKind.ContestEnd, m_Now, Stage(), $"{Joined(level)}番 並んで残り{toGo:F0}m", level);
    }

    static string Joined(int[] numbers) => string.Join(numbers.Length == 2 ? "番と" : "番、", numbers);

    // Standings count every horse still on its feet, finished or not, so a horse leaving the race does not look like a pass.
    void TrackPasses(float time)
    {
        var current = new int[m_Runners.Length];
        for (var i = 0; i < m_Runners.Length; i++)
        {
            if (m_Runners[i].State == RunnerState.Down) continue;
            current[i] = 1;
            for (var j = 0; j < m_Runners.Length; j++)
            {
                if (j == i || m_Runners[j].State == RunnerState.Down) continue;
                if (m_Runners[j].Progress > m_Runners[i].Progress
                    || (m_Runners[j].Progress == m_Runners[i].Progress && j < i))
                {
                    current[i]++;
                }
            }
        }

        if (m_LeaderShare >= k_PassWindow)
        {
            for (var n = 0; n < m_Runners.Length; n++)
            {
                if (current[n] == 0 || m_Standing[n] == 0 || current[n] > k_PassTopRanks || current[n] >= m_Standing[n]) continue;
                var passed = -1;
                for (var m = 0; m < m_Runners.Length; m++)
                {
                    if (current[m] == 0 || m_Standing[m] == 0) continue;
                    if (m_Standing[m] < m_Standing[n] && current[m] > current[n] && (passed < 0 || current[m] < current[passed]))
                    {
                        passed = m;
                    }
                }
                if (passed < 0) continue;
                var key = n * 100 + passed;
                if (m_PassSeen.TryGetValue(key, out var seen) && time - seen < k_PassRepeatSeconds) continue;
                m_PassSeen[key] = time;
                Add(RaceEventKind.Pass, time, Stage(), $"{n + 1}番が{passed + 1}番をかわして{current[n]}番手", n + 1, passed + 1);
            }
        }
        Array.Copy(current, m_Standing, current.Length);
    }

    void SamplePositions(float time)
    {
        m_Positions.Append(time.ToString("F1", CultureInfo.InvariantCulture));
        foreach (var runner in m_Runners)
        {
            m_Positions.Append(',').Append(runner.Progress.ToString("F2", CultureInfo.InvariantCulture));
        }
        m_Positions.Append('\n');
    }

    int Stage() => StageAt(m_LeaderShare);

    static int StageAt(float share)
    {
        if (share < 0.1f) return 1;
        if (share < 0.4f) return 2;
        if (share < 0.6f) return 3;
        if (share < 0.8f) return 4;
        return share < 1f ? 5 : 6;
    }

    void Add(RaceEventKind kind, float time, int stage, string text, params int[] numbers)
    {
        m_Events.Add(new RaceEvent { Time = time, Stage = stage, Kind = kind, Numbers = numbers, Text = text });
    }

    static string MarginWord(float metres)
    {
        var lengths = metres / k_BodyLength;
        if (lengths < 0.1f) return "ハナ";
        if (lengths < 0.25f) return "アタマ";
        if (lengths < 0.4f) return "クビ";
        if (lengths < 0.6f) return "1/2馬身";
        if (lengths < 0.85f) return "3/4馬身";
        if (lengths >= 10f) return "大差";
        var nearest = 0;
        for (var i = 1; i < k_LengthSteps.Length; i++)
        {
            if (Mathf.Abs(k_LengthSteps[i] - lengths) < Mathf.Abs(k_LengthSteps[nearest] - lengths)) nearest = i;
        }
        return k_LengthWords[nearest] + "馬身";
    }

    // The race's laps as an official lap row gives them: for each 200 m, the time from the first finisher at one mark
    // to the first at the next. They are built from the laps as race.json writes them, so tools/lap_shape.py reads the
    // same numbers. The pace is the average of the first half of these laps against the rest.
    string PaceClass(int sections, out double frontLap, out double backLap)
    {
        var written = new double[m_FinishOrder.Count];
        var crossed = new float[m_FinishOrder.Count];
        var laps = new double[sections];
        var before = 0.0;
        for (var k = 0; k < sections; k++)
        {
            var mark = Array.IndexOf(m_Marks, k_SectionMetres * (k + 1));
            for (var place = 0; place < m_FinishOrder.Count; place++)
            {
                var at = m_Cross[m_FinishOrder[place]][mark];
                written[place] += Math.Round((double)(at - crossed[place]), 3);
                crossed[place] = at;
            }
            var first = written.Min();
            laps[k] = Math.Round(first - before, 3);
            before = first;
        }
        var half = sections / 2;
        frontLap = laps.Take(half).Average();
        backLap = laps.Skip(half).Average();
        var diff = Math.Round(frontLap - backLap, 2);
        if (diff < -k_EvenPaceLap) return "前傾（ハイペース）";
        return diff > k_EvenPaceLap ? "後傾（スローペース）" : "平均ペース";
    }

    static string F(float value, int digits)
    {
        return float.IsNaN(value) ? "null" : value.ToString("F" + digits, CultureInfo.InvariantCulture);
    }

    static string Quote(string text)
    {
        var quoted = new StringBuilder("\"");
        foreach (var c in text)
        {
            if (c == '"' || c == '\\') quoted.Append('\\').Append(c);
            else if (c < ' ') quoted.Append(' ');
            else quoted.Append(c);
        }
        return quoted.Append('"').ToString();
    }

    // Writes the three files and returns the summary line.
    public string Write()
    {
        var winner = m_FinishOrder.Count > 0 ? m_FinishOrder[0] : -1;
        var sections = (int)Math.Round(m_Distance / k_SectionMetres);
        var firstHalf = winner >= 0 ? m_FirstTime[m_HalfMark] : float.NaN;
        var winningTime = winner >= 0 ? FinishTime(winner) : float.NaN;
        var secondHalf = winningTime - firstHalf;
        var frontLap = double.NaN;
        var backLap = double.NaN;
        var paceClass = winner >= 0 ? PaceClass(sections, out frontLap, out backLap) : "";
        if (winner >= 0)
        {
            Add(RaceEventKind.Pace, firstHalf, StageAt(0.5f), $"前半{firstHalf.ToString("F1", CultureInfo.InvariantCulture)}秒 {paceClass}");
        }
        var events = m_Events.OrderBy(e => e.Time).ToList();

        var steps = 0;
        double errorSum = 0;
        foreach (var runner in m_Runners)
        {
            errorSum += runner.TrackErrorSum;
            steps += runner.TrackSteps;
        }
        var tracking = steps > 0 ? (float)(errorSum / steps) : float.NaN;

        Directory.CreateDirectory(m_OutDir);
        File.WriteAllText(Path.Combine(m_OutDir, "timeline.csv"), TimelineCsv(events), new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(m_OutDir, "positions.csv"), m_Positions.ToString(), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(m_OutDir, "race.json"),
            RaceJson(events, sections, firstHalf, secondHalf, frontLap, backLap, paceClass, winningTime, tracking),
            new UTF8Encoding(false));

        var dnf = m_Runners.Count(r => r.State == RunnerState.Down);
        var order = string.Join(",", m_FinishOrder.Select(i => (i + 1).ToString(CultureInfo.InvariantCulture)));
        return FormattableString.Invariant(
            $"[Race] result seed={m_Seed} distance={m_Distance:F0} horses={m_Runners.Length} winner={winner + 1} time={winningTime:F2} first_half={firstHalf:F2} pace={paceClass} order={order} dnf={dnf} track={tracking:F3} out={m_OutDir}");
    }

    string TimelineCsv(List<RaceEvent> events)
    {
        var csv = new StringBuilder("t_s,stage,kind,numbers,text\n");
        foreach (var e in events)
        {
            csv.Append(e.Time.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
                .Append('S').Append(e.Stage).Append(',')
                .Append(e.Kind).Append(',')
                .Append(string.Join(" ", e.Numbers)).Append(',')
                .Append(e.Text.Contains(",") ? Quote(e.Text) : e.Text).Append('\n');
        }
        return csv.ToString();
    }

    string RaceJson(List<RaceEvent> events, int sections, float firstHalf, float secondHalf, double frontLap,
        double backLap, string paceClass, float winningTime, float tracking)
    {
        var json = new StringBuilder();
        json.Append("{\"title\": ").Append(Quote($"{m_Distance:F0}m {m_Runners.Length}頭 seed {m_Seed}"));
        json.Append(", \"distance\": ").Append(F(m_Distance, 0));
        json.Append(", \"seed\": ").Append(m_Seed);
        json.Append(", \"field\": ").Append(Quote(m_FieldName));
        json.Append(", \"winning_time_s\": ").Append(F(winningTime, 3));
        json.Append(", \"pace\": {\"first_half_s\": ").Append(F(firstHalf, 3))
            .Append(", \"second_half_s\": ").Append(F(secondHalf, 3))
            .Append(", \"front_half_lap_s\": ").Append(F((float)frontLap, 3))
            .Append(", \"back_half_lap_s\": ").Append(F((float)backLap, 3))
            .Append(", \"class\": ").Append(Quote(paceClass)).Append('}');

        var tairetsuMark = Array.IndexOf(m_Marks, k_SectionMetres * Mathf.CeilToInt(sections / 2f));
        json.Append(", \"race\": {\"horses\": [");
        for (var place = 0; place < m_FinishOrder.Count; place++)
        {
            var i = m_FinishOrder[place];
            var runner = m_Runners[i];
            if (place > 0) json.Append(", ");
            json.Append("{\"finish\": ").Append(place + 1);
            json.Append(", \"tairetsu\": ").Append(m_CrossRank[i][tairetsuMark]);
            json.Append(", \"laps\": [");
            var ranks = new List<string>();
            var before = 0f;
            for (var k = 1; k <= sections; k++)
            {
                var mark = Array.IndexOf(m_Marks, k_SectionMetres * k);
                if (k > 1) json.Append(", ");
                json.Append(F(m_Cross[i][mark] - before, 3));
                before = m_Cross[i][mark];
                ranks.Add(m_CrossRank[i][mark].ToString(CultureInfo.InvariantCulture));
            }
            json.Append("], \"number\": ").Append(i + 1);
            json.Append(", \"name\": ").Append(Quote(runner.Entry.Name));
            json.Append(", \"style\": ").Append(Quote(runner.Entry.StyleName));
            json.Append(", \"time\": ").Append(F(FinishTime(i), 3));
            json.Append(", \"margin\": ").Append(Quote(m_Margin[i]));
            json.Append(", \"ranks\": [").Append(string.Join(", ", ranks)).Append(']');
            json.Append(", \"kick_at_m\": ").Append(F(runner.KickAtMetres, 1));
            json.Append(", \"kick_reserve\": ").Append(F(runner.KickReserve, 3)).Append('}');
        }
        json.Append("]}");
        json.Append(", \"tracking_error\": ").Append(F(tracking, 4));

        json.Append(", \"dnf\": [");
        var downed = m_Runners.Where(r => r.State == RunnerState.Down).ToList();
        for (var d = 0; d < downed.Count; d++)
        {
            if (d > 0) json.Append(", ");
            json.Append("{\"number\": ").Append(downed[d].Entry.Number)
                .Append(", \"name\": ").Append(Quote(downed[d].Entry.Name))
                .Append(", \"at_m\": ").Append(F(downed[d].DownAtMetres, 1)).Append('}');
        }
        json.Append("], \"events\": [");
        for (var k = 0; k < sections; k++)
        {
            var from = k == 0 ? 0f : FirstAt(k_SectionMetres * k);
            var until = k == sections - 1 ? float.PositiveInfinity : FirstAt(k_SectionMetres * (k + 1));
            var texts = events.Where(e => e.Kind != RaceEventKind.Mark && e.Time >= from && e.Time < until)
                .OrderBy(e => SummaryRank(e.Kind)).ThenBy(e => e.Time).Take(k_SummaryEvents)
                .OrderBy(e => e.Time).Select(e => e.Text).ToList();
            if (k > 0) json.Append(", ");
            json.Append(Quote(texts.Count > 0 ? string.Join("。", texts) : k_NoChange));
        }
        json.Append("]}\n");
        return json.ToString();
    }

    // Which events a section summary keeps when it has more than k_SummaryEvents, lowest first.
    static int SummaryRank(RaceEventKind kind)
    {
        switch (kind)
        {
            case RaceEventKind.Down:
            case RaceEventKind.Result:
                return 0;
            case RaceEventKind.LateStart:
            case RaceEventKind.Finish:
            case RaceEventKind.Photo:
                return 1;
            case RaceEventKind.Lead:
            case RaceEventKind.LeadChange:
            case RaceEventKind.Contest:
            case RaceEventKind.ContestEnd:
                return 2;
            case RaceEventKind.Final200:
            case RaceEventKind.Pace:
                return 3;
            case RaceEventKind.Pass:
                return 4;
            case RaceEventKind.Move:
                return 5;
            case RaceEventKind.Fade:
                return 6;
            default:
                return 7;
        }
    }

    float FirstAt(float metres)
    {
        return m_FirstTime[Array.IndexOf(m_Marks, metres)];
    }
}
