using System;
using System.Globalization;
using System.IO;
using UnityEngine;

// Runs one race. It reads its settings from the command line:
//   -raceField <csv>  -raceTuning <json>  -raceSeed <int>  -raceDistance <m>  -raceOut <dir>
//   -raceShot <dir>   save screenshots there and quit shortly after the last horse finishes
public class RaceDirector : MonoBehaviour
{
    const string k_FieldFlag = "-raceField";
    const string k_TuningFlag = "-raceTuning";
    const string k_SeedFlag = "-raceSeed";
    const string k_DistanceFlag = "-raceDistance";
    const string k_OutFlag = "-raceOut";
    const string k_ShotFlag = "-raceShot";
    const float k_BatchTimeScale = 20f;
    const float k_LaneWidth = 3f;
    const float k_TrackMargin = 20f;
    const float k_TrackLead = 50f;
    const float k_RunOut = 250f;
    const float k_LineSpacing = 10f;
    const float k_SectionMetres = 200f;
    const float k_QuitDelay = 2f;
    const float k_ShotQuitDelay = 3f;
    const float k_FirstShot = 3f;
    const float k_ShotEvery = 20f;
    const float k_WinnerShotDelay = 1f;
    const float k_TimeoutPerQuarter = 0.25f;
    const float k_TimeoutBase = 60f;
    const int k_MaxBracket = 8;

    [SerializeField] GameObject m_Prefab;
    [SerializeField] Material[] m_BracketMaterials;
    [SerializeField] Material m_Turf;
    [SerializeField] Material m_Line;
    [SerializeField] PhysicsMaterial m_Grip;

    Runner[] m_Runners;
    HorseAgent[] m_Agents;
    SpeedGovernor[] m_Governors;
    FieldView m_Field;
    RaceRecorder m_Recorder;
    float m_Distance;
    int m_Seed;
    string m_ShotDir;
    int m_Step;
    float m_NextShot = k_FirstShot;
    bool m_WinnerShot;
    bool m_Written;
    float m_QuitAt = -1f;

    public Runner[] Runners => m_Runners;
    public RaceRecorder Recorder => m_Recorder;
    public float Distance => m_Distance;
    public int Seed => m_Seed;
    public float RaceTime => m_Step * Time.fixedDeltaTime;

    void Awake()
    {
        var args = Environment.GetCommandLineArgs();
        try
        {
            Setup(args);
        }
        catch (Exception problem) when (problem is FormatException || problem is IOException)
        {
            Debug.LogError($"[Race] {problem.Message}");
            Application.Quit(1);
            enabled = false;
        }
    }

    void Setup(string[] args)
    {
        var fieldPath = Argument(args, k_FieldFlag) ?? Path.Combine(Application.streamingAssetsPath, "field.csv");
        var tuningPath = Argument(args, k_TuningFlag) ?? Path.Combine(Application.streamingAssetsPath, "tuning.json");
        var entries = FieldFile.Load(fieldPath);
        var tuning = RaceTuning.Load(tuningPath);

        var seed = Argument(args, k_SeedFlag);
        m_Seed = seed != null ? int.Parse(seed, CultureInfo.InvariantCulture)
            : Application.isBatchMode ? 1 : (int)(DateTime.Now.Ticks % 100000);
        var distance = Argument(args, k_DistanceFlag);
        m_Distance = distance != null ? float.Parse(distance, CultureInfo.InvariantCulture) : 1000f;
        if (m_Distance < 400f || m_Distance > 2400f || m_Distance % k_SectionMetres != 0f)
        {
            throw new FormatException($"{k_DistanceFlag} must be a multiple of {k_SectionMetres:F0} from 400 to 2400");
        }
        var outDir = Argument(args, k_OutFlag) ?? Path.Combine(Application.persistentDataPath, "races",
            $"{DateTime.Now:yyyyMMdd-HHmmss}-seed{m_Seed}");
        m_ShotDir = Argument(args, k_ShotFlag);
        if (m_ShotDir != null) Directory.CreateDirectory(m_ShotDir);
        if (Application.isBatchMode) Time.timeScale = k_BatchTimeScale;

        BuildTrack(entries.Length);
        Spawn(entries, tuning, Path.GetFileName(fieldPath), outDir);
    }

    void Spawn(Entry[] entries, RaceTuning tuning, string fieldName, string outDir)
    {
        var count = entries.Length;
        m_Runners = new Runner[count];
        m_Agents = new HorseAgent[count];
        m_Governors = new SpeedGovernor[count];
        m_Field = new FieldView(m_Runners);
        // The horses draw their stride phase from this generator when they are created.
        UnityEngine.Random.InitState(m_Seed);
        var standing = m_Prefab.GetComponent<HorseBody>().StandingHeight;
        var rotation = Quaternion.identity;
        var raise = new Action<RaceEventKind, Runner>((kind, runner) => m_Recorder.Raise(kind, runner));
        for (var i = 0; i < count; i++)
        {
            var entry = entries[i];
            var position = new Vector3((entry.Number - (count + 1) / 2f) * k_LaneWidth, standing, 0f);
            var horse = Instantiate(m_Prefab, position, rotation);
            horse.name = $"Horse{entry.Number}";
            Colour(horse, Bracket(entry.Number, count));
            m_Agents[i] = horse.GetComponent<HorseAgent>();
            m_Governors[i] = new SpeedGovernor(tuning);
            m_Runners[i] = new Runner(entry, tuning, m_Distance, new System.Random(m_Seed * 7919 + entry.Number), raise);
        }
        m_Recorder = new RaceRecorder(m_Runners, tuning, m_Distance, m_Seed, fieldName, outDir);
    }

    public Color BracketColour(int number)
    {
        return m_BracketMaterials[Bracket(number, m_Runners.Length) - 1].color;
    }

    // Brackets 1 to 8. Up to 8 horses have one each. With more, the highest numbers share brackets two by two.
    public static int Bracket(int number, int horses)
    {
        if (horses <= k_MaxBracket) return number;
        var single = 2 * k_MaxBracket - horses;
        return number <= single ? number : single + (number - single + 1) / 2;
    }

    void Colour(GameObject horse, int bracket)
    {
        foreach (var renderer in horse.GetComponentsInChildren<MeshRenderer>())
        {
            if (renderer.sharedMaterial.name == "Coat") renderer.sharedMaterial = m_BracketMaterials[bracket - 1];
        }
    }

    void BuildTrack(int lanes)
    {
        var width = lanes * k_LaneWidth + 2f * k_TrackMargin;
        var length = m_Distance + k_TrackLead + k_RunOut;
        var ground = GameObject.CreatePrimitive(PrimitiveType.Cube);
        ground.name = "Track";
        ground.transform.position = new Vector3(0f, -0.5f, (m_Distance + k_RunOut - k_TrackLead) / 2f);
        ground.transform.localScale = new Vector3(width, 1f, length);
        ground.GetComponent<MeshRenderer>().sharedMaterial = m_Turf;
        ground.GetComponent<Collider>().sharedMaterial = m_Grip;

        var parent = new GameObject("Markers").transform;
        for (var z = 0f; z <= m_Distance + k_RunOut; z += k_LineSpacing)
        {
            Decoration(parent, $"{z:F0}m", new Vector3(0f, 0.005f, z), new Vector3(width, 0.01f, 0.15f));
        }
        var side = lanes * k_LaneWidth / 2f + 2f;
        for (var z = k_SectionMetres; z <= m_Distance; z += k_SectionMetres)
        {
            Decoration(parent, $"Post{z:F0}", new Vector3(-side, 2.5f, z), new Vector3(0.4f, 5f, 0.4f));
            Decoration(parent, $"Post{z:F0}", new Vector3(side, 2.5f, z), new Vector3(0.4f, 5f, 0.4f));
        }
    }

    void Decoration(Transform parent, string name, Vector3 position, Vector3 size)
    {
        var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = name;
        part.transform.SetParent(parent, false);
        part.transform.position = position;
        part.transform.localScale = size;
        part.GetComponent<MeshRenderer>().sharedMaterial = m_Line;
        Destroy(part.GetComponent<Collider>());
    }

    void FixedUpdate()
    {
        if (m_Runners == null) return;
        if (m_Written)
        {
            if (Time.time >= m_QuitAt) Application.Quit();
            return;
        }

        var step = Time.fixedDeltaTime;
        var time = RaceTime;
        m_Recorder.Begin(time);
        for (var i = 0; i < m_Runners.Length; i++)
        {
            var agent = m_Agents[i];
            var along = agent.Body.Trunk.transform.position.z;
            m_Runners[i].Sense(along, agent.ForwardSpeed, agent.Down, step);
        }
        m_Field.Update(m_Recorder.Tuning);
        for (var i = 0; i < m_Runners.Length; i++)
        {
            m_Runners[i].Step(step, time, m_Field);
            m_Agents[i].Pace = m_Governors[i].Pace(m_Runners[i].State, m_Runners[i].Target, m_Runners[i].Speed, step);
        }
        m_Recorder.Step(time, step, m_Field);
        m_Step++;

        TakeShots();
        if (m_Recorder.Complete)
        {
            Debug.Log(m_Recorder.Write());
            m_Written = true;
            if (Application.isBatchMode || m_ShotDir != null)
            {
                m_QuitAt = Time.time + (Application.isBatchMode ? k_QuitDelay : k_ShotQuitDelay);
            }
            return;
        }
        var timeout = m_Distance * k_TimeoutPerQuarter + k_TimeoutBase;
        if ((Application.isBatchMode || m_ShotDir != null) && time > timeout)
        {
            Debug.LogError(FormattableString.Invariant(
                $"[Race] timeout seed={m_Seed} distance={m_Distance:F0} after={time:F0}s finished={m_Recorder.FinishedCount}"));
            Application.Quit(1);
            enabled = false;
        }
    }

    void TakeShots()
    {
        if (m_ShotDir == null) return;
        var time = RaceTime;
        if (time >= m_NextShot)
        {
            Shot(m_NextShot);
            m_NextShot = m_NextShot < k_ShotEvery ? k_ShotEvery : m_NextShot + k_ShotEvery;
        }
        var winner = m_Recorder.WinnerTime;
        if (!m_WinnerShot && !float.IsNaN(winner) && time >= winner + k_WinnerShotDelay)
        {
            m_WinnerShot = true;
            Shot(winner + k_WinnerShotDelay);
        }
    }

    void Shot(float seconds)
    {
        var name = $"shot-{Mathf.RoundToInt(seconds)}.png";
        ScreenCapture.CaptureScreenshot(Path.Combine(m_ShotDir, name));
    }

    static string Argument(string[] args, string flag)
    {
        var at = Array.IndexOf(args, flag);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }
}
