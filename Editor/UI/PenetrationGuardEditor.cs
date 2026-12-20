using UnityEditor;
using UnityEngine;

namespace PenetrationPrevention.Editor
{
    [CustomEditor(typeof(PhysBonePenetrationGuard))]
    public class PenetrationGuardEditor : UnityEditor.Editor
    {
        private PerformanceBudgetReport _cachedPerf;
        private double _lastPerfCalcTime;
        private bool _showAdvancedFoldout = false;

        public override void OnInspectorGUI()
        {
            var guard = (PhysBonePenetrationGuard)target;
            serializedObject.Update();

            if (EditorApplication.timeSinceStartup - _lastPerfCalcTime > 0.6)
            {
                _cachedPerf = PhysBoneAnalyzer.EstimatePerformanceStats(guard);
                _lastPerfCalcTime = EditorApplication.timeSinceStartup;
            }

            float prevLabelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(EditorGUIUtility.currentViewWidth * 0.50f, 150f, 230f);

                // ステータス概要
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("PhysBone 貫通ガード（NDMF 非破壊）", EditorStyles.boldLabel);
                int enabledRules = 0;
                foreach (var r in guard.physBoneRules)
                {
                    if (r != null && r.enabled && r.targetPhysBone != null) enabledRules++;
                }

                EditorGUILayout.LabelField(
                    $"選択 PhysBone: {enabledRules} / {guard.physBoneRules.Count} 個　|　使用コライダー: {_cachedPerf.GeneratedColliders} 個　|　PC ランク予測: {_cachedPerf.OverallDynamicsRank}",
                    EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.LabelField(
                    "チェックした PhysBone とその使用コライダーだけを非破壊で適用します（Limit は変更しません）。",
                    EditorStyles.wordWrappedMiniLabel);
                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(4);

                // 1. 強さ 3 ボタン
                EditorGUILayout.LabelField("貫通防止の強さ（押すだけで自動反映）", EditorStyles.miniBoldLabel);
                EditorGUILayout.BeginHorizontal();
                DrawPresetButton(guard, GuardTuningPreset.Natural, "自然（推奨）", "元の揺れを邪魔せず自然に防ぎます。");
                DrawPresetButton(guard, GuardTuningPreset.Balanced, "標準", "自然さと貫通防止のバランス設定。");
                DrawPresetButton(guard, GuardTuningPreset.Strict, "しっかり", "激しい動きでも貫通を強く抑えます。");
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.Space(4);

                // 2. よく使う微調整だけ（2スライダー + 2チェック）
                var settingsProp = serializedObject.FindProperty("settings");
                bool refitChanged = false;
                bool analyzeChanged = false;

                EditorGUI.BeginChangeCheck();
                var padProp = settingsProp.FindPropertyRelative("globalPadding");
                float padMm = EditorGUILayout.Slider(
                    new GUIContent("コライダー大きさ (mm)", "マイナスで控えめ、プラスで大きめ。動かすと自動で反映されます。"),
                    padProp.floatValue * 1000f, -15f, 15f);
                if (EditorGUI.EndChangeCheck())
                {
                    padProp.floatValue = padMm * 0.001f;
                    analyzeChanged = true;
                }

                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(
                    settingsProp.FindPropertyRelative("radiusThicknessRatio"),
                    new GUIContent("PhysBone 半径の強さ", "揺れもの側の衝突半径（Radius）の太さ割合。"));
                if (EditorGUI.EndChangeCheck()) analyzeChanged = true;

                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(
                    settingsProp.FindPropertyRelative("separateOutfitColliders"),
                    new GUIContent("服の脱ぎ着に連動する", "素体と衣装のコライダーを分離し、服を脱いだ時に元の服のコライダーが自動で消えるようにします。"));
                EditorGUILayout.PropertyField(
                    settingsProp.FindPropertyRelative("avoidPhysBoneRoots"),
                    new GUIContent("付け根にコライダーを入れない", "PhysBone の生え際・ウエスト等の付け根にコライダーが重ならないようにします。"));
                if (EditorGUI.EndChangeCheck()) refitChanged = true;

                EditorGUILayout.PropertyField(
                    serializedObject.FindProperty("showColliderGizmos"),
                    new GUIContent("SceneView にコライダー表示"));
                EditorGUILayout.PropertyField(
                    serializedObject.FindProperty("showPhysBoneGizmos"),
                    new GUIContent("SceneView に PB 半径を表示"));

                EditorGUILayout.Space(4);

                if (GUILayout.Button("専用ウィンドウ（かんたん設定・テスト確認）を開く", GUILayout.Height(28)))
                {
                    PenetrationGuardWindow.OpenFor(guard);
                }

                EditorGUILayout.Space(4);

                // 3. 折りたたみ詳細設定
                _showAdvancedFoldout = EditorGUILayout.Foldout(_showAdvancedFoldout, "詳細設定（通常は変更不要）", true);
                if (_showAdvancedFoldout)
                {
                    EditorGUILayout.BeginVertical(EditorStyles.helpBox);

                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("rootAvoidanceMargin"), new GUIContent("付け根回避距離 (m)"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("useEllipticalDualCapsules"), new GUIContent("胴体・腰を2本フィット"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("jointBridgeOverlap"), new GUIContent("関節つなぎ重ね率"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("fitQuantile"), new GUIContent("メッシュフィット率"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("detectBreastBones"), new GUIContent("胸ボーン自動検出"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("includeExtremities"), new GUIContent("手・足先も含める"));
                    if (EditorGUI.EndChangeCheck()) refitChanged = true;

                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("proximityMargin"), new GUIContent("紐づけ距離余白 (m)"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("maxCollidersPerPhysBone"), new GUIContent("PB 最大コライダー数"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("rootRadiusTaper"), new GUIContent("根元の半径を0にする"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("clampRadiusToRestClearance"), new GUIContent("静止時の隙間内に制限"));
                    if (EditorGUI.EndChangeCheck()) analyzeChanged = true;

                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("autoUpdateOnEdit"), new GUIContent("編集時に自動更新"));
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("autoRefitOnBuild"), new GUIContent("ビルド時に自動再フィット"));
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("showPhysBoneGizmos"), new GUIContent("PhysBone 半径を表示"));

                    EditorGUILayout.Space(4);
                    if (GUILayout.Button("今すぐ手動で再フィット＆解析", GUILayout.Height(22)))
                    {
                        if (PenetrationSimulator.IsPreviewActive) PenetrationSimulator.StopPreview();
                        Undo.RecordObject(guard, "手動再フィット＆解析");
                        MeshColliderFitter.AutoFitColliders(guard, preserveManualOverrides: true);
                        PhysBoneAnalyzer.AnalyzeAllPhysBones(guard, preserveExistingManualRules: true);
                        EditorUtility.SetDirty(guard);
                        _cachedPerf = PhysBoneAnalyzer.EstimatePerformanceStats(guard);
                        SceneView.RepaintAll();
                    }

                    EditorGUILayout.EndVertical();
                }

                if (serializedObject.ApplyModifiedProperties())
                {
                    if (refitChanged)
                    {
                        GuardAutoUpdater.Schedule(guard, refitColliders: true, analyzePhysBones: true);
                    }
                    else if (analyzeChanged)
                    {
                        GuardAutoUpdater.Schedule(guard, refitColliders: false, analyzePhysBones: true);
                    }
                    SceneView.RepaintAll();
                }
            }
            finally
            {
                EditorGUIUtility.labelWidth = prevLabelWidth;
            }
        }

        private void DrawPresetButton(PhysBonePenetrationGuard guard, GuardTuningPreset preset, string label, string tooltip)
        {
            bool active = guard.activePreset == preset;
            var prevBg = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.35f, 0.72f, 1f);
            if (GUILayout.Button(new GUIContent(label, tooltip), GUILayout.Height(26)))
            {
                ApplyPresetFromInspector(guard, preset);
            }
            GUI.backgroundColor = prevBg;
        }

        private void ApplyPresetFromInspector(PhysBonePenetrationGuard guard, GuardTuningPreset preset)
        {
            if (PenetrationSimulator.IsPreviewActive) PenetrationSimulator.StopPreview();
            Undo.RecordObject(guard, $"強さプリセット適用 ({preset})");
            guard.activePreset = preset;
            guard.settings.ApplyPreset(preset);
            MeshColliderFitter.AutoFitColliders(guard, preserveManualOverrides: true);
            PhysBoneAnalyzer.AnalyzeAllPhysBones(guard, preserveExistingManualRules: true);
            EditorUtility.SetDirty(guard);
            _cachedPerf = PhysBoneAnalyzer.EstimatePerformanceStats(guard);
            SceneView.RepaintAll();
        }
    }
}
