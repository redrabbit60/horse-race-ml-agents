using System.IO;
using Unity.InferenceEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class HorseBuilder
{
    const string k_Look = "Assets/Horse/Look";
    const string k_PrefabPath = "Assets/Horse/Horse.prefab";
    const string k_ModelPath = "Assets/Horse/Horse.onnx";
    const string k_TrainingScene = "Assets/Horse/HorseTraining.unity";
    const string k_RunScene = "Assets/Horse/HorseRun.unity";
    const string k_RaceFolder = "Assets/Race";
    const string k_RacePrefabPath = "Assets/Race/RaceHorse.prefab";
    const string k_RaceScene = "Assets/Race/Race.unity";
    const string k_StreamingFolder = "Assets/StreamingAssets";

    const int k_TrainingHorses = 16;
    const int k_RunHorses = 8;
    // The run scene asks each horse for a different pace, spread evenly between these.
    const float k_SlowestRunPace = 3f;
    const float k_FastestRunPace = 10f;
    const float k_LaneWidth = 3f;
    const float k_TrackMargin = 100f;
    const float k_TrackLength = 1200f;
    const float k_TrackLead = 50f;
    const float k_MarkerSpacing = 10f;

    const float k_PhysicsStep = 0.01f;
    const int k_DecisionPeriod = 2;
    const float k_EpisodeSeconds = 20f;

    // Sizes in metres, masses in kilograms, angles in degrees. The horse faces +Z.
    static readonly Vector3 k_TrunkSize = new Vector3(0.5f, 0.6f, 1.5f);
    static readonly Vector3 k_CentreOfMass = new Vector3(0f, 0.05f, 0.12f);
    const float k_TrunkMass = 380f;
    const float k_HipDrop = 0.2f;
    const float k_HipSide = 0.2f;
    const float k_HipFore = 0.6f;
    const float k_UpperLength = 0.5f;
    const float k_LowerLength = 0.5f;
    const float k_UpperMass = 12f;
    const float k_LowerMass = 5.5f;
    const float k_HoofRadius = 0.06f;

    // A positive angle swings a limb backwards. Fore knees fold backwards and hocks fold forwards,
    // as on a horse, so the hock's action range is negative to keep "positive action" meaning "fold".
    static readonly JointPlan k_ForeHip = new JointPlan(-8f, -60f, 50f, 50f, 20000f, 800f, 6000f);
    static readonly JointPlan k_ForeKnee = new JointPlan(16f, 0f, 120f, 90f, 8000f, 250f, 4000f);
    static readonly JointPlan k_HindHip = new JointPlan(8f, -50f, 60f, 50f, 20000f, 800f, 6000f);
    static readonly JointPlan k_Hock = new JointPlan(-16f, -120f, 0f, -90f, 8000f, 250f, 4000f);

    // The bracket colours of Japanese racing, brackets 1 to 8.
    static readonly Color[] k_BracketColours =
    {
        new Color(0.95f, 0.95f, 0.95f),
        new Color(0.08f, 0.08f, 0.08f),
        new Color(0.85f, 0.1f, 0.1f),
        new Color(0.1f, 0.3f, 0.85f),
        new Color(0.95f, 0.85f, 0.1f),
        new Color(0.1f, 0.6f, 0.2f),
        new Color(0.95f, 0.5f, 0.1f),
        new Color(0.95f, 0.55f, 0.7f),
    };

    readonly struct JointPlan
    {
        public readonly float Rest;
        public readonly float Lower;
        public readonly float Upper;
        public readonly float ActionRange;
        public readonly float Stiffness;
        public readonly float Damping;
        public readonly float ForceLimit;

        public JointPlan(float rest, float lower, float upper, float actionRange, float stiffness, float damping,
            float forceLimit)
        {
            Rest = rest;
            Lower = lower;
            Upper = upper;
            ActionRange = actionRange;
            Stiffness = stiffness;
            Damping = damping;
            ForceLimit = forceLimit;
        }
    }

    [MenuItem("Tools/Horse/Build Training Player")]
    public static void BuildTrainingPlayer()
    {
        CreateScene(k_TrainingScene, k_TrainingHorses, false);
        PlayerBuild.Build("HorseTraining", k_TrainingScene);
    }

    [MenuItem("Tools/Horse/Build Run Player")]
    public static void BuildRunPlayer()
    {
        CreateScene(k_RunScene, k_RunHorses, true);
        PlayerBuild.Build("HorseRun", k_RunScene);
    }

    [MenuItem("Tools/Horse/Build Race Player")]
    public static void BuildRacePlayer()
    {
        var model = AssetDatabase.LoadAssetAtPath<ModelAsset>(k_ModelPath);
        if (model == null)
        {
            PlayerBuild.Fail($"no model at {k_ModelPath}");
            return;
        }
        var races = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "races"));
        Directory.CreateDirectory(Path.Combine(Application.dataPath, "StreamingAssets"));
        foreach (var pair in new[] { ("field16.csv", "field.csv"), ("tuning.json", "tuning.json") })
        {
            var source = Path.Combine(races, pair.Item1);
            if (!File.Exists(source))
            {
                PlayerBuild.Fail($"missing {source}");
                return;
            }
            File.Copy(source, Path.Combine(Application.dataPath, "StreamingAssets", pair.Item2), true);
        }

        var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
        SetPhysicsStep();
        NameLayer();
        var coat = Paint("Coat", new Color(0.45f, 0.27f, 0.14f));
        CreatePrefab(coat);
        var prefab = CreateRacePrefab(model);

        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.55f, 0.55f, 0.55f);
        var camera = Object.FindFirstObjectByType<Camera>();
        camera.farClipPlane = 800f;
        camera.gameObject.AddComponent<RaceCamera>();

        var director = new GameObject("Race").AddComponent<RaceDirector>();
        director.gameObject.AddComponent<RaceBoard>();
        var fields = new SerializedObject(director);
        fields.FindProperty("m_Prefab").objectReferenceValue = prefab;
        var brackets = fields.FindProperty("m_BracketMaterials");
        brackets.arraySize = k_BracketColours.Length;
        for (var i = 0; i < k_BracketColours.Length; i++)
        {
            brackets.GetArrayElementAtIndex(i).objectReferenceValue = Paint($"Bracket{i + 1}", k_BracketColours[i]);
        }
        fields.FindProperty("m_Turf").objectReferenceValue = Paint("Turf", new Color(0.25f, 0.5f, 0.2f));
        fields.FindProperty("m_Line").objectReferenceValue = Paint("Line", new Color(0.9f, 0.9f, 0.9f));
        fields.FindProperty("m_Grip").objectReferenceValue = Grip();
        fields.ApplyModifiedProperties();

        EditorSceneManager.SaveScene(scene, k_RaceScene);
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        PlayerBuild.Build("Race", k_RaceScene);
    }

    static GameObject CreateRacePrefab(ModelAsset model)
    {
        if (!AssetDatabase.IsValidFolder(k_RaceFolder)) AssetDatabase.CreateFolder("Assets", "Race");
        AssetDatabase.CopyAsset(k_PrefabPath, k_RacePrefabPath);
        var contents = PrefabUtility.LoadPrefabContents(k_RacePrefabPath);
        var agent = contents.GetComponent<HorseAgent>();
        agent.MaxStep = 0;
        agent.Racing = true;
        var behavior = contents.GetComponent<BehaviorParameters>();
        behavior.Model = model;
        behavior.BehaviorType = BehaviorType.InferenceOnly;
        behavior.DeterministicInference = true;
        var prefab = PrefabUtility.SaveAsPrefabAsset(contents, k_RacePrefabPath);
        PrefabUtility.UnloadPrefabContents(contents);
        return prefab;
    }

    static void CreateScene(string path, int horses, bool watchable)
    {
        var setup = watchable ? NewSceneSetup.DefaultGameObjects : NewSceneSetup.EmptyScene;
        var scene = EditorSceneManager.NewScene(setup, NewSceneMode.Single);
        // Assets are loaded only after NewScene, which unloads whatever was loaded before it.
        SetPhysicsStep();
        NameLayer();
        var coat = Paint("Coat", new Color(0.45f, 0.27f, 0.14f));
        var prefab = CreatePrefab(coat);
        var standing = prefab.GetComponent<HorseBody>().StandingHeight;
        var model = watchable ? AssetDatabase.LoadAssetAtPath<ModelAsset>(k_ModelPath) : null;
        if (watchable && model == null) Debug.Log($"[Build] no model at {k_ModelPath}, the horses will trot open-loop");

        CreateTrack(horses, watchable);
        for (var i = 0; i < horses; i++)
        {
            var horse = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            horse.name = $"Horse{i + 1}";
            horse.transform.position = new Vector3((i - (horses - 1) / 2f) * k_LaneWidth, standing, 0f);
            if (!watchable) continue;

            var bracket = Paint($"Bracket{i % k_BracketColours.Length + 1}", k_BracketColours[i % k_BracketColours.Length]);
            foreach (var renderer in horse.GetComponentsInChildren<MeshRenderer>())
            {
                if (renderer.sharedMaterial != coat) continue;
                renderer.sharedMaterial = bracket;
                PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            }
            // No time limit here, so the horses keep going down the track instead of starting over.
            var agent = horse.GetComponent<HorseAgent>();
            agent.Pace = Mathf.Lerp(k_SlowestRunPace, k_FastestRunPace, i / (horses - 1f));
            agent.MaxStep = 0;
            PrefabUtility.RecordPrefabInstancePropertyModifications(agent);
            if (model == null) continue;
            var behavior = horse.GetComponent<BehaviorParameters>();
            behavior.Model = model;
            behavior.BehaviorType = BehaviorType.InferenceOnly;
            behavior.DeterministicInference = true;
            PrefabUtility.RecordPrefabInstancePropertyModifications(behavior);
        }

        if (watchable)
        {
            // Flat ambient light needs no baked lighting, which a command-line build does not produce.
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.55f, 0.55f);
            var camera = Object.FindFirstObjectByType<Camera>();
            camera.farClipPlane = 800f;
            camera.gameObject.AddComponent<ChaseCamera>();
            new GameObject("Evaluation").AddComponent<HorseEvaluation>();
        }
        EditorSceneManager.SaveScene(scene, path);
        AssetDatabase.SaveAssets();
    }

    static GameObject CreatePrefab(Material coat)
    {
        var dark = Paint("Hoof", new Color(0.1f, 0.1f, 0.1f));
        var grip = Grip();

        var root = new GameObject("Horse");
        var trunk = root.AddComponent<ArticulationBody>();
        trunk.mass = k_TrunkMass;
        trunk.automaticCenterOfMass = false;
        trunk.centerOfMass = k_CentreOfMass;
        trunk.solverIterations = 16;
        trunk.solverVelocityIterations = 4;

        Box(root.transform, "Trunk", Vector3.zero, Quaternion.identity, k_TrunkSize, coat);
        Box(root.transform, "Neck", new Vector3(0f, 0.515f, 0.965f), Quaternion.Euler(-45f, 0f, 0f),
            new Vector3(0.22f, 0.32f, 0.8f), coat);
        Box(root.transform, "Head", new Vector3(0f, 0.665f, 1.394f), Quaternion.Euler(35f, 0f, 0f),
            new Vector3(0.18f, 0.24f, 0.55f), coat);
        var tail = Box(root.transform, "Tail", new Vector3(0f, 0f, -0.82f), Quaternion.Euler(-12f, 0f, 0f),
            new Vector3(0.08f, 0.55f, 0.08f), dark);
        Object.DestroyImmediate(tail.GetComponent<Collider>());

        var joints = new ArticulationBody[HorseBody.JointCount];
        var hooves = new Transform[HorseBody.LegCount];
        var restAngles = new float[HorseBody.JointCount];
        var actionRanges = new float[HorseBody.JointCount];
        var shin = k_LowerLength - k_HoofRadius;
        for (var i = 0; i < HorseBody.LegCount; i++)
        {
            var leg = (Leg)i;
            var fore = leg == Leg.LeftFore || leg == Leg.RightFore;
            var left = leg == Leg.LeftFore || leg == Leg.LeftHind;
            var hipPlan = fore ? k_ForeHip : k_HindHip;
            var kneePlan = fore ? k_ForeKnee : k_Hock;

            var hip = new Vector3(left ? -k_HipSide : k_HipSide, -k_HipDrop, fore ? k_HipFore : -k_HipFore);
            var upper = Link(root.transform, $"{leg}Upper", hip, k_UpperMass, hipPlan);
            Box(upper.transform, "Shape", new Vector3(0f, -k_UpperLength / 2f, 0f), Quaternion.identity,
                new Vector3(0.12f, k_UpperLength, 0.14f), coat);

            var lower = Link(upper.transform, $"{leg}Lower", new Vector3(0f, -k_UpperLength, 0f), k_LowerMass, kneePlan);
            Box(lower.transform, "Shape", new Vector3(0f, -shin / 2f, 0f), Quaternion.identity,
                new Vector3(0.09f, shin, 0.1f), coat);

            var hoof = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            hoof.name = "Hoof";
            hoof.transform.SetParent(lower.transform, false);
            hoof.transform.localPosition = new Vector3(0f, -shin, 0f);
            hoof.transform.localScale = Vector3.one * (2f * k_HoofRadius);
            hoof.GetComponent<MeshRenderer>().sharedMaterial = dark;
            hoof.GetComponent<Collider>().sharedMaterial = grip;

            joints[2 * i] = upper;
            joints[2 * i + 1] = lower;
            hooves[i] = hoof.transform;
            restAngles[2 * i] = hipPlan.Rest;
            restAngles[2 * i + 1] = kneePlan.Rest;
            actionRanges[2 * i] = hipPlan.ActionRange;
            actionRanges[2 * i + 1] = kneePlan.ActionRange;
        }
        foreach (var part in root.GetComponentsInChildren<Transform>())
        {
            part.gameObject.layer = HorseBody.Layer;
        }

        // Fore and hind legs rest at mirrored angles, so one leg gives the standing height of all four.
        var upperTilt = k_ForeHip.Rest * Mathf.Deg2Rad;
        var lowerTilt = (k_ForeHip.Rest + k_ForeKnee.Rest) * Mathf.Deg2Rad;
        var standing = k_HipDrop + k_UpperLength * Mathf.Cos(upperTilt) + shin * Mathf.Cos(lowerTilt) + k_HoofRadius;

        root.AddComponent<HorseBody>().Assemble(trunk, joints, hooves, k_HoofRadius, restAngles, actionRanges, standing);
        root.AddComponent<HorseAgent>().MaxStep = Mathf.RoundToInt(k_EpisodeSeconds / k_PhysicsStep);
        var behavior = root.GetComponent<BehaviorParameters>();
        behavior.BehaviorName = "Horse";
        behavior.BrainParameters.VectorObservationSize = HorseAgent.ObservationSize;
        behavior.BrainParameters.ActionSpec = ActionSpec.MakeContinuous(HorseBody.JointCount);
        root.AddComponent<DecisionRequester>().DecisionPeriod = k_DecisionPeriod;

        var prefab = PrefabUtility.SaveAsPrefabAsset(root, k_PrefabPath);
        Object.DestroyImmediate(root);
        return prefab;
    }

    static ArticulationBody Link(Transform parent, string name, Vector3 pivot, float mass, JointPlan plan)
    {
        var link = new GameObject(name);
        link.transform.SetParent(parent, false);
        link.transform.localPosition = pivot;
        var body = link.AddComponent<ArticulationBody>();
        body.jointType = ArticulationJointType.RevoluteJoint;
        body.anchorPosition = Vector3.zero;
        body.anchorRotation = Quaternion.identity;
        body.twistLock = ArticulationDofLock.LimitedMotion;
        body.mass = mass;
        body.jointFriction = 0f;
        body.xDrive = new ArticulationDrive
        {
            driveType = ArticulationDriveType.Force,
            lowerLimit = plan.Lower,
            upperLimit = plan.Upper,
            stiffness = plan.Stiffness,
            damping = plan.Damping,
            forceLimit = plan.ForceLimit,
            target = plan.Rest,
        };
        return body;
    }

    static GameObject Box(Transform parent, string name, Vector3 centre, Quaternion rotation, Vector3 size,
        Material material)
    {
        var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.name = name;
        box.transform.SetParent(parent, false);
        box.transform.localPosition = centre;
        box.transform.localRotation = rotation;
        box.transform.localScale = size;
        box.GetComponent<MeshRenderer>().sharedMaterial = material;
        return box;
    }

    static void CreateTrack(int lanes, bool markers)
    {
        var width = lanes * k_LaneWidth + 2f * k_TrackMargin;
        var track = Box(null, "Track", new Vector3(0f, -0.5f, k_TrackLength / 2f - k_TrackLead), Quaternion.identity,
            new Vector3(width, 1f, k_TrackLength), Paint("Turf", new Color(0.25f, 0.5f, 0.2f)));
        track.GetComponent<Collider>().sharedMaterial = Grip();
        if (!markers) return;

        var line = Paint("Line", new Color(0.9f, 0.9f, 0.9f));
        var parent = new GameObject("Markers").transform;
        for (var z = 0f; z < k_TrackLength - k_TrackLead; z += k_MarkerSpacing)
        {
            var marker = Box(parent, $"{z:F0}m", new Vector3(0f, 0.005f, z), Quaternion.identity,
                new Vector3(width, 0.01f, 0.15f), line);
            Object.DestroyImmediate(marker.GetComponent<Collider>());
        }
    }

    static Material Paint(string name, Color colour)
    {
        var path = $"{k_Look}/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, path);
        }
        material.color = colour;
        EditorUtility.SetDirty(material);
        return material;
    }

    static PhysicsMaterial Grip()
    {
        var path = $"{k_Look}/Grip.physicMaterial";
        var grip = AssetDatabase.LoadAssetAtPath<PhysicsMaterial>(path);
        if (grip == null)
        {
            grip = new PhysicsMaterial();
            AssetDatabase.CreateAsset(grip, path);
        }
        grip.staticFriction = 1f;
        grip.dynamicFriction = 1f;
        grip.bounciness = 0f;
        EditorUtility.SetDirty(grip);
        return grip;
    }

    // Assigning Time.fixedDeltaTime from an editor script does not reach the settings file,
    // so the stored value is written directly. The file keeps the step as a tick count.
    static void SetPhysicsStep()
    {
        var time = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TimeManager.asset")[0]);
        var step = time.FindProperty("Fixed Timestep");
        var rate = step.FindPropertyRelative("m_Rate");
        var ticksPerSecond = (double)rate.FindPropertyRelative("m_Numerator").longValue
            / rate.FindPropertyRelative("m_Denominator").longValue;
        step.FindPropertyRelative("m_Count").longValue = (long)System.Math.Round(k_PhysicsStep * ticksPerSecond);
        time.ApplyModifiedProperties();
    }

    static void NameLayer()
    {
        var tags = new SerializedObject(AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/TagManager.asset")[0]);
        var layer = tags.FindProperty("layers").GetArrayElementAtIndex(HorseBody.Layer);
        if (layer.stringValue == "Horse") return;
        layer.stringValue = "Horse";
        tags.ApplyModifiedProperties();
    }
}
