using Nova.TvPilot;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

internal static class CreateClassroomPilot
{
    [MenuItem("NOVA/Create Classroom TV Pilot Scene")]
    private static void Create()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        const string path = "Assets/Nova/Scenes/ClassroomTvPilot.unity";
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(path) != null)
        {
            EditorSceneManager.OpenScene(path);
            return;
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("NOVA TV Pilot", typeof(ClassroomPilotView));
        EditorSceneManager.SaveScene(scene, path);
    }
}
