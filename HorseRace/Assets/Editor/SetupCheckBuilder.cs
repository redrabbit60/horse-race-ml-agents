using Unity.InferenceEngine;
using Unity.MLAgents;
using Unity.MLAgents.Actuators;
using Unity.MLAgents.Policies;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SetupCheckBuilder
{
    const string k_ScenePath = "Assets/SetupCheck/SetupCheck.unity";
    const string k_ModelPath = "Assets/SetupCheck/SetupCheck.onnx";
    const int k_AgentCount = 8;

    [MenuItem("Tools/Setup Check/Build Training Player")]
    public static void BuildTrainingPlayer()
    {
        CreateScene(false);
        PlayerBuild.Build("SetupCheck", k_ScenePath);
    }

    [MenuItem("Tools/Setup Check/Build Inference Player")]
    public static void BuildInferencePlayer()
    {
        if (CreateScene(true)) PlayerBuild.Build("SetupCheckInference", k_ScenePath);
    }

    public static void ProbeTrainerConnection()
    {
        // The trainer pushes its time scale into the editor. Outside play mode that lands in the
        // project settings, so it is put back before the editor exits and saves them.
        var timeScale = Time.timeScale;
        var connected = Academy.Instance.IsCommunicatorOn;
        Debug.Log($"[SetupCheck] editor trainer connection {(connected ? "OK" : "FAILED")}");
        Academy.Instance.Dispose();
        Time.timeScale = timeScale;
        EditorApplication.Exit(connected ? 0 : 1);
    }

    static bool CreateScene(bool useTrainedModel)
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        // Load the model only after NewScene. A ModelAsset loaded before it compares equal to null
        // afterwards, so a null check would skip the assignment without any error.
        ModelAsset model = null;
        if (useTrainedModel)
        {
            model = AssetDatabase.LoadAssetAtPath<ModelAsset>(k_ModelPath);
            if (model == null)
            {
                PlayerBuild.Fail($"model not found at {k_ModelPath}");
                return false;
            }
        }
        for (var i = 0; i < k_AgentCount; i++)
        {
            var go = new GameObject($"SetupCheckAgent{i}");
            var agent = go.AddComponent<SetupCheckAgent>();
            agent.MaxStep = 30;
            var parameters = go.GetComponent<BehaviorParameters>();
            parameters.BehaviorName = "SetupCheck";
            parameters.BrainParameters.VectorObservationSize = 2;
            parameters.BrainParameters.ActionSpec = ActionSpec.MakeContinuous(1);
            if (useTrainedModel)
            {
                parameters.Model = model;
                parameters.BehaviorType = BehaviorType.InferenceOnly;
            }
            go.AddComponent<DecisionRequester>().DecisionPeriod = 1;
        }
        EditorSceneManager.SaveScene(scene, k_ScenePath);
        return true;
    }
}
