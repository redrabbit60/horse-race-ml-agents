using System;
using System.Globalization;
using System.Text;
using UnityEngine;

// The scoreboard drawn over the race.
public class RaceBoard : MonoBehaviour
{
    const float k_BodyLength = 2.5f;
    const int k_EventLines = 3;
    const float k_Padding = 10f;

    RaceDirector m_Director;
    GUIStyle m_Text;
    int m_FontSize;
    int[] m_Order;

    void Start()
    {
        if (Application.isBatchMode)
        {
            enabled = false;
            return;
        }
        m_Director = FindFirstObjectByType<RaceDirector>();
    }

    void OnGUI()
    {
        var runners = m_Director != null ? m_Director.Runners : null;
        if (runners == null) return;

        var size = Mathf.Max(12, Mathf.RoundToInt(Screen.height / 42f));
        if (m_Text == null || size != m_FontSize)
        {
            m_FontSize = size;
            m_Text = new GUIStyle(GUI.skin.label) { fontSize = size, richText = false };
            m_Text.normal.textColor = Color.white;
        }
        var row = size * 1.4f;
        var recorder = m_Director.Recorder;
        var done = recorder.FinishedCount > 0;

        var remaining = Mathf.Max(0f, m_Director.Distance - recorder.LeaderProgress);
        var lines = runners.Length + 1 + k_EventLines + 1;
        var width = size * 25f;
        var panel = new Rect(Screen.width - width - k_Padding, k_Padding, width, row * lines + k_Padding);
        GUI.color = new Color(0f, 0f, 0f, 0.5f);
        GUI.DrawTexture(panel, Texture2D.whiteTexture);
        GUI.color = Color.white;

        var y = panel.y + k_Padding / 2f;
        Label(panel.x + k_Padding, y, width, row, string.Format(CultureInfo.InvariantCulture,
            "{0:F0}m 残り {1:F0}m {2:F1}秒 seed {3}", m_Director.Distance, remaining, m_Director.RaceTime, m_Director.Seed));
        y += row;

        Order(runners, recorder);
        var leader = runners[m_Order[0]].Progress;
        foreach (var i in m_Order)
        {
            var runner = runners[i];
            var chip = new Rect(panel.x + k_Padding, y + row * 0.2f, size * 0.9f, row * 0.6f);
            GUI.color = m_Director.BracketColour(runner.Entry.Number).linear;
            GUI.DrawTexture(chip, Texture2D.whiteTexture);
            GUI.color = Color.white;
            var place = recorder.FinishRank(i);
            string tail;
            if (runner.State == RunnerState.Down) tail = "落馬";
            else if (place > 0) tail = string.Format(CultureInfo.InvariantCulture, "{0}着 {1:F2} {2}", place, recorder.FinishTime(i), recorder.Margin(i));
            else tail = string.Format(CultureInfo.InvariantCulture, "{0:F1}", (leader - runner.Progress) / k_BodyLength);
            Label(chip.xMax + size * 0.4f, y, width, row, string.Format(CultureInfo.InvariantCulture,
                "{0,2} {1} {2} {3}", runner.Entry.Number, runner.Entry.Name, runner.Entry.StyleName, tail));
            y += row;
        }

        y += row * 0.3f;
        var events = recorder.Events;
        for (var e = Math.Max(0, events.Count - k_EventLines); e < events.Count; e++)
        {
            Label(panel.x + k_Padding, y, width, row, events[e].Text);
            y += row;
        }
    }

    void Order(Runner[] runners, RaceRecorder recorder)
    {
        if (m_Order == null) m_Order = new int[runners.Length];
        for (var i = 0; i < m_Order.Length; i++) m_Order[i] = i;
        Array.Sort(m_Order, (a, b) => Compare(runners, recorder, a, b));
    }

    static int Compare(Runner[] runners, RaceRecorder recorder, int a, int b)
    {
        var groupA = Group(runners[a], recorder, a);
        var groupB = Group(runners[b], recorder, b);
        if (groupA != groupB) return groupA.CompareTo(groupB);
        if (groupA == 0) return recorder.FinishRank(a).CompareTo(recorder.FinishRank(b));
        var byProgress = runners[b].Progress.CompareTo(runners[a].Progress);
        return byProgress != 0 ? byProgress : a.CompareTo(b);
    }

    static int Group(Runner runner, RaceRecorder recorder, int index)
    {
        if (runner.State == RunnerState.Down) return 2;
        return recorder.FinishRank(index) > 0 ? 0 : 1;
    }

    void Label(float x, float y, float width, float height, string text)
    {
        GUI.Label(new Rect(x, y, width, height), text, m_Text);
    }
}
