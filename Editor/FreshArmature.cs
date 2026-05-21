using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;

public sealed class FreshArmatureWindow : EditorWindow
{
    private static MethodInfo _setupHumanSkeletonMethod;

    private readonly List<GameObject> _models = new List<GameObject>();
    private Vector2 _scroll;
    private bool _busy;
    private string _statusText;
    private MessageType _statusType = MessageType.Info;

    private static readonly Color DropZoneNormal = new Color(0.18f, 0.18f, 0.18f, 0.6f);
    private static readonly Color DropZoneHover = new Color(0.3f, 0.55f, 0.85f, 0.6f);

    [MenuItem("Tools/RubyNouille/FreshArmature")]
    private static void Open() => GetWindow<FreshArmatureWindow>("Fresh Armature");

    private void OnGUI()
    {
        DrawDropZone();
        DrawModelList();
        DrawActionBar();
        DrawStatus();
    }

    private void DrawDropZone()
    {
        var rect = GUILayoutUtility.GetRect(0, 80, GUILayout.ExpandWidth(true));
        var hovering = rect.Contains(Event.current.mousePosition);

        EditorGUI.DrawRect(rect, hovering ? DropZoneHover : DropZoneNormal);

        var style = new GUIStyle(EditorStyles.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontSize = 13,
            normal = { textColor = hovering ? Color.white : new Color(0.7f, 0.7f, 0.7f) }
        };

        GUI.Label(rect, _models.Count == 0 ? "Drop FBX models here" : "Drop more FBX models here", style);

        HandleDragAndDrop(rect);
    }

    private void HandleDragAndDrop(Rect dropRect)
    {
        var evt = Event.current;

        switch (evt.type)
        {
            case EventType.DragUpdated:
            case EventType.DragPerform:
                if (!dropRect.Contains(evt.mousePosition)) return;

                DragAndDrop.visualMode = DragAndDrop.objectReferences.Any(IsFBX)
                    ? DragAndDropVisualMode.Copy
                    : DragAndDropVisualMode.Rejected;

                if (evt.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();

                    foreach (var obj in DragAndDrop.objectReferences)
                    {
                        if (IsFBX(obj) && !_models.Contains(obj as GameObject))
                            _models.Add(obj as GameObject);
                    }

                    _statusText = string.Empty;
                }

                evt.Use();
                break;
        }
    }

    private void DrawModelList()
    {
        if (_models.Count == 0) return;

        EditorGUILayout.Space(4);
        _scroll = EditorGUILayout.BeginScrollView(_scroll, GUILayout.ExpandHeight(true));

        for (int i = _models.Count - 1; i >= 0; i--)
        {
            var model = _models[i];

            using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
            {
                var icon = AssetDatabase.GetCachedIcon(AssetDatabase.GetAssetPath(model));
                GUILayout.Label(icon, GUILayout.Width(20), GUILayout.Height(20));
                EditorGUILayout.LabelField(model.name, EditorStyles.label);

                if (GUILayout.Button("\u2715", EditorStyles.miniButton, GUILayout.Width(22)))
                {
                    _models.RemoveAt(i);
                }
            }
        }

        EditorGUILayout.EndScrollView();

        using (new EditorGUILayout.HorizontalScope())
        {
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Clear All", EditorStyles.miniButton))
            {
                _models.Clear();
                _statusText = string.Empty;
            }
        }
    }

    private void DrawActionBar()
    {
        EditorGUILayout.Space(6);

        using (new EditorGUI.DisabledScope(_busy || _models.Count == 0))
        {
            if (GUILayout.Button("Refresh armature", GUILayout.Height(32)))
            {
                RefreshArmatures();
            }
        }
    }

    private void DrawStatus()
    {
        if (string.IsNullOrEmpty(_statusText)) return;

        EditorGUILayout.Space(4);
        EditorGUILayout.HelpBox(_statusText, _statusType);
    }

    private void RefreshArmatures()
    {
        if (_busy) return;

        _busy = true;
        _statusText = string.Empty;
        _statusType = MessageType.Info;
        Repaint();

        try
        {
            int total = _models.Count;
            int success = 0;
            int skipped = 0;

            for (int i = 0; i < total; i++)
            {
                var model = _models[i];
                if (model == null) { skipped++; continue; }

                if (EditorUtility.DisplayCancelableProgressBar("Refresh armature", model.name, (float)i / total))
                {
                    _statusText = $"Canceled after {i} model(s).";
                    _statusType = MessageType.Warning;
                    return;
                }

                var importer = AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(model)) as ModelImporter;
                if (importer == null) { skipped++; continue; }

                if (TryResetImporterAvatar(importer, out string msg))
                    success++;
                else
                {
                    skipped++;
                    if (!string.IsNullOrEmpty(msg))
                    {
                        _statusText = msg;
                        _statusType = MessageType.Warning;
                    }
                }
            }

            if (success > 0 && skipped == 0)
            {
                _statusText = success == 1
                    ? "Avatar armature reset for 1 model."
                    : $"Avatar armature reset for {success} models.";
                _statusType = MessageType.Info;
            }
            else if (success > 0)
            {
                _statusText = $"{success} reset, {skipped} skipped.";
                _statusType = MessageType.Warning;
            }
            else if (string.IsNullOrEmpty(_statusText))
            {
                _statusText = "Nothing was reset.";
                _statusType = MessageType.Warning;
            }
        }
        catch (Exception ex)
        {
            _statusText = ex.Message;
            _statusType = MessageType.Error;
        }
        finally
        {
            EditorUtility.ClearProgressBar();
            _busy = false;
            Repaint();
            SceneView.RepaintAll();
        }
    }

    private static bool TryResetImporterAvatar(ModelImporter importer, out string message)
    {
        message = string.Empty;

        if (importer == null) { message = "Importer is null."; return false; }
        if (importer.animationType != ModelImporterAnimationType.Human)
        {
            message = $"{importer.assetPath}: not a humanoid rig.";
            return false;
        }

        var modelRoot = AssetDatabase.LoadAssetAtPath<GameObject>(importer.assetPath);
        if (modelRoot == null) { message = $"{importer.assetPath}: model root not found."; return false; }

        var setupMethod = GetSetupHumanSkeletonMethod();
        if (setupMethod == null) { message = "Unity internal Avatar setup method not found."; return false; }

        object[] args = { modelRoot, Array.Empty<HumanBone>(), null, null };

        try { setupMethod.Invoke(null, args); }
        catch (TargetInvocationException tie) { message = tie.InnerException?.Message ?? tie.Message; return false; }
        catch (Exception ex) { message = ex.Message; return false; }

        var humanBones = args[1] as HumanBone[];
        var skeletonBones = args[2] as SkeletonBone[];
        var hasTranslationDoF = args[3] is bool b && b;

        if (humanBones == null || skeletonBones == null)
        {
            message = $"{importer.assetPath}: failed to sample avatar pose.";
            return false;
        }

        var description = importer.humanDescription;
        description.human = humanBones;
        description.skeleton = skeletonBones;
        description.hasTranslationDoF = hasTranslationDoF;
        importer.humanDescription = description;

        EditorUtility.SetDirty(importer);
        importer.SaveAndReimport();

        message = $"{importer.assetPath}: avatar pose reset.";
        return true;
    }

    private static MethodInfo GetSetupHumanSkeletonMethod()
    {
        if (_setupHumanSkeletonMethod != null) return _setupHumanSkeletonMethod;

        var type = typeof(Editor).Assembly.GetType("UnityEditor.AvatarSetupTool");
        if (type == null) return null;

        _setupHumanSkeletonMethod = type.GetMethod("SetupHumanSkeleton", BindingFlags.NonPublic | BindingFlags.Static);
        return _setupHumanSkeletonMethod;
    }

    private static bool IsFBX(UnityEngine.Object obj)
    {
        if (!(obj is GameObject go)) return false;
        var path = AssetDatabase.GetAssetPath(go);
        return path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
    }
}
