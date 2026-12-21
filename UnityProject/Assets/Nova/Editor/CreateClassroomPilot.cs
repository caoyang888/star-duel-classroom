using System;
using System.IO;
using Nova.TvPilot;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Build.Reporting;
using UnityEngine;

internal static class CreateClassroomPilot
{
    private const string ScenePath = "Assets/Nova/Scenes/ClassroomTvPilot.unity";

    [MenuItem("NOVA/Create Classroom TV Pilot Scene")]
    private static void Create()
    {
        if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) EnsureScene();
    }

    private static void EnsureScene()
    {
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) != null)
        {
            EditorSceneManager.OpenScene(ScenePath);
            return;
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("NOVA TV Pilot", typeof(ClassroomPilotView));
        if (!EditorSceneManager.SaveScene(scene, ScenePath))
            throw new InvalidOperationException("Cannot save the classroom pilot scene.");
    }

    public static void ExportAndroidGradle()
    {
        var target = Environment.GetEnvironmentVariable("NOVA_TV_EXPORT_DIR");
        if (!Application.isBatchMode || string.IsNullOrWhiteSpace(target) || !Path.IsPathRooted(target) ||
            Directory.Exists(target) || File.Exists(target))
            throw new InvalidOperationException("Use the NOVA batch exporter with a new absolute Gradle directory.");
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            throw new InvalidOperationException("Run the locked editor with the Android build module and -buildTarget Android.");
        EnsureScene();
        EditorUserBuildSettings.exportAsGoogleAndroidProject = true;
        EditorUserBuildSettings.buildAppBundle = false;
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath },
            target = BuildTarget.Android,
            locationPathName = target,
            options = BuildOptions.Development
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException("NOVA Android Gradle export failed: " + report.summary.result);
    }
}
