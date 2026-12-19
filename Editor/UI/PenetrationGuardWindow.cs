using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace PenetrationPrevention.Editor
{
    public class PenetrationGuardWindow : EditorWindow
    {
        private PhysBonePenetrationGuard _guard;
        private int _mainTab = 0;       // 0: かんたん設定, 1: 詳細調整
        private int _advancedSubTab = 0; // 0: コライダー個別, 1: PhysBone 個別, 2: 詳細パラメーター

        private Vector2 _easyScroll;
        private Vector2 _colliderListScroll;
        private Vector2 _colliderDetailScroll;
        private Vector2 _pbListScroll;
        private Vector2 _pbDetailScroll;
        private Vector2 _advancedParamScroll;

        private string _pbSearchQuery = "";
        private bool _showObstacleRenderersFoldout = false;
        private bool _showSwayOptionsFoldout = false;
        private PerformanceBudgetReport _perfReport;
        private double _lastPerfUpdate;

        private static GUIStyle _leftClippedButtonStyle;

        private static GUIStyle LeftButtonStyle
        {
            get
            {
                if (_leftClippedButtonStyle == null)
                {
                    _leftClippedButtonStyle = new GUIStyle(EditorStyles.label)
                    {
                        alignment = TextAnchor.MiddleLeft,
                        clipping = TextClipping.Clip
                    };
                }
                return _leftClippedButtonStyle;
            }
        }

        [MenuItem("Tools/貫通防止ツール/PhysBone 貫通ガード")]
        public static void OpenWindow()
        {
            var win = GetWindow<PenetrationGuardWindow>("PhysBone 貫通ガード");
            win.minSize = new Vector2(640f, 480f);
            win.TryAutoBindFromSelection();
            win.Show();
        }

        public static void OpenFor(PhysBonePenetrationGuard guard)
        {
            var win = GetWindow<PenetrationGuardWindow>("PhysBone 貫通ガード");
            win.minSize = new Vector2(640f, 480f);
            win.SetGuard(guard);
            win.Show();
        }

        private void OnEnable()
        {
            if (_guard == null) TryAutoBindFromSelection();
            PenetrationSceneOverlay.WindowTrackedGuard = _guard;
            Selection.selectionChanged += OnSelectionChanged;
            GuardAutoUpdater.OnAutoUpdated += OnGuardAutoUpdated;
        }

        private void OnDisable()
        {
            Selection.selectionChanged -= OnSelectionChanged;
            GuardAutoUpdater.OnAutoUpdated -= OnGuardAutoUpdated;
            if (PenetrationSceneOverlay.WindowTrackedGuard == _guard)
            {
                PenetrationSceneOverlay.WindowTrackedGuard = null;
            }
            if (PenetrationSimulator.IsPreviewActive && PenetrationSimulator.ActiveGuard == _guard)
            {
                PenetrationSimulator.StopPreview();
            }
            SceneView.RepaintAll();
        }

        private void OnGuardAutoUpdated(PhysBonePenetrationGuard updatedGuard)
        {
            if (updatedGuard == _guard)
            {
                RefreshPerformanceStats(force: true);
                Repaint();
            }
        }

        private void OnSelectionChanged()
        {
            if (_guard == null)
            {
                TryAutoBindFromSelection();
                Repaint();
            }
        }

        private void SetGuard(PhysBonePenetrationGuard guard)
        {
            if (_guard != guard && PenetrationSimulator.IsPreviewActive)
            {
                PenetrationSimulator.StopPreview();
            }
            _guard = guard;
            PenetrationSceneOverlay.WindowTrackedGuard = _guard;
            RefreshPerformanceStats(force: true);
            SceneView.RepaintAll();
            Repaint();
        }

        private void TryAutoBindFromSelection()
        {
            if (Selection.activeGameObject != null)
            {
                var found = Selection.activeGameObject.GetComponent<PhysBonePenetrationGuard>()
                            ?? Selection.activeGameObject.GetComponentInParent<PhysBonePenetrationGuard>()
                            ?? Selection.activeGameObject.GetComponentInChildren<PhysBonePenetrationGuard>(true);
                if (found != null)
                {
                    SetGuard(found);
                    return;
                }
            }

            var any = FindObjectOfType<PhysBonePenetrationGuard>();
            if (any != null)
            {
                SetGuard(any);
            }
        }

        private void RefreshPerformanceStats(bool force = false)
        {
            if (_guard == null) return;
            if (force || EditorApplication.timeSinceStartup - _lastPerfUpdate > 0.75)
            {
                _perfReport = PhysBoneAnalyzer.EstimatePerformanceStats(_guard);
                _lastPerfUpdate = EditorApplication.timeSinceStartup;
            }
        }

        private void OnGUI()
        {
            DrawTopBar();

            if (_guard == null)
            {
                DrawEmptyState();
                return;
            }

            RefreshPerformanceStats();

            // メイン 2 タブ（普段は「かんたん設定」だけで完結）
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            string[] mainTabs =
            {
                "かんたん設定",
                $"詳細調整（コライダー {_guard.colliderSpecs.Count} / PB {_guard.physBoneRules.Count}）"
            };
            int nextMain = GUILayout.Toolbar(_mainTab, mainTabs, EditorStyles.toolbarButton);
            if (nextMain != _mainTab)
            {
                _mainTab = nextMain;
                SceneView.RepaintAll();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4);

            if (_mainTab == 0)
            {
                DrawEasyModeTab();
            }
            else
            {
                DrawAdvancedTab();
            }
        }

        private void DrawTopBar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            EditorGUILayout.LabelField("対象", GUILayout.Width(34));
            var picked = (PhysBonePenetrationGuard)EditorGUILayout.ObjectField(
                _guard, typeof(PhysBonePenetrationGuard), true, GUILayout.MinWidth(150));
            if (picked != _guard)
            {
                SetGuard(picked);
            }

            if (GUILayout.Button("選択アバターに適用", EditorStyles.toolbarButton, GUILayout.Width(130)))
            {
                AttachToSelectedAvatar();
            }

            GUILayout.FlexibleSpace();

            if (_guard != null)
            {
                EditorGUI.BeginChangeCheck();
                bool nextAuto = GUILayout.Toggle(
                    _guard.settings.autoUpdateOnEdit,
                    new GUIContent(_guard.settings.autoUpdateOnEdit ? "自動更新: ON" : "自動更新: OFF", "設定変更時に自動で再フィット・再解析します。"),
                    EditorStyles.toolbarButton,
                    GUILayout.Width(94));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_guard, "自動更新切替");
                    _guard.settings.autoUpdateOnEdit = nextAuto;
                    EditorUtility.SetDirty(_guard);
                }
            }
            EditorGUILayout.EndHorizontal();
        }

        private void DrawEmptyState()
        {
            GUILayout.FlexibleSpace();
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(460));
            EditorGUILayout.LabelField("かんたん 3 ステップで PhysBone 貫通対策", EditorStyles.boldLabel);
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField(
                "1. Hierarchy でアバターを選択して下のボタンを押す\n" +
                "2. 「自然 / 標準 / しっかり」から好みの強さを選ぶ\n" +
                "3. 座り・しゃがみポーズで確認して完了（NDMF 非破壊）",
                EditorStyles.wordWrappedLabel);
            EditorGUILayout.Space(10);
            if (GUILayout.Button("選択中のアバターに適用して自動セットアップ", GUILayout.Height(34)))
            {
                AttachToSelectedAvatar();
            }
            EditorGUILayout.EndVertical();
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
        }

        private void AttachToSelectedAvatar()
        {
            if (Selection.activeGameObject == null)
            {
                EditorUtility.DisplayDialog("アバターを選択してください", "先に Hierarchy で対象のアバターを選択してから押してください。", "OK");
                return;
            }

            GameObject targetGo = Selection.activeGameObject;
            var anim = targetGo.GetComponentInParent<Animator>() ?? targetGo.GetComponentInChildren<Animator>(true);
            if (anim != null && anim.isHuman)
            {
                targetGo = anim.gameObject;
            }

            var existing = targetGo.GetComponent<PhysBonePenetrationGuard>();
            if (existing == null)
            {
                existing = Undo.AddComponent<PhysBonePenetrationGuard>(targetGo);
                existing.activePreset = GuardTuningPreset.Natural;
                existing.settings.ApplyPreset(GuardTuningPreset.Natural);
            }

            SetGuard(existing);
            if (existing.colliderSpecs.Count == 0)
            {
                RunFullAutoSetup(preserveManual: true);
            }
        }

        private void ApplyPresetAndRebuild(GuardTuningPreset preset)
        {
            if (_guard == null) return;
            bool wasPreview = PenetrationSimulator.IsPreviewActive && PenetrationSimulator.ActiveGuard == _guard;
            var savedPose = PenetrationSimulator.CurrentPose;
            float savedBlend = PenetrationSimulator.PoseBlend;

            if (wasPreview) PenetrationSimulator.StopPreview();

            Undo.RecordObject(_guard, $"強さプリセット適用 ({preset})");
            _guard.activePreset = preset;
            _guard.settings.ApplyPreset(preset);
            MeshColliderFitter.AutoFitColliders(_guard, preserveManualOverrides: true);
            PhysBoneAnalyzer.AnalyzeAllPhysBones(_guard, preserveExistingManualRules: true);
            EditorUtility.SetDirty(_guard);
            RefreshPerformanceStats(force: true);

            if (wasPreview)
            {
                PenetrationSimulator.BeginOrUpdatePreview(_guard, savedPose, savedBlend, runScan: true);
            }

            SceneView.RepaintAll();
            Repaint();
        }

        private void RunFullAutoSetup(bool preserveManual)
        {
            if (_guard == null) return;
            if (PenetrationSimulator.IsPreviewActive) PenetrationSimulator.StopPreview();

            Undo.RecordObject(_guard, "PhysBone 貫通ガード 再フィット");
            MeshColliderFitter.AutoFitColliders(_guard, preserveManualOverrides: preserveManual);
            PhysBoneAnalyzer.AnalyzeAllPhysBones(_guard, preserveExistingManualRules: preserveManual);
            EditorUtility.SetDirty(_guard);
            RefreshPerformanceStats(force: true);
            SceneView.RepaintAll();
            Repaint();
        }

        // =====================================================================
        // メインタブ 1: かんたん設定（ポチ、ポチ、ポチ。で完結）
        // =====================================================================
        private void DrawEasyModeTab()
        {
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(position.width * 0.36f, 175f, 240f);
                _easyScroll = EditorGUILayout.BeginScrollView(_easyScroll);

                // ステータス 1 行バー
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                string avatarName = _guard.GetAvatarRoot() != null ? _guard.GetAvatarRoot().name : _guard.name;
                EditorGUILayout.LabelField($"対象アバター: {avatarName}", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                var prevColor = GUI.color;
                GUI.color = GetRankColor(_perfReport.OverallDynamicsRank);
                EditorGUILayout.LabelField($"PC ランク予測: {_perfReport.OverallDynamicsRank}", EditorStyles.boldLabel, GUILayout.Width(175));
                GUI.color = prevColor;
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.LabelField(
                    $"コライダー {_perfReport.TotalColliders} 個（生成 {_perfReport.GeneratedColliders}）　|　対象 PhysBone {_guard.physBoneRules.Count} 個　|　衝突チェック {_perfReport.TotalCollisionChecks}",
                    EditorStyles.miniLabel);
                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(6);

                // STEP 1: 強さを選ぶ（1 ポチ）
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("ステップ 1：貫通防止の強さを選ぶ", EditorStyles.boldLabel);
                EditorGUILayout.Space(2);
                EditorGUILayout.BeginHorizontal();
                DrawPresetButton(GuardTuningPreset.Natural, "自然（元動き優先）", "おすすめ。元の揺れを邪魔せず、付け根を避けて自然に貫通を防ぎます。");
                DrawPresetButton(GuardTuningPreset.Balanced, "標準（バランス）", "動きの自然さと貫通防止の中間設定。");
                DrawPresetButton(GuardTuningPreset.Strict, "しっかり（貫通優先）", "激しい動きでも貫通を強く抑えます。");
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.Space(8);

                // 微調整スライダー 2 本 + 最小チェック 2 個（触ると即自動反映）
                var so = new SerializedObject(_guard);
                so.Update();
                var settingsProp = so.FindProperty("settings");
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
                    new GUIContent("PhysBone 半径の強さ", "揺れもの側の当たり判定（Radius）の太さ。Limit（角度制限）は変更しません。"));
                if (EditorGUI.EndChangeCheck()) analyzeChanged = true;

                EditorGUILayout.Space(4);
                EditorGUILayout.BeginHorizontal();
                EditorGUI.BeginChangeCheck();
                var avoidProp = settingsProp.FindPropertyRelative("avoidPhysBoneRoots");
                bool nextAvoid = EditorGUILayout.ToggleLeft(
                    new GUIContent("付け根にコライダーを入れない", "髪・スカート・袖などの付け根にコライダーが来ないように自動回避します。"),
                    avoidProp.boolValue,
                    GUILayout.MinWidth(210));
                if (EditorGUI.EndChangeCheck())
                {
                    avoidProp.boolValue = nextAvoid;
                    refitChanged = true;
                }

                var gizmoProp = so.FindProperty("showColliderGizmos");
                gizmoProp.boolValue = EditorGUILayout.ToggleLeft(
                    new GUIContent("SceneView にコライダーを表示", "フィットされたコライダーを SceneView に表示します。"),
                    gizmoProp.boolValue,
                    GUILayout.MinWidth(190));
                EditorGUILayout.EndHorizontal();

                if (so.ApplyModifiedProperties())
                {
                    if (refitChanged)
                    {
                        GuardAutoUpdater.Schedule(_guard, refitColliders: true, analyzePhysBones: true);
                    }
                    else if (analyzeChanged)
                    {
                        GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
                    }
                    SceneView.RepaintAll();
                }

                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(6);

                // STEP 2: ポーズで確認（1 ポチ）
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField("ステップ 2：ポーズで確認（元のデータは汚れません）", EditorStyles.boldLabel);
                GUILayout.FlexibleSpace();
                if (PenetrationSimulator.IsPreviewActive)
                {
                    if (GUILayout.Button("元の姿勢に戻す", GUILayout.Width(115), GUILayout.Height(20)))
                    {
                        PenetrationSimulator.StopPreview();
                    }
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.Space(4);
                var quickPoses = new[]
                {
                    TestPosePreset.Rest,
                    TestPosePreset.Sit,
                    TestPosePreset.Crouch,
                    TestPosePreset.LeanForward,
                    TestPosePreset.Stride,
                    TestPosePreset.ArmsUp
                };

                EditorGUILayout.BeginHorizontal();
                for (int i = 0; i < quickPoses.Length; i++)
                {
                    var preset = quickPoses[i];
                    bool active = PenetrationSimulator.IsPreviewActive && PenetrationSimulator.CurrentPose == preset;
                    var prevBg = GUI.backgroundColor;
                    if (active) GUI.backgroundColor = new Color(0.35f, 0.72f, 1f);
                    if (GUILayout.Button(GuardLabelsJa.PoseName(preset), GUILayout.Height(26)))
                    {
                        if (preset == TestPosePreset.Rest && !PenetrationSimulator.SimulateSway)
                        {
                            PenetrationSimulator.StopPreview();
                        }
                        else
                        {
                            PenetrationSimulator.BeginOrUpdatePreview(_guard, preset, 1f, true);
                        }
                    }
                    GUI.backgroundColor = prevBg;
                }
                EditorGUILayout.EndHorizontal();

                EditorGUILayout.Space(6);

                // 対策前後 ON/OFF 比較 & 貫通ヒット自動補正
                EditorGUILayout.BeginHorizontal();
                bool guardOn = GUILayout.Toggle(PenetrationSimulator.GuardPreviewEnabled, "対策後（ON）", EditorStyles.miniButtonLeft, GUILayout.Height(24), GUILayout.Width(115));
                bool guardOff = GUILayout.Toggle(!PenetrationSimulator.GuardPreviewEnabled, "対策前（OFF）", EditorStyles.miniButtonRight, GUILayout.Height(24), GUILayout.Width(115));
                bool nextState = PenetrationSimulator.GuardPreviewEnabled;
                if (guardOn && !PenetrationSimulator.GuardPreviewEnabled) nextState = true;
                if (guardOff && PenetrationSimulator.GuardPreviewEnabled) nextState = false;
                if (nextState != PenetrationSimulator.GuardPreviewEnabled)
                {
                    PenetrationSimulator.GuardPreviewEnabled = nextState;
                    if (PenetrationSimulator.IsPreviewActive)
                    {
                        PenetrationSimulator.RefreshPreview(true);
                    }
                    else
                    {
                        PenetrationSimulator.BeginOrUpdatePreview(_guard, PenetrationSimulator.CurrentPose, 1f, true);
                    }
                }

                GUILayout.Space(8);
                var hits = PenetrationSimulator.LastHits;
                EditorGUILayout.LabelField(
                    hits.Count == 0 ? "検出された貫通: なし" : $"貫通を {hits.Count} 件検出",
                    EditorStyles.miniBoldLabel,
                    GUILayout.MinWidth(110));

                GUILayout.FlexibleSpace();
                GUI.enabled = hits.Count > 0;
                if (GUILayout.Button("残った貫通を自動補正", GUILayout.Height(24), GUILayout.Width(155)))
                {
                    int fixedCount = PenetrationSimulator.AutoFixDetectedPenetrations(_guard);
                    RefreshPerformanceStats(force: true);
                    Debug.Log($"[PhysBone 貫通ガード] {fixedCount} 件の貫通補正を適用しました。");
                }
                GUI.enabled = true;
                EditorGUILayout.EndHorizontal();

                // 検出ヒットがある時だけコンパクトに表示（注目ボタン付き）
                if (hits.Count > 0)
                {
                    EditorGUILayout.Space(4);
                    int showMax = Mathf.Min(hits.Count, 8);
                    for (int i = 0; i < showMax; i++)
                    {
                        var hit = hits[i];
                        EditorGUILayout.BeginHorizontal();
                        EditorGUILayout.LabelField(
                            $"・{hit.PhysBoneName} → {hit.ColliderLabel}（{hit.DepthMeters * 1000f:F1} mm）",
                            EditorStyles.wordWrappedMiniLabel);
                        if (GUILayout.Button("注目", GUILayout.Width(48)))
                        {
                            FocusScenePoint(hit.WorldPoint, 0.25f);
                        }
                        EditorGUILayout.EndHorizontal();
                    }
                    if (hits.Count > showMax)
                    {
                        EditorGUILayout.LabelField($"ほか {hits.Count - showMax} 件...", EditorStyles.miniLabel);
                    }
                }

                // 任意の揺れ傾きテスト（普段は閉じてスッキリ）
                EditorGUILayout.Space(4);
                _showSwayOptionsFoldout = EditorGUILayout.Foldout(_showSwayOptionsFoldout, "重力・風テスト（もっと揺らして試したい時）", true);
                if (_showSwayOptionsFoldout)
                {
                    EditorGUI.BeginChangeCheck();
                    float tiltX = EditorGUILayout.Slider("重力の前後傾き（度）", PenetrationSimulator.SwayTiltX, -75f, 75f);
                    float tiltZ = EditorGUILayout.Slider("重力の左右傾き（度）", PenetrationSimulator.SwayTiltZ, -75f, 75f);
                    float wind = EditorGUILayout.Slider("仮想の風（前後）", PenetrationSimulator.WindStrength, -1.5f, 1.5f);
                    if (EditorGUI.EndChangeCheck())
                    {
                        PenetrationSimulator.SimulateSway = true;
                        PenetrationSimulator.SwayTiltX = tiltX;
                        PenetrationSimulator.SwayTiltZ = tiltZ;
                        PenetrationSimulator.WindStrength = wind;
                        if (PenetrationSimulator.IsPreviewActive) PenetrationSimulator.RefreshPreview(true);
                        else PenetrationSimulator.BeginOrUpdatePreview(_guard, PenetrationSimulator.CurrentPose, 1f, true);
                    }
                    if (GUILayout.Button("傾き・風をリセット", GUILayout.Width(135)))
                    {
                        PenetrationSimulator.SwayTiltX = 0f;
                        PenetrationSimulator.SwayTiltZ = 0f;
                        PenetrationSimulator.WindStrength = 0f;
                        if (PenetrationSimulator.IsPreviewActive) PenetrationSimulator.RefreshPreview(true);
                    }
                }
                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(6);

                // STEP 3: 完了ガイド
                EditorGUILayout.HelpBox(
                    "設定は自動保存されます。このまま Play Mode や VRChat アップロードを行うと NDMF により非破壊で反映されます（PhysBone の Limit は変更しません）。\n" +
                    "特定部位だけ細かく直したい場合は、上の「詳細調整」タブを開いてください。",
                    MessageType.None);

                EditorGUILayout.EndScrollView();
            }
            finally
            {
                EditorGUIUtility.labelWidth = prevLabelWidth;
            }
        }

        private void DrawPresetButton(GuardTuningPreset preset, string label, string tooltip)
        {
            bool active = _guard.activePreset == preset;
            var prevBg = GUI.backgroundColor;
            if (active) GUI.backgroundColor = new Color(0.35f, 0.72f, 1f);
            if (GUILayout.Button(new GUIContent(label, tooltip), GUILayout.Height(30)))
            {
                ApplyPresetAndRebuild(preset);
            }
            GUI.backgroundColor = prevBg;
        }

        // =====================================================================
        // メインタブ 2: 詳細調整（コライダー個別 / PhysBone 個別 / 詳細パラメーター）
        // =====================================================================
        private void DrawAdvancedTab()
        {
            EditorGUILayout.BeginHorizontal();
            string[] subTabs =
            {
                $"コライダー個別 ({_guard.colliderSpecs.Count})",
                $"PhysBone 個別 ({_guard.physBoneRules.Count})",
                "詳細パラメーター"
            };
            _advancedSubTab = GUILayout.Toolbar(_advancedSubTab, subTabs, GUILayout.Height(22));
            if (GUILayout.Button("手動で再フィット", GUILayout.Width(110), GUILayout.Height(22)))
            {
                RunFullAutoSetup(preserveManual: true);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(4);

            switch (_advancedSubTab)
            {
                case 0: DrawCollidersSubTab(); break;
                case 1: DrawPhysBonesSubTab(); break;
                case 2: DrawAdvancedParamsSubTab(); break;
            }
        }

        private void DrawCollidersSubTab()
        {
            const float leftWidth = 225f;
            float rightWidth = Mathf.Max(300f, position.width - leftWidth - 24f);

            EditorGUILayout.BeginHorizontal();

            // 左: コライダー一覧
            EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(leftWidth));
            if (GUILayout.Button("+ カスタムコライダーを追加", GUILayout.Height(22)))
            {
                Undo.RecordObject(_guard, "カスタムコライダーを追加");
                var bone = Selection.activeTransform != null && Selection.activeTransform.IsChildOf(_guard.GetAvatarRoot())
                    ? Selection.activeTransform
                    : _guard.GetAvatarRoot();
                var custom = new ColliderFitSpec
                {
                    label = $"カスタム_{_guard.colliderSpecs.Count + 1}",
                    region = BodyRegion.Custom,
                    rootTransform = bone,
                    shapeType = VRCPhysBoneColliderBase.ShapeType.Capsule,
                    radius = 0.05f,
                    height = 0.16f,
                    manualOverride = true
                };
                _guard.colliderSpecs.Add(custom);
                _guard.selectedColliderIndex = _guard.colliderSpecs.Count - 1;
                EditorUtility.SetDirty(_guard);
                GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
                SceneView.RepaintAll();
            }

            EditorGUILayout.Space(4);
            _colliderListScroll = EditorGUILayout.BeginScrollView(_colliderListScroll);
            for (int i = 0; i < _guard.colliderSpecs.Count; i++)
            {
                var spec = _guard.colliderSpecs[i];
                if (spec == null) continue;
                bool isSelected = i == _guard.selectedColliderIndex;

                EditorGUILayout.BeginHorizontal(isSelected ? EditorStyles.selectionRect : EditorStyles.label);
                EditorGUI.BeginChangeCheck();
                bool en = EditorGUILayout.Toggle(spec.enabled, GUILayout.Width(16));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_guard, "コライダー有効切替");
                    spec.enabled = en;
                    EditorUtility.SetDirty(_guard);
                    GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
                    RefreshPerformanceStats(force: true);
                    SceneView.RepaintAll();
                }

                string tag = spec.manualOverride ? " [手動]" : "";
                string shapeShort = GuardLabelsJa.ShapeShortName(spec.shapeType);
                string rowText = $"{spec.label} ({shapeShort}){tag}";
                if (GUILayout.Button(new GUIContent(rowText, rowText), LeftButtonStyle, GUILayout.ExpandWidth(true)))
                {
                    _guard.selectedColliderIndex = i;
                    SceneView.RepaintAll();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            // 右: 詳細編集
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(rightWidth * 0.40f, 150f, 210f);
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                if (_guard.selectedColliderIndex >= 0 && _guard.selectedColliderIndex < _guard.colliderSpecs.Count)
                {
                    var spec = _guard.colliderSpecs[_guard.selectedColliderIndex];
                    _colliderDetailScroll = EditorGUILayout.BeginScrollView(_colliderDetailScroll);

                    EditorGUILayout.BeginHorizontal();
                    EditorGUILayout.LabelField($"コライダー: {spec.label}", EditorStyles.boldLabel);
                    if (GUILayout.Button("Scene で注目", GUILayout.Width(96)))
                    {
                        var shape = WorldColliderShape.FromSpec(spec, _guard.settings.globalPadding);
                        FocusScenePoint(shape.Center, Mathf.Max(0.25f, shape.Radius * 4f));
                    }
                    EditorGUILayout.EndHorizontal();

                    EditorGUILayout.LabelField(
                        $"部位: {GuardLabelsJa.RegionName(spec.region)}　|　フィット頂点数: {spec.fittedVertexCount}",
                        EditorStyles.wordWrappedMiniLabel);
                    EditorGUILayout.Space(4);

                    EditorGUI.BeginChangeCheck();
                    string newLabel = EditorGUILayout.TextField("名前", spec.label);
                    bool newEnabled = EditorGUILayout.Toggle("有効", spec.enabled);
                    Transform newRoot = (Transform)EditorGUILayout.ObjectField("追従ボーン", spec.rootTransform, typeof(Transform), true);
                    var newShape = (VRCPhysBoneColliderBase.ShapeType)EditorGUILayout.EnumPopup("形状", spec.shapeType);
                    Vector3 newPos = EditorGUILayout.Vector3Field("ローカル位置", spec.position);
                    Vector3 euler = spec.rotation.eulerAngles;
                    Vector3 newEuler = EditorGUILayout.Vector3Field("ローカル回転", euler);
                    float newRadius = EditorGUILayout.Slider("半径 (Radius)", spec.radius, 0.002f, 0.40f);
                    float newHeight = spec.height;
                    if (newShape == VRCPhysBoneColliderBase.ShapeType.Capsule)
                    {
                        newHeight = EditorGUILayout.Slider("高さ (Height)", spec.height, newRadius * 2f, 1.20f);
                    }
                    float newPadding = EditorGUILayout.Slider("個別余白 (m)", spec.padding, -0.03f, 0.05f);
                    bool newInside = EditorGUILayout.Toggle("内側判定 (Inside)", spec.insideBounds);
                    bool newManual = EditorGUILayout.Toggle("手動調整をロック", spec.manualOverride);

                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(_guard, "コライダー設定を編集");
                        bool geometryChanged = newShape != spec.shapeType || newPos != spec.position ||
                                               newEuler != euler || !Mathf.Approximately(newRadius, spec.radius) ||
                                               !Mathf.Approximately(newHeight, spec.height);
                        spec.label = newLabel;
                        spec.enabled = newEnabled;
                        spec.rootTransform = newRoot;
                        spec.shapeType = newShape;
                        spec.position = newPos;
                        spec.rotation = Quaternion.Euler(newEuler);
                        spec.radius = newRadius;
                        spec.height = newHeight;
                        spec.padding = newPadding;
                        spec.insideBounds = newInside;
                        spec.manualOverride = geometryChanged ? true : newManual;
                        EditorUtility.SetDirty(_guard);
                        GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true, delaySeconds: 0.16);
                        SceneView.RepaintAll();
                    }

                    EditorGUILayout.Space(8);
                    EditorGUILayout.BeginHorizontal();
                    if (GUILayout.Button("この部位だけ再フィット"))
                    {
                        if (PenetrationSimulator.IsPreviewActive) PenetrationSimulator.StopPreview();
                        Undo.RecordObject(_guard, "コライダー単体再フィット");
                        MeshColliderFitter.RefitSingleSpec(_guard, _guard.selectedColliderIndex);
                        EditorUtility.SetDirty(_guard);
                        GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
                        SceneView.RepaintAll();
                    }

                    if (GUILayout.Button("左右ミラーコピー"))
                    {
                        MirrorColliderToOppositeSide(spec);
                    }

                    if (GUILayout.Button("削除", GUILayout.Width(58)))
                    {
                        Undo.RecordObject(_guard, "コライダーを削除");
                        _guard.colliderSpecs.RemoveAt(_guard.selectedColliderIndex);
                        _guard.selectedColliderIndex = Mathf.Clamp(_guard.selectedColliderIndex, -1, _guard.colliderSpecs.Count - 1);
                        EditorUtility.SetDirty(_guard);
                        GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
                        RefreshPerformanceStats(force: true);
                        SceneView.RepaintAll();
                    }
                    EditorGUILayout.EndHorizontal();

                    EditorGUILayout.Space(6);
                    EditorGUILayout.HelpBox(
                        "ヒント: 選択中のコライダーは、SceneView 上のハンドルをドラッグして位置・半径・高さを直接調整できます。",
                        MessageType.None);

                    EditorGUILayout.EndScrollView();
                }
                else
                {
                    EditorGUILayout.LabelField("左のリストからコライダーを選択すると詳細を調整できます。", EditorStyles.centeredGreyMiniLabel);
                }
                EditorGUILayout.EndVertical();
            }
            finally
            {
                EditorGUIUtility.labelWidth = prevLabelWidth;
            }

            EditorGUILayout.EndHorizontal();
        }

        private void DrawPhysBonesSubTab()
        {
            const float leftWidth = 245f;
            float rightWidth = Mathf.Max(310f, position.width - leftWidth - 24f);

            EditorGUILayout.BeginHorizontal();

            // 左: PhysBone 一覧
            EditorGUILayout.BeginVertical(EditorStyles.helpBox, GUILayout.Width(leftWidth));
            _pbSearchQuery = EditorGUILayout.TextField(_pbSearchQuery, EditorStyles.toolbarSearchField);
            EditorGUILayout.Space(4);

            _pbListScroll = EditorGUILayout.BeginScrollView(_pbListScroll);
            for (int i = 0; i < _guard.physBoneRules.Count; i++)
            {
                var rule = _guard.physBoneRules[i];
                if (rule == null || rule.targetPhysBone == null) continue;
                string pbName = rule.targetPhysBone.name;
                string catJa = GuardLabelsJa.CategoryName(rule.detectedCategory);
                if (!string.IsNullOrEmpty(_pbSearchQuery) &&
                    pbName.IndexOf(_pbSearchQuery, StringComparison.OrdinalIgnoreCase) < 0 &&
                    catJa.IndexOf(_pbSearchQuery, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                bool isSelected = i == _guard.selectedRuleIndex;
                EditorGUILayout.BeginHorizontal(isSelected ? EditorStyles.selectionRect : EditorStyles.label);

                EditorGUI.BeginChangeCheck();
                bool en = EditorGUILayout.Toggle(rule.enabled, GUILayout.Width(16));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_guard, "PhysBone ルール有効切替");
                    rule.enabled = en;
                    EditorUtility.SetDirty(_guard);
                    RefreshPerformanceStats(force: true);
                    SceneView.RepaintAll();
                }

                int colCount = rule.assignedColliderIds != null ? rule.assignedColliderIds.Count : 0;
                string labelText = $"{pbName} [{catJa}] ({colCount})";
                if (GUILayout.Button(new GUIContent(labelText, labelText), LeftButtonStyle, GUILayout.ExpandWidth(true)))
                {
                    _guard.selectedRuleIndex = i;
                    SceneView.RepaintAll();
                }
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            EditorGUILayout.EndVertical();

            // 右: 詳細（Limit は非表示・一切変更しない）
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(rightWidth * 0.42f, 165f, 230f);
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                if (_guard.selectedRuleIndex >= 0 && _guard.selectedRuleIndex < _guard.physBoneRules.Count)
                {
                    var rule = _guard.physBoneRules[_guard.selectedRuleIndex];
                    if (rule != null && rule.targetPhysBone != null)
                    {
                        DrawPhysBoneRuleInspector(rule, rightWidth);
                    }
                }
                else
                {
                    EditorGUILayout.LabelField("左のリストから PhysBone を選択すると詳細を調整できます。", EditorStyles.centeredGreyMiniLabel);
                }
                EditorGUILayout.EndVertical();
            }
            finally
            {
                EditorGUIUtility.labelWidth = prevLabelWidth;
            }

            EditorGUILayout.EndHorizontal();
        }

        private void DrawPhysBoneRuleInspector(PhysBoneGuardRule rule, float panelWidth)
        {
            _pbDetailScroll = EditorGUILayout.BeginScrollView(_pbDetailScroll);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField(rule.targetPhysBone.name, EditorStyles.boldLabel);
            if (GUILayout.Button("対象を選択・注目", GUILayout.Width(110)))
            {
                EditorGUIUtility.PingObject(rule.targetPhysBone);
                var root = rule.targetPhysBone.rootTransform != null ? rule.targetPhysBone.rootTransform : rule.targetPhysBone.transform;
                FocusScenePoint(root.position, 0.35f);
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.LabelField(
                $"推定部位: {GuardLabelsJa.CategoryName(rule.detectedCategory)}　|　ボーン数: {rule.chainBoneCount}　|　元の半径: {rule.targetPhysBone.radius:F3}",
                EditorStyles.wordWrappedMiniLabel);

            EditorGUILayout.Space(6);

            // コライダー紐づけ
            EditorGUILayout.LabelField("コライダー紐づけ", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            bool autoAssign = EditorGUILayout.Toggle("近接コライダーを自動紐づけ", rule.autoAssignColliders);
            bool keepExisting = EditorGUILayout.Toggle("既存のコライダーも残す", rule.keepExistingColliders);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_guard, "PhysBone コライダー紐づけ設定を変更");
                rule.autoAssignColliders = autoAssign;
                rule.keepExistingColliders = keepExisting;
                EditorUtility.SetDirty(_guard);
                if (autoAssign) GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
            }

            EditorGUILayout.Space(2);
            int colsPerRow = Mathf.Clamp(Mathf.FloorToInt((panelWidth - 36f) / 110f), 2, 5);
            int colIdx = 0;
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            for (int i = 0; i < _guard.colliderSpecs.Count; i++)
            {
                var spec = _guard.colliderSpecs[i];
                if (spec == null || !spec.enabled) continue;
                if (colIdx % colsPerRow == 0) EditorGUILayout.BeginHorizontal();

                bool isLinked = rule.assignedColliderIds.Contains(spec.id);
                EditorGUI.BeginChangeCheck();
                bool nextLinked = EditorGUILayout.ToggleLeft(
                    new GUIContent(spec.label, $"{spec.label}（{GuardLabelsJa.RegionName(spec.region)}）"),
                    isLinked,
                    GUILayout.MinWidth(92));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_guard, "コライダー紐づけを切り替え");
                    if (nextLinked && !rule.assignedColliderIds.Contains(spec.id))
                    {
                        rule.assignedColliderIds.Add(spec.id);
                    }
                    else if (!nextLinked)
                    {
                        rule.assignedColliderIds.Remove(spec.id);
                    }
                    rule.autoAssignColliders = false;
                    EditorUtility.SetDirty(_guard);
                    RefreshPerformanceStats(force: true);
                    if (PenetrationSimulator.IsPreviewActive) PenetrationSimulator.RefreshPreview(true);
                    SceneView.RepaintAll();
                }

                colIdx++;
                if (colIdx % colsPerRow == 0) EditorGUILayout.EndHorizontal();
            }
            if (colIdx % colsPerRow != 0) EditorGUILayout.EndHorizontal();
            EditorGUILayout.EndVertical();

            EditorGUILayout.Space(8);

            // 衝突半径
            EditorGUILayout.LabelField("衝突半径（Radius）調整", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            bool ovRadius = EditorGUILayout.Toggle("衝突半径を上書き", rule.overrideRadius);
            using (new EditorGUI.DisabledScope(!ovRadius))
            {
                float rMult = EditorGUILayout.Slider("厚み倍率", rule.radiusMultiplier, 0.25f, 2.5f);
                float rPad = EditorGUILayout.Slider("追加余白 (m)", rule.radiusPadding, -0.01f, 0.04f);
                float compR = EditorGUILayout.Slider("基準半径 (Radius)", rule.computedRadius, 0.001f, 0.20f);
                AnimationCurve compCurve = EditorGUILayout.CurveField("半径カーブ (Curve)", rule.computedRadiusCurve ?? AnimationCurve.Constant(0f, 1f, 1f));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(_guard, "PhysBone 衝突半径設定を変更");
                    bool needsRecalc = !Mathf.Approximately(rMult, rule.radiusMultiplier) || !Mathf.Approximately(rPad, rule.radiusPadding);
                    rule.overrideRadius = ovRadius;
                    rule.radiusMultiplier = rMult;
                    rule.radiusPadding = rPad;
                    rule.computedRadius = compR;
                    rule.computedRadiusCurve = compCurve;
                    EditorUtility.SetDirty(_guard);
                    if (needsRecalc)
                    {
                        GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true, delaySeconds: 0.14);
                    }
                    else if (PenetrationSimulator.IsPreviewActive)
                    {
                        PenetrationSimulator.RefreshPreview(true);
                    }
                    SceneView.RepaintAll();
                }
            }

            EditorGUILayout.Space(8);

            // 先端位置
            EditorGUILayout.LabelField("先端判定 (Endpoint)", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            bool autoEnd = EditorGUILayout.Toggle("未設定の先端を自動補完", rule.autoFillEndpoint);
            Vector3 compEnd = EditorGUILayout.Vector3Field("算出された先端位置", rule.computedEndpoint);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(_guard, "PhysBone 先端位置設定を変更");
                rule.autoFillEndpoint = autoEnd;
                rule.computedEndpoint = compEnd;
                EditorUtility.SetDirty(_guard);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawAdvancedParamsSubTab()
        {
            float prevLabelWidth = EditorGUIUtility.labelWidth;
            try
            {
                EditorGUIUtility.labelWidth = Mathf.Clamp(position.width * 0.42f, 200f, 290f);
                _advancedParamScroll = EditorGUILayout.BeginScrollView(_advancedParamScroll);

                var so = new SerializedObject(_guard);
                so.Update();
                var settingsProp = so.FindProperty("settings");

                bool refitChanged = false;
                bool analyzeChanged = false;

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("コライダー形状・付け根回避パラメーター", EditorStyles.boldLabel);
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("avoidPhysBoneRoots"), new GUIContent("付け根にコライダーを入れない"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("rootAvoidanceMargin"), new GUIContent("付け根回避距離 (m)"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("useEllipticalDualCapsules"), new GUIContent("胴体・腰を2本フィット"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("jointBridgeOverlap"), new GUIContent("関節つなぎ重ね率"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("fitQuantile"), new GUIContent("メッシュフィット率"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("minBoneWeight"), new GUIContent("最小ボーンウェイト"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("excludePhysBoneVertices"), new GUIContent("PhysBone 頂点を除外"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("detectBreastBones"), new GUIContent("胸ボーンを自動検出"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("includeExtremities"), new GUIContent("手・足先も含める"));
                if (EditorGUI.EndChangeCheck()) refitChanged = true;
                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(6);

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("PhysBone 紐づけ・衝突半径パラメーター", EditorStyles.boldLabel);
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("globalPadding"), new GUIContent("全体余白パディング (m)"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("proximityMargin"), new GUIContent("近接紐づけ余白 (m)"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("maxCollidersPerPhysBone"), new GUIContent("PB 最大コライダー数"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("preventRestPoseInsideOverlap"), new GUIContent("初期めり込みを回避"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("rootRadiusTaper"), new GUIContent("根元の半径を0にする"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("clampRadiusToRestClearance"), new GUIContent("静止時の隙間内に自動制限"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("radiusThicknessRatio"), new GUIContent("メッシュ厚み反映率"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("minPhysBoneRadius"), new GUIContent("PhysBone 最小半径 (m)"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("maxPhysBoneRadius"), new GUIContent("PhysBone 最大半径 (m)"));
                if (EditorGUI.EndChangeCheck()) analyzeChanged = true;
                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(6);

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                EditorGUILayout.LabelField("表示・ビルド動作", EditorStyles.boldLabel);
                EditorGUILayout.PropertyField(so.FindProperty("showColliderGizmos"), new GUIContent("生成コライダーを表示"));
                EditorGUILayout.PropertyField(so.FindProperty("showPhysBoneGizmos"), new GUIContent("PhysBone 半径を表示"));
                EditorGUILayout.PropertyField(so.FindProperty("showOnlySelectedRuleColliders"), new GUIContent("選択 PB のコライダーのみ表示"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("autoUpdateOnEdit"), new GUIContent("編集時に自動更新"));
                EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("autoRefitOnBuild"), new GUIContent("ビルド時に自動再フィット"));
                EditorGUILayout.EndVertical();

                EditorGUILayout.Space(6);

                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                _showObstacleRenderersFoldout = EditorGUILayout.Foldout(_showObstacleRenderersFoldout, "素体・衣装レンダラーの手動指定／除外", true);
                if (_showObstacleRenderersFoldout)
                {
                    EditorGUI.BeginChangeCheck();
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("obstacleRenderers"), new GUIContent("対象レンダラー（明示指定）"), true);
                    EditorGUILayout.PropertyField(settingsProp.FindPropertyRelative("excludedObstacleRenderers"), new GUIContent("除外レンダラー"), true);
                    if (EditorGUI.EndChangeCheck()) refitChanged = true;
                }
                EditorGUILayout.EndVertical();

                if (so.ApplyModifiedProperties())
                {
                    if (refitChanged) GuardAutoUpdater.Schedule(_guard, refitColliders: true, analyzePhysBones: true);
                    else if (analyzeChanged) GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
                    RefreshPerformanceStats(force: true);
                    SceneView.RepaintAll();
                }

                EditorGUILayout.EndScrollView();
            }
            finally
            {
                EditorGUIUtility.labelWidth = prevLabelWidth;
            }
        }

        private void MirrorColliderToOppositeSide(ColliderFitSpec source)
        {
            if (source == null || source.rootTransform == null) return;
            BodyRegion? oppositeRegion = GetOppositeRegion(source.region);
            if (!oppositeRegion.HasValue)
            {
                EditorUtility.DisplayDialog("左右ミラー", "左右ミラーは左右対称の部位（腕・脚・手・足・胸）で利用できます。", "OK");
                return;
            }

            var target = _guard.colliderSpecs.FirstOrDefault(s => s != null && s.region == oppositeRegion.Value);
            if (target == null || target.rootTransform == null)
            {
                EditorUtility.DisplayDialog("左右ミラー", $"反対側の部位（{GuardLabelsJa.RegionName(oppositeRegion.Value)}）が見つかりません。", "OK");
                return;
            }

            Transform avatarRoot = _guard.GetAvatarRoot();
            var srcWorld = WorldColliderShape.FromSpec(source, 0f);
            Vector3 avatarLocalPos = avatarRoot.InverseTransformPoint(srcWorld.Center);
            avatarLocalPos.x = -avatarLocalPos.x;
            Vector3 mirroredWorldPos = avatarRoot.TransformPoint(avatarLocalPos);

            Vector3 avatarLocalAxis = avatarRoot.InverseTransformDirection(srcWorld.Axis);
            avatarLocalAxis.x = -avatarLocalAxis.x;
            Vector3 mirroredWorldAxis = avatarRoot.TransformDirection(avatarLocalAxis).normalized;

            float dstScale = WorldColliderShape.GetUniformScale(target.rootTransform);
            float invDstScale = dstScale > 1e-5f ? 1f / dstScale : 1f;

            Undo.RecordObject(_guard, "コライダー左右ミラー");
            target.shapeType = source.shapeType;
            target.position = target.rootTransform.InverseTransformPoint(mirroredWorldPos);
            Vector3 localAxis = target.rootTransform.InverseTransformDirection(mirroredWorldAxis);
            target.rotation = localAxis.sqrMagnitude > 1e-6f
                ? Quaternion.FromToRotation(Vector3.up, localAxis.normalized)
                : Quaternion.identity;
            target.radius = srcWorld.Radius * invDstScale - source.padding;
            target.height = srcWorld.Height * invDstScale - source.padding * 2f;
            target.padding = source.padding;
            target.insideBounds = source.insideBounds;
            target.manualOverride = true;

            EditorUtility.SetDirty(_guard);
            GuardAutoUpdater.Schedule(_guard, refitColliders: false, analyzePhysBones: true);
            SceneView.RepaintAll();
        }

        private static BodyRegion? GetOppositeRegion(BodyRegion r)
        {
            switch (r)
            {
                case BodyRegion.LeftUpperArm: return BodyRegion.RightUpperArm;
                case BodyRegion.RightUpperArm: return BodyRegion.LeftUpperArm;
                case BodyRegion.LeftLowerArm: return BodyRegion.RightLowerArm;
                case BodyRegion.RightLowerArm: return BodyRegion.LeftLowerArm;
                case BodyRegion.LeftHand: return BodyRegion.RightHand;
                case BodyRegion.RightHand: return BodyRegion.LeftHand;
                case BodyRegion.LeftUpperLeg: return BodyRegion.RightUpperLeg;
                case BodyRegion.RightUpperLeg: return BodyRegion.LeftUpperLeg;
                case BodyRegion.LeftLowerLeg: return BodyRegion.RightLowerLeg;
                case BodyRegion.RightLowerLeg: return BodyRegion.LeftLowerLeg;
                case BodyRegion.LeftFoot: return BodyRegion.RightFoot;
                case BodyRegion.RightFoot: return BodyRegion.LeftFoot;
                case BodyRegion.LeftBreast: return BodyRegion.RightBreast;
                case BodyRegion.RightBreast: return BodyRegion.LeftBreast;
                default: return null;
            }
        }

        private static Color GetRankColor(string rank)
        {
            switch (rank)
            {
                case "Excellent": return new Color(0.35f, 0.90f, 0.55f);
                case "Good": return new Color(0.45f, 0.85f, 0.95f);
                case "Medium": return new Color(0.95f, 0.80f, 0.35f);
                case "Poor": return new Color(0.98f, 0.55f, 0.25f);
                default: return new Color(0.96f, 0.35f, 0.35f);
            }
        }

        private static void FocusScenePoint(Vector3 worldPoint, float size)
        {
            var sv = SceneView.lastActiveSceneView;
            if (sv != null)
            {
                sv.Frame(new Bounds(worldPoint, Vector3.one * size), false);
                sv.Repaint();
            }
        }
    }
}
