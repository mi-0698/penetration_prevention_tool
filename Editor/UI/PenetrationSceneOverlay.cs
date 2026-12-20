using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace PenetrationPrevention.Editor
{
    [InitializeOnLoad]
    public static class PenetrationSceneOverlay
    {
        public static PhysBonePenetrationGuard WindowTrackedGuard { get; set; }

        private static PhysBonePenetrationGuard _highlightedGuard;
        private static readonly List<PhysBoneGuardRule> _highlightedRules = new List<PhysBoneGuardRule>();
        private static int _cachedHighlightSignature;
        private static double _cachedHighlightTime;
        private static readonly List<Vector3> _cachedHighlightMeshPts = new List<Vector3>(512);

        private static readonly Color ColorAutoCollider = new Color(0.22f, 0.74f, 0.97f, 0.65f);
        private static readonly Color ColorOutfitCollider = new Color(0.32f, 0.84f, 0.68f, 0.72f);
        private static readonly Color ColorManualCollider = new Color(0.96f, 0.62f, 0.05f, 0.80f);
        private static readonly Color ColorSelectedCollider = new Color(0.15f, 0.90f, 1.00f, 1.00f);
        private static readonly Color ColorDisabledCollider = new Color(0.55f, 0.55f, 0.55f, 0.28f);
        private static readonly Color ColorPhysBone = new Color(0.30f, 0.85f, 0.55f, 0.65f);
        private static readonly Color ColorPhysBoneSelected = new Color(0.45f, 1.00f, 0.65f, 0.95f);
        private static readonly Color ColorHighlightBone = new Color(1.00f, 0.68f, 0.10f, 1.00f);
        private static readonly Color ColorHighlightRoot = new Color(1.00f, 0.95f, 0.35f, 1.00f);
        private static readonly Color ColorHighlightMeshDot = new Color(1.00f, 0.82f, 0.18f, 0.85f);
        private static readonly Color ColorHighlightRadius = new Color(1.00f, 0.55f, 0.15f, 0.78f);
        private static readonly Color ColorPenetration = new Color(0.95f, 0.25f, 0.25f, 0.95f);

        public static PhysBoneGuardRule HighlightedRule => _highlightedRules.Count == 1 ? _highlightedRules[0] : null;

        public static bool IsRuleHighlighted(PhysBoneGuardRule rule)
        {
            return rule != null && _highlightedRules.Contains(rule);
        }

        public static void SetHighlightedRule(PhysBonePenetrationGuard guard, PhysBoneGuardRule rule)
        {
            if (rule == null)
            {
                ClearHighlight();
                return;
            }
            if (_highlightedGuard == guard && _highlightedRules.Count == 1 && _highlightedRules[0] == rule) return;
            _highlightedGuard = guard;
            _highlightedRules.Clear();
            _highlightedRules.Add(rule);
            _cachedHighlightSignature = 0;
            _cachedHighlightMeshPts.Clear();
            SceneView.RepaintAll();
        }

        public static void SetHighlightedRules(PhysBonePenetrationGuard guard, IReadOnlyList<PhysBoneGuardRule> rules)
        {
            if (rules == null || rules.Count == 0)
            {
                ClearHighlight();
                return;
            }
            if (_highlightedGuard == guard && _highlightedRules.Count == rules.Count)
            {
                bool same = true;
                for (int i = 0; i < rules.Count; i++)
                {
                    if (_highlightedRules[i] != rules[i]) { same = false; break; }
                }
                if (same) return;
            }

            _highlightedGuard = guard;
            _highlightedRules.Clear();
            for (int i = 0; i < rules.Count; i++)
            {
                if (rules[i] != null && rules[i].targetPhysBone != null) _highlightedRules.Add(rules[i]);
            }
            _cachedHighlightSignature = 0;
            _cachedHighlightMeshPts.Clear();
            SceneView.RepaintAll();
        }

        public static void ClearHighlight()
        {
            if (_highlightedGuard == null && _highlightedRules.Count == 0) return;
            _highlightedGuard = null;
            _highlightedRules.Clear();
            _cachedHighlightSignature = 0;
            _cachedHighlightMeshPts.Clear();
            SceneView.RepaintAll();
        }

        static PenetrationSceneOverlay()
        {
            SceneView.duringSceneGui += OnSceneGUI;
        }

        private static PhysBonePenetrationGuard ResolveActiveGuard()
        {
            if (WindowTrackedGuard != null) return WindowTrackedGuard;
            if (PenetrationSimulator.IsPreviewActive && PenetrationSimulator.ActiveGuard != null)
            {
                return PenetrationSimulator.ActiveGuard;
            }
            if (Selection.activeGameObject != null)
            {
                var g = Selection.activeGameObject.GetComponent<PhysBonePenetrationGuard>()
                        ?? Selection.activeGameObject.GetComponentInParent<PhysBonePenetrationGuard>();
                if (g != null) return g;
            }
            return null;
        }

        private static void OnSceneGUI(SceneView sceneView)
        {
            var guard = ResolveActiveGuard();
            if (guard == null) return;

            bool hasHighlight = _highlightedGuard == guard && _highlightedRules.Count > 0;
            HashSet<string> highlightLinkedCols = null;
            HashSet<PhysBoneGuardRule> highlightedSet = null;
            if (hasHighlight)
            {
                highlightLinkedCols = new HashSet<string>();
                highlightedSet = new HashSet<PhysBoneGuardRule>();
                for (int h = 0; h < _highlightedRules.Count; h++)
                {
                    var hr = _highlightedRules[h];
                    if (hr == null || hr.targetPhysBone == null) continue;
                    highlightedSet.Add(hr);
                    if (hr.assignedColliderIds != null)
                    {
                        for (int k = 0; k < hr.assignedColliderIds.Count; k++)
                        {
                            highlightLinkedCols.Add(hr.assignedColliderIds[k]);
                        }
                    }
                }
                if (highlightedSet.Count == 0) hasHighlight = false;
            }

            // 1. コライダーと選択中コライダーの操作ハンドルを描画
            if (guard.showColliderGizmos && guard.colliderSpecs != null)
            {
                HashSet<string> filterIds = null;
                if (guard.showOnlySelectedRuleColliders &&
                    guard.selectedRuleIndex >= 0 &&
                    guard.selectedRuleIndex < guard.physBoneRules.Count)
                {
                    var selRule = guard.physBoneRules[guard.selectedRuleIndex];
                    if (selRule != null && selRule.assignedColliderIds != null)
                    {
                        filterIds = new HashSet<string>(selRule.assignedColliderIds);
                    }
                }
                else if (guard.physBoneRules != null)
                {
                    // If the user selected specific PhysBones, highlight only colliders actually used by them
                    bool anyRuleEnabled = false;
                    var usedByEnabled = new HashSet<string>();
                    for (int r = 0; r < guard.physBoneRules.Count; r++)
                    {
                        var rule = guard.physBoneRules[r];
                        if (rule == null || !rule.enabled || rule.targetPhysBone == null) continue;
                        anyRuleEnabled = true;
                        if (rule.assignedColliderIds != null)
                        {
                            for (int k = 0; k < rule.assignedColliderIds.Count; k++)
                            {
                                usedByEnabled.Add(rule.assignedColliderIds[k]);
                            }
                        }
                    }
                    if (anyRuleEnabled)
                    {
                        filterIds = usedByEnabled;
                    }
                }

                for (int i = 0; i < guard.colliderSpecs.Count; i++)
                {
                    var spec = guard.colliderSpecs[i];
                    if (spec == null || spec.rootTransform == null) continue;
                    bool isSelected = i == guard.selectedColliderIndex;

                    bool isHostActive = spec.toggleHostObject == null || spec.toggleHostObject.activeInHierarchy;
                    bool isLinkedToHighlight = highlightLinkedCols != null && highlightLinkedCols.Contains(spec.id);
                    if (filterIds != null && !isSelected && !isLinkedToHighlight && !filterIds.Contains(spec.id)) continue;
                    if ((!spec.enabled || !isHostActive) && !isSelected) continue;

                    var shape = WorldColliderShape.FromSpec(spec, guard.settings.globalPadding);
                    Color col = (!spec.enabled || !isHostActive) ? ColorDisabledCollider :
                                isSelected ? ColorSelectedCollider :
                                spec.manualOverride ? ColorManualCollider :
                                spec.toggleHostObject != null ? ColorOutfitCollider : ColorAutoCollider;

                    if (hasHighlight && !isLinkedToHighlight)
                    {
                        col.a *= 0.25f;
                    }

                    DrawColliderShape(shape, col, isSelected ? 2.2f : (isLinkedToHighlight ? 1.8f : 1.2f));

                    if (isSelected && !PenetrationSimulator.IsPreviewActive)
                    {
                        DrawInteractiveColliderHandles(guard, spec, shape);
                    }
                }
            }

            // 2. PhysBone チェーン・衝突半径を描画
            if (guard.showPhysBoneGizmos && guard.physBoneRules != null)
            {
                for (int i = 0; i < guard.physBoneRules.Count; i++)
                {
                    var rule = guard.physBoneRules[i];
                    if (rule == null || rule.targetPhysBone == null) continue;
                    if (hasHighlight && highlightedSet.Contains(rule)) continue; // Drawn prominently in step 2.5
                    bool isSelected = i == guard.selectedRuleIndex;
                    if (!rule.enabled && !isSelected) continue;

                    DrawPhysBoneRuleGizmo(rule, isSelected, hasHighlight ? 0.25f : 1f);
                }
            }

            // 2.5 ホバー／ホールド中の PhysBone（単体または親グループ一括）を最前面透過で鮮明ハイライト！
            if (hasHighlight)
            {
                DrawHighlightedPhysBones(guard, _highlightedRules);
            }

            // 3. 貫通スキャンの検出箇所を描画
            var hits = PenetrationSimulator.LastHits;
            if (hits != null && hits.Count > 0)
            {
                DrawPenetrationHits(hits);
            }

            // 4. テストポーズ実行中バナー（1クリックで元に戻せる）
            if (PenetrationSimulator.IsPreviewActive && PenetrationSimulator.ActiveGuard == guard)
            {
                DrawPreviewModeHud(sceneView);
            }
        }

        private static void DrawInteractiveColliderHandles(
            PhysBonePenetrationGuard guard,
            ColliderFitSpec spec,
            WorldColliderShape shape)
        {
            Transform root = spec.rootTransform;
            if (root == null) return;

            float scale = WorldColliderShape.GetUniformScale(root);
            float invScale = scale > 1e-5f ? 1f / scale : 1f;

            // 位置ハンドル
            EditorGUI.BeginChangeCheck();
            Vector3 newWorldCenter = Handles.PositionHandle(shape.Center, shape.Rotation);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(guard, "コライダー位置を移動");
                spec.position = root.InverseTransformPoint(newWorldCenter);
                spec.manualOverride = true;
                EditorUtility.SetDirty(guard);
                GuardAutoUpdater.Schedule(guard, refitColliders: false, analyzePhysBones: true, delaySeconds: 0.18);
            }

            // 半径ハンドル（ローカル +X 方向）
            Vector3 rightDir = shape.Rotation * Vector3.right;
            Vector3 radHandlePos = shape.Center + rightDir * shape.Radius;
            float handleSize = HandleUtility.GetHandleSize(radHandlePos) * 0.07f;

            Handles.color = ColorSelectedCollider;
            EditorGUI.BeginChangeCheck();
            Vector3 movedRad = Handles.Slider(radHandlePos, rightDir, handleSize, Handles.DotHandleCap, 0.001f);
            if (EditorGUI.EndChangeCheck())
            {
                float newWorldR = Mathf.Max(0.004f, Vector3.Dot(movedRad - shape.Center, rightDir));
                Undo.RecordObject(guard, "コライダー半径を変更");
                spec.radius = Mathf.Max(0.002f, newWorldR * invScale - spec.padding - guard.settings.globalPadding);
                spec.manualOverride = true;
                EditorUtility.SetDirty(guard);
                GuardAutoUpdater.Schedule(guard, refitColliders: false, analyzePhysBones: true, delaySeconds: 0.18);
            }

            // 高さハンドル（カプセル時のみ・ローカル +Y 方向）
            if (spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule)
            {
                Vector3 upDir = shape.Rotation * Vector3.up;
                Vector3 topTip = shape.Center + upDir * (shape.Height * 0.5f);
                float tipSize = HandleUtility.GetHandleSize(topTip) * 0.07f;

                EditorGUI.BeginChangeCheck();
                Vector3 movedTop = Handles.Slider(topTip, upDir, tipSize, Handles.DotHandleCap, 0.001f);
                if (EditorGUI.EndChangeCheck())
                {
                    float halfH = Mathf.Max(shape.Radius, Vector3.Dot(movedTop - shape.Center, upDir));
                    float newWorldH = halfH * 2f;
                    Undo.RecordObject(guard, "コライダー高さを変更");
                    spec.height = Mathf.Max(spec.radius * 2f, newWorldH * invScale - (spec.padding + guard.settings.globalPadding) * 2f);
                    spec.manualOverride = true;
                    EditorUtility.SetDirty(guard);
                    GuardAutoUpdater.Schedule(guard, refitColliders: false, analyzePhysBones: true, delaySeconds: 0.18);
                }
            }
        }

        public static void DrawColliderShape(WorldColliderShape shape, Color color, float thickness = 1.2f)
        {
            Handles.color = color;

            if (shape.ShapeType == VRCPhysBoneColliderBase.ShapeType.Sphere)
            {
                Handles.DrawWireDisc(shape.Center, shape.Rotation * Vector3.up, shape.Radius, thickness);
                Handles.DrawWireDisc(shape.Center, shape.Rotation * Vector3.right, shape.Radius, thickness);
                Handles.DrawWireDisc(shape.Center, shape.Rotation * Vector3.forward, shape.Radius, thickness);
                return;
            }

            if (shape.ShapeType == VRCPhysBoneColliderBase.ShapeType.Plane)
            {
                Vector3 n = shape.Rotation * Vector3.up;
                Vector3 r = shape.Rotation * Vector3.right * 0.25f;
                Vector3 f = shape.Rotation * Vector3.forward * 0.25f;
                Vector3 c = shape.Center;
                Handles.DrawPolyLine(c - r - f, c + r - f, c + r + f, c - r + f, c - r - f);
                Handles.DrawLine(c, c + n * 0.12f, thickness);
                return;
            }

            Vector3 up = shape.Rotation * Vector3.up;
            Vector3 right = shape.Rotation * Vector3.right;
            Vector3 fwd = shape.Rotation * Vector3.forward;
            float rVal = shape.Radius;
            Vector3 p0 = shape.P0;
            Vector3 p1 = shape.P1;

            Handles.DrawWireDisc(p0, up, rVal, thickness);
            Handles.DrawWireDisc(p1, up, rVal, thickness);

            Handles.DrawLine(p0 + right * rVal, p1 + right * rVal, thickness);
            Handles.DrawLine(p0 - right * rVal, p1 - right * rVal, thickness);
            Handles.DrawLine(p0 + fwd * rVal, p1 + fwd * rVal, thickness);
            Handles.DrawLine(p0 - fwd * rVal, p1 - fwd * rVal, thickness);

            Handles.DrawWireArc(p1, fwd, right, 180f, rVal, thickness);
            Handles.DrawWireArc(p1, right, -fwd, 180f, rVal, thickness);
            Handles.DrawWireArc(p0, fwd, -right, 180f, rVal, thickness);
            Handles.DrawWireArc(p0, right, fwd, 180f, rVal, thickness);
        }

        private static void DrawPhysBoneRuleGizmo(PhysBoneGuardRule rule, bool isSelected, float alphaScale = 1f)
        {
            var pb = rule.targetPhysBone;
            var chain = PhysBoneAnalyzer.ExtractPhysBoneChain(pb);
            if (chain.Segments.Count == 0) return;

            float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
            float baseR = (rule.overrideRadius ? rule.computedRadius : pb.radius) * rootScale;
            AnimationCurve curve = rule.overrideRadius ? rule.computedRadiusCurve : pb.radiusCurve;

            Color c = isSelected ? ColorPhysBoneSelected : ColorPhysBone;
            c.a *= alphaScale;
            Handles.color = c;
            foreach (var seg in chain.Segments)
            {
                Handles.DrawLine(seg.WorldStart, seg.WorldEnd, isSelected ? 2.0f : 1.0f);
                float segR = baseR * (curve != null && curve.length > 0 ? Mathf.Clamp01(curve.Evaluate(seg.DepthT)) : 1f);
                if (segR > 0.002f)
                {
                    Vector3 dir = (seg.WorldEnd - seg.WorldStart);
                    Vector3 normal = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.up;
                    Handles.DrawWireDisc(seg.WorldEnd, normal, segR);
                    if (isSelected)
                    {
                        Handles.DrawWireDisc((seg.WorldStart + seg.WorldEnd) * 0.5f, normal, segR);
                    }
                }
            }
        }

        private static void DrawHighlightedPhysBones(PhysBonePenetrationGuard guard, List<PhysBoneGuardRule> rules)
        {
            if (rules == null || rules.Count == 0) return;

            int sig = 17;
            var chains = new List<(PhysBoneGuardRule rule, PhysBoneChainData chain)>(rules.Count);
            for (int i = 0; i < rules.Count; i++)
            {
                var r = rules[i];
                if (r == null || r.targetPhysBone == null) continue;
                var ch = PhysBoneAnalyzer.ExtractPhysBoneChain(r.targetPhysBone);
                if (ch.Root == null) continue;
                chains.Add((r, ch));
                sig = sig * 31 + r.targetPhysBone.GetInstanceID();
            }
            if (chains.Count == 0) return;

            if (_cachedHighlightSignature != sig || EditorApplication.timeSinceStartup - _cachedHighlightTime > 0.35)
            {
                RebuildHighlightMeshCache(guard.GetAvatarRoot(), chains, sig);
            }

            var prevZTest = Handles.zTest;
            try
            {
                Handles.zTest = CompareFunction.Always;

                // 1. Highlighted mesh surface vertices weighted to these PhysBone(s)
                if (_cachedHighlightMeshPts.Count > 0)
                {
                    Handles.color = ColorHighlightMeshDot;
                    Camera cam = SceneView.currentDrawingSceneView != null
                        ? SceneView.currentDrawingSceneView.camera
                        : Camera.current;
                    Vector3 camFwd = cam != null ? cam.transform.forward : Vector3.forward;

                    for (int i = 0; i < _cachedHighlightMeshPts.Count; i++)
                    {
                        Vector3 pt = _cachedHighlightMeshPts[i];
                        float dotR = HandleUtility.GetHandleSize(pt) * 0.012f;
                        Handles.DrawSolidDisc(pt, camFwd, dotR);
                    }
                }

                bool singleMode = chains.Count == 1;
                var tagStyle = new GUIStyle(EditorStyles.helpBox)
                {
                    fontSize = 11,
                    fontStyle = FontStyle.Bold,
                    alignment = TextAnchor.MiddleCenter,
                    normal = { textColor = new Color(1f, 0.94f, 0.72f) }
                };

                for (int cIdx = 0; cIdx < chains.Count; cIdx++)
                {
                    var (rule, chain) = chains[cIdx];
                    var pb = rule.targetPhysBone;

                    float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
                    float baseR = (rule.overrideRadius ? rule.computedRadius : pb.radius) * rootScale;
                    AnimationCurve curve = rule.overrideRadius ? rule.computedRadiusCurve : pb.radiusCurve;

                    for (int i = 0; i < chain.Segments.Count; i++)
                    {
                        var seg = chain.Segments[i];
                        Handles.color = ColorHighlightBone;
                        Handles.DrawLine(seg.WorldStart, seg.WorldEnd, singleMode ? 3.6f : 2.6f);

                        float jointSize = HandleUtility.GetHandleSize(seg.WorldEnd) * (singleMode ? 0.032f : 0.022f);
                        Handles.SphereHandleCap(0, seg.WorldEnd, Quaternion.identity, jointSize, EventType.Repaint);

                        if (singleMode)
                        {
                            float segR = baseR * (curve != null && curve.length > 0 ? Mathf.Clamp01(curve.Evaluate(seg.DepthT)) : 1f);
                            if (segR > 0.002f)
                            {
                                Handles.color = ColorHighlightRadius;
                                Vector3 dir = seg.WorldEnd - seg.WorldStart;
                                Vector3 normal = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.up;
                                Handles.DrawWireDisc(seg.WorldEnd, normal, segR, 1.8f);
                                Handles.DrawWireDisc((seg.WorldStart + seg.WorldEnd) * 0.5f, normal, segR, 1.2f);
                            }
                        }
                    }

                    Handles.color = ColorHighlightRoot;
                    var attachPts = PhysBoneAnalyzer.GetAttachmentWorldPositions(chain);
                    for (int i = 0; i < attachPts.Count; i++)
                    {
                        float rootMarker = HandleUtility.GetHandleSize(attachPts[i]) * (singleMode ? 0.055f : 0.040f);
                        Handles.SphereHandleCap(0, attachPts[i], Quaternion.identity, rootMarker, EventType.Repaint);
                    }

                    if (singleMode)
                    {
                        Vector3 labelPos = chain.Root.position + Vector3.up * 0.035f;
                        string catJa = GuardLabelsJa.CategoryName(rule.detectedCategory);
                        string stateJa = rule.enabled ? "選択中" : "未選択";
                        Handles.Label(labelPos, $"{pb.name} [{catJa}]（{stateJa}）", tagStyle);
                    }
                }
            }
            finally
            {
                Handles.zTest = prevZTest;
            }
        }

        private static void RebuildHighlightMeshCache(
            Transform avatarRoot,
            List<(PhysBoneGuardRule rule, PhysBoneChainData chain)> chains,
            int signature)
        {
            _cachedHighlightSignature = signature;
            _cachedHighlightTime = EditorApplication.timeSinceStartup;
            _cachedHighlightMeshPts.Clear();
            if (avatarRoot == null || chains == null || chains.Count == 0) return;

            var targetSet = new HashSet<Transform>();
            for (int i = 0; i < chains.Count; i++)
            {
                var list = chains[i].chain.AllTransforms;
                for (int j = 0; j < list.Count; j++) targetSet.Add(list[j]);
            }
            if (targetSet.Count == 0) return;

            var smrs = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var rawPts = new List<Vector3>(512);
            var tempMesh = new Mesh { name = "PPGuard_HighlightBake" };

            try
            {
                foreach (var smr in smrs)
                {
                    if (smr == null || smr.sharedMesh == null || !smr.gameObject.activeInHierarchy) continue;
                    var bones = smr.bones;
                    if (bones == null || bones.Length == 0) continue;

                    bool anyMatch = false;
                    var isTarget = new bool[bones.Length];
                    for (int b = 0; b < bones.Length; b++)
                    {
                        if (bones[b] != null && targetSet.Contains(bones[b]))
                        {
                            isTarget[b] = true;
                            anyMatch = true;
                        }
                    }
                    if (!anyMatch) continue;

                    var weights = smr.sharedMesh.boneWeights;
                    if (weights == null || weights.Length == 0) continue;

                    var worldVerts = ColliderGeometryUtil.BakeWorldVertices(smr, tempMesh);
                    int count = Mathf.Min(worldVerts.Length, weights.Length);
                    for (int v = 0; v < count; v++)
                    {
                        BoneWeight bw = weights[v];
                        float w = 0f;
                        if (bw.boneIndex0 >= 0 && bw.boneIndex0 < bones.Length && isTarget[bw.boneIndex0]) w += bw.weight0;
                        if (bw.boneIndex1 >= 0 && bw.boneIndex1 < bones.Length && isTarget[bw.boneIndex1]) w += bw.weight1;
                        if (bw.boneIndex2 >= 0 && bw.boneIndex2 < bones.Length && isTarget[bw.boneIndex2]) w += bw.weight2;
                        if (bw.boneIndex3 >= 0 && bw.boneIndex3 < bones.Length && isTarget[bw.boneIndex3]) w += bw.weight3;
                        if (w >= 0.25f)
                        {
                            rawPts.Add(worldVerts[v]);
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempMesh);
            }

            if (rawPts.Count == 0) return;
            int maxPts = chains.Count == 1 ? 320 : 420;
            int step = Mathf.Max(1, rawPts.Count / maxPts);
            for (int i = 0; i < rawPts.Count; i += step)
            {
                _cachedHighlightMeshPts.Add(rawPts[i]);
            }
        }

        private static void DrawPenetrationHits(IReadOnlyList<PenetrationHit> hits)
        {
            var labelStyle = new GUIStyle(EditorStyles.boldLabel)
            {
                fontSize = 10,
                normal = { textColor = new Color(1f, 0.85f, 0.85f) }
            };

            int drawCount = Mathf.Min(hits.Count, 32);
            for (int i = 0; i < drawCount; i++)
            {
                var hit = hits[i];
                float markerR = Mathf.Clamp(hit.DepthMeters * 0.5f, 0.006f, 0.025f);

                Handles.color = ColorPenetration;
                Handles.SphereHandleCap(0, hit.WorldPoint, Quaternion.identity, markerR * 2f, EventType.Repaint);
                Handles.DrawLine(hit.WorldPoint, hit.WorldPoint + hit.PushOutNormal * Mathf.Max(0.03f, hit.DepthMeters * 2f), 2.2f);

                string tag = hit.IsColliderAssigned ? "" : " [未紐づけ]";
                Handles.Label(
                    hit.WorldPoint + hit.PushOutNormal * 0.025f,
                    $"{hit.PhysBoneName} → {hit.ColliderLabel} ({hit.DepthMeters * 1000f:F1}mm){tag}",
                    labelStyle);
            }
        }

        private static void DrawPreviewModeHud(SceneView sceneView)
        {
            Handles.BeginGUI();
            const float w = 340f;
            const float h = 56f;
            var rect = new Rect(12f, sceneView.position.height - h - 36f, w, h);

            EditorGUI.DrawRect(rect, new Color(0.11f, 0.13f, 0.16f, 0.92f));
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, 4f, rect.height),
                PenetrationSimulator.GuardPreviewEnabled
                    ? new Color(0.18f, 0.78f, 0.45f, 1f)
                    : new Color(0.95f, 0.45f, 0.15f, 1f));

            GUILayout.BeginArea(new Rect(rect.x + 10f, rect.y + 6f, rect.width - 16f, rect.height - 10f));
            string modeLabel = PenetrationSimulator.GuardPreviewEnabled ? "ガードON（対策後）" : "ガードOFF（対策前）";
            int hitCount = PenetrationSimulator.LastHits.Count;
            GUILayout.Label(
                $"プレビュー中: {GuardLabelsJa.PoseName(PenetrationSimulator.CurrentPose)} | {modeLabel} | 貫通: {hitCount}件",
                EditorStyles.miniBoldLabel);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(PenetrationSimulator.GuardPreviewEnabled ? "ガードOFF（対策前）に切替" : "ガードON（対策後）に切替", GUILayout.Height(20f)))
            {
                PenetrationSimulator.GuardPreviewEnabled = !PenetrationSimulator.GuardPreviewEnabled;
                PenetrationSimulator.RefreshPreview(true);
            }
            if (GUILayout.Button("元の姿勢に戻す", GUILayout.Height(20f), GUILayout.Width(110f)))
            {
                PenetrationSimulator.StopPreview();
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            Handles.EndGUI();
        }
    }
}
