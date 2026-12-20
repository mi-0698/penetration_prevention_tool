using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

        private struct MaFollowerBinding
        {
            public Transform BaseBone;
            public Transform MergeBone;
            public Vector3 RelLocalPos;
            public Quaternion RelRot;
            public Vector3 OrigLocalScale;
            public int Depth;
        }

        private static PhysBonePenetrationGuard _activeGuard;
        private static Transform _activeAvatarRoot;
        private static readonly List<(Transform tf, TransformSnapshot snap)> _snapshotList = new List<(Transform, TransformSnapshot)>();
        private static readonly List<MaFollowerBinding> _maFollowerBindings = new List<MaFollowerBinding>();
        private static readonly HashSet<Transform> _maFollowerTransforms = new HashSet<Transform>();
        private static readonly List<Component> _pausedMergeArmatures = new List<Component>();
        private static readonly List<Component> _pausedMoveIndeps = new List<Component>();
        private static readonly List<PenetrationHit> _lastHits = new List<PenetrationHit>();

        public static bool IsPreviewActive => _activeGuard != null && _snapshotList.Count > 0;
        public static bool HasActiveModularAvatarLock => _pausedMergeArmatures.Count > 0 || _pausedMoveIndeps.Count > 0;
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
                // Restore EVERY transform (base + outfits) cleanly to the exact initial rest snapshot first
                RestoreSnapshotOnly();
            }

            CurrentPose = pose;
            PoseBlend = Mathf.Clamp01(blend);

            // 1. Pose avatar base Humanoid bones
            ApplyHumanoidTestPose(guard, avatarRoot, CurrentPose, PoseBlend);

            // 2. Follow all Modular Avatar MergeArmature & BoneProxy outfit bones directly from initial relative offsets
            //    (Works regardless of MA LockMode, tracks instantly on the same frame, and NEVER accumulates drift!)
            SyncModularAvatarFollowersToPose();

            // 3. Simulate PhysBone sway (skipping MA-bound skeleton bones, simulating outfit skirts/ribbons/hair cleanly)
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
            if (_snapshotList.Count > 0)
            {
                RestoreSnapshotOnly();
                _snapshotList.Clear();
            }

            // Re-enable & cleanly reinitialize MA ArmatureLock at the exact restored rest pose
            ResumeAndResetModularAvatarLocks();

            _maFollowerBindings.Clear();
            _maFollowerTransforms.Clear();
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
            _snapshotList.Clear();
            _maFollowerBindings.Clear();
            _maFollowerTransforms.Clear();
            _pausedMergeArmatures.Clear();
            _pausedMoveIndeps.Clear();
            _activeGuard = guard;
            _activeAvatarRoot = avatarRoot;

            // 1. Snapshot EVERY transform under avatarRoot in top-down (parent-before-child) order
            //    so "Restore Rest Pose" unconditionally reverts every single bone & outfit back to 0.000mm drift!
            foreach (var tf in avatarRoot.GetComponentsInChildren<Transform>(true))
            {
                if (tf == null) continue;
                _snapshotList.Add((tf, new TransformSnapshot
                {
                    LocalPosition = tf.localPosition,
                    LocalRotation = tf.localRotation,
                    LocalScale = tf.localScale
                }));
            }

            // 2. Capture Modular Avatar MergeArmature & BoneProxy relative bindings AND temporarily pause MA's
            //    background ArmatureLock during preview so it never corrupts its own offsets while switching poses.
            CaptureAndPauseModularAvatarLocks(avatarRoot);
        }

        private static void CaptureAndPauseModularAvatarLocks(Transform avatarRoot)
        {
            if (avatarRoot == null) return;

            var components = avatarRoot.GetComponentsInChildren<Component>(true);
            for (int i = 0; i < components.Length; i++)
            {
                var comp = components[i];
                if (comp == null) continue;
                Type t = comp.GetType();
                string typeName = t.Name;

                if (typeName == "ModularAvatarMergeArmature")
                {
                    // Also bind (mergeTargetObject, mergeRoot) itself so MergeArmatures attached directly
                    // to a moving bone (e.g. Head/Chest/Hips hat or outfit piece) follow the pose too!
                    try
                    {
                        var targetObjProp = t.GetProperty("mergeTargetObject", BindingFlags.Public | BindingFlags.Instance);
                        if (targetObjProp?.GetValue(comp) is GameObject baseRootGo &&
                            baseRootGo != null &&
                            baseRootGo.transform != comp.transform &&
                            _maFollowerTransforms.Add(comp.transform))
                        {
                            Transform baseTf = baseRootGo.transform;
                            _maFollowerBindings.Add(new MaFollowerBinding
                            {
                                BaseBone = baseTf,
                                MergeBone = comp.transform,
                                RelLocalPos = baseTf.InverseTransformPoint(comp.transform.position),
                                RelRot = Quaternion.Inverse(baseTf.rotation) * comp.transform.rotation,
                                OrigLocalScale = comp.transform.localScale,
                                Depth = GetHierarchyDepth(comp.transform)
                            });
                        }
                    }
                    catch
                    {
                        // Ignore reflection fallback
                    }

                    // Collect exact (baseBone, mergeBone) pairs via public GetBonesMapping()
                    var getMapMethod = t.GetMethod("GetBonesMapping", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                    if (getMapMethod != null)
                    {
                        try
                        {
                            var pairsObj = getMapMethod.Invoke(comp, null) as IEnumerable;
                            if (pairsObj != null)
                            {
                                foreach (var pair in pairsObj)
                                {
                                    if (pair == null) continue;
                                    var pt = pair.GetType();
                                    var f1 = pt.GetField("Item1");
                                    var f2 = pt.GetField("Item2");
                                    if (f1?.GetValue(pair) is Transform baseBone &&
                                        f2?.GetValue(pair) is Transform mergeBone &&
                                        baseBone != null && mergeBone != null &&
                                        _maFollowerTransforms.Add(mergeBone))
                                    {
                                        _maFollowerBindings.Add(new MaFollowerBinding
                                        {
                                            BaseBone = baseBone,
                                            MergeBone = mergeBone,
                                            RelLocalPos = baseBone.InverseTransformPoint(mergeBone.position),
                                            RelRot = Quaternion.Inverse(baseBone.rotation) * mergeBone.rotation,
                                            OrigLocalScale = mergeBone.localScale,
                                            Depth = GetHierarchyDepth(mergeBone)
                                        });
                                    }
                                }
                            }
                        }
                        catch
                        {
                            // Ignore reflection errors if MA internals change
                        }
                    }

                    // Temporarily pause MA's internal _lockController ONLY if it was enabled, without mutating serialized fields
                    try
                    {
                        var ctrlField = t.GetField("_lockController", BindingFlags.NonPublic | BindingFlags.Instance);
                        object ctrl = ctrlField?.GetValue(comp);
                        if (ctrl != null)
                        {
                            var enabledProp = ctrl.GetType().GetProperty("Enabled", BindingFlags.Public | BindingFlags.Instance);
                            if (enabledProp != null && enabledProp.CanRead && enabledProp.CanWrite &&
                                enabledProp.GetValue(ctrl) is bool wasEnabled && wasEnabled)
                            {
                                enabledProp.SetValue(ctrl, false);
                                _pausedMergeArmatures.Add(comp);
                            }
                        }
                    }
                    catch
                    {
                        // Safe fallback
                    }
                }
                else if (typeName == "ModularAvatarBoneProxy")
                {
                    try
                    {
                        var targetProp = t.GetProperty("target", BindingFlags.Public | BindingFlags.Instance);
                        if (targetProp?.GetValue(comp) is Transform targetBone && targetBone != null &&
                            _maFollowerTransforms.Add(comp.transform))
                        {
                            _maFollowerBindings.Add(new MaFollowerBinding
                            {
                                BaseBone = targetBone,
                                MergeBone = comp.transform,
                                RelLocalPos = targetBone.InverseTransformPoint(comp.transform.position),
                                RelRot = Quaternion.Inverse(targetBone.rotation) * comp.transform.rotation,
                                OrigLocalScale = comp.transform.localScale,
                                Depth = GetHierarchyDepth(comp.transform)
                            });
                        }
                    }
                    catch
                    {
                        // Safe fallback
                    }
                }
                else if (typeName == "MAMoveIndependently")
                {
                    try
                    {
                        var mgrType = t.Assembly.GetType("nadena.dev.modular_avatar.core.armature_lock.MaMoveIndependentlyManager");
                        var instProp = mgrType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                        object mgr = instProp?.GetValue(null);
                        var deactMethod = mgrType?.GetMethod("Deactivate", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (mgr != null && deactMethod != null)
                        {
                            deactMethod.Invoke(mgr, new object[] { comp });
                            _pausedMoveIndeps.Add(comp);
                        }
                    }
                    catch
                    {
                        // Safe fallback
                    }
                }
            }

            // Sort bindings parent-before-child so child outfit bones always follow updated parents
            _maFollowerBindings.Sort((a, b) => a.Depth.CompareTo(b.Depth));
        }

        private static void SyncModularAvatarFollowersToPose()
        {
            for (int i = 0; i < _maFollowerBindings.Count; i++)
            {
                var b = _maFollowerBindings[i];
                if (b.BaseBone == null || b.MergeBone == null) continue;
                b.MergeBone.position = b.BaseBone.TransformPoint(b.RelLocalPos);
                b.MergeBone.rotation = b.BaseBone.rotation * b.RelRot;
                b.MergeBone.localScale = b.OrigLocalScale;
            }
        }

        private static void ResumeAndResetModularAvatarLocks()
        {
            for (int i = 0; i < _pausedMergeArmatures.Count; i++)
            {
                var comp = _pausedMergeArmatures[i];
                if (comp == null) continue;
                try
                {
                    var resetMethod = comp.GetType().GetMethod("ResetArmatureLock", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                    if (resetMethod != null)
                    {
                        resetMethod.Invoke(comp, null);
                    }
                    else
                    {
                        var ctrlField = comp.GetType().GetField("_lockController", BindingFlags.NonPublic | BindingFlags.Instance);
                        object ctrl = ctrlField?.GetValue(comp);
                        var enabledProp = ctrl?.GetType().GetProperty("Enabled", BindingFlags.Public | BindingFlags.Instance);
                        bool isCompEnabled = comp is Behaviour beh && beh.enabled;
                        enabledProp?.SetValue(ctrl, isCompEnabled);
                    }
                }
                catch
                {
                    // Ignore
                }
            }
            _pausedMergeArmatures.Clear();

            for (int i = 0; i < _pausedMoveIndeps.Count; i++)
            {
                var comp = _pausedMoveIndeps[i];
                if (comp == null) continue;
                try
                {
                    if (comp is Behaviour beh && !beh.enabled) continue;
                    var mgrType = comp.GetType().Assembly.GetType("nadena.dev.modular_avatar.core.armature_lock.MaMoveIndependentlyManager");
                    var instProp = mgrType?.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                    object mgr = instProp?.GetValue(null);
                    var actMethod = mgrType?.GetMethod("Activate", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (mgr != null && actMethod != null)
                    {
                        actMethod.Invoke(mgr, new object[] { comp });
                    }
                }
                catch
                {
                    // Ignore
                }
            }
            _pausedMoveIndeps.Clear();
        }

        private static int GetHierarchyDepth(Transform tf)
        {
            int d = 0;
            while (tf != null && tf.parent != null)
            {
                d++;
                tf = tf.parent;
            }
            return d;
        }

        private static void RestoreSnapshotOnly()
        {
            for (int i = 0; i < _snapshotList.Count; i++)
            {
                var (tf, snap) = _snapshotList[i];
                if (tf == null) continue;
                tf.localPosition = snap.LocalPosition;
                tf.localRotation = snap.LocalRotation;
                tf.localScale = snap.LocalScale;
            }
        }

        /// <summary>
        /// Applies rig-independent Humanoid poses using target world directions (AimBoneToward),
        /// so legs, arms, elbows, wrists, and fingers bend naturally regardless of bone roll axes.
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
            Transform lFoot = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
            Transform lToes = anim.GetBoneTransform(HumanBodyBones.LeftToes);

            Transform rUpLeg = anim.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            Transform rLoLeg = anim.GetBoneTransform(HumanBodyBones.RightLowerLeg);
            Transform rFoot = anim.GetBoneTransform(HumanBodyBones.RightFoot);
            Transform rToes = anim.GetBoneTransform(HumanBodyBones.RightToes);

            Transform lShoulder = anim.GetBoneTransform(HumanBodyBones.LeftShoulder);
            Transform lUpArm = anim.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            Transform lLoArm = anim.GetBoneTransform(HumanBodyBones.LeftLowerArm);
            Transform lHand = anim.GetBoneTransform(HumanBodyBones.LeftHand);

            Transform rShoulder = anim.GetBoneTransform(HumanBodyBones.RightShoulder);
            Transform rUpArm = anim.GetBoneTransform(HumanBodyBones.RightUpperArm);
            Transform rLoArm = anim.GetBoneTransform(HumanBodyBones.RightLowerArm);
            Transform rHand = anim.GetBoneTransform(HumanBodyBones.RightHand);

            // Compute canonical Avatar basis (Up, Right = LeftLeg->RightLeg, Forward)
            Vector3 up = avatarRoot.up.normalized;
            Vector3 right = avatarRoot.right.normalized;
            if (lUpLeg != null && rUpLeg != null && (rUpLeg.position - lUpLeg.position).sqrMagnitude > 1e-5f)
            {
                Vector3 lr = rUpLeg.position - lUpLeg.position;
                lr -= up * Vector3.Dot(lr, up);
                if (lr.sqrMagnitude > 1e-5f) right = lr.normalized;
            }
            else if (lUpArm != null && rUpArm != null && (rUpArm.position - lUpArm.position).sqrMagnitude > 1e-5f)
            {
                Vector3 lr = rUpArm.position - lUpArm.position;
                lr -= up * Vector3.Dot(lr, up);
                if (lr.sqrMagnitude > 1e-5f) right = lr.normalized;
            }

            Vector3 forward = Vector3.Cross(right, up).normalized;
            // Verify forward against Foot->Toes (most reliable indicator of avatar facing direction)
            Vector3 refFwd = avatarRoot.forward;
            if (lFoot != null && lToes != null && (lToes.position - lFoot.position).sqrMagnitude > 1e-5f)
            {
                refFwd = lToes.position - lFoot.position;
            }
            else if (rFoot != null && rToes != null && (rToes.position - rFoot.position).sqrMagnitude > 1e-5f)
            {
                refFwd = rToes.position - rFoot.position;
            }
            refFwd -= up * Vector3.Dot(refFwd, up);
            if (refFwd.sqrMagnitude > 1e-5f && Vector3.Dot(forward, refFwd) < 0f)
            {
                forward = -forward;
            }

            // Pitch axis: rotating by +angle around pitchRight pitches upper body FORWARD (up -> forward)
            Vector3 pitchRight = Vector3.Cross(up, forward).normalized;
            if (pitchRight.sqrMagnitude < 1e-5f) pitchRight = right;

            Vector3 lSide = -right;
            Vector3 rSide = right;

            float legLen = 0.35f;
            if (lUpLeg != null && lLoLeg != null)
            {
                legLen = Vector3.Distance(lUpLeg.position, lLoLeg.position);
            }

            switch (pose)
            {
                case TestPosePreset.Stand:
                    // Natural relaxed standing pose (arms lowered smoothly, elbows & fingers softly bent)
                    AimShoulderDown(lShoulder, lUpArm, lSide, up, 0.14f, blend);
                    AimShoulderDown(rShoulder, rUpArm, rSide, up, 0.14f, blend);
                    AimBoneToward(lUpArm, lLoArm, -up * 0.94f + lSide * 0.25f + forward * 0.08f, blend);
                    AimBoneToward(lLoArm, lHand, -up * 0.90f + lSide * 0.15f + forward * 0.30f, blend);
                    AimBoneToward(rUpArm, rLoArm, -up * 0.94f + rSide * 0.25f + forward * 0.08f, blend);
                    AimBoneToward(rLoArm, rHand, -up * 0.90f + rSide * 0.15f + forward * 0.30f, blend);
                    RelaxHandAndFingers(anim, true, -up * 0.92f + forward * 0.24f, rSide, 22f, blend);
                    RelaxHandAndFingers(anim, false, -up * 0.92f + forward * 0.24f, lSide, 22f, blend);
                    break;

                case TestPosePreset.Sit:
                    if (hips != null) hips.position -= up * (legLen * 0.85f * blend);
                    RotateWorldAxis(spine, pitchRight, 8f * blend);
                    AimBoneToward(lUpLeg, lLoLeg, forward * 0.96f + lSide * 0.12f - up * 0.08f, blend);
                    AimBoneToward(lLoLeg, lFoot, -up * 0.98f + forward * 0.08f, blend);
                    AimBoneToward(rUpLeg, rLoLeg, forward * 0.96f + rSide * 0.12f - up * 0.08f, blend);
                    AimBoneToward(rLoLeg, rFoot, -up * 0.98f + forward * 0.08f, blend);

                    // Arms lowered with hands resting naturally above thighs/knees
                    AimShoulderDown(lShoulder, lUpArm, lSide, up, 0.15f, blend);
                    AimShoulderDown(rShoulder, rUpArm, rSide, up, 0.15f, blend);
                    AimBoneToward(lUpArm, lLoArm, -up * 0.85f + forward * 0.42f + lSide * 0.20f, blend);
                    AimBoneToward(lLoArm, lHand, forward * 0.86f - up * 0.38f + rSide * 0.24f, blend);
                    AimBoneToward(rUpArm, rLoArm, -up * 0.85f + forward * 0.42f + rSide * 0.20f, blend);
                    AimBoneToward(rLoArm, rHand, forward * 0.86f - up * 0.38f + lSide * 0.24f, blend);
                    RelaxHandAndFingers(anim, true, forward * 0.88f - up * 0.35f, -up, 26f, blend);
                    RelaxHandAndFingers(anim, false, forward * 0.88f - up * 0.35f, -up, 26f, blend);
                    break;

                case TestPosePreset.Crouch:
                    if (hips != null) hips.position -= up * (legLen * 1.15f * blend);
                    RotateWorldAxis(spine, pitchRight, 16f * blend);
                    RotateWorldAxis(chest, pitchRight, 12f * blend);
                    RotateWorldAxis(head, pitchRight, -16f * blend);
                    AimBoneToward(lUpLeg, lLoLeg, forward * 0.88f + up * 0.32f + lSide * 0.20f, blend);
                    AimBoneToward(lLoLeg, lFoot, -up * 0.78f - forward * 0.60f, blend);
                    AimBoneToward(rUpLeg, rLoLeg, forward * 0.88f + up * 0.32f + rSide * 0.20f, blend);
                    AimBoneToward(rLoLeg, rFoot, -up * 0.78f - forward * 0.60f, blend);

                    AimShoulderDown(lShoulder, lUpArm, lSide, up, 0.16f, blend);
                    AimShoulderDown(rShoulder, rUpArm, rSide, up, 0.16f, blend);
                    AimBoneToward(lUpArm, lLoArm, -up * 0.74f + forward * 0.60f + lSide * 0.18f, blend);
                    AimBoneToward(lLoArm, lHand, forward * 0.64f - up * 0.64f + rSide * 0.25f, blend);
                    AimBoneToward(rUpArm, rLoArm, -up * 0.74f + forward * 0.60f + rSide * 0.18f, blend);
                    AimBoneToward(rLoArm, rHand, forward * 0.64f - up * 0.64f + lSide * 0.25f, blend);
                    RelaxHandAndFingers(anim, true, forward * 0.60f - up * 0.72f, rSide, 30f, blend);
                    RelaxHandAndFingers(anim, false, forward * 0.60f - up * 0.72f, lSide, 30f, blend);
                    break;

                case TestPosePreset.LeanForward:
                    RotateWorldAxis(spine, pitchRight, 22f * blend);
                    RotateWorldAxis(chest, pitchRight, 24f * blend);
                    if (upperChest != null) RotateWorldAxis(upperChest, pitchRight, 10f * blend);
                    RotateWorldAxis(head, pitchRight, -18f * blend);

                    AimShoulderDown(lShoulder, lUpArm, lSide, up, 0.12f, blend);
                    AimShoulderDown(rShoulder, rUpArm, rSide, up, 0.12f, blend);
                    AimBoneToward(lUpArm, lLoArm, -up * 0.96f + lSide * 0.14f + forward * 0.16f, blend);
                    AimBoneToward(lLoArm, lHand, -up * 0.94f + forward * 0.28f + lSide * 0.08f, blend);
                    AimBoneToward(rUpArm, rLoArm, -up * 0.96f + rSide * 0.14f + forward * 0.16f, blend);
                    AimBoneToward(rLoArm, rHand, -up * 0.94f + forward * 0.28f + rSide * 0.08f, blend);
                    RelaxHandAndFingers(anim, true, -up * 0.95f + forward * 0.20f, rSide, 22f, blend);
                    RelaxHandAndFingers(anim, false, -up * 0.95f + forward * 0.20f, lSide, 22f, blend);
                    break;

                case TestPosePreset.LeanBack:
                    RotateWorldAxis(spine, pitchRight, -14f * blend);
                    RotateWorldAxis(chest, pitchRight, -18f * blend);
                    if (upperChest != null) RotateWorldAxis(upperChest, pitchRight, -8f * blend);
                    RotateWorldAxis(head, pitchRight, 14f * blend);

                    AimShoulderDown(lShoulder, lUpArm, lSide, up, 0.12f, blend);
                    AimShoulderDown(rShoulder, rUpArm, rSide, up, 0.12f, blend);
                    AimBoneToward(lUpArm, lLoArm, -up * 0.90f + lSide * 0.26f - forward * 0.22f, blend);
                    AimBoneToward(lLoArm, lHand, -up * 0.88f + lSide * 0.20f + forward * 0.18f, blend);
                    AimBoneToward(rUpArm, rLoArm, -up * 0.90f + rSide * 0.26f - forward * 0.22f, blend);
                    AimBoneToward(rLoArm, rHand, -up * 0.88f + rSide * 0.20f + forward * 0.18f, blend);
                    RelaxHandAndFingers(anim, true, -up * 0.92f + forward * 0.12f, rSide, 22f, blend);
                    RelaxHandAndFingers(anim, false, -up * 0.92f + forward * 0.12f, lSide, 22f, blend);
                    break;

                case TestPosePreset.ArmsUp:
                    AimBoneToward(lUpArm, lLoArm, up * 0.86f + lSide * 0.44f + forward * 0.14f, blend);
                    AimBoneToward(lLoArm, lHand, up * 0.94f + lSide * 0.14f + forward * 0.24f, blend);
                    AimBoneToward(rUpArm, rLoArm, up * 0.86f + rSide * 0.44f + forward * 0.14f, blend);
                    AimBoneToward(rLoArm, rHand, up * 0.94f + rSide * 0.14f + forward * 0.24f, blend);
                    RelaxHandAndFingers(anim, true, up * 0.94f + forward * 0.20f, rSide, 20f, blend);
                    RelaxHandAndFingers(anim, false, up * 0.94f + forward * 0.20f, lSide, 20f, blend);
                    break;

                case TestPosePreset.Stride:
                    RotateWorldAxis(spine, pitchRight, 6f * blend);
                    AimBoneToward(lUpLeg, lLoLeg, -up * 0.74f + forward * 0.64f + lSide * 0.06f, blend);
                    AimBoneToward(lLoLeg, lFoot, -up * 0.92f + forward * 0.34f, blend);
                    AimBoneToward(rUpLeg, rLoLeg, -up * 0.84f - forward * 0.50f + rSide * 0.06f, blend);
                    AimBoneToward(rLoLeg, rFoot, -up * 0.68f - forward * 0.72f, blend);

                    // Natural walking arm swing (opposite to legs)
                    AimShoulderDown(lShoulder, lUpArm, lSide, up, 0.14f, blend);
                    AimShoulderDown(rShoulder, rUpArm, rSide, up, 0.14f, blend);
                    AimBoneToward(lUpArm, lLoArm, -up * 0.88f - forward * 0.34f + lSide * 0.20f, blend);
                    AimBoneToward(lLoArm, lHand, -up * 0.90f - forward * 0.05f + lSide * 0.14f, blend);
                    AimBoneToward(rUpArm, rLoArm, -up * 0.84f + forward * 0.44f + rSide * 0.20f, blend);
                    AimBoneToward(rLoArm, rHand, -up * 0.58f + forward * 0.78f + lSide * 0.12f, blend);
                    RelaxHandAndFingers(anim, true, -up * 0.92f + forward * 0.08f, rSide, 25f, blend);
                    RelaxHandAndFingers(anim, false, -up * 0.50f + forward * 0.84f, lSide, 28f, blend);
                    break;
            }
        }

        private static void AimShoulderDown(Transform shoulder, Transform upperArm, Vector3 sideDir, Vector3 upDir, float dropFactor, float blend)
        {
            if (shoulder == null || upperArm == null) return;
            AimBoneToward(shoulder, upperArm, (sideDir - upDir * dropFactor).normalized, blend);
        }

        private static void AimBoneToward(Transform bone, Transform child, Vector3 targetWorldDir, float blend)
        {
            if (bone == null || child == null || blend <= 1e-4f) return;
            Vector3 cur = child.position - bone.position;
            if (cur.sqrMagnitude < 1e-6f || targetWorldDir.sqrMagnitude < 1e-6f) return;
            Quaternion delta = Quaternion.FromToRotation(cur.normalized, targetWorldDir.normalized);
            bone.rotation = Quaternion.Slerp(Quaternion.identity, delta, Mathf.Clamp01(blend)) * bone.rotation;
        }

        private static void RelaxHandAndFingers(
            Animator anim,
            bool isLeft,
            Vector3 handTargetDir,
            Vector3 palmInwardDir,
            float curlDeg,
            float blend)
        {
            if (anim == null || blend <= 1e-4f) return;

            Transform hand = anim.GetBoneTransform(isLeft ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
            Transform midProx = anim.GetBoneTransform(isLeft ? HumanBodyBones.LeftMiddleProximal : HumanBodyBones.RightMiddleProximal);
            if (hand != null && midProx != null)
            {
                AimBoneToward(hand, midProx, handTargetDir, blend * 0.7f);
            }

            // Gently curl proximal and intermediate finger joints inward toward the palm so hands don't stay rigid T-pose
            var fingers = isLeft
                ? new[]
                {
                    (HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal),
                    (HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal),
                    (HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal),
                    (HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal),
                }
                : new[]
                {
                    (HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal),
                    (HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal),
                    (HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal),
                    (HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal),
                };

            Vector3 palmDir = palmInwardDir.sqrMagnitude > 1e-5f ? palmInwardDir.normalized : Vector3.down;
            for (int i = 0; i < fingers.Length; i++)
            {
                Transform prox = anim.GetBoneTransform(fingers[i].Item1);
                Transform inter = anim.GetBoneTransform(fingers[i].Item2);
                Transform dist = anim.GetBoneTransform(fingers[i].Item3);
                float fingerFactor = 1f + i * 0.14f; // Little finger curls slightly more for natural look

                CurlFingerJoint(prox, inter, palmDir, curlDeg * fingerFactor, blend);
                CurlFingerJoint(inter, dist, palmDir, curlDeg * 1.15f * fingerFactor, blend);
            }
        }

        private static void CurlFingerJoint(Transform joint, Transform nextJoint, Vector3 palmDir, float angleDeg, float blend)
        {
            if (joint == null || nextJoint == null) return;
            Vector3 segDir = nextJoint.position - joint.position;
            if (segDir.sqrMagnitude < 1e-6f) return;
            segDir.Normalize();
            Vector3 bendAxis = Vector3.Cross(segDir, palmDir);
            if (bendAxis.sqrMagnitude < 1e-5f) return;
            Quaternion rot = Quaternion.AngleAxis(angleDeg * Mathf.Clamp01(blend), bendAxis.normalized);
            joint.rotation = rot * joint.rotation;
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

            // Build world-space colliders in the CURRENT test pose (skipping toggled-OFF outfit colliders!)
            var guardColliderMap = new Dictionary<string, WorldColliderShape>();
            foreach (var spec in guard.colliderSpecs)
            {
                if (spec == null || !spec.enabled || spec.rootTransform == null) continue;
                if (spec.toggleHostObject != null && !spec.toggleHostObject.activeInHierarchy) continue;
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
                        if (_maFollowerTransforms.Contains(seg.ParentBone)) continue;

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
                if (spec.toggleHostObject != null && !spec.toggleHostObject.activeInHierarchy) continue;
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
                ruleByPb.TryGetValue(pb, out var rule);
                // Only scan PhysBones that the user has selected to edit
                if (rule == null || !rule.enabled) continue;

                var chain = PhysBoneAnalyzer.ExtractPhysBoneChain(pb, allRoots);
                if (chain.Segments.Count == 0) continue;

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
