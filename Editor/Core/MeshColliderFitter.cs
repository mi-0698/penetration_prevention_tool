using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.Dynamics;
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
        }

        private static readonly RegionDefinition[] StandardRegions =
        {
            new RegionDefinition { Region = BodyRegion.Head, Bone = HumanBodyBones.Head, ChildHint = HumanBodyBones.LastBone, Label = "頭", PreferSphere = true, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.Neck, Bone = HumanBodyBones.Neck, ChildHint = HumanBodyBones.Head, Label = "首", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.UpperChest, Bone = HumanBodyBones.UpperChest, ChildHint = HumanBodyBones.Neck, Label = "上胸", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true },
            new RegionDefinition { Region = BodyRegion.Chest, Bone = HumanBodyBones.Chest, ChildHint = HumanBodyBones.UpperChest, Label = "胸", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true },
            new RegionDefinition { Region = BodyRegion.Spine, Bone = HumanBodyBones.Spine, ChildHint = HumanBodyBones.Chest, Label = "胴", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true },
            new RegionDefinition { Region = BodyRegion.Hips, Bone = HumanBodyBones.Hips, ChildHint = HumanBodyBones.Spine, Label = "腰", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = true },

            new RegionDefinition { Region = BodyRegion.LeftUpperArm, Bone = HumanBodyBones.LeftUpperArm, ChildHint = HumanBodyBones.LeftLowerArm, Label = "左上腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.LeftLowerArm, Bone = HumanBodyBones.LeftLowerArm, ChildHint = HumanBodyBones.LeftHand, Label = "左前腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.LeftHand, Bone = HumanBodyBones.LeftHand, ChildHint = HumanBodyBones.LeftMiddleProximal, Label = "左手", PreferSphere = true, IsExtremity = true, AllowEllipticalSplit = false },

            new RegionDefinition { Region = BodyRegion.RightUpperArm, Bone = HumanBodyBones.RightUpperArm, ChildHint = HumanBodyBones.RightLowerArm, Label = "右上腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.RightLowerArm, Bone = HumanBodyBones.RightLowerArm, ChildHint = HumanBodyBones.RightHand, Label = "右前腕", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.RightHand, Bone = HumanBodyBones.RightHand, ChildHint = HumanBodyBones.RightMiddleProximal, Label = "右手", PreferSphere = true, IsExtremity = true, AllowEllipticalSplit = false },

            new RegionDefinition { Region = BodyRegion.LeftUpperLeg, Bone = HumanBodyBones.LeftUpperLeg, ChildHint = HumanBodyBones.LeftLowerLeg, Label = "左太もも", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.LeftLowerLeg, Bone = HumanBodyBones.LeftLowerLeg, ChildHint = HumanBodyBones.LeftFoot, Label = "左すね", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.LeftFoot, Bone = HumanBodyBones.LeftFoot, ChildHint = HumanBodyBones.LeftToes, Label = "左足", PreferSphere = false, IsExtremity = true, AllowEllipticalSplit = false },

            new RegionDefinition { Region = BodyRegion.RightUpperLeg, Bone = HumanBodyBones.RightUpperLeg, ChildHint = HumanBodyBones.RightLowerLeg, Label = "右太もも", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.RightLowerLeg, Bone = HumanBodyBones.RightLowerLeg, ChildHint = HumanBodyBones.RightFoot, Label = "右すね", PreferSphere = false, IsExtremity = false, AllowEllipticalSplit = false },
            new RegionDefinition { Region = BodyRegion.RightFoot, Bone = HumanBodyBones.RightFoot, ChildHint = HumanBodyBones.RightToes, Label = "右足", PreferSphere = false, IsExtremity = true, AllowEllipticalSplit = false },
        };

        /// <summary>
        /// Auto-fits colliders for the avatar based on body and outfit meshes.
        /// Uses elliptical dual-capsule fitting for torso/hips to avoid front/back ballooning.
        /// </summary>
        public static void AutoFitColliders(PhysBonePenetrationGuard guard, bool preserveManualOverrides = true)
        {
            if (guard == null) return;
            Transform avatarRoot = guard.GetAvatarRoot();
            Animator animator = guard.FindAvatarAnimator();
            var settings = guard.settings;

            Vector3 avatarRight = ComputeAvatarRightAxis(avatarRoot, animator);

            var physBoneControlled = CollectAllPhysBoneTransforms(avatarRoot);
            var physBoneRootZones = CollectPhysBoneRootZones(avatarRoot);
            float vertExcludeRadiusSq = settings.avoidPhysBoneRoots
                ? Mathf.Pow(Mathf.Max(0.012f, settings.rootAvoidanceMargin * 1.6f), 2f)
                : 0f;

            var targetBones = new List<TargetBoneInfo>();
            var boneLookup = new Dictionary<Transform, TargetBoneInfo>();
            var normalizedNameToTarget = new Dictionary<string, TargetBoneInfo>(StringComparer.OrdinalIgnoreCase);

            if (animator != null && animator.isHuman)
            {
                foreach (var def in StandardRegions)
                {
                    if (def.IsExtremity && !settings.includeExtremities) continue;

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
                        AllowEllipticalSplit = def.AllowEllipticalSplit
                    };
                    targetBones.Add(info);
                    boneLookup[bone] = info;
                    RegisterBoneNameAliases(normalizedNameToTarget, bone.name, info);
                }

                if (settings.detectBreastBones)
                {
                    DetectBreastBones(animator, targetBones, boneLookup, normalizedNameToTarget);
                }
            }

            // Preserve manual overrides grouped by BodyRegion (supports multi-capsule regions) + custom colliders
            var manualByRegion = new Dictionary<BodyRegion, List<ColliderFitSpec>>();
            var manualCustom = new List<ColliderFitSpec>();
            if (preserveManualOverrides && guard.colliderSpecs != null)
            {
                foreach (var existing in guard.colliderSpecs)
                {
                    if (existing == null) continue;
                    if (existing.region == BodyRegion.Custom)
                    {
                        manualCustom.Add(existing);
                    }
                    else if (existing.manualOverride)
                    {
                        if (!manualByRegion.TryGetValue(existing.region, out var list))
                        {
                            list = new List<ColliderFitSpec>();
                            manualByRegion[existing.region] = list;
                        }
                        list.Add(existing);
                    }
                }
            }

            var obstacleSmrs = ResolveObstacleSkinnedRenderers(avatarRoot, settings, physBoneControlled);

            var tempMesh = new Mesh { name = "PPGuard_TempBake" };
            try
            {
                foreach (var smr in obstacleSmrs)
                {
                    if (smr == null || smr.sharedMesh == null || !smr.gameObject.activeInHierarchy) continue;
                    var bones = smr.bones;
                    if (bones == null || bones.Length == 0) continue;

                    var mesh = smr.sharedMesh;
                    var weights = mesh.boneWeights;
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

                        // Exclude vertices immediately around any PhysBone root attachment point
                        // (e.g. tail/tentacle base bulge on Hips/Spine) so body colliders don't puff out onto the root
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

            // Preserve stable IDs by (region, label) so manual PhysBone assignments survive refits
            var existingIdByKey = new Dictionary<(BodyRegion, string), string>();
            if (guard.colliderSpecs != null)
            {
                foreach (var old in guard.colliderSpecs)
                {
                    if (old != null && old.region != BodyRegion.Custom)
                    {
                        var key = (old.region, old.label ?? "");
                        if (!existingIdByKey.ContainsKey(key)) existingIdByKey[key] = old.id;
                    }
                }
            }

            var newSpecs = new List<ColliderFitSpec>();
            foreach (var info in targetBones)
            {
                if (manualByRegion.TryGetValue(info.Region, out var manualSpecs) && manualSpecs.Count > 0)
                {
                    foreach (var ms in manualSpecs)
                    {
                        if (ms.rootTransform == null) ms.rootTransform = info.Bone;
                        newSpecs.Add(ms);
                    }
                    continue;
                }

                if (info.WorldVertices.Count < 8)
                {
                    continue;
                }

                var fittedList = FitCollidersForRegion(info, settings, avatarRight);
                foreach (var spec in fittedList)
                {
                    if (existingIdByKey.TryGetValue((spec.region, spec.label), out var stableId))
                    {
                        spec.id = stableId;
                    }
                    newSpecs.Add(spec);
                }
            }

            // Trim auto-fitted capsule ends away from PhysBone root attachment points
            if (settings.avoidPhysBoneRoots)
            {
                TrimCollidersAwayFromPhysBoneRoots(avatarRoot, newSpecs, settings);
            }

            newSpecs.AddRange(manualCustom);
            guard.colliderSpecs = newSpecs;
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

        /// <summary>
        /// Pulls back capsule endpoints and gently relieves collider surfaces that overlap PhysBone root zones
        /// (including tails, tentacles, wings, hair, and skirt roots) so no collider sits on a PhysBone's base.
        /// </summary>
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

            // Gather PhysBone root attachment points with whether each chain protrudes outward (tail/tentacle/etc.)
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

                // For tails / tentacles, also guard the midpoint of the first root segment so the base hinge stays completely clear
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

                // Pass 1: Axial pull-back for capsule endpoints reaching into neighboring PhysBone roots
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
                            // For non-protruding roots on the exact same bone (e.g. skirt around Hips),
                            // avoid carving away the entire waist collider needed by other PhysBones.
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

                // Pass 2: Radial relief specifically for protruding roots (tails / tentacles / wings)
                // Gently shifts the collider slightly away from the tail/tentacle base and trims excess radius
                // so the collider visually & physically clears the root without distorting the body silhouette.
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
                    // Push collider center gently away from root (half via shift, half via slight radius shrink)
                    float shiftAmt = Mathf.Min(overlap * 0.55f, shape.Radius * 0.25f);
                    float shrinkAmt = Mathf.Min(overlap * 0.45f, shape.Radius * 0.22f);

                    // Project shift perpendicular to capsule axis so we don't drift along the limb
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

        /// <summary>
        /// Refits a single existing ColliderFitSpec against the avatar's obstacle meshes.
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

            var physBoneControlled = CollectAllPhysBoneTransforms(avatarRoot);
            var physBoneRootZones = CollectPhysBoneRootZones(avatarRoot);
            float vertExcludeRadiusSq = settings.avoidPhysBoneRoots
                ? Mathf.Pow(Mathf.Max(0.012f, settings.rootAvoidanceMargin * 1.6f), 2f)
                : 0f;
            var obstacleSmrs = ResolveObstacleSkinnedRenderers(avatarRoot, settings, physBoneControlled);

            Transform childHint = null;
            bool preferSphere = spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Sphere;
            if (animator != null && animator.isHuman)
            {
                var def = StandardRegions.FirstOrDefault(d => d.Region == spec.region);
                if (def.Region == spec.region && def.ChildHint != HumanBodyBones.LastBone)
                {
                    childHint = animator.GetBoneTransform(def.ChildHint);
                    preferSphere = def.PreferSphere;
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
                AllowEllipticalSplit = false
            };

            string targetNorm = NormalizeBoneName(spec.rootTransform.name);
            var tempMesh = new Mesh { name = "PPGuard_TempBakeSingle" };
            try
            {
                foreach (var smr in obstacleSmrs)
                {
                    if (smr == null || smr.sharedMesh == null || !smr.gameObject.activeInHierarchy) continue;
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
            var fittedList = FitCollidersForRegion(info, settings, avatarRight);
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
            Vector3 avatarRight)
        {
            var results = new List<ColliderFitSpec>();
            var pts = info.WorldVertices;
            if (pts.Count == 0 || info.Bone == null) return results;

            Vector3 centroid = ComputeRobustCentroid(pts);

            // Primary bone axis (Y) in world space
            Vector3 axisY;
            if (info.ChildHint != null && (info.ChildHint.position - info.Bone.position).sqrMagnitude > 1e-6f)
            {
                axisY = (info.ChildHint.position - info.Bone.position).normalized;
            }
            else if (info.Region == BodyRegion.Head)
            {
                axisY = info.Bone.up;
            }
            else
            {
                Vector3 fallback = info.Bone.up.sqrMagnitude > 1e-6f ? info.Bone.up : Vector3.up;
                axisY = ColliderGeometryUtil.ComputePrincipalAxis(pts, centroid, fallback);
            }

            // Construct orthonormal frame (axisX = lateral/left-right, axisY = up/bone, axisZ = front-back)
            Vector3 axisX = avatarRight - axisY * Vector3.Dot(avatarRight, axisY);
            if (axisX.sqrMagnitude < 1e-5f)
            {
                axisX = Vector3.Cross(axisY, Vector3.forward);
                if (axisX.sqrMagnitude < 1e-5f) axisX = Vector3.Cross(axisY, Vector3.right);
            }
            axisX.Normalize();
            Vector3 axisZ = Vector3.Cross(axisX, axisY).normalized;

            var xVals = new List<float>(pts.Count);
            var yVals = new List<float>(pts.Count);
            var zVals = new List<float>(pts.Count);
            var radialVals = new List<float>(pts.Count);

            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 rel = pts[i] - centroid;
                float x = Vector3.Dot(rel, axisX);
                float y = Vector3.Dot(rel, axisY);
                float z = Vector3.Dot(rel, axisZ);
                xVals.Add(x);
                yVals.Add(y);
                zVals.Add(z);
                radialVals.Add(Mathf.Sqrt(x * x + z * z));
            }

            // Compute vertex axial extent (3%..97%) and bone-pivot ball-joint span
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

            // Determine ball-joint hemisphere center span along axisY
            // Placing capsule hemisphere centers right at (bone.position .. childHint.position) guarantees
            // zero V-gap at elbows, knees, shoulders, hips, neck, and spine even under deep bending!
            bool hasJointSegment = info.ChildHint != null &&
                                   (info.ChildHint.position - info.Bone.position).sqrMagnitude > 1e-6f &&
                                   !info.PreferSphere;
            float boneY = Vector3.Dot(info.Bone.position - centroid, axisY);
            float childY = hasJointSegment ? Vector3.Dot(info.ChildHint.position - centroid, axisY) : boneY;
            float jointMinY = Mathf.Min(boneY, childY);
            float jointMaxY = Mathf.Max(boneY, childY);

            // Helper to compute final (yMid, worldHeight) given fitted worldRadius
            float overlapRatio = Mathf.Clamp(settings.jointBridgeOverlap, 0f, 0.45f);
            bool isRootSocket = info.Region == BodyRegion.LeftUpperArm || info.Region == BodyRegion.RightUpperArm ||
                                info.Region == BodyRegion.LeftUpperLeg || info.Region == BodyRegion.RightUpperLeg ||
                                info.Region == BodyRegion.Neck;

            void ComputeBridgedCapsuleSpan(float radius, out float outYMid, out float outHeight)
            {
                if (hasJointSegment)
                {
                    float extRoot = radius * overlapRatio * (isRootSocket ? 1.45f : 0.85f);
                    float extChild = radius * overlapRatio * 0.75f;
                    // For Spine/Chest/UpperChest/Hips, blend with vertex extent so torso edges stay covered
                    float p0Y = jointMinY - extRoot;
                    float p1Y = jointMaxY + extChild;
                    if (info.AllowEllipticalSplit)
                    {
                        // Ensure hemisphere tips cover vertex bounds without over-extending past joints
                        p0Y = Mathf.Min(p0Y, yVertMin + radius * 0.55f);
                        p1Y = Mathf.Max(p1Y, yVertMax - radius * 0.55f);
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

            // Elliptical dual-capsule fit for wide torso/hips regions!
            // Eliminates front/back "invisible barrel" wall that makes hair and skirts violently jitter.
            if (info.AllowEllipticalSplit &&
                settings.useEllipticalDualCapsules &&
                halfW > halfD * 1.22f &&
                halfD > 0.015f)
            {
                float capsuleR = halfD;
                float sideOffset = Mathf.Max(0.005f, halfW - halfD);
                ComputeBridgedCapsuleSpan(capsuleR, out float dualYMid, out float dualWorldH);
                bool useDualSpheres = dualWorldH <= capsuleR * 2.08f;
                Vector3 dualCenter = centroid + axisX * xMid + axisY * dualYMid + axisZ * zMid;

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
            float effectiveQ = info.Region == BodyRegion.Head ? Mathf.Max(0.72f, q - 0.04f) : q;
            float worldRadius;

            if (info.AllowEllipticalSplit)
            {
                // Even when dual-capsules are disabled, avoid huge front/back overhang on torso/hips
                worldRadius = Mathf.Min(Mathf.Sqrt(halfW * halfD), halfD * 1.18f);
            }
            else if (info.Region == BodyRegion.Neck)
            {
                // Neck is roughly cylindrical; keep it snug to neck thickness so hair slides around it cleanly
                worldRadius = Mathf.Min(Mathf.Sqrt(halfW * halfD), ColliderGeometryUtil.Quantile(radialVals, Mathf.Max(0.72f, q - 0.04f)));
            }
            else
            {
                worldRadius = ColliderGeometryUtil.Quantile(radialVals, effectiveQ);
            }

            worldRadius = Mathf.Max(0.006f, worldRadius);
            ComputeBridgedCapsuleSpan(worldRadius, out float singleYMid, out float singleWorldH);
            Vector3 boxCenter = centroid + axisX * xMid + axisY * singleYMid + axisZ * zMid;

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

        public static List<SkinnedMeshRenderer> ResolveObstacleSkinnedRenderers(
            Transform avatarRoot,
            GuardGlobalSettings settings,
            HashSet<Transform> physBoneControlled)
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
                if (!smr.gameObject.activeInHierarchy) continue;

                string n = smr.name.ToLowerInvariant();
                if (n.Contains("hair") || n.Contains("ahoge") || n.Contains("bang") || n.Contains("twintail") ||
                    n.Contains("ponytail") || n.Contains("kami") || n.Contains("effect") || n.Contains("aura") ||
                    n.Contains("particle"))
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
                    AllowEllipticalSplit = false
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
                    AllowEllipticalSplit = false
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
            public readonly List<Vector3> WorldVertices = new List<Vector3>(256);
        }
    }
}
