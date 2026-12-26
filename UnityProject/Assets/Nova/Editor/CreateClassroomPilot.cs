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

    private const string FontPath = "Assets/Nova/Content/Shared/Fonts/NotoSansCJKsc-Regular.otf";

    private static void EnsureScene(bool requireBundledFont = false)
    {
        var font = AssetDatabase.LoadAssetAtPath<Font>(FontPath);
        if (requireBundledFont && font == null)
            throw new InvalidOperationException("The locked simplified Chinese font did not import.");

        bool exists = AssetDatabase.LoadAssetAtPath<SceneAsset>(ScenePath) != null;
        var scene = exists
            ? EditorSceneManager.OpenScene(ScenePath)
            : EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        if (!exists)
            new GameObject("NOVA TV Pilot", typeof(ClassroomPilotView));

        if (font != null)
        {
            var view = UnityEngine.Object.FindObjectOfType<ClassroomPilotView>();
            if (view == null)
                throw new InvalidOperationException("The classroom pilot scene has no active view.");
            var binding = new SerializedObject(view);
            var field = binding.FindProperty("classroomFont");
            if (field == null)
                throw new InvalidOperationException("The classroom font field could not be found.");
            field.objectReferenceValue = font;
            binding.ApplyModifiedPropertiesWithoutUndo();
        }
        if ((!exists || scene.isDirty) && !EditorSceneManager.SaveScene(scene, ScenePath))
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
        EnsureScene(requireBundledFont: true);
        PlayerSettings.productName = "星穹对决 NOVA";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "net.novaclassroom.tv");
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel34;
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
