using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;

namespace PenetrationPrevention.Editor
{
    [InitializeOnLoad]
    public static class PenetrationSceneOverlay
    {
        public static PhysBonePenetrationGuard WindowTrackedGuard { get; set; }

        private static readonly Color ColorAutoCollider = new Color(0.22f, 0.74f, 0.97f, 0.65f);
        private static readonly Color ColorManualCollider = new Color(0.96f, 0.62f, 0.05f, 0.80f);
        private static readonly Color ColorSelectedCollider = new Color(0.15f, 0.90f, 1.00f, 1.00f);
        private static readonly Color ColorDisabledCollider = new Color(0.55f, 0.55f, 0.55f, 0.28f);
        private static readonly Color ColorPhysBone = new Color(0.30f, 0.85f, 0.55f, 0.65f);
        private static readonly Color ColorPhysBoneSelected = new Color(0.45f, 1.00f, 0.65f, 0.95f);
        private static readonly Color ColorPenetration = new Color(0.95f, 0.25f, 0.25f, 0.95f);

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

                for (int i = 0; i < guard.colliderSpecs.Count; i++)
                {
                    var spec = guard.colliderSpecs[i];
                    if (spec == null || spec.rootTransform == null) continue;
                    bool isSelected = i == guard.selectedColliderIndex;

                    if (filterIds != null && !isSelected && !filterIds.Contains(spec.id)) continue;
                    if (!spec.enabled && !isSelected) continue;

                    var shape = WorldColliderShape.FromSpec(spec, guard.settings.globalPadding);
                    Color col = !spec.enabled ? ColorDisabledCollider :
                                isSelected ? ColorSelectedCollider :
                                spec.manualOverride ? ColorManualCollider : ColorAutoCollider;

                    DrawColliderShape(shape, col, isSelected ? 2.2f : 1.2f);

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
                    bool isSelected = i == guard.selectedRuleIndex;
                    if (!rule.enabled && !isSelected) continue;

                    DrawPhysBoneRuleGizmo(rule, isSelected);
                }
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

        private static void DrawPhysBoneRuleGizmo(PhysBoneGuardRule rule, bool isSelected)
        {
            var pb = rule.targetPhysBone;
            var chain = PhysBoneAnalyzer.ExtractPhysBoneChain(pb);
            if (chain.Segments.Count == 0) return;

            float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
            float baseR = (rule.overrideRadius ? rule.computedRadius : pb.radius) * rootScale;
            AnimationCurve curve = rule.overrideRadius ? rule.computedRadiusCurve : pb.radiusCurve;

            Handles.color = isSelected ? ColorPhysBoneSelected : ColorPhysBone;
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
