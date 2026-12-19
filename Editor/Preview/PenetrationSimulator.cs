using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace PenetrationPrevention.Editor
{
    public struct PenetrationHit
    {
        public VRCPhysBone PhysBone;
        public string PhysBoneName;
        public string ColliderId;
        public string ColliderLabel;
        public Vector3 WorldPoint;
        public Vector3 PushOutNormal;
        public float DepthMeters;
        public bool IsColliderAssigned;
    }

    /// <summary>
    /// Non-destructive Edit-Mode test pose & PhysBone sway previewer with guaranteed transform restoration.
    /// </summary>
    [InitializeOnLoad]
    public static class PenetrationSimulator
    {
        private struct TransformSnapshot
        {
            public Vector3 LocalPosition;
            public Quaternion LocalRotation;
            public Vector3 LocalScale;
        }

        private static PhysBonePenetrationGuard _activeGuard;
        private static Transform _activeAvatarRoot;
        private static readonly Dictionary<Transform, TransformSnapshot> _snapshots = new Dictionary<Transform, TransformSnapshot>();
        private static readonly List<PenetrationHit> _lastHits = new List<PenetrationHit>();

        public static bool IsPreviewActive => _activeGuard != null && _snapshots.Count > 0;
        public static PhysBonePenetrationGuard ActiveGuard => _activeGuard;
        public static IReadOnlyList<PenetrationHit> LastHits => _lastHits;

        public static TestPosePreset CurrentPose { get; private set; } = TestPosePreset.Rest;
        public static float PoseBlend { get; private set; } = 1f;
        public static bool SimulateSway { get; set; } = true;
        public static bool GuardPreviewEnabled { get; set; } = true;
        public static float SwayTiltX { get; set; } = 0f; // Forward/Back gravity tilt (deg)
        public static float SwayTiltZ { get; set; } = 0f; // Left/Right gravity tilt (deg)
        public static float WindStrength { get; set; } = 0f; // Virtual wind pushing inward/backward

        static PenetrationSimulator()
        {
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            AssemblyReloadEvents.beforeAssemblyReload += StopPreview;
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingEditMode)
            {
                StopPreview();
            }
        }

        private static void OnSceneSaving(Scene scene, string path)
        {
            // Never allow test poses to be accidentally saved into the scene file
            if (IsPreviewActive)
            {
                StopPreview();
            }
        }

        public static void BeginOrUpdatePreview(
            PhysBonePenetrationGuard guard,
            TestPosePreset pose,
            float blend,
            bool runScan = true)
        {
            if (guard == null)
            {
                StopPreview();
                return;
            }

            Transform avatarRoot = guard.GetAvatarRoot();
            if (avatarRoot == null) return;

            if (_activeGuard != guard || _activeAvatarRoot != avatarRoot)
            {
                StopPreview();
                CaptureSnapshot(guard, avatarRoot);
            }
            else
            {
                // Restore cleanly to rest pose before re-applying new pose & simulation
                RestoreSnapshotOnly();
            }

            CurrentPose = pose;
            PoseBlend = Mathf.Clamp01(blend);

            ApplyHumanoidTestPose(guard, avatarRoot, CurrentPose, PoseBlend);

            if (SimulateSway)
            {
                RunStaticSwaySimulation(guard, avatarRoot, GuardPreviewEnabled);
            }

            if (runScan)
            {
                ScanPenetrationsInternal(guard, avatarRoot);
            }

            SceneView.RepaintAll();
        }

        public static void RefreshPreview(bool runScan = true)
        {
            if (!IsPreviewActive || _activeGuard == null) return;
            BeginOrUpdatePreview(_activeGuard, CurrentPose, PoseBlend, runScan);
        }

        public static void StopPreview()
        {
            if (_snapshots.Count > 0)
            {
                RestoreSnapshotOnly();
                _snapshots.Clear();
            }
            _activeGuard = null;
            _activeAvatarRoot = null;
            _lastHits.Clear();
            CurrentPose = TestPosePreset.Rest;
            SceneView.RepaintAll();
        }

        public static void RunStandaloneScan(PhysBonePenetrationGuard guard)
        {
            if (guard == null) return;
            Transform avatarRoot = guard.GetAvatarRoot();
            if (avatarRoot == null) return;
            ScanPenetrationsInternal(guard, avatarRoot);
            SceneView.RepaintAll();
        }

        /// <summary>
        /// Automatically links missing colliders and slightly boosts padding/radius for detected penetration hits.
        /// Returns number of adjustments made.
        /// </summary>
        public static int AutoFixDetectedPenetrations(PhysBonePenetrationGuard guard)
        {
            if (guard == null || _lastHits.Count == 0) return 0;

            Undo.RecordObject(guard, "Auto-Fix PhysBone Penetrations");

            int fixes = 0;
            var ruleByPb = new Dictionary<VRCPhysBone, PhysBoneGuardRule>();
            foreach (var r in guard.physBoneRules)
            {
                if (r != null && r.targetPhysBone != null && !ruleByPb.ContainsKey(r.targetPhysBone))
                {
                    ruleByPb[r.targetPhysBone] = r;
                }
            }

            var boostedColliders = new HashSet<string>();
            var boostedRules = new HashSet<VRCPhysBone>();

            foreach (var hit in _lastHits)
            {
                if (hit.PhysBone == null || !ruleByPb.TryGetValue(hit.PhysBone, out var rule)) continue;

                if (!hit.IsColliderAssigned && !string.IsNullOrEmpty(hit.ColliderId))
                {
                    if (!rule.assignedColliderIds.Contains(hit.ColliderId))
                    {
                        rule.assignedColliderIds.Add(hit.ColliderId);
                        rule.enabled = true;
                        fixes++;
                    }
                }
                else
                {
                    // Already assigned: gently nudge collider padding & radius without causing over-inflation
                    if (!string.IsNullOrEmpty(hit.ColliderId) && boostedColliders.Add(hit.ColliderId))
                    {
                        var spec = guard.FindColliderById(hit.ColliderId);
                        if (spec != null)
                        {
                            float delta = Mathf.Clamp(hit.DepthMeters * 0.30f, 0.001f, 0.006f);
                            spec.padding = Mathf.Clamp(spec.padding + delta, -0.02f, 0.018f);
                            fixes++;
                        }
                    }

                    if (boostedRules.Add(hit.PhysBone))
                    {
                        rule.overrideRadius = true;
                        rule.radiusPadding = Mathf.Clamp(rule.radiusPadding + 0.001f, 0f, 0.012f);
                        rule.computedRadius = Mathf.Clamp(rule.computedRadius + 0.001f, guard.settings.minPhysBoneRadius, guard.settings.maxPhysBoneRadius);
                        fixes++;
                    }
                }
            }

            EditorUtility.SetDirty(guard);
            if (IsPreviewActive && _activeGuard == guard)
            {
                RefreshPreview(runScan: true);
            }
            return fixes;
        }

        private static void CaptureSnapshot(PhysBonePenetrationGuard guard, Transform avatarRoot)
        {
            _snapshots.Clear();
            _activeGuard = guard;
            _activeAvatarRoot = avatarRoot;

            foreach (var tf in avatarRoot.GetComponentsInChildren<Transform>(true))
            {
                if (tf == null) continue;
                _snapshots[tf] = new TransformSnapshot
                {
                    LocalPosition = tf.localPosition,
                    LocalRotation = tf.localRotation,
                    LocalScale = tf.localScale
                };
            }
        }

        private static void RestoreSnapshotOnly()
        {
            foreach (var kv in _snapshots)
            {
                if (kv.Key == null) continue;
                kv.Key.localPosition = kv.Value.LocalPosition;
                kv.Key.localRotation = kv.Value.LocalRotation;
                kv.Key.localScale = kv.Value.LocalScale;
            }
        }

        /// <summary>
        /// Applies rig-independent Humanoid poses using Avatar-space axes (Right/Up/Forward),
        /// so poses bend cleanly regardless of Blender/FBX bone roll differences.
        /// </summary>
        private static void ApplyHumanoidTestPose(
            PhysBonePenetrationGuard guard,
            Transform avatarRoot,
            TestPosePreset pose,
            float blend)
        {
            if (pose == TestPosePreset.Rest || blend <= 1e-4f) return;

            Animator anim = guard.FindAvatarAnimator();
            if (anim == null || !anim.isHuman) return;

            Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips);
            Transform spine = anim.GetBoneTransform(HumanBodyBones.Spine);
            Transform chest = anim.GetBoneTransform(HumanBodyBones.Chest);
            Transform upperChest = anim.GetBoneTransform(HumanBodyBones.UpperChest);
            Transform head = anim.GetBoneTransform(HumanBodyBones.Head);

            Transform lUpLeg = anim.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            Transform lLoLeg = anim.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
            Transform rUpLeg = anim.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            Transform rLoLeg = anim.GetBoneTransform(HumanBodyBones.RightLowerLeg);

            Transform lUpArm = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            Transform lLoArm = anim.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            Transform rUpArm = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
            Transform rLoArm = anim.GetBoneTransform(HumanBodyBones.RightLowerArm);

            // Compute canonical Avatar basis in world space
            Vector3 up = avatarRoot.up.normalized;
            Vector3 right = avatarRoot.right.normalized;
            if (lUpLeg != null && rUpLeg != null && (rUpLeg.position - lUpLeg.position).sqrMagnitude > 1e-5f)
            {
                Vector3 lr = rUpLeg.position - lUpLeg.position;
                lr -= up * Vector3.Dot(lr, up);
                if (lr.sqrMagnitude > 1e-5f) right = lr.normalized;
            }
            Vector3 forward = Vector3.Cross(right, up).normalized;
            // Ensure forward matches avatarRoot.forward direction
            if (Vector3.Dot(forward, avatarRoot.forward) < 0f)
            {
                forward = -forward;
                right = -right;
            }

            float legLen = 0.35f;
            if (lUpLeg != null && lLoLeg != null)
            {
                legLen = Vector3.Distance(lUpLeg.position, lLoLeg.position);
            }

            switch (pose)
            {
                case TestPosePreset.Sit:
                    if (hips != null) hips.position -= up * (legLen * 0.85f * blend);
                    RotateWorldAxis(spine, right, 8f * blend);
                    RotateWorldAxis(lUpLeg, right, -85f * blend);
                    RotateWorldAxis(lUpLeg, forward, 6f * blend);
                    RotateWorldAxis(lLoLeg, right, 85f * blend);
                    RotateWorldAxis(rUpLeg, right, -85f * blend);
                    RotateWorldAxis(rUpLeg, forward, -6f * blend);
                    RotateWorldAxis(rLoLeg, right, 85f * blend);
                    RotateWorldAxis(lUpArm, forward, -35f * blend);
                    RotateWorldAxis(rUpArm, forward, 35f * blend);
                    break;

                case TestPosePreset.Crouch:
                    if (hips != null) hips.position -= up * (legLen * 1.15f * blend);
                    RotateWorldAxis(spine, right, 16f * blend);
                    RotateWorldAxis(chest, right, 12f * blend);
                    RotateWorldAxis(head, right, -16f * blend);
                    RotateWorldAxis(lUpLeg, right, -108f * blend);
                    RotateWorldAxis(lUpLeg, forward, 10f * blend);
                    RotateWorldAxis(lLoLeg, right, 122f * blend);
                    RotateWorldAxis(rUpLeg, right, -108f * blend);
                    RotateWorldAxis(rUpLeg, forward, -10f * blend);
                    RotateWorldAxis(rLoLeg, right, 122f * blend);
                    RotateWorldAxis(lUpArm, forward, -42f * blend);
                    RotateWorldAxis(rUpArm, forward, 42f * blend);
                    break;

                case TestPosePreset.LeanForward:
                    RotateWorldAxis(spine, right, 22f * blend);
                    RotateWorldAxis(chest, right, 24f * blend);
                    if (upperChest != null) RotateWorldAxis(upperChest, right, 10f * blend);
                    RotateWorldAxis(head, right, -18f * blend);
                    RotateWorldAxis(lUpArm, forward, -45f * blend);
                    RotateWorldAxis(rUpArm, forward, 45f * blend);
                    break;

                case TestPosePreset.LeanBack:
                    RotateWorldAxis(spine, right, -14f * blend);
                    RotateWorldAxis(chest, right, -18f * blend);
                    if (upperChest != null) RotateWorldAxis(upperChest, right, -8f * blend);
                    RotateWorldAxis(head, right, 14f * blend);
                    break;

                case TestPosePreset.ArmsUp:
                    RotateWorldAxis(lUpArm, forward, 105f * blend);
                    RotateWorldAxis(lLoArm, forward, 20f * blend);
                    RotateWorldAxis(rUpArm, forward, -105f * blend);
                    RotateWorldAxis(rLoArm, forward, -20f * blend);
                    break;

                case TestPosePreset.Stride:
                    RotateWorldAxis(spine, right, 6f * blend);
                    RotateWorldAxis(lUpLeg, right, -42f * blend);
                    RotateWorldAxis(lLoLeg, right, 22f * blend);
                    RotateWorldAxis(rUpLeg, right, 32f * blend);
                    RotateWorldAxis(rLoLeg, right, 36f * blend);
                    RotateWorldAxis(lUpArm, forward, -50f * blend);
                    RotateWorldAxis(lUpArm, right, 20f * blend);
                    RotateWorldAxis(rUpArm, forward, 50f * blend);
                    RotateWorldAxis(rUpArm, right, -25f * blend);
                    break;
            }
        }

        private static void RotateWorldAxis(Transform bone, Vector3 worldAxis, float angleDeg)
        {
            if (bone == null || Mathf.Abs(angleDeg) < 1e-4f) return;
            bone.rotation = Quaternion.AngleAxis(angleDeg, worldAxis) * bone.rotation;
        }

        /// <summary>
        /// Lightweight Edit-Mode iterative PhysBone equilibrium solver (gravity + pull + optional Guard colliders & limits).
        /// Lets the user A/B toggle Guard ON vs OFF in SceneView!
        /// </summary>
        private static void RunStaticSwaySimulation(
            PhysBonePenetrationGuard guard,
            Transform avatarRoot,
            bool useGuardConfig)
        {
            var physBones = avatarRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var allRoots = new HashSet<Transform>(physBones.Where(p => p != null)
                .Select(p => p.rootTransform != null ? p.rootTransform : p.transform));

            var ruleByPb = new Dictionary<VRCPhysBone, PhysBoneGuardRule>();
            foreach (var r in guard.physBoneRules)
            {
                if (r != null && r.targetPhysBone != null && !ruleByPb.ContainsKey(r.targetPhysBone))
                {
                    ruleByPb[r.targetPhysBone] = r;
                }
            }

            // Build world-space colliders in the CURRENT test pose
            var guardColliderMap = new Dictionary<string, WorldColliderShape>();
            foreach (var spec in guard.colliderSpecs)
            {
                if (spec == null || !spec.enabled || spec.rootTransform == null) continue;
                guardColliderMap[spec.id] = WorldColliderShape.FromSpec(spec, guard.settings.globalPadding);
            }

            // Gravity direction tilted by user sliders
            Quaternion tilt = Quaternion.Euler(SwayTiltX, 0f, SwayTiltZ);
            Vector3 gravityDir = (tilt * Vector3.down).normalized;
            Vector3 windDir = avatarRoot.forward * WindStrength;

            foreach (var pb in physBones)
            {
                if (pb == null || !pb.enabled) continue;
                ruleByPb.TryGetValue(pb, out var rule);
                bool applyRule = useGuardConfig && rule != null && rule.enabled;

                var chain = PhysBoneAnalyzer.ExtractPhysBoneChain(pb, allRoots);
                if (chain.Segments.Count == 0) continue;

                // Gather active colliders for this PhysBone in either Guard ON or OFF mode
                var activeCols = new List<WorldColliderShape>();
                if (!applyRule || rule.keepExistingColliders)
                {
                    if (pb.colliders != null)
                    {
                        foreach (var c in pb.colliders)
                        {
                            if (c != null) activeCols.Add(WorldColliderShape.FromVrcCollider(c));
                        }
                    }
                }
                if (applyRule)
                {
                    if (rule.assignedColliderIds != null)
                    {
                        foreach (var id in rule.assignedColliderIds)
                        {
                            if (guardColliderMap.TryGetValue(id, out var shape))
                            {
                                activeCols.Add(shape);
                            }
                        }
                    }
                    if (rule.extraSceneColliders != null)
                    {
                        foreach (var c in rule.extraSceneColliders)
                        {
                            if (c != null) activeCols.Add(WorldColliderShape.FromVrcCollider(c));
                        }
                    }
                }

                float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
                float baseRadius = (applyRule && rule.overrideRadius ? rule.computedRadius : pb.radius) * rootScale;
                AnimationCurve radiusCurve = applyRule && rule.overrideRadius ? rule.computedRadiusCurve : pb.radiusCurve;

                // Limit parameters: always respect the avatar's original Limit without overriding it
                var limitType = pb.limitType;
                float maxAngleX = pb.maxAngleX;
                float maxAngleZ = pb.maxAngleZ;
                Vector3 limitRot = pb.limitRotation;

                // Effective pull / gravity for equilibrium preview
                float pull = Mathf.Clamp(pb.pull, 0.05f, 1f);
                float grav = Mathf.Max(0.15f, Mathf.Abs(pb.gravity) + (Mathf.Abs(SwayTiltX) + Mathf.Abs(SwayTiltZ) > 1f ? 0.35f : 0.1f));

                // Solve top-down along segments (3 passes for chain stability)
                for (int iter = 0; iter < 3; iter++)
                {
                    foreach (var seg in chain.Segments)
                    {
                        if (seg.ParentBone == null || seg.ChildBone == null) continue;

                        Vector3 parentPos = seg.ParentBone.position;
                        Vector3 childPos = seg.ChildBone.position;
                        Vector3 restVec = childPos - parentPos;
                        float segLen = restVec.magnitude;
                        if (segLen < 1e-5f) continue;

                        Vector3 restDir = restVec / segLen;
                        Vector3 targetDir = restDir;

                        // Apply gravity & wind pull proportional to (1 - pull)
                        float swayFactor = Mathf.Clamp01((1f - pull) * 0.75f + 0.15f);
                        Vector3 forceVec = gravityDir * grav * 0.35f + windDir * 0.4f;
                        targetDir = (restDir + forceVec * swayFactor).normalized;

                        // Apply simplified Limit constraint around parent bone
                        if (limitType != VRCPhysBoneBase.LimitType.None && maxAngleX < 179f)
                        {
                            Quaternion limitCenterRot = seg.ParentBone.rotation * Quaternion.Euler(limitRot);
                            Vector3 limitAxis = (limitCenterRot * Quaternion.Inverse(seg.ParentBone.rotation)) * restDir;
                            float maxDeg = limitType == VRCPhysBoneBase.LimitType.Polar
                                ? Mathf.Max(maxAngleX, maxAngleZ)
                                : maxAngleX;
                            float angle = Vector3.Angle(limitAxis, targetDir);
                            if (angle > maxDeg)
                            {
                                targetDir = Vector3.RotateTowards(limitAxis, targetDir, maxDeg * Mathf.Deg2Rad, 0f).normalized;
                            }
                        }

                        Vector3 proposedEnd = parentPos + targetDir * segLen;

                        // Push out of active colliders
                        float segR = baseRadius * (radiusCurve != null && radiusCurve.length > 0
                            ? Mathf.Clamp01(radiusCurve.Evaluate(seg.DepthT))
                            : 1f);

                        if (pb.allowCollision != VRCPhysBoneBase.AdvancedBool.False || applyRule)
                        {
                            for (int cPass = 0; cPass < 2; cPass++)
                            {
                                for (int c = 0; c < activeCols.Count; c++)
                                {
                                    float sdf = activeCols[c].SegmentSignedDistance(parentPos, proposedEnd, segR, out _, out Vector3 pushOut);
                                    if (sdf < 0f)
                                    {
                                        proposedEnd += pushOut * (-sdf + 0.001f);
                                        Vector3 fixedDir = (proposedEnd - parentPos);
                                        if (fixedDir.sqrMagnitude > 1e-8f)
                                        {
                                            proposedEnd = parentPos + fixedDir.normalized * segLen;
                                        }
                                    }
                                }
                            }
                        }

                        Vector3 finalDir = (proposedEnd - parentPos).normalized;
                        Quaternion deltaRot = Quaternion.FromToRotation(restDir, finalDir);
                        seg.ParentBone.rotation = deltaRot * seg.ParentBone.rotation;
                    }
                }
            }
        }

        private static void ScanPenetrationsInternal(PhysBonePenetrationGuard guard, Transform avatarRoot)
        {
            _lastHits.Clear();
            if (guard == null || avatarRoot == null) return;

            var worldColliders = new List<(ColliderFitSpec spec, WorldColliderShape shape)>();
            foreach (var spec in guard.colliderSpecs)
            {
                if (spec == null || !spec.enabled || spec.rootTransform == null) continue;
                worldColliders.Add((spec, WorldColliderShape.FromSpec(spec, guard.settings.globalPadding)));
            }
            if (worldColliders.Count == 0) return;

            var allPbs = avatarRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var allRoots = new HashSet<Transform>(allPbs.Where(p => p != null)
                .Select(p => p.rootTransform != null ? p.rootTransform : p.transform));

            var ruleByPb = new Dictionary<VRCPhysBone, PhysBoneGuardRule>();
            foreach (var r in guard.physBoneRules)
            {
                if (r != null && r.targetPhysBone != null && !ruleByPb.ContainsKey(r.targetPhysBone))
                {
                    ruleByPb[r.targetPhysBone] = r;
                }
            }

            foreach (var pb in allPbs)
            {
                if (pb == null || !pb.enabled) continue;
                var chain = PhysBoneAnalyzer.ExtractPhysBoneChain(pb, allRoots);
                if (chain.Segments.Count == 0) continue;

                ruleByPb.TryGetValue(pb, out var rule);
                if (rule != null && rule.detectedCategory == PhysBoneCategory.Breast && !rule.autoAssignColliders)
                {
                    continue;
                }

                var ownBones = new HashSet<Transform>(chain.AllTransforms);
                var assignedIds = new HashSet<string>(rule?.assignedColliderIds ?? new List<string>());
                var colliderBones = new HashSet<Transform>(worldColliders.Where(w => w.spec.rootTransform != null).Select(w => w.spec.rootTransform));
                Transform attachmentBone = chain.Root != null
                    ? MeshColliderFitter.FindNearestAncestorInSet(chain.Root.parent, colliderBones)
                    : null;
                var attachmentPoints = PhysBoneAnalyzer.GetAttachmentWorldPositions(chain);
                var cat = rule != null ? rule.detectedCategory : PhysBoneAnalyzer.DetectCategory(pb, chain);

                float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
                float baseRadius = (rule != null && rule.overrideRadius ? rule.computedRadius : pb.radius) * rootScale;
                AnimationCurve curve = rule != null && rule.overrideRadius ? rule.computedRadiusCurve : pb.radiusCurve;

                // Track worst penetration per (PhysBone, Collider) pair
                var worstByCol = new Dictionary<string, PenetrationHit>();

                foreach (var seg in chain.Segments)
                {
                    // Never flag the root bone segment itself (DepthIndex == 0) when root avoidance is active
                    if (guard.settings.avoidPhysBoneRoots && seg.DepthIndex == 0) continue;

                    float segR = baseRadius * (curve != null && curve.length > 0 ? Mathf.Clamp01(curve.Evaluate(seg.DepthT)) : 1f);

                    foreach (var (spec, shape) in worldColliders)
                    {
                        if (spec.rootTransform != null && ownBones.Contains(spec.rootTransform)) continue;
                        // Respect root attachment avoidance: never flag or re-link any collider excluded for the root zone
                        if (!assignedIds.Contains(spec.id) &&
                            PhysBoneAnalyzer.ShouldExcludeColliderForRootZone(chain, cat, attachmentBone, attachmentPoints, spec, shape, guard.settings))
                        {
                            continue;
                        }

                        // Test segment tip and midpoint for non-root segments
                        Vector3 testPt = seg.WorldEnd;
                        float sdf = shape.SignedDistance(testPt, out Vector3 pushOut) - segR;

                        Vector3 midPt = (seg.WorldStart + seg.WorldEnd) * 0.5f;
                        float midSdf = shape.SignedDistance(midPt, out Vector3 midOut) - segR;
                        if (midSdf < sdf)
                        {
                            sdf = midSdf;
                            testPt = midPt;
                            pushOut = midOut;
                        }

                        // Ignore tiny sub-2mm grazing contact
                        if (sdf < -0.002f)
                        {
                            float depth = -sdf;
                            if (!worstByCol.TryGetValue(spec.id, out var existing) || depth > existing.DepthMeters)
                            {
                                worstByCol[spec.id] = new PenetrationHit
                                {
                                    PhysBone = pb,
                                    PhysBoneName = pb.name,
                                    ColliderId = spec.id,
                                    ColliderLabel = spec.label,
                                    WorldPoint = testPt,
                                    PushOutNormal = pushOut,
                                    DepthMeters = depth,
                                    IsColliderAssigned = assignedIds.Contains(spec.id)
                                };
                            }
                        }
                    }
                }

                _lastHits.AddRange(worstByCol.Values);
            }

            _lastHits.Sort((a, b) => b.DepthMeters.CompareTo(a.DepthMeters));
        }
    }
}
