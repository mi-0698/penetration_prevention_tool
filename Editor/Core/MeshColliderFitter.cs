using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace PenetrationPrevention.Editor
{
    public static class MeshColliderFitter
    {
        private struct RegionDefinition
        {
            public BodyRegion Region;
            public HumanBodyBones Bone;
            public HumanBodyBones ChildHint;
            public string Label;
            public bool PreferSphere;
            public bool IsExtremity;
            public bool AllowEllipticalSplit;
            public bool UseBoneAxisCore;
        }

        private static readonly RegionDefinition[] StandardRegions =
        {
            new RegionDefinition { Region = BodyRegion.Head, Bone = HumanBodyBones.Head, ChildHint = HumanBodyBones.LastBone, Label = "頭", PreferSphere = true, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = false },
            new RegionDefinition { Region = BodyRegion.Neck, Bone = HumanBodyBones.Neck, ChildHint = HumanBodyBones.Head, Label = "首", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.UpperChest, Bone = HumanBodyBones.UpperChest, ChildHint = HumanBodyBones.Neck, Label = "上胸", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true, UseBoneAxisCore = false },
            new RegionDefinition { Region = BodyRegion.Chest, Bone = HumanBodyBones.Chest, ChildHint = HumanBodyBones.UpperChest, Label = "胸", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true, UseBoneAxisCore = false },
            new RegionDefinition { Region = BodyRegion.Spine, Bone = HumanBodyBones.Spine, ChildHint = HumanBodyBones.Chest, Label = "胴", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true, UseBoneAxisCore = false },
            new RegionDefinition { Region = BodyRegion.Hips, Bone = HumanBodyBones.Hips, ChildHint = HumanBodyBones.Spine, Label = "腰", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true, UseBoneAxisCore = false },

            new RegionDefinition { Region = BodyRegion.LeftUpperArm, Bone = HumanBodyBones.LeftUpperArm, ChildHint = HumanBodyBones.LeftLowerArm, Label = "左上腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.LeftLowerArm, Bone = HumanBodyBones.LeftLowerArm, ChildHint = HumanBodyBones.LeftHand, Label = "左前腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.LeftHand, Bone = HumanBodyBones.LeftHand, ChildHint = HumanBodyBones.LeftMiddleProximal, Label = "左手", PreferSphere = true, IsExtremity = true, AllowEllipticalSplit = false, UseBoneAxisCore = false },

            new RegionDefinition { Region = BodyRegion.RightUpperArm, Bone = HumanBodyBones.RightUpperArm, ChildHint = HumanBodyBones.RightLowerArm, Label = "右上腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.RightLowerArm, Bone = HumanBodyBones.RightLowerArm, ChildHint = HumanBodyBones.RightHand, Label = "右前腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.RightHand, Bone = HumanBodyBones.RightHand, ChildHint = HumanBodyBones.RightMiddleProximal, Label = "右手", PreferSphere = true, IsExtremity = true, AllowEllipticalSplit = false, UseBoneAxisCore = false },

            new RegionDefinition { Region = BodyRegion.LeftUpperLeg, Bone = HumanBodyBones.LeftUpperLeg, ChildHint = HumanBodyBones.LeftLowerLeg, Label = "左太もも", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.LeftLowerLeg, Bone = HumanBodyBones.LeftLowerLeg, ChildHint = HumanBodyBones.LeftFoot, Label = "左すね", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.LeftFoot, Bone = HumanBodyBones.LeftFoot, ChildHint = HumanBodyBones.LeftToes, Label = "左足", PreferSphere = false, IsExtremity = true, AllowEllipticalSplit = false, UseBoneAxisCore = true },

            new RegionDefinition { Region = BodyRegion.RightUpperLeg, Bone = HumanBodyBones.RightUpperLeg, ChildHint = HumanBodyBones.RightLowerLeg, Label = "右太もも", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.RightLowerLeg, Bone = HumanBodyBones.RightLowerLeg, ChildHint = HumanBodyBones.RightFoot, Label = "右すね", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false, UseBoneAxisCore = true },
            new RegionDefinition { Region = BodyRegion.RightFoot, Bone = HumanBodyBones.RightFoot, ChildHint = HumanBodyBones.RightToes, Label = "右足", PreferSphere = false, IsExtremity = true, AllowEllipticalSplit = false, UseBoneAxisCore = true },
        };

        /// <summary>
        /// Auto-fits slim base body colliders and (optionally) separate outfit-linked colliders
        /// that automatically turn ON/OFF when clothes are toggled in VRChat.
        /// </summary>
        public static void AutoFitColliders(PhysBonePenetrationGuard guard, bool preserveManualOverrides = true)
        {
            if (guard == null) return;
            Transform avatarRoot = guard.GetAvatarRoot();
            Animator animator = guard.FindAvatarAnimator();
            var settings = guard.settings;

            Vector3 avatarRight = ComputeAvatarRightAxis(avatarRoot, animator);
            float shoulderHalfSpan = ComputeShoulderHalfSpan(animator, avatarRight);

            var physBoneControlled = CollectAllPhysBoneTransforms(avatarRoot);
            var physBoneRootZones = CollectPhysBoneRootZones(avatarRoot);
            float vertExcludeRadiusSq = settings.avoidPhysBoneRoots
                ? Mathf.Pow(Mathf.Max(0.012f, settings.rootAvoidanceMargin * 1.6f), 2f)
                : 0f;

            // Preserve manual overrides grouped by (region, toggleHostObject) + custom colliders
            var manualByKey = new Dictionary<(BodyRegion, GameObject), List<ColliderFitSpec>>();
            var manualCustom = new List<ColliderFitSpec>();
            var existingIdByKey = new Dictionary<(BodyRegion, string, GameObject), string>();

            if (guard.colliderSpecs != null)
            {
                foreach (var existing in guard.colliderSpecs)
                {
                    if (existing == null) continue;
                    var idKey = (existing.region, existing.label ?? "", existing.toggleHostObject);
                    if (!existingIdByKey.ContainsKey(idKey)) existingIdByKey[idKey] = existing.id;

                    if (!preserveManualOverrides) continue;
                    if (existing.region == BodyRegion.Custom)
                    {
                        manualCustom.Add(existing);
                    }
                    else if (existing.manualOverride)
                    {
                        var key = (existing.region, existing.toggleHostObject);
                        if (!manualByKey.TryGetValue(key, out var list))
                        {
                            list = new List<ColliderFitSpec>();
                            manualByKey[key] = list;
                        }
                        list.Add(existing);
                    }
                }
            }

            // Classify obstacle renderers into Base Body (always active) vs Toggleable Outfits (linked to GameObject active state)
            ClassifyObstacleRenderers(
                avatarRoot,
                settings,
                physBoneControlled,
                out var baseBodySmrs,
                out var outfitGroups);

            var newSpecs = new List<ColliderFitSpec>();

            // 1. Fit Base Body Colliders (always ON, slim & accurate to body)
            var baseSpecs = FitColliderGroup(
                animator,
                settings,
                baseBodySmrs,
                toggleHost: null,
                avatarRight,
                shoulderHalfSpan,
                physBoneControlled,
                physBoneRootZones,
                vertExcludeRadiusSq,
                manualByKey,
                existingIdByKey);
            newSpecs.AddRange(baseSpecs);

            // Track max world radius per BodyRegion for base body so we only emit outfit colliders where clothes actually add thickness
            var baseWorldMaxRadiusByRegion = new Dictionary<BodyRegion, float>();
            foreach (var bs in baseSpecs)
            {
                if (bs == null || bs.rootTransform == null) continue;
                float wr = WorldColliderShape.FromSpec(bs, 0f).Radius;
                if (!baseWorldMaxRadiusByRegion.TryGetValue(bs.region, out float cur) || wr > cur)
                {
                    baseWorldMaxRadiusByRegion[bs.region] = wr;
                }
            }

            // 2. Fit Separate Outfit-Linked Colliders (automatically disable when the outfit GameObject is toggled OFF!)
            if (settings.separateOutfitColliders && outfitGroups.Count > 0)
            {
                float thicknessThreshold = Mathf.Max(0.002f, settings.outfitThicknessThreshold);

                foreach (var kv in outfitGroups)
                {
                    GameObject hostGo = kv.Key;
                    List<SkinnedMeshRenderer> hostSmrs = kv.Value;
                    if (hostGo == null || hostSmrs == null || hostSmrs.Count == 0) continue;

                    var outfitCandidates = FitColliderGroup(
                        animator,
                        settings,
                        hostSmrs,
                        toggleHost: hostGo,
                        avatarRight,
                        shoulderHalfSpan,
                        physBoneControlled,
                        physBoneRootZones,
                        vertExcludeRadiusSq,
                        manualByKey,
                        existingIdByKey);

                    foreach (var cand in outfitCandidates)
                    {
                        if (cand == null || cand.rootTransform == null) continue;

                        // Keep manual overrides unconditionally
                        if (cand.manualOverride)
                        {
                            newSpecs.Add(cand);
                            continue;
                        }

                        // Skip redundant outfit colliders that barely exceed the base body (e.g. tight innerwear/tank tops)
                        float outfitWorldR = WorldColliderShape.FromSpec(cand, 0f).Radius;
                        if (baseWorldMaxRadiusByRegion.TryGetValue(cand.region, out float baseWorldR) &&
                            outfitWorldR <= baseWorldR + thicknessThreshold)
                        {
                            continue;
                        }

                        cand.toggleHostObject = hostGo;
                        string shortHost = ShortenHostName(hostGo.name);
                        if (!cand.label.StartsWith($"[{shortHost}]"))
                        {
                            cand.label = $"[{shortHost}] {cand.label}";
                        }

                        var stableKey = (cand.region, cand.label, hostGo);
                        if (existingIdByKey.TryGetValue(stableKey, out var stableId))
                        {
                            cand.id = stableId;
                        }

                        newSpecs.Add(cand);
                    }
                }
            }

            // 3. Trim auto-fitted colliders away from PhysBone root attachment zones (tails, tentacles, hair, skirts)
            if (settings.avoidPhysBoneRoots)
            {
                TrimCollidersAwayFromPhysBoneRoots(avatarRoot, newSpecs, settings);
            }

            newSpecs.AddRange(manualCustom);
            guard.colliderSpecs = newSpecs;
        }

        private static List<ColliderFitSpec> FitColliderGroup(
            Animator animator,
            GuardGlobalSettings settings,
            List<SkinnedMeshRenderer> renderers,
            GameObject toggleHost,
            Vector3 avatarRight,
            float shoulderHalfSpan,
            HashSet<Transform> physBoneControlled,
            List<Vector3> physBoneRootZones,
            float vertExcludeRadiusSq,
            Dictionary<(BodyRegion, GameObject), List<ColliderFitSpec>> manualByKey,
            Dictionary<(BodyRegion, string, GameObject), string> existingIdByKey)
        {
            var groupSpecs = new List<ColliderFitSpec>();
            if (renderers == null || renderers.Count == 0) return groupSpecs;

            var targetBones = new List<TargetBoneInfo>();
            var boneLookup = new Dictionary<Transform, TargetBoneInfo>();
            var normalizedNameToTarget = new Dictionary<string, TargetBoneInfo>(StringComparer.OrdinalIgnoreCase);

            if (animator != null && animator.isHuman)
            {
                foreach (var def in StandardRegions)
                {
                    if (def.IsExtremity && !settings.includeExtremities) continue;
                    // For outfit groups, skip Head/Neck unless outfit explicitly covers them strongly
                    Transform bone = animator.GetBoneTransform(def.Bone);
                    if (bone == null) continue;

                    Transform childHint = def.ChildHint != HumanBodyBones.LastBone
                        ? animator.GetBoneTransform(def.ChildHint)
                        : null;
                    if (def.Region == BodyRegion.Chest && childHint == null)
                    {
                        childHint = animator.GetBoneTransform(HumanBodyBones.Neck) ?? animator.GetBoneTransform(HumanBodyBones.Head);
                    }

                    var info = new TargetBoneInfo
                    {
                        Region = def.Region,
                        Label = def.Label,
                        Bone = bone,
                        ChildHint = childHint,
                        PreferSphere = def.PreferSphere,
                        IsBreast = false,
                        AllowEllipticalSplit = def.AllowEllipticalSplit,
                        UseBoneAxisCore = def.UseBoneAxisCore,
                        IsOutfitLayer = toggleHost != null
                    };
                    targetBones.Add(info);
                    boneLookup[bone] = info;
                    RegisterBoneNameAliases(normalizedNameToTarget, bone.name, info);
                }

                // Detect breast bones primarily on base body (and thick tops if needed)
                if (settings.detectBreastBones)
                {
                    DetectBreastBones(animator, toggleHost != null, targetBones, boneLookup, normalizedNameToTarget);
                }
            }

            var tempMesh = new Mesh { name = "PPGuard_TempBake" };
            try
            {
                foreach (var smr in renderers)
                {
                    if (smr == null || smr.sharedMesh == null) continue;
                    var bones = smr.bones;
                    if (bones == null || bones.Length == 0) continue;

                    var weights = smr.sharedMesh.boneWeights;
                    if (weights == null || weights.Length == 0) continue;

                    var smrBoneToTarget = new TargetBoneInfo[bones.Length];
                    var smrBoneIsPhysBone = new bool[bones.Length];

                    for (int b = 0; b < bones.Length; b++)
                    {
                        Transform boneTf = bones[b];
                        if (boneTf == null) continue;

                        if (physBoneControlled.Contains(boneTf))
                        {
                            smrBoneIsPhysBone[b] = true;
                        }

                        if (boneLookup.TryGetValue(boneTf, out var direct))
                        {
                            smrBoneToTarget[b] = direct;
                        }
                        else
                        {
                            string norm = NormalizeBoneName(boneTf.name);
                            if (normalizedNameToTarget.TryGetValue(norm, out var byName))
                            {
                                smrBoneToTarget[b] = byName;
                            }
                        }
                    }

                    Vector3[] worldVerts = ColliderGeometryUtil.BakeWorldVertices(smr, tempMesh);
                    int vertCount = Mathf.Min(worldVerts.Length, weights.Length);

                    for (int v = 0; v < vertCount; v++)
                    {
                        BoneWeight bw = weights[v];

                        float pbWeight = 0f;
                        if (bw.boneIndex0 >= 0 && bw.boneIndex0 < bones.Length && smrBoneIsPhysBone[bw.boneIndex0]) pbWeight += bw.weight0;
                        if (bw.boneIndex1 >= 0 && bw.boneIndex1 < bones.Length && smrBoneIsPhysBone[bw.boneIndex1]) pbWeight += bw.weight1;
                        if (bw.boneIndex2 >= 0 && bw.boneIndex2 < bones.Length && smrBoneIsPhysBone[bw.boneIndex2]) pbWeight += bw.weight2;
                        if (bw.boneIndex3 >= 0 && bw.boneIndex3 < bones.Length && smrBoneIsPhysBone[bw.boneIndex3]) pbWeight += bw.weight3;

                        TargetBoneInfo bestTarget = null;
                        float bestWeight = 0f;

                        EvaluateWeight(bw.boneIndex0, bw.weight0, smrBoneToTarget, ref bestTarget, ref bestWeight);
                        EvaluateWeight(bw.boneIndex1, bw.weight1, smrBoneToTarget, ref bestTarget, ref bestWeight);
                        EvaluateWeight(bw.boneIndex2, bw.weight2, smrBoneToTarget, ref bestTarget, ref bestWeight);
                        EvaluateWeight(bw.boneIndex3, bw.weight3, smrBoneToTarget, ref bestTarget, ref bestWeight);

                        if (bestTarget == null || bestWeight < settings.minBoneWeight) continue;

                        if (settings.excludePhysBoneVertices && !bestTarget.IsBreast && pbWeight >= 0.05f)
                        {
                            continue;
                        }

                        if (vertExcludeRadiusSq > 0f && !bestTarget.IsBreast && IsInsideAnyRootZone(worldVerts[v], physBoneRootZones, vertExcludeRadiusSq))
                        {
                            continue;
                        }

                        bestTarget.WorldVertices.Add(worldVerts[v]);
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempMesh);
            }

            foreach (var info in targetBones)
            {
                if (manualByKey.TryGetValue((info.Region, toggleHost), out var manualSpecs) && manualSpecs.Count > 0)
                {
                    foreach (var ms in manualSpecs)
                    {
                        if (ms.rootTransform == null) ms.rootTransform = info.Bone;
                        groupSpecs.Add(ms);
                    }
                    continue;
                }

                // Require enough vertices so tiny stray weights on an outfit don't create bogus colliders
                int minVerts = toggleHost != null ? 24 : 8;
                if (info.WorldVertices.Count < minVerts)
                {
                    continue;
                }

                var fittedList = FitCollidersForRegion(info, settings, avatarRight, shoulderHalfSpan);
                foreach (var spec in fittedList)
                {
                    spec.toggleHostObject = toggleHost;
                    if (existingIdByKey.TryGetValue((spec.region, spec.label, toggleHost), out var stableId))
                    {
                        spec.id = stableId;
                    }
                    groupSpecs.Add(spec);
                }
            }

            return groupSpecs;
        }

        /// <summary>
        /// Refits a single existing ColliderFitSpec against its corresponding base/outfit meshes.
        /// </summary>
        public static bool RefitSingleSpec(PhysBonePenetrationGuard guard, int specIndex)
        {
            if (guard == null || specIndex < 0 || specIndex >= guard.colliderSpecs.Count) return false;
            var spec = guard.colliderSpecs[specIndex];
            if (spec == null || spec.rootTransform == null) return false;

            Transform avatarRoot = guard.GetAvatarRoot();
            Animator animator = guard.FindAvatarAnimator();
            var settings = guard.settings;
            Vector3 avatarRight = ComputeAvatarRightAxis(avatarRoot, animator);
            float shoulderHalfSpan = ComputeShoulderHalfSpan(animator, avatarRight);

            var physBoneControlled = CollectAllPhysBoneTransforms(avatarRoot);
            List<SkinnedMeshRenderer> obstacleSmrs;
            if (spec.toggleHostObject != null)
            {
                obstacleSmrs = spec.toggleHostObject.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(s => s != null && s.sharedMesh != null).ToList();
            }
            else
            {
                ClassifyObstacleRenderers(avatarRoot, settings, physBoneControlled, out obstacleSmrs, out _);
            }

            Transform childHint = null;
            bool preferSphere = spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Sphere;
            bool useBoneAxisCore = false;
            if (animator != null && animator.isHuman)
            {
                var def = StandardRegions.FirstOrDefault(d => d.Region == spec.region);
                if (def.Region == spec.region && def.ChildHint != HumanBodyBones.LastBone)
                {
                    childHint = animator.GetBoneTransform(def.ChildHint);
                    preferSphere = def.PreferSphere;
                    useBoneAxisCore = def.UseBoneAxisCore;
                }
            }

            var info = new TargetBoneInfo
            {
                Region = spec.region,
                Label = spec.label,
                Bone = spec.rootTransform,
                ChildHint = childHint,
                PreferSphere = preferSphere,
                IsBreast = spec.region == BodyRegion.LeftBreast || spec.region == BodyRegion.RightBreast,
                AllowEllipticalSplit = false,
                UseBoneAxisCore = useBoneAxisCore,
                IsOutfitLayer = spec.toggleHostObject != null
            };

            string targetNorm = NormalizeBoneName(spec.rootTransform.name);
            var tempMesh = new Mesh { name = "PPGuard_TempBakeSingle" };
            try
            {
                foreach (var smr in obstacleSmrs)
                {
                    if (smr == null || smr.sharedMesh == null) continue;
                    var bones = smr.bones;
                    if (bones == null || bones.Length == 0) continue;
                    var weights = smr.sharedMesh.boneWeights;
                    if (weights == null || weights.Length == 0) continue;

                    var matchesBone = new bool[bones.Length];
                    bool anyMatch = false;
                    for (int b = 0; b < bones.Length; b++)
                    {
                        if (bones[b] == spec.rootTransform || (bones[b] != null && NormalizeBoneName(bones[b].name) == targetNorm))
                        {
                            matchesBone[b] = true;
                            anyMatch = true;
                        }
                    }
                    if (!anyMatch) continue;

                    Vector3[] worldVerts = ColliderGeometryUtil.BakeWorldVertices(smr, tempMesh);
                    int count = Mathf.Min(worldVerts.Length, weights.Length);
                    for (int v = 0; v < count; v++)
                    {
                        BoneWeight bw = weights[v];
                        float w = 0f;
                        if (bw.boneIndex0 >= 0 && bw.boneIndex0 < bones.Length && matchesBone[bw.boneIndex0]) w += bw.weight0;
                        if (bw.boneIndex1 >= 0 && bw.boneIndex1 < bones.Length && matchesBone[bw.boneIndex1]) w += bw.weight1;
                        if (bw.boneIndex2 >= 0 && bw.boneIndex2 < bones.Length && matchesBone[bw.boneIndex2]) w += bw.weight2;
                        if (bw.boneIndex3 >= 0 && bw.boneIndex3 < bones.Length && matchesBone[bw.boneIndex3]) w += bw.weight3;
                        if (w >= settings.minBoneWeight)
                        {
                            info.WorldVertices.Add(worldVerts[v]);
                        }
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempMesh);
            }

            if (info.WorldVertices.Count < 6) return false;
            var fittedList = FitCollidersForRegion(info, settings, avatarRight, shoulderHalfSpan);
            if (fittedList.Count == 0) return false;

            var fitted = fittedList[0];
            spec.shapeType = fitted.shapeType;
            spec.position = fitted.position;
            spec.rotation = fitted.rotation;
            spec.radius = fitted.radius;
            spec.height = fitted.height;
            spec.fittedVertexCount = fitted.fittedVertexCount;
            spec.manualOverride = false;
            return true;
        }

        private static List<ColliderFitSpec> FitCollidersForRegion(
            TargetBoneInfo info,
            GuardGlobalSettings settings,
            Vector3 avatarRight,
            float shoulderHalfSpan)
        {
            var results = new List<ColliderFitSpec>();
            var pts = info.WorldVertices;
            if (pts.Count == 0 || info.Bone == null) return results;

            bool hasJointSegment = info.ChildHint != null &&
                                   (info.ChildHint.position - info.Bone.position).sqrMagnitude > 1e-6f &&
                                   !info.PreferSphere;

            // Primary bone axis (Y) in world space
            Vector3 axisY;
            if (hasJointSegment)
            {
                axisY = (info.ChildHint.position - info.Bone.position).normalized;
            }
            else if (info.Region == BodyRegion.Head)
            {
                axisY = info.Bone.up;
            }
            else
            {
                Vector3 centroidTmp = ComputeRobustCentroid(pts);
                Vector3 fallback = info.Bone.up.sqrMagnitude > 1e-6f ? info.Bone.up : Vector3.up;
                axisY = ColliderGeometryUtil.ComputePrincipalAxis(pts, centroidTmp, fallback);
            }

            // Use actual bone position as axis origin for limbs/neck so asymmetric clothing/shoulder vertices
            // never pull the arm/leg collider off the real bone centerline!
            Vector3 origin = (info.UseBoneAxisCore && hasJointSegment)
                ? info.Bone.position
                : ComputeRobustCentroid(pts);

            Vector3 axisX = avatarRight - axisY * Vector3.Dot(avatarRight, axisY);
            if (axisX.sqrMagnitude < 1e-5f)
            {
                axisX = Vector3.Cross(axisY, Vector3.forward);
                if (axisX.sqrMagnitude < 1e-5f) axisX = Vector3.Cross(axisY, Vector3.right);
            }
            axisX.Normalize();
            Vector3 axisZ = Vector3.Cross(axisX, axisY).normalized;

            float boneY = Vector3.Dot(info.Bone.position - origin, axisY);
            float childY = hasJointSegment ? Vector3.Dot(info.ChildHint.position - origin, axisY) : boneY;
            float jointMinY = Mathf.Min(boneY, childY);
            float jointMaxY = Mathf.Max(boneY, childY);
            float boneSpan = Mathf.Max(0.005f, jointMaxY - jointMinY);

            var xVals = new List<float>(pts.Count);
            var yVals = new List<float>(pts.Count);
            var zVals = new List<float>(pts.Count);
            var allRadialVals = new List<float>(pts.Count);
            var midRadialVals = new List<float>(pts.Count);
            var midXVals = new List<float>(pts.Count);
            var midZVals = new List<float>(pts.Count);

            float midLo = jointMinY + boneSpan * 0.18f;
            float midHi = jointMinY + boneSpan * 0.84f;

            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 rel = pts[i] - origin;
                float x = Vector3.Dot(rel, axisX);
                float y = Vector3.Dot(rel, axisY);
                float z = Vector3.Dot(rel, axisZ);
                float rad = Mathf.Sqrt(x * x + z * z);

                xVals.Add(x);
                yVals.Add(y);
                zVals.Add(z);
                allRadialVals.Add(rad);

                if (hasJointSegment && y >= midLo && y <= midHi)
                {
                    midRadialVals.Add(rad);
                    midXVals.Add(x);
                    midZVals.Add(z);
                }
            }

            float yVertMin = ColliderGeometryUtil.Quantile(new List<float>(yVals), 0.03f);
            float yVertMax = ColliderGeometryUtil.Quantile(new List<float>(yVals), 0.97f);

            float q = Mathf.Clamp(settings.fitQuantile, 0.70f, 0.98f);
            float loQ = Mathf.Clamp(1f - q, 0.02f, 0.30f);

            float xMin = ColliderGeometryUtil.Quantile(new List<float>(xVals), loQ);
            float xMax = ColliderGeometryUtil.Quantile(new List<float>(xVals), q);
            float zMin = ColliderGeometryUtil.Quantile(new List<float>(zVals), loQ);
            float zMax = ColliderGeometryUtil.Quantile(new List<float>(zVals), q);

            float halfW = Mathf.Max(0.006f, (xMax - xMin) * 0.5f);
            float halfD = Mathf.Max(0.006f, (zMax - zMin) * 0.5f);
            float xMid = (xMin + xMax) * 0.5f;
            float zMid = (zMin + zMax) * 0.5f;

            // Clamp Chest / UpperChest width inside actual shoulder joint span so torso colliders
            // NEVER balloon out into exposed slim shoulders!
            bool isUpperTorso = info.Region == BodyRegion.Chest || info.Region == BodyRegion.UpperChest;
            if (isUpperTorso && shoulderHalfSpan > 0.04f)
            {
                float maxAllowedHalfW = info.IsOutfitLayer ? shoulderHalfSpan * 1.04f : shoulderHalfSpan * 0.86f;
                halfW = Mathf.Min(halfW, maxAllowedHalfW);
            }

            float overlapRatio = Mathf.Clamp(settings.jointBridgeOverlap, 0f, 0.45f);
            bool isArm = info.Region == BodyRegion.LeftUpperArm || info.Region == BodyRegion.RightUpperArm ||
                         info.Region == BodyRegion.LeftLowerArm || info.Region == BodyRegion.RightLowerArm;
            bool isUpperArm = info.Region == BodyRegion.LeftUpperArm || info.Region == BodyRegion.RightUpperArm;
            bool isLegRoot = info.Region == BodyRegion.LeftUpperLeg || info.Region == BodyRegion.RightUpperLeg;

            void ComputeBridgedCapsuleSpan(float radius, out float outYMid, out float outHeight)
            {
                if (hasJointSegment)
                {
                    // Keep upper-arm shoulder extension modest so exposed slim shoulders don't get a bulky sphere poking out
                    float rootExtFactor = isUpperArm ? 0.45f : (isLegRoot || info.Region == BodyRegion.Neck ? 1.25f : 0.75f);
                    float childExtFactor = isArm ? 0.55f : 0.75f;

                    float extRoot = radius * overlapRatio * rootExtFactor;
                    float extChild = radius * overlapRatio * childExtFactor;

                    float p0Y = jointMinY - extRoot;
                    float p1Y = jointMaxY + extChild;

                    if (info.AllowEllipticalSplit)
                    {
                        p0Y = Mathf.Min(p0Y, yVertMin + radius * 0.55f);
                        p1Y = Mathf.Max(p1Y, yVertMax - radius * 0.55f);
                    }
                    else if (info.IsOutfitLayer)
                    {
                        // Outfit limb colliders (e.g. short sleeves / armwarmers) should only cover where the outfit mesh actually exists!
                        p0Y = Mathf.Max(p0Y, yVertMin + radius * 0.35f);
                        p1Y = Mathf.Min(p1Y, yVertMax - radius * 0.35f);
                        if (p1Y < p0Y)
                        {
                            float m = (yVertMin + yVertMax) * 0.5f;
                            p0Y = m;
                            p1Y = m;
                        }
                    }

                    outYMid = (p0Y + p1Y) * 0.5f;
                    float cylLen = Mathf.Max(0f, p1Y - p0Y);
                    outHeight = cylLen + radius * 2f;
                }
                else
                {
                    float vertSpan = Mathf.Max(0.006f, yVertMax - yVertMin);
                    outYMid = (yVertMin + yVertMax) * 0.5f;
                    outHeight = Mathf.Max(radius * 2f, vertSpan + radius * overlapRatio);
                }
            }

            // Elliptical dual-capsule fit for wide torso/hips
            if (info.AllowEllipticalSplit &&
                settings.useEllipticalDualCapsules &&
                halfW > halfD * 1.22f &&
                halfD > 0.015f)
            {
                float capsuleR = halfD;
                float sideOffset = Mathf.Max(0.005f, halfW - halfD);
                ComputeBridgedCapsuleSpan(capsuleR, out float dualYMid, out float dualWorldH);
                bool useDualSpheres = dualWorldH <= capsuleR * 2.08f;
                Vector3 dualCenter = origin + axisX * xMid + axisY * dualYMid + axisZ * zMid;

                results.Add(CreateLocalSpec(
                    info.Bone, info.Region, $"{info.Label}_左",
                    useDualSpheres ? VRCPhysBoneColliderBase.ShapeType.Sphere : VRCPhysBoneColliderBase.ShapeType.Capsule,
                    dualCenter - axisX * sideOffset, axisY, capsuleR, useDualSpheres ? 0f : dualWorldH, pts.Count));

                results.Add(CreateLocalSpec(
                    info.Bone, info.Region, $"{info.Label}_右",
                    useDualSpheres ? VRCPhysBoneColliderBase.ShapeType.Sphere : VRCPhysBoneColliderBase.ShapeType.Capsule,
                    dualCenter + axisX * sideOffset, axisY, capsuleR, useDualSpheres ? 0f : dualWorldH, pts.Count));

                return results;
            }

            // Single Sphere or Capsule fit
            float effectiveQ = q;
            if (info.Region == BodyRegion.Head)
            {
                effectiveQ = Mathf.Max(0.72f, q - 0.04f);
            }
            else if (isArm && !info.IsOutfitLayer)
            {
                // Base body arms should hug slim exposed arms tightly so hair never catches on invisible bulk
                effectiveQ = Mathf.Clamp(q - 0.09f, 0.65f, 0.78f);
            }

            float worldRadius;
            if (info.AllowEllipticalSplit)
            {
                worldRadius = Mathf.Min(Mathf.Sqrt(halfW * halfD), halfD * 1.18f);
            }
            else if (info.UseBoneAxisCore && midRadialVals.Count >= 8)
            {
                // Use mid-limb vertices (18%..84%) so shoulder flare, armpit, hip joint, or cuffs don't bloat the limb!
                worldRadius = ColliderGeometryUtil.Quantile(midRadialVals, effectiveQ);
                // Keep lateral center close to the real bone centerline
                float midXCenter = ColliderGeometryUtil.Quantile(midXVals, 0.5f);
                float midZCenter = ColliderGeometryUtil.Quantile(midZVals, 0.5f);
                float maxShift = worldRadius * 0.28f;
                xMid = Mathf.Clamp(midXCenter, -maxShift, maxShift);
                zMid = Mathf.Clamp(midZCenter, -maxShift, maxShift);
            }
            else if (info.Region == BodyRegion.Neck)
            {
                worldRadius = Mathf.Min(Mathf.Sqrt(halfW * halfD), ColliderGeometryUtil.Quantile(allRadialVals, Mathf.Max(0.70f, q - 0.05f)));
            }
            else
            {
                worldRadius = ColliderGeometryUtil.Quantile(allRadialVals, effectiveQ);
            }

            worldRadius = Mathf.Max(0.006f, worldRadius);
            ComputeBridgedCapsuleSpan(worldRadius, out float singleYMid, out float singleWorldH);
            Vector3 boxCenter = origin + axisX * xMid + axisY * singleYMid + axisZ * zMid;

            bool useSphere = info.PreferSphere || (!hasJointSegment && singleWorldH <= worldRadius * 2.10f);
            if (useSphere)
            {
                var sphereDists = new List<float>(pts.Count);
                for (int i = 0; i < pts.Count; i++)
                {
                    sphereDists.Add(Vector3.Distance(pts[i], boxCenter));
                }
                worldRadius = Mathf.Max(0.006f, ColliderGeometryUtil.Quantile(sphereDists, effectiveQ));
            }

            float worldHeight = useSphere ? 0f : Mathf.Max(worldRadius * 2f, singleWorldH);

            results.Add(CreateLocalSpec(
                info.Bone,
                info.Region,
                info.Label,
                useSphere ? VRCPhysBoneColliderBase.ShapeType.Sphere : VRCPhysBoneColliderBase.ShapeType.Capsule,
                boxCenter,
                axisY,
                worldRadius,
                worldHeight,
                pts.Count));

            return results;
        }

        private static float ComputeShoulderHalfSpan(Animator animator, Vector3 avatarRight)
        {
            if (animator == null || !animator.isHuman) return 0f;
            Transform lArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
            Transform rArm = animator.GetBoneTransform(HumanBodyBones.RightUpperArm);
            if (lArm == null || rArm == null) return 0f;
            float span = Mathf.Abs(Vector3.Dot(rArm.position - lArm.position, avatarRight));
            return span * 0.5f;
        }

        private static string ShortenHostName(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "衣装";
            string s = raw.Trim();
            string[] prefixes = { "Costume_", "costume_", "Cloth_", "cloth_", "Outfit_", "outfit_" };
            foreach (var p in prefixes)
            {
                if (s.StartsWith(p, StringComparison.OrdinalIgnoreCase) && s.Length > p.Length)
                {
                    s = s.Substring(p.Length);
                    break;
                }
            }
            return s.Length > 14 ? s.Substring(0, 14) : s;
        }

        /// <summary>
        /// Splits avatar SkinnedMeshRenderers into always-on Base Body meshes and Toggleable Outfit groups
        /// (using FX Animator m_IsActive bindings + naming heuristics).
        /// </summary>
        private static void ClassifyObstacleRenderers(
            Transform avatarRoot,
            GuardGlobalSettings settings,
            HashSet<Transform> physBoneControlled,
            out List<SkinnedMeshRenderer> baseBodySmrs,
            out Dictionary<GameObject, List<SkinnedMeshRenderer>> outfitGroups)
        {
            baseBodySmrs = new List<SkinnedMeshRenderer>();
            outfitGroups = new Dictionary<GameObject, List<SkinnedMeshRenderer>>();
            if (avatarRoot == null) return;

            var fxToggleObjects = CollectFxActiveToggleObjects(avatarRoot);
            var candidates = ResolveAllObstacleCandidates(avatarRoot, settings, physBoneControlled, fxToggleObjects);

            if (!settings.separateOutfitColliders)
            {
                baseBodySmrs.AddRange(candidates);
                return;
            }

            var nonToggleOthers = new List<SkinnedMeshRenderer>();

            foreach (var smr in candidates)
            {
                if (smr == null) continue;

                // 1. Check if this renderer (or an ancestor inside avatarRoot) is animated via FX m_IsActive
                GameObject fxHost = FindToggleAncestor(smr.transform, avatarRoot, fxToggleObjects);
                if (fxHost != null && !IsClearlyBaseBodyName(smr.name))
                {
                    AddToOutfitGroup(outfitGroups, fxHost, smr);
                    continue;
                }

                // 2. Clearly named Base Body / Face / Skin
                if (IsClearlyBaseBodyName(smr.name))
                {
                    baseBodySmrs.Add(smr);
                    continue;
                }

                // 3. Clearly named Outfit / Clothing mesh
                if (IsClearlyOutfitName(smr.name))
                {
                    AddToOutfitGroup(outfitGroups, smr.gameObject, smr);
                    continue;
                }

                nonToggleOthers.Add(smr);
            }

            // If we found explicit base body meshes, treat remaining extra meshes as outfit layers;
            // otherwise (single-mesh / custom-named avatar), treat all non-FX meshes as base body.
            if (baseBodySmrs.Count > 0)
            {
                foreach (var smr in nonToggleOthers)
                {
                    AddToOutfitGroup(outfitGroups, smr.gameObject, smr);
                }
            }
            else
            {
                baseBodySmrs.AddRange(nonToggleOthers);
                // If even then baseBodySmrs is empty (everything was classified as outfit), keep active ones in base as fallback
                if (baseBodySmrs.Count == 0 && outfitGroups.Count > 0)
                {
                    foreach (var kv in outfitGroups)
                    {
                        foreach (var smr in kv.Value)
                        {
                            if (smr.gameObject.activeInHierarchy) baseBodySmrs.Add(smr);
                        }
                    }
                    outfitGroups.Clear();
                }
            }
        }

        private static void AddToOutfitGroup(Dictionary<GameObject, List<SkinnedMeshRenderer>> map, GameObject host, SkinnedMeshRenderer smr)
        {
            if (host == null || smr == null) return;
            if (!map.TryGetValue(host, out var list))
            {
                list = new List<SkinnedMeshRenderer>();
                map[host] = list;
            }
            if (!list.Contains(smr)) list.Add(smr);
        }

        private static HashSet<GameObject> CollectFxActiveToggleObjects(Transform avatarRoot)
        {
            var set = new HashSet<GameObject>();
            if (avatarRoot == null) return set;

            var controllers = new HashSet<RuntimeAnimatorController>();
            var desc = avatarRoot.GetComponent<VRCAvatarDescriptor>();
            if (desc != null && desc.baseAnimationLayers != null)
            {
                for (int i = 0; i < desc.baseAnimationLayers.Length; i++)
                {
                    var layer = desc.baseAnimationLayers[i];
                    if (layer.animatorController != null)
                    {
                        controllers.Add(layer.animatorController);
                    }
                }
            }

            // Also inspect clips in all AnimatorControllers found
            var visitedClips = new HashSet<AnimationClip>();
            foreach (var rac in controllers)
            {
                if (rac == null) continue;
                var clips = rac.animationClips;
                if (clips == null) continue;
                for (int c = 0; c < clips.Length; c++)
                {
                    var clip = clips[c];
                    if (clip == null || !visitedClips.Add(clip)) continue;
                    var bindings = AnimationUtility.GetCurveBindings(clip);
                    for (int b = 0; b < bindings.Length; b++)
                    {
                        if (bindings[b].propertyName != "m_IsActive") continue;
                        if (string.IsNullOrEmpty(bindings[b].path)) continue;
                        Transform found = avatarRoot.Find(bindings[b].path);
                        if (found != null && found != avatarRoot)
                        {
                            set.Add(found.gameObject);
                        }
                    }
                }
            }

            return set;
        }

        private static GameObject FindToggleAncestor(Transform current, Transform avatarRoot, HashSet<GameObject> fxToggleObjects)
        {
            if (fxToggleObjects == null || fxToggleObjects.Count == 0) return null;
            Transform t = current;
            while (t != null && t != avatarRoot)
            {
                if (fxToggleObjects.Contains(t.gameObject)) return t.gameObject;
                t = t.parent;
            }
            return null;
        }

        private static bool IsClearlyBaseBodyName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            if (IsClearlyOutfitName(n)) return false;
            return n.Contains("body") || n.Contains("face") || n.Contains("head") ||
                   n.Contains("skin") || n.Contains("sotai") || n.Contains("素体") ||
                   n.Contains("素肌") || n.Contains("顔") || n == "base";
        }

        private static bool IsClearlyOutfitName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            return n.Contains("costume") || n.Contains("cloth") || n.Contains("jacket") ||
                   n.Contains("coat") || n.Contains("shirt") || n.Contains("top") ||
                   n.Contains("dress") || n.Contains("skirt") || n.Contains("pants") ||
                   n.Contains("armwarmer") || n.Contains("sleeve") || n.Contains("hoodie") ||
                   n.Contains("sweater") || n.Contains("vest") || n.Contains("cape") ||
                   n.Contains("outfit") || n.Contains("uniform") || n.Contains("underwear") ||
                   n.Contains("bra") || n.Contains("shorts") || n.Contains("belt") ||
                   n.Contains("shoe") || n.Contains("boot") || n.Contains("sock") ||
                   n.Contains("choker") || n.Contains("collar") || n.Contains("glove") ||
                   n.Contains("衣装") || n.Contains("服");
        }

        private static List<SkinnedMeshRenderer> ResolveAllObstacleCandidates(
            Transform avatarRoot,
            GuardGlobalSettings settings,
            HashSet<Transform> physBoneControlled,
            HashSet<GameObject> fxToggleObjects)
        {
            var result = new List<SkinnedMeshRenderer>();
            if (avatarRoot == null) return result;

            var excluded = new HashSet<Renderer>(settings.excludedObstacleRenderers.Where(r => r != null));

            if (settings.obstacleRenderers != null && settings.obstacleRenderers.Count > 0)
            {
                foreach (var r in settings.obstacleRenderers)
                {
                    if (r is SkinnedMeshRenderer smr && !excluded.Contains(smr))
                    {
                        result.Add(smr);
                    }
                }
                return result;
            }

            var allSmrs = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            foreach (var smr in allSmrs)
            {
                if (smr == null || smr.sharedMesh == null || excluded.Contains(smr)) continue;

                bool isActive = smr.gameObject.activeInHierarchy;
                bool isFxToggleable = FindToggleAncestor(smr.transform, avatarRoot, fxToggleObjects) != null;

                if (!isActive && !(settings.includeInactiveToggleOutfits && isFxToggleable))
                {
                    continue;
                }

                string n = smr.name.ToLowerInvariant();
                if (n.Contains("hair") || n.Contains("ahoge") || n.Contains("bang") || n.Contains("twintail") ||
                    n.Contains("ponytail") || n.Contains("kami") || n.Contains("effect") || n.Contains("aura") ||
                    n.Contains("particle") || n.Contains("lash") || n.Contains("brow") || n.Contains("eye"))
                {
                    continue;
                }

                if (smr.bones != null && smr.bones.Length > 0 && physBoneControlled != null && physBoneControlled.Count > 0)
                {
                    int pbBones = 0;
                    int validBones = 0;
                    for (int i = 0; i < smr.bones.Length; i++)
                    {
                        if (smr.bones[i] == null) continue;
                        validBones++;
                        if (physBoneControlled.Contains(smr.bones[i])) pbBones++;
                    }
                    if (validBones > 0 && (float)pbBones / validBones > 0.80f)
                    {
                        continue;
                    }
                }

                result.Add(smr);
            }

            return result;
        }

        private static List<Vector3> CollectPhysBoneRootZones(Transform avatarRoot)
        {
            var pts = new List<Vector3>();
            if (avatarRoot == null) return pts;

            var physBones = avatarRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var allRoots = new HashSet<Transform>(physBones.Where(p => p != null)
                .Select(p => p.rootTransform != null ? p.rootTransform : p.transform));

            foreach (var pb in physBones)
            {
                if (pb == null || !pb.enabled) continue;
                var chain = PhysBoneAnalyzer.ExtractPhysBoneChain(pb, allRoots);
                if (chain.Root == null) continue;
                if (PhysBoneAnalyzer.DetectCategory(pb, chain) == PhysBoneCategory.Breast) continue;

                var attachPts = PhysBoneAnalyzer.GetAttachmentWorldPositions(chain);
                for (int i = 0; i < attachPts.Count; i++)
                {
                    pts.Add(attachPts[i]);
                }
            }
            return pts;
        }

        private static bool IsInsideAnyRootZone(Vector3 worldPos, List<Vector3> rootZones, float radiusSq)
        {
            for (int i = 0; i < rootZones.Count; i++)
            {
                if ((worldPos - rootZones[i]).sqrMagnitude < radiusSq) return true;
            }
            return false;
        }

        private static void TrimCollidersAwayFromPhysBoneRoots(
            Transform avatarRoot,
            List<ColliderFitSpec> specs,
            GuardGlobalSettings settings)
        {
            if (avatarRoot == null || specs == null || specs.Count == 0) return;

            var colliderBones = new HashSet<Transform>();
            foreach (var s in specs)
            {
                if (s != null && s.rootTransform != null) colliderBones.Add(s.rootTransform);
            }

            var rootEntries = new List<(Vector3 pos, Transform attachmentBone, bool isProtruding)>();
            var physBones = avatarRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var allRoots = new HashSet<Transform>(physBones.Where(p => p != null)
                .Select(p => p.rootTransform != null ? p.rootTransform : p.transform));

            foreach (var pb in physBones)
            {
                if (pb == null || !pb.enabled) continue;
                var chain = PhysBoneAnalyzer.ExtractPhysBoneChain(pb, allRoots);
                if (chain.Root == null) continue;
                var cat = PhysBoneAnalyzer.DetectCategory(pb, chain);
                if (cat == PhysBoneCategory.Breast) continue;

                Transform attachBone = FindNearestAncestorInSet(chain.Root.parent, colliderBones);
                bool isProtruding = cat == PhysBoneCategory.TailOrEar || PhysBoneAnalyzer.IsOutwardProtrudingChain(chain, attachBone);
                var attachPts = PhysBoneAnalyzer.GetAttachmentWorldPositions(chain);

                for (int i = 0; i < attachPts.Count; i++)
                {
                    rootEntries.Add((attachPts[i], attachBone, isProtruding));
                }

                if (isProtruding)
                {
                    for (int s = 0; s < chain.Segments.Count; s++)
                    {
                        var seg = chain.Segments[s];
                        if (seg.DepthIndex != 0) continue;
                        rootEntries.Add((Vector3.Lerp(seg.WorldStart, seg.WorldEnd, 0.45f), attachBone, true));
                    }
                }
            }

            if (rootEntries.Count == 0) return;

            float baseMargin = Mathf.Max(0.004f, settings.rootAvoidanceMargin);

            for (int i = 0; i < specs.Count; i++)
            {
                var spec = specs[i];
                if (spec == null || !spec.enabled || spec.manualOverride || spec.rootTransform == null) continue;
                if (spec.shapeType != VRCPhysBoneColliderBase.ShapeType.Capsule &&
                    spec.shapeType != VRCPhysBoneColliderBase.ShapeType.Sphere) continue;

                var shape = WorldColliderShape.FromSpec(spec, 0f);
                float scale = WorldColliderShape.GetUniformScale(spec.rootTransform);
                float invScale = scale > 1e-5f ? 1f / scale : 1f;

                // Pass 1: Axial pull-back
                if (spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule)
                {
                    float origHalfCyl = Mathf.Max(0f, shape.Height * 0.5f - shape.Radius);
                    if (origHalfCyl >= 0.004f)
                    {
                        float p0 = -origHalfCyl;
                        float p1 = +origHalfCyl;
                        bool trimmed = false;

                        for (int r = 0; r < rootEntries.Count; r++)
                        {
                            var (rootPos, attachBone, isProtruding) = rootEntries[r];
                            if (!isProtruding && attachBone == spec.rootTransform) continue;

                            float margin = isProtruding ? baseMargin * 1.6f : baseMargin;
                            float safeR = shape.Radius + margin;

                            Vector3 rel = rootPos - shape.Center;
                            float axial = Vector3.Dot(rel, shape.Axis);
                            Vector3 perp = rel - shape.Axis * axial;
                            float radialDist = perp.magnitude;
                            if (radialDist >= safeR) continue;

                            float axialClear = Mathf.Sqrt(Mathf.Max(0f, safeR * safeR - radialDist * radialDist));

                            if (axial >= 0f && p1 > axial - axialClear && axial > p0 + origHalfCyl * 0.35f)
                            {
                                float newP1 = Mathf.Max(p0 + origHalfCyl * 0.40f, axial - axialClear);
                                if (newP1 < p1 - 0.001f)
                                {
                                    p1 = newP1;
                                    trimmed = true;
                                }
                            }
                            else if (axial < 0f && p0 < axial + axialClear && axial < p1 - origHalfCyl * 0.35f)
                            {
                                float newP0 = Mathf.Min(p1 - origHalfCyl * 0.40f, axial + axialClear);
                                if (newP0 > p0 + 0.001f)
                                {
                                    p0 = newP0;
                                    trimmed = true;
                                }
                            }
                        }

                        if (trimmed && p1 >= p0)
                        {
                            float newMid = (p0 + p1) * 0.5f;
                            float newCyl = Mathf.Max(0f, p1 - p0);
                            float newWorldH = newCyl + shape.Radius * 2f;
                            Vector3 newWorldCenter = shape.Center + shape.Axis * newMid;

                            spec.position = spec.rootTransform.InverseTransformPoint(newWorldCenter);
                            spec.height = newWorldH * invScale;
                            shape = WorldColliderShape.FromSpec(spec, 0f);
                        }
                    }
                }

                // Pass 2: Radial relief for protruding roots (tails / tentacles / wings)
                Vector3 totalShift = Vector3.zero;
                float radiusReduction = 0f;

                for (int r = 0; r < rootEntries.Count; r++)
                {
                    var (rootPos, _, isProtruding) = rootEntries[r];
                    if (!isProtruding) continue;

                    float margin = baseMargin * 1.4f;
                    float sdf = shape.SignedDistance(rootPos, out Vector3 towardRoot);
                    if (sdf >= margin) continue;

                    float overlap = margin - sdf;
                    float shiftAmt = Mathf.Min(overlap * 0.55f, shape.Radius * 0.25f);
                    float shrinkAmt = Mathf.Min(overlap * 0.45f, shape.Radius * 0.22f);

                    Vector3 shiftDir = -towardRoot;
                    if (spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule)
                    {
                        shiftDir -= shape.Axis * Vector3.Dot(shiftDir, shape.Axis);
                    }
                    if (shiftDir.sqrMagnitude > 1e-5f)
                    {
                        totalShift += shiftDir.normalized * shiftAmt;
                    }
                    if (shrinkAmt > radiusReduction) radiusReduction = shrinkAmt;
                }

                if (totalShift.sqrMagnitude > 1e-7f || radiusReduction > 0.0005f)
                {
                    float maxShift = shape.Radius * 0.28f;
                    if (totalShift.magnitude > maxShift) totalShift = totalShift.normalized * maxShift;

                    Vector3 adjustedWorldCenter = shape.Center + totalShift;
                    float adjustedWorldRadius = Mathf.Max(0.008f, shape.Radius - radiusReduction);

                    spec.position = spec.rootTransform.InverseTransformPoint(adjustedWorldCenter);
                    spec.radius = adjustedWorldRadius * invScale;
                    if (spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule)
                    {
                        spec.height = Mathf.Max(spec.radius * 2f, spec.height);
                    }
                }
            }
        }

        public static Transform FindNearestAncestorInSet(Transform start, HashSet<Transform> candidates)
        {
            Transform cur = start;
            while (cur != null)
            {
                if (candidates.Contains(cur)) return cur;
                cur = cur.parent;
            }
            return null;
        }

        private static ColliderFitSpec CreateLocalSpec(
            Transform root,
            BodyRegion region,
            string label,
            VRCPhysBoneColliderBase.ShapeType shapeType,
            Vector3 worldCenter,
            Vector3 worldAxisY,
            float worldRadius,
            float worldHeight,
            int vertCount)
        {
            float scale = WorldColliderShape.GetUniformScale(root);
            float invScale = scale > 1e-5f ? 1f / scale : 1f;

            Vector3 localPos = root.InverseTransformPoint(worldCenter);
            Vector3 localAxis = root.InverseTransformDirection(worldAxisY);
            Quaternion localRot = localAxis.sqrMagnitude > 1e-6f
                ? Quaternion.FromToRotation(Vector3.up, localAxis.normalized)
                : Quaternion.identity;

            return new ColliderFitSpec
            {
                id = Guid.NewGuid().ToString("N"),
                enabled = true,
                label = label,
                region = region,
                rootTransform = root,
                toggleHostObject = null,
                shapeType = shapeType,
                position = localPos,
                rotation = localRot,
                radius = worldRadius * invScale,
                height = worldHeight * invScale,
                insideBounds = false,
                padding = 0f,
                manualOverride = false,
                fittedVertexCount = vertCount
            };
        }

        private static Vector3 ComputeAvatarRightAxis(Transform avatarRoot, Animator animator)
        {
            if (animator != null && animator.isHuman)
            {
                Transform lLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
                Transform rLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
                if (lLeg != null && rLeg != null && (rLeg.position - lLeg.position).sqrMagnitude > 1e-5f)
                {
                    Vector3 up = avatarRoot != null ? avatarRoot.up : Vector3.up;
                    Vector3 lr = rLeg.position - lLeg.position;
                    lr -= up * Vector3.Dot(lr, up);
                    if (lr.sqrMagnitude > 1e-5f) return lr.normalized;
                }
            }
            return avatarRoot != null ? avatarRoot.right.normalized : Vector3.right;
        }

        private static Vector3 ComputeRobustCentroid(List<Vector3> pts)
        {
            var xs = new List<float>(pts.Count);
            var ys = new List<float>(pts.Count);
            var zs = new List<float>(pts.Count);
            for (int i = 0; i < pts.Count; i++)
            {
                xs.Add(pts[i].x);
                ys.Add(pts[i].y);
                zs.Add(pts[i].z);
            }
            return new Vector3(
                ColliderGeometryUtil.Quantile(xs, 0.5f),
                ColliderGeometryUtil.Quantile(ys, 0.5f),
                ColliderGeometryUtil.Quantile(zs, 0.5f)
            );
        }

        public static HashSet<Transform> CollectAllPhysBoneTransforms(Transform avatarRoot)
        {
            var set = new HashSet<Transform>();
            if (avatarRoot == null) return set;

            var physBones = avatarRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var allRoots = new HashSet<Transform>();
            foreach (var pb in physBones)
            {
                if (pb == null) continue;
                Transform r = pb.rootTransform != null ? pb.rootTransform : pb.transform;
                if (r != null) allRoots.Add(r);
            }

            foreach (var pb in physBones)
            {
                if (pb == null) continue;
                var bones = PhysBoneAnalyzer.ExtractPhysBoneTransforms(pb, allRoots);
                for (int i = 0; i < bones.Count; i++)
                {
                    set.Add(bones[i]);
                }
            }

            return set;
        }

        private static void DetectBreastBones(
            Animator animator,
            bool isOutfitLayer,
            List<TargetBoneInfo> targetBones,
            Dictionary<Transform, TargetBoneInfo> boneLookup,
            Dictionary<string, TargetBoneInfo> normalizedNameToTarget)
        {
            Transform chest = animator.GetBoneTransform(HumanBodyBones.UpperChest)
                              ?? animator.GetBoneTransform(HumanBodyBones.Chest);
            if (chest == null) return;

            Transform leftBreast = null;
            Transform rightBreast = null;

            foreach (var child in chest.GetComponentsInChildren<Transform>(true))
            {
                if (child == chest || boneLookup.ContainsKey(child)) continue;
                string lower = child.name.ToLowerInvariant();
                bool isBreast = lower.Contains("breast") || lower.Contains("bust") ||
                                lower.Contains("oppai") || lower.Contains("mune") ||
                                lower.Contains("boob");
                if (!isBreast) continue;
                if (lower.Contains("end") || lower.Contains("tip") || lower.Contains("02") || lower.Contains("_2")) continue;

                if (IsLeftName(lower) && leftBreast == null)
                {
                    leftBreast = child;
                }
                else if (IsRightName(lower) && rightBreast == null)
                {
                    rightBreast = child;
                }
            }

            if (leftBreast != null)
            {
                var info = new TargetBoneInfo
                {
                    Region = BodyRegion.LeftBreast,
                    Label = "左胸",
                    Bone = leftBreast,
                    PreferSphere = true,
                    IsBreast = true,
                    AllowEllipticalSplit = false,
                    UseBoneAxisCore = false,
                    IsOutfitLayer = isOutfitLayer
                };
                targetBones.Add(info);
                boneLookup[leftBreast] = info;
                RegisterBoneNameAliases(normalizedNameToTarget, leftBreast.name, info);
            }

            if (rightBreast != null)
            {
                var info = new TargetBoneInfo
                {
                    Region = BodyRegion.RightBreast,
                    Label = "右胸",
                    Bone = rightBreast,
                    PreferSphere = true,
                    IsBreast = true,
                    AllowEllipticalSplit = false,
                    UseBoneAxisCore = false,
                    IsOutfitLayer = isOutfitLayer
                };
                targetBones.Add(info);
                boneLookup[rightBreast] = info;
                RegisterBoneNameAliases(normalizedNameToTarget, rightBreast.name, info);
            }
        }

        private static bool IsLeftName(string lower)
        {
            return lower.EndsWith("_l") || lower.EndsWith(".l") || lower.Contains("left") || lower.Contains("_l_") || lower.Contains("l_");
        }

        private static bool IsRightName(string lower)
        {
            return lower.EndsWith("_r") || lower.EndsWith(".r") || lower.Contains("right") || lower.Contains("_r_") || lower.Contains("r_");
        }

        private static void EvaluateWeight(
            int boneIndex,
            float weight,
            TargetBoneInfo[] map,
            ref TargetBoneInfo bestTarget,
            ref float bestWeight)
        {
            if (weight <= bestWeight || boneIndex < 0 || boneIndex >= map.Length) return;
            var candidate = map[boneIndex];
            if (candidate != null)
            {
                bestTarget = candidate;
                bestWeight = weight;
            }
        }

        private static void RegisterBoneNameAliases(Dictionary<string, TargetBoneInfo> dict, string rawName, TargetBoneInfo info)
        {
            string norm = NormalizeBoneName(rawName);
            if (!string.IsNullOrEmpty(norm) && !dict.ContainsKey(norm))
            {
                dict[norm] = info;
            }
        }

        public static string NormalizeBoneName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s = name.Trim();
            int colon = s.LastIndexOf(':');
            if (colon >= 0 && colon + 1 < s.Length) s = s.Substring(colon + 1);
            s = s.Replace(" ", "").Replace("-", "_").Replace(".", "_").ToLowerInvariant();
            return s;
        }

        private class TargetBoneInfo
        {
            public BodyRegion Region;
            public string Label;
            public Transform Bone;
            public Transform ChildHint;
            public bool PreferSphere;
            public bool IsBreast;
            public bool AllowEllipticalSplit;
            public bool UseBoneAxisCore;
            public bool IsOutfitLayer;
            public readonly List<Vector3> WorldVertices = new List<Vector3>(256);
        }
    }
}
