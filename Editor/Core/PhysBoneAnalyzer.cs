using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace PenetrationPrevention.Editor
{
    public struct PhysBoneSegmentInfo
    {
        public Transform ParentBone;
        public Transform ChildBone; // null if synthetic endpoint
        public Vector3 WorldStart;
        public Vector3 WorldEnd;
        public float DepthT; // 0 at root, 1 at tip
        public int DepthIndex;
        public float CumulativeLengthFromRoot;
        public bool IsEndpoint;
    }

    public class PhysBoneChainData
    {
        public VRCPhysBone PhysBone;
        public Transform Root;
        public List<Transform> AllTransforms = new List<Transform>();
        public List<PhysBoneSegmentInfo> Segments = new List<PhysBoneSegmentInfo>();
        public int MaxDepth;
        public float MaxChainLength;
        public int CollisionCheckTransformCount => Mathf.Max(1, Segments.Count);
    }

    public struct PerformanceBudgetReport
    {
        public int ExistingSceneColliders;
        public int GeneratedColliders;
        public int TotalColliders;
        public int TotalCollisionChecks;
        public string ColliderRank;
        public string CollisionCheckRank;
        public string OverallDynamicsRank;
    }

    public static class PhysBoneAnalyzer
    {
        /// <summary>
        /// Full analysis pass: syncs rules with all VRCPhysBones on the avatar,
        /// computes mesh-thickness Radius/RadiusCurve, assigns nearby colliders safely,
        /// checks rest-pose overlaps, and computes recommended Limit & Endpoint settings.
        /// </summary>
        public static void AnalyzeAllPhysBones(PhysBonePenetrationGuard guard, bool preserveExistingManualRules = true)
        {
            if (guard == null) return;
            Transform avatarRoot = guard.GetAvatarRoot();
            if (avatarRoot == null) return;

            var physBones = avatarRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var allRoots = new HashSet<Transform>();
            foreach (var pb in physBones)
            {
                if (pb == null) continue;
                Transform r = pb.rootTransform != null ? pb.rootTransform : pb.transform;
                if (r != null) allRoots.Add(r);
            }

            // Build lookup of existing rules to preserve user toggles
            var existingByPb = new Dictionary<VRCPhysBone, PhysBoneGuardRule>();
            if (preserveExistingManualRules && guard.physBoneRules != null)
            {
                foreach (var rule in guard.physBoneRules)
                {
                    if (rule != null && rule.targetPhysBone != null && !existingByPb.ContainsKey(rule.targetPhysBone))
                    {
                        existingByPb[rule.targetPhysBone] = rule;
                    }
                }
            }

            // Extract chain data for every PhysBone
            var chainMap = new Dictionary<VRCPhysBone, PhysBoneChainData>();
            var allControlledTransforms = new HashSet<Transform>();
            foreach (var pb in physBones)
            {
                if (pb == null) continue;
                var chain = ExtractPhysBoneChain(pb, allRoots);
                chainMap[pb] = chain;
                foreach (var t in chain.AllTransforms) allControlledTransforms.Add(t);
            }

            // Pre-bake world vertices per transform for all SkinnedMeshRenderers once (fast!)
            var boneVertexMap = CollectBoneWeightedWorldVertices(avatarRoot, allControlledTransforms);

            // Build world-space collider shapes from guard.colliderSpecs
            var worldColliders = new List<(ColliderFitSpec spec, WorldColliderShape shape)>();
            if (guard.colliderSpecs != null)
            {
                foreach (var spec in guard.colliderSpecs)
                {
                    if (spec == null || !spec.enabled || spec.rootTransform == null) continue;
                    worldColliders.Add((spec, WorldColliderShape.FromSpec(spec, guard.settings.globalPadding)));
                }
            }

            var newRules = new List<PhysBoneGuardRule>();
            foreach (var pb in physBones)
            {
                if (pb == null) continue;
                var chain = chainMap[pb];

                PhysBoneGuardRule rule;
                bool isNewRule = false;
                if (existingByPb.TryGetValue(pb, out var existing))
                {
                    rule = existing;
                }
                else
                {
                    isNewRule = true;
                    rule = new PhysBoneGuardRule
                    {
                        targetPhysBone = pb,
                        // Start unselected so the user chooses which PhysBones to edit first
                        enabled = false,
                        autoAssignColliders = true,
                        keepExistingColliders = true,
                        overrideRadius = true,
                        overrideLimit = false,
                        onlyApplyLimitIfUnset = true,
                        autoFillEndpoint = true
                    };
                }

                rule.detectedCategory = DetectCategory(pb, chain);
                rule.chainBoneCount = chain.AllTransforms.Count;

                // For newly detected Breast PhysBones, disable auto collider assignment by default
                // so breasts don't get locked up by torso/breast colliders unless user enables it.
                if (isNewRule && rule.detectedCategory == PhysBoneCategory.Breast)
                {
                    rule.autoAssignColliders = false;
                    rule.overrideRadius = false;
                    rule.overrideLimit = false;
                }

                // 1. Compute mesh-thickness Radius & RadiusCurve (with optional root taper)
                ComputeRadiusAndCurve(pb, chain, boneVertexMap, guard.settings, rule);

                // 2. Compute Endpoint recommendation if missing on leaf bones
                ComputeEndpointRecommendation(pb, chain, boneVertexMap, rule);

                // 3. Auto-assign nearby colliders & check rest-pose overlap
                if (rule.autoAssignColliders)
                {
                    AssignNearbyColliders(pb, chain, worldColliders, guard.settings, rule);
                }
                else
                {
                    CheckRestPoseOverlaps(pb, chain, worldColliders, rule);
                }

                // 4. Clamp PhysBone radius to rest-pose clearance so it NEVER fights colliders at rest
                if (guard.settings.clampRadiusToRestClearance && rule.overrideRadius)
                {
                    ClampRadiusToRestPoseClearance(pb, chain, worldColliders, guard.settings, rule);
                }

                // Note: We intentionally do NOT modify PhysBone Limits (Angle/Hinge/Polar),
                // so the avatar author's intended swing behavior is never distorted.
                rule.overrideLimit = false;

                newRules.Add(rule);
            }

            guard.physBoneRules = newRules;
        }

        public static List<Transform> ExtractPhysBoneTransforms(VRCPhysBone pb, HashSet<Transform> allPhysBoneRoots = null)
        {
            var list = new List<Transform>();
            if (pb == null) return list;
            Transform root = pb.rootTransform != null ? pb.rootTransform : pb.transform;
            if (root == null) return list;

            var ignoreSet = new HashSet<Transform>();
            if (pb.ignoreTransforms != null)
            {
                foreach (var ig in pb.ignoreTransforms)
                {
                    if (ig != null) ignoreSet.Add(ig);
                }
            }

            WalkTransforms(root, root, pb, ignoreSet, allPhysBoneRoots, list);
            return list;
        }

        private static void WalkTransforms(
            Transform current,
            Transform root,
            VRCPhysBone pb,
            HashSet<Transform> ignoreSet,
            HashSet<Transform> allPhysBoneRoots,
            List<Transform> output)
        {
            if (current == null) return;
            if (current != root)
            {
                if (ignoreSet.Contains(current)) return;
                if (pb.ignoreOtherPhysBones && allPhysBoneRoots != null && allPhysBoneRoots.Contains(current)) return;
            }

            output.Add(current);
            for (int i = 0; i < current.childCount; i++)
            {
                WalkTransforms(current.GetChild(i), root, pb, ignoreSet, allPhysBoneRoots, output);
            }
        }

        public static PhysBoneChainData ExtractPhysBoneChain(VRCPhysBone pb, HashSet<Transform> allPhysBoneRoots = null)
        {
            var data = new PhysBoneChainData { PhysBone = pb };
            if (pb == null) return data;

            Transform root = pb.rootTransform != null ? pb.rootTransform : pb.transform;
            data.Root = root;
            if (root == null) return data;

            var ignoreSet = new HashSet<Transform>();
            if (pb.ignoreTransforms != null)
            {
                foreach (var ig in pb.ignoreTransforms)
                {
                    if (ig != null) ignoreSet.Add(ig);
                }
            }

            // First pass: find max depth for normalized DepthT
            int maxDepth = 0;
            FindMaxDepth(root, root, pb, ignoreSet, allPhysBoneRoots, 0, ref maxDepth);
            data.MaxDepth = Mathf.Max(1, maxDepth);

            // Second pass: collect transforms & segments
            WalkChain(root, root, pb, ignoreSet, allPhysBoneRoots, 0, 0f, data);
            return data;
        }

        private static void FindMaxDepth(
            Transform current,
            Transform root,
            VRCPhysBone pb,
            HashSet<Transform> ignoreSet,
            HashSet<Transform> allPhysBoneRoots,
            int depth,
            ref int maxDepth)
        {
            if (current == null) return;
            if (current != root)
            {
                if (ignoreSet.Contains(current)) return;
                if (pb.ignoreOtherPhysBones && allPhysBoneRoots != null && allPhysBoneRoots.Contains(current)) return;
            }

            if (depth > maxDepth) maxDepth = depth;
            bool hasValidChild = false;
            for (int i = 0; i < current.childCount; i++)
            {
                Transform c = current.GetChild(i);
                if (ignoreSet.Contains(c)) continue;
                if (pb.ignoreOtherPhysBones && allPhysBoneRoots != null && allPhysBoneRoots.Contains(c)) continue;
                hasValidChild = true;
                FindMaxDepth(c, root, pb, ignoreSet, allPhysBoneRoots, depth + 1, ref maxDepth);
            }

            if (!hasValidChild && pb.endpointPosition.sqrMagnitude > 1e-6f)
            {
                if (depth + 1 > maxDepth) maxDepth = depth + 1;
            }
        }

        private static void WalkChain(
            Transform current,
            Transform root,
            VRCPhysBone pb,
            HashSet<Transform> ignoreSet,
            HashSet<Transform> allPhysBoneRoots,
            int depth,
            float cumulativeLen,
            PhysBoneChainData data)
        {
            if (current == null) return;
            if (current != root)
            {
                if (ignoreSet.Contains(current)) return;
                if (pb.ignoreOtherPhysBones && allPhysBoneRoots != null && allPhysBoneRoots.Contains(current)) return;
            }

            data.AllTransforms.Add(current);

            var validChildren = new List<Transform>();
            for (int i = 0; i < current.childCount; i++)
            {
                Transform c = current.GetChild(i);
                if (ignoreSet.Contains(c)) continue;
                if (pb.ignoreOtherPhysBones && allPhysBoneRoots != null && allPhysBoneRoots.Contains(c)) continue;
                validChildren.Add(c);
            }

            if (validChildren.Count == 0)
            {
                if (pb.endpointPosition.sqrMagnitude > 1e-6f)
                {
                    Vector3 worldEnd = current.TransformPoint(pb.endpointPosition);
                    float segLen = Vector3.Distance(current.position, worldEnd);
                    float nextLen = cumulativeLen + segLen;
                    if (nextLen > data.MaxChainLength) data.MaxChainLength = nextLen;

                    data.Segments.Add(new PhysBoneSegmentInfo
                    {
                        ParentBone = current,
                        ChildBone = null,
                        WorldStart = current.position,
                        WorldEnd = worldEnd,
                        DepthIndex = depth,
                        DepthT = Mathf.Clamp01((float)(depth + 1) / data.MaxDepth),
                        CumulativeLengthFromRoot = nextLen,
                        IsEndpoint = true
                    });
                }
                else
                {
                    if (cumulativeLen > data.MaxChainLength) data.MaxChainLength = cumulativeLen;
                }
                return;
            }

            foreach (var c in validChildren)
            {
                float segLen = Vector3.Distance(current.position, c.position);
                float nextLen = cumulativeLen + segLen;
                if (nextLen > data.MaxChainLength) data.MaxChainLength = nextLen;

                data.Segments.Add(new PhysBoneSegmentInfo
                {
                    ParentBone = current,
                    ChildBone = c,
                    WorldStart = current.position,
                    WorldEnd = c.position,
                    DepthIndex = depth,
                    DepthT = Mathf.Clamp01((float)(depth + 1) / data.MaxDepth),
                    CumulativeLengthFromRoot = nextLen,
                    IsEndpoint = false
                });

                WalkChain(c, root, pb, ignoreSet, allPhysBoneRoots, depth + 1, nextLen, data);
            }
        }

        private static Dictionary<Transform, List<Vector3>> CollectBoneWeightedWorldVertices(
            Transform avatarRoot,
            HashSet<Transform> targetTransforms)
        {
            var map = new Dictionary<Transform, List<Vector3>>();
            if (avatarRoot == null || targetTransforms == null || targetTransforms.Count == 0) return map;

            // Also build normalized-name fallback for unmerged outfit armatures in Edit Mode
            var nameToTarget = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            foreach (var tf in targetTransforms)
            {
                if (tf == null) continue;
                string norm = MeshColliderFitter.NormalizeBoneName(tf.name);
                if (!string.IsNullOrEmpty(norm) && !nameToTarget.ContainsKey(norm))
                {
                    nameToTarget[norm] = tf;
                }
            }

            var smrs = avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var tempMesh = new Mesh { name = "PPGuard_PBVertBake" };
            try
            {
                foreach (var smr in smrs)
                {
                    if (smr == null || smr.sharedMesh == null || !smr.gameObject.activeInHierarchy) continue;
                    var bones = smr.bones;
                    if (bones == null || bones.Length == 0) continue;

                    bool anyRelevant = false;
                    var relevantBone = new Transform[bones.Length];
                    for (int b = 0; b < bones.Length; b++)
                    {
                        Transform boneTf = bones[b];
                        if (boneTf == null) continue;
                        if (targetTransforms.Contains(boneTf))
                        {
                            relevantBone[b] = boneTf;
                            anyRelevant = true;
                        }
                        else
                        {
                            string norm = MeshColliderFitter.NormalizeBoneName(boneTf.name);
                            if (nameToTarget.TryGetValue(norm, out var byName))
                            {
                                relevantBone[b] = byName;
                                anyRelevant = true;
                            }
                        }
                    }
                    if (!anyRelevant) continue;

                    var weights = smr.sharedMesh.boneWeights;
                    if (weights == null || weights.Length == 0) continue;

                    var worldVerts = ColliderGeometryUtil.BakeWorldVertices(smr, tempMesh);
                    int count = Mathf.Min(worldVerts.Length, weights.Length);

                    for (int v = 0; v < count; v++)
                    {
                        BoneWeight bw = weights[v];
                        TryAccumulateVertex(bw.boneIndex0, bw.weight0, relevantBone, worldVerts[v], map);
                        TryAccumulateVertex(bw.boneIndex1, bw.weight1, relevantBone, worldVerts[v], map);
                        TryAccumulateVertex(bw.boneIndex2, bw.weight2, relevantBone, worldVerts[v], map);
                        TryAccumulateVertex(bw.boneIndex3, bw.weight3, relevantBone, worldVerts[v], map);
                    }
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tempMesh);
            }

            return map;
        }

        private static void TryAccumulateVertex(
            int boneIdx,
            float weight,
            Transform[] relevantBone,
            Vector3 worldPos,
            Dictionary<Transform, List<Vector3>> map)
        {
            // Include vertices weighted >= 0.20 so offset/flared outfit meshes are fully enclosed
            if (weight < 0.20f || boneIdx < 0 || boneIdx >= relevantBone.Length) return;
            Transform bone = relevantBone[boneIdx];
            if (bone == null) return;
            if (!map.TryGetValue(bone, out var list))
            {
                list = new List<Vector3>(128);
                map[bone] = list;
            }
            list.Add(worldPos);
        }

        private static void ComputeRadiusAndCurve(
            VRCPhysBone pb,
            PhysBoneChainData chain,
            Dictionary<Transform, List<Vector3>> boneVertexMap,
            GuardGlobalSettings settings,
            PhysBoneGuardRule rule)
        {
            // Bucket vertex-to-bone distances across 5 normalized chain bins [0..4].
            // Because distance is measured directly from the bone segment to every weighted mesh vertex,
            // meshes offset away from the bone position are automatically enclosed inside the resulting radius!
            var binSamples = new List<float>[5];
            for (int i = 0; i < 5; i++) binSamples[i] = new List<float>(64);

            float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
            float invScale = rootScale > 1e-5f ? 1f / rootScale : 1f;

            foreach (var seg in chain.Segments)
            {
                int startBin = Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(0f, seg.DepthT - (1f / Mathf.Max(1, chain.MaxDepth))) * 4f), 0, 4);
                int endBin = Mathf.Clamp(Mathf.RoundToInt(seg.DepthT * 4f), 0, 4);

                CollectMeshEnvelopeDistanceForBone(seg.ParentBone, seg.WorldStart, seg.WorldEnd, boneVertexMap, binSamples[startBin]);
                if (seg.ChildBone != null)
                {
                    CollectMeshEnvelopeDistanceForBone(seg.ChildBone, seg.WorldStart, seg.WorldEnd, boneVertexMap, binSamples[endBin]);
                }
                else
                {
                    // Synthetic endpoint segment: measure tip vertices against the segment as well
                    CollectMeshEnvelopeDistanceForBone(seg.ParentBone, seg.WorldStart, seg.WorldEnd, boneVertexMap, binSamples[endBin]);
                }
            }

            // Also include any leaf bones that have weighted vertices beyond their last joint
            if (chain.Segments.Count == 0 && chain.Root != null && boneVertexMap.TryGetValue(chain.Root, out var rootVerts))
            {
                for (int i = 0; i < rootVerts.Count; i++)
                {
                    binSamples[0].Add(Vector3.Distance(rootVerts[i], chain.Root.position));
                }
            }

            float[] binRadii = new float[5];
            bool anySample = false;
            float coverageQ = Mathf.Clamp(settings.meshRadiusCoverageQuantile, 0.75f, 1.0f);
            float thicknessRatio = Mathf.Clamp(settings.radiusThicknessRatio, 0.20f, 1.50f);

            for (int i = 0; i < 5; i++)
            {
                if (binSamples[i].Count >= 1)
                {
                    // Use high coverage quantile (default 95%) so offset/distant weighted meshes stay inside the radius
                    float rawWorldR = ColliderGeometryUtil.Quantile(binSamples[i], coverageQ) * thicknessRatio;
                    float adjusted = rawWorldR * rule.radiusMultiplier + rule.radiusPadding;
                    binRadii[i] = Mathf.Clamp(adjusted, settings.minPhysBoneRadius, settings.maxPhysBoneRadius);
                    anySample = true;
                }
                else
                {
                    binRadii[i] = -1f;
                }
            }

            if (!anySample)
            {
                float origWorldR = pb.radius * rootScale;
                float defaultR = origWorldR > 0.002f ? origWorldR :
                                 rule.detectedCategory == PhysBoneCategory.Skirt ? 0.018f :
                                 rule.detectedCategory == PhysBoneCategory.Hair ? 0.012f : 0.010f;
                rule.computedRadius = Mathf.Clamp(defaultR, settings.minPhysBoneRadius, settings.maxPhysBoneRadius) * invScale;
                rule.computedRadiusCurve = BuildTaperedCurve(new[] { 1f, 1f, 1f, 1f, 1f }, settings.rootRadiusTaper);
                return;
            }

            // Fill empty bins from nearest valid neighbor
            for (int i = 0; i < 5; i++)
            {
                if (binRadii[i] >= 0f) continue;
                float best = settings.minPhysBoneRadius;
                int bestDist = 99;
                for (int j = 0; j < 5; j++)
                {
                    if (binRadii[j] >= 0f && Mathf.Abs(i - j) < bestDist)
                    {
                        bestDist = Mathf.Abs(i - j);
                        best = binRadii[j];
                    }
                }
                binRadii[i] = best;
            }

            float maxWorldR = 0f;
            for (int i = 0; i < 5; i++)
            {
                if (binRadii[i] > maxWorldR) maxWorldR = binRadii[i];
            }
            maxWorldR = Mathf.Max(settings.minPhysBoneRadius, maxWorldR);

            rule.computedRadius = maxWorldR * invScale;
            var norms = new float[5];
            for (int i = 0; i < 5; i++)
            {
                norms[i] = Mathf.Clamp(binRadii[i] / maxWorldR, 0.10f, 1f);
            }
            rule.computedRadiusCurve = BuildTaperedCurve(norms, settings.rootRadiusTaper);
        }

        private static AnimationCurve BuildTaperedCurve(float[] normBins, bool rootTaper)
        {
            // Keep root anchor at 0 when rootTaper is on, then ramp to full 1.0 mesh coverage across mid..tip
            float[] taperWeights = rootTaper
                ? new[] { 0.0f, 0.65f, 1.0f, 1.0f, 1.0f }
                : new[] { 1.0f, 1.0f, 1.0f, 1.0f, 1.0f };

            var keys = new Keyframe[5];
            for (int i = 0; i < 5; i++)
            {
                float v = Mathf.Clamp01(normBins[i] * taperWeights[i]);
                keys[i] = new Keyframe(i * 0.25f, v);
            }
            var curve = new AnimationCurve(keys);
            for (int i = 0; i < keys.Length; i++)
            {
                curve.SmoothTangents(i, 0f);
            }
            if (rootTaper)
            {
                var k0 = curve.keys[0];
                k0.inTangent = 0f;
                k0.outTangent = Mathf.Max(0f, k0.outTangent);
                curve.MoveKey(0, k0);
            }
            return curve;
        }

        private static void CollectMeshEnvelopeDistanceForBone(
            Transform bone,
            Vector3 segStart,
            Vector3 segEnd,
            Dictionary<Transform, List<Vector3>> boneVertexMap,
            List<float> dest)
        {
            if (bone == null || !boneVertexMap.TryGetValue(bone, out var verts)) return;
            // Sample densely (up to 512 vertices per bone) so offset mesh silhouettes are accurately captured
            int step = Mathf.Max(1, verts.Count / 512);
            for (int i = 0; i < verts.Count; i += step)
            {
                Vector3 closest = ColliderGeometryUtil.ClosestPointOnSegment(segStart, segEnd, verts[i]);
                float d = Vector3.Distance(verts[i], closest);
                if (d > 0.0005f) dest.Add(d);
            }
        }

        /// <summary>
        /// Guarantees zero rest-pose fighting by capping computedRadius to 75% of the tightest
        /// rest-pose clearance against assigned colliders (for mid/tip segments).
        /// </summary>
        private static void ClampRadiusToRestPoseClearance(
            VRCPhysBone pb,
            PhysBoneChainData chain,
            List<(ColliderFitSpec spec, WorldColliderShape shape)> worldColliders,
            GuardGlobalSettings settings,
            PhysBoneGuardRule rule)
        {
            if (chain.Segments.Count == 0 || rule.assignedColliderIds == null || rule.assignedColliderIds.Count == 0)
            {
                return;
            }

            var assignedSet = new HashSet<string>(rule.assignedColliderIds);
            float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
            float currentWorldBaseR = rule.computedRadius * rootScale;
            if (currentWorldBaseR <= 1e-5f) return;

            float tightestScale = 1f;
            foreach (var seg in chain.Segments)
            {
                // Ignore root anchor segment when root taper is active (it already tapers to 0 at anchor)
                if (seg.DepthIndex == 0 && settings.rootRadiusTaper) continue;

                float curveVal = rule.computedRadiusCurve != null && rule.computedRadiusCurve.length > 0
                    ? Mathf.Clamp01(rule.computedRadiusCurve.Evaluate(seg.DepthT))
                    : 1f;
                float segWorldR = currentWorldBaseR * curveVal;
                if (segWorldR <= 1e-4f) continue;

                foreach (var (spec, shape) in worldColliders)
                {
                    if (!assignedSet.Contains(spec.id)) continue;

                    float clearance = shape.SegmentSignedDistance(seg.WorldStart, seg.WorldEnd, 0f, out _, out _);
                    // Only clamp when segment is outside or grazing the collider; keep 25% breathing room so rest pose never jitters
                    if (clearance > 0.001f && segWorldR > clearance * 0.75f)
                    {
                        float neededScale = (clearance * 0.75f) / segWorldR;
                        if (neededScale < tightestScale) tightestScale = neededScale;
                    }
                    else if (clearance <= 0.001f && clearance > -0.006f)
                    {
                        // Very close grazing contact in rest pose: shrink radius cleanly to minimum safe value
                        float minScale = (settings.minPhysBoneRadius * 0.65f) / currentWorldBaseR;
                        if (minScale < tightestScale) tightestScale = minScale;
                    }
                }
            }

            if (tightestScale < 0.999f)
            {
                float invScale = rootScale > 1e-5f ? 1f / rootScale : 1f;
                float minAllowed = settings.minPhysBoneRadius * 0.5f * invScale;
                rule.computedRadius = Mathf.Max(minAllowed, rule.computedRadius * tightestScale);
            }
        }

        private static void CollectThicknessForBone(
            Transform bone,
            Vector3 segStart,
            Vector3 segEnd,
            Dictionary<Transform, List<Vector3>> boneVertexMap,
            List<float> dest)
        {
            if (bone == null || !boneVertexMap.TryGetValue(bone, out var verts)) return;
            int step = Mathf.Max(1, verts.Count / 128);
            for (int i = 0; i < verts.Count; i += step)
            {
                Vector3 closest = ColliderGeometryUtil.ClosestPointOnSegment(segStart, segEnd, verts[i]);
                float d = Vector3.Distance(verts[i], closest);
                if (d > 0.0005f) dest.Add(d);
            }
        }

        private static void ComputeEndpointRecommendation(
            VRCPhysBone pb,
            PhysBoneChainData chain,
            Dictionary<Transform, List<Vector3>> boneVertexMap,
            PhysBoneGuardRule rule)
        {
            if (pb.endpointPosition.sqrMagnitude > 1e-6f)
            {
                rule.computedEndpoint = pb.endpointPosition;
                return;
            }

            // Find leaf bones and estimate average local extension vector from mesh vertices
            var leafLocalTips = new List<Vector3>();
            foreach (var bone in chain.AllTransforms)
            {
                if (bone == null || bone.childCount > 0) continue;
                if (!boneVertexMap.TryGetValue(bone, out var verts) || verts.Count < 3) continue;

                // Estimate tip direction from parent->bone or furthest vertex
                Vector3 dir = bone.parent != null && (bone.position - bone.parent.position).sqrMagnitude > 1e-6f
                    ? (bone.position - bone.parent.position).normalized
                    : -Vector3.up;

                float maxProj = 0f;
                for (int i = 0; i < verts.Count; i++)
                {
                    float proj = Vector3.Dot(verts[i] - bone.position, dir);
                    if (proj > maxProj) maxProj = proj;
                }

                if (maxProj > 0.01f && maxProj < 0.35f)
                {
                    Vector3 worldTip = bone.position + dir * (maxProj * 0.85f);
                    leafLocalTips.Add(bone.InverseTransformPoint(worldTip));
                }
            }

            if (leafLocalTips.Count > 0)
            {
                Vector3 avg = Vector3.zero;
                for (int i = 0; i < leafLocalTips.Count; i++) avg += leafLocalTips[i];
                avg /= leafLocalTips.Count;
                rule.computedEndpoint = avg;
            }
            else
            {
                rule.computedEndpoint = Vector3.zero;
            }
        }

        /// <summary>
        /// Returns the world positions of a PhysBone's actual root attachment point(s).
        /// For branching roots (e.g. SkirtRoot -> 8 skirt chains), includes the immediate child start bones as well.
        /// </summary>
        public static List<Vector3> GetAttachmentWorldPositions(PhysBoneChainData chain)
        {
            var pts = new List<Vector3>();
            if (chain == null || chain.Root == null) return pts;

            pts.Add(chain.Root.position);
            int rootSegCount = 0;
            for (int i = 0; i < chain.Segments.Count; i++)
            {
                if (chain.Segments[i].DepthIndex == 0) rootSegCount++;
            }

            // If this PhysBone branches immediately from a container root (e.g. HairRoot / SkirtRoot),
            // each first child bone is an actual root attachment point on the avatar!
            if (rootSegCount >= 2)
            {
                for (int i = 0; i < chain.Segments.Count; i++)
                {
                    var seg = chain.Segments[i];
                    if (seg.DepthIndex == 0 && seg.ChildBone != null)
                    {
                        pts.Add(seg.ChildBone.position);
                    }
                }
            }

            return pts;
        }

        /// <summary>
        /// Geometrically detects chains protruding outward from their attachment bone
        /// (e.g. tails, tentacles, wings, feelers) even when bone names are generic or symmetric pairs share one root.
        /// </summary>
        public static bool IsOutwardProtrudingChain(PhysBoneChainData chain, Transform attachmentBone)
        {
            if (chain == null || chain.Root == null || chain.Segments.Count == 0) return false;
            if (attachmentBone == null) return false;

            int totalFirst = 0;
            int outwardFirst = 0;

            for (int i = 0; i < chain.Segments.Count; i++)
            {
                var seg = chain.Segments[i];
                if (seg.DepthIndex != 0) continue;
                Vector3 d = seg.WorldEnd - seg.WorldStart;
                if (d.sqrMagnitude < 1e-6f) continue;

                totalFirst++;
                Vector3 segDir = d.normalized;
                Vector3 fromAttach = seg.WorldStart - attachmentBone.position;
                if (fromAttach.sqrMagnitude < 1e-5f)
                {
                    fromAttach = seg.WorldEnd - attachmentBone.position;
                }
                if (fromAttach.sqrMagnitude < 1e-5f) continue;

                float outwardDot = Vector3.Dot(fromAttach.normalized, segDir);
                float horizontalMag = new Vector2(segDir.x, segDir.z).magnitude;
                if (outwardDot > 0.20f && horizontalMag > 0.32f)
                {
                    outwardFirst++;
                }
            }

            return totalFirst > 0 && outwardFirst * 2 >= totalFirst;
        }

        /// <summary>
        /// Shared strict check: returns true if a collider sits inside/too close to this PhysBone's root zone
        /// (attachment bone, root points, or entire first bone segment), so linking it would distort root motion.
        /// </summary>
        public static bool ShouldExcludeColliderForRootZone(
            PhysBoneChainData chain,
            PhysBoneCategory category,
            Transform attachmentBone,
            List<Vector3> attachmentPoints,
            ColliderFitSpec spec,
            WorldColliderShape shape,
            GuardGlobalSettings settings)
        {
            if (settings == null || !settings.avoidPhysBoneRoots || chain == null || spec == null) return false;

            bool isProtruding = category == PhysBoneCategory.TailOrEar || IsOutwardProtrudingChain(chain, attachmentBone);
            float baseMargin = Mathf.Max(0.004f, settings.rootAvoidanceMargin);
            float effectiveMargin = isProtruding ? baseMargin * 1.9f : baseMargin;

            // 1. Collider living on the exact attachment bone itself (e.g. Hips->Tail/Skirt, Head->Hair, Spine->Tentacle)
            if (attachmentBone != null && spec.rootTransform == attachmentBone)
            {
                // For tails/tentacles/wings rooted directly on Hips/Spine/Chest, NEVER link the attachment bone's collider
                if (isProtruding) return true;

                float minRootSdf = float.MaxValue;
                for (int a = 0; a < attachmentPoints.Count; a++)
                {
                    float rsdf = shape.SignedDistance(attachmentPoints[a], out _);
                    if (rsdf < minRootSdf) minRootSdf = rsdf;
                }
                if (minRootSdf < 0.035f + effectiveMargin) return true;
            }

            // 2. Any collider touching or sitting within effectiveMargin of any root attachment point
            for (int a = 0; a < attachmentPoints.Count; a++)
            {
                if (shape.SignedDistance(attachmentPoints[a], out _) < effectiveMargin)
                {
                    return true;
                }
            }

            // 3. First root segment (DepthIndex == 0):
            //    VRChat collides the bone line segment itself even when radiusCurve(0) == 0!
            //    Check the entire first bone segment for tails/tentacles (and proximal 65% for general PhysBones).
            for (int sIdx = 0; sIdx < chain.Segments.Count; sIdx++)
            {
                var seg = chain.Segments[sIdx];
                if (seg.DepthIndex == 0)
                {
                    Vector3 checkEnd = isProtruding
                        ? seg.WorldEnd
                        : Vector3.Lerp(seg.WorldStart, seg.WorldEnd, 0.65f);
                    float segSdf = shape.SegmentSignedDistance(seg.WorldStart, checkEnd, 0f, out _, out _);
                    if (segSdf < effectiveMargin)
                    {
                        return true;
                    }
                }
                else if (isProtruding && seg.DepthIndex == 1)
                {
                    // For tails/tentacles, also keep the base of the 2nd bone clear of colliders
                    Vector3 earlyPt = Vector3.Lerp(seg.WorldStart, seg.WorldEnd, 0.30f);
                    if (shape.SignedDistance(earlyPt, out _) < baseMargin)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static void AssignNearbyColliders(
            VRCPhysBone pb,
            PhysBoneChainData chain,
            List<(ColliderFitSpec spec, WorldColliderShape shape)> worldColliders,
            GuardGlobalSettings settings,
            PhysBoneGuardRule rule)
        {
            var ownBones = new HashSet<Transform>(chain.AllTransforms);
            var colliderBones = new HashSet<Transform>(worldColliders.Where(w => w.spec.rootTransform != null).Select(w => w.spec.rootTransform));
            Transform attachmentBone = chain.Root != null
                ? MeshColliderFitter.FindNearestAncestorInSet(chain.Root.parent, colliderBones)
                : null;
            var attachmentPoints = GetAttachmentWorldPositions(chain);

            var baseCandidates = new List<(string id, BodyRegion region, float scoreDist)>();
            var outfitCandidates = new List<(string id, BodyRegion region, float scoreDist)>();
            var warnings = new List<string>();

            float rootScale = WorldColliderShape.GetUniformScale(chain.Root);
            float effectivePbRadius = (rule.overrideRadius ? rule.computedRadius : pb.radius) * rootScale;

            foreach (var (spec, shape) in worldColliders)
            {
                // Never assign a collider attached to a bone inside this PhysBone's own chain
                if (spec.rootTransform != null && ownBones.Contains(spec.rootTransform)) continue;

                // Root Attachment Avoidance: completely exclude any collider sitting on or near the root / 1st bone
                if (ShouldExcludeColliderForRootZone(chain, rule.detectedCategory, attachmentBone, attachmentPoints, spec, shape, settings))
                {
                    continue;
                }

                float minSurfaceDist = float.MaxValue;
                float minReachAdjustedDist = float.MaxValue;
                bool rootOrFirstInside = false;
                int deeplyInsideSegments = 0;

                if (chain.Segments.Count == 0 && chain.Root != null)
                {
                    float sdf = shape.SignedDistance(chain.Root.position, out _);
                    minSurfaceDist = sdf;
                    minReachAdjustedDist = sdf - settings.proximityMargin;
                    if (sdf < -0.004f) rootOrFirstInside = true;
                }
                else
                {
                    foreach (var seg in chain.Segments)
                    {
                        float segR = effectivePbRadius * (rule.overrideRadius && rule.computedRadiusCurve != null
                            ? Mathf.Clamp01(rule.computedRadiusCurve.Evaluate(seg.DepthT))
                            : 1f);

                        float sdf = shape.SegmentSignedDistance(seg.WorldStart, seg.WorldEnd, segR, out _, out _);
                        if (sdf < minSurfaceDist) minSurfaceDist = sdf;

                        float swingAllowance = Mathf.Min(seg.CumulativeLengthFromRoot * 0.55f, 0.16f) + settings.proximityMargin;
                        float reachDist = sdf - swingAllowance;
                        if (reachDist < minReachAdjustedDist) minReachAdjustedDist = reachDist;

                        float rawCenterSdf = shape.SegmentSignedDistance(seg.WorldStart, seg.WorldEnd, 0f, out _, out _);
                        if (rawCenterSdf < -0.008f) deeplyInsideSegments++;

                        if (seg.DepthIndex == 0)
                        {
                            float startSdf = shape.SignedDistance(seg.WorldStart, out _);
                            float endSdf = shape.SignedDistance(seg.WorldEnd, out _);
                            if (startSdf < -0.005f || endSdf < -0.008f)
                            {
                                rootOrFirstInside = true;
                            }
                        }
                        else if (seg.DepthIndex == 1)
                        {
                            float startSdf = shape.SignedDistance(seg.WorldStart, out _);
                            if (startSdf < -0.008f)
                            {
                                rootOrFirstInside = true;
                            }
                        }
                    }

                    if (chain.Segments.Count > 0 && deeplyInsideSegments * 2 > chain.Segments.Count)
                    {
                        rootOrFirstInside = true;
                    }
                }

                if (minReachAdjustedDist <= 0f)
                {
                    if (rootOrFirstInside && settings.preventRestPoseInsideOverlap)
                    {
                        warnings.Add($"{spec.label}（通常姿勢で内側に重なるためスキップ）");
                        continue;
                    }

                    if (spec.toggleHostObject == null)
                    {
                        baseCandidates.Add((spec.id, spec.region, minSurfaceDist));
                    }
                    else
                    {
                        outfitCandidates.Add((spec.id, spec.region, minSurfaceDist));
                    }

                    if (rootOrFirstInside)
                    {
                        warnings.Add($"{spec.label}（根元ボーンがコライダー内部に重なっています）");
                    }
                }
            }

            baseCandidates.Sort((a, b) => a.scoreDist.CompareTo(b.scoreDist));
            outfitCandidates.Sort((a, b) => a.scoreDist.CompareTo(b.scoreDist));

            rule.assignedColliderIds.Clear();
            var selectedRegions = new HashSet<BodyRegion>();
            int baseLimit = settings.maxCollidersPerPhysBone > 0
                ? Mathf.Min(settings.maxCollidersPerPhysBone, baseCandidates.Count)
                : baseCandidates.Count;

            for (int i = 0; i < baseLimit; i++)
            {
                rule.assignedColliderIds.Add(baseCandidates[i].id);
                selectedRegions.Add(baseCandidates[i].region);
            }

            // Pair outfit-linked colliders matching selected base regions (or closest extra outfit regions),
            // so when clothes are worn they guard the outfit surface, and when removed only base colliders remain!
            int totalCap = settings.maxCollidersPerPhysBone > 0 ? settings.maxCollidersPerPhysBone * 2 : int.MaxValue;
            foreach (var oc in outfitCandidates)
            {
                if (rule.assignedColliderIds.Count >= totalCap) break;
                if (selectedRegions.Contains(oc.region) || rule.assignedColliderIds.Count < baseLimit)
                {
                    rule.assignedColliderIds.Add(oc.id);
                }
            }

            rule.hasRestPoseOverlapWarning = warnings.Count > 0;
            rule.overlapWarningDetail = string.Join(", ", warnings);
        }

        private static void CheckRestPoseOverlaps(
            VRCPhysBone pb,
            PhysBoneChainData chain,
            List<(ColliderFitSpec spec, WorldColliderShape shape)> worldColliders,
            PhysBoneGuardRule rule)
        {
            var assigned = new HashSet<string>(rule.assignedColliderIds ?? new List<string>());
            var warnings = new List<string>();

            foreach (var (spec, shape) in worldColliders)
            {
                if (!assigned.Contains(spec.id)) continue;
                foreach (var seg in chain.Segments)
                {
                    if (seg.DepthIndex > 0) continue;
                    if (shape.SignedDistance(seg.WorldStart, out _) < -0.012f)
                    {
                        warnings.Add($"{spec.label}（根元がコライダー内側）");
                        break;
                    }
                }
            }

            rule.hasRestPoseOverlapWarning = warnings.Count > 0;
            rule.overlapWarningDetail = string.Join(", ", warnings);
        }

        private static void ComputeRecommendedLimit(
            VRCPhysBone pb,
            PhysBoneChainData chain,
            List<(ColliderFitSpec spec, WorldColliderShape shape)> worldColliders,
            GuardGlobalSettings settings,
            PhysBoneGuardRule rule)
        {
            if (chain.Segments.Count == 0 || chain.Root == null)
            {
                rule.limitType = VRCPhysBoneBase.LimitType.None;
                return;
            }

            var assignedSet = new HashSet<string>(rule.assignedColliderIds ?? new List<string>());
            if (assignedSet.Count == 0)
            {
                // Generic gentle cone limit if no assigned colliders
                rule.limitType = VRCPhysBoneBase.LimitType.Angle;
                rule.maxAngleX = 60f;
                rule.maxAngleZ = 60f;
                rule.limitRotation = Vector3.zero;
                return;
            }

            // Compute average rest bone direction & weighted inward vector toward closest assigned collider
            Vector3 avgRestDir = Vector3.zero;
            Vector3 avgOutwardNormal = Vector3.zero;
            float minDistToObstacle = float.MaxValue;
            float avgSegLen = 0f;

            foreach (var seg in chain.Segments)
            {
                Vector3 d = seg.WorldEnd - seg.WorldStart;
                float len = d.magnitude;
                if (len < 1e-5f) continue;
                avgRestDir += d / len;
                avgSegLen += len;

                foreach (var (spec, shape) in worldColliders)
                {
                    if (!assignedSet.Contains(spec.id)) continue;
                    float sdf = shape.SegmentSignedDistance(seg.WorldStart, seg.WorldEnd, 0f, out _, out Vector3 pushOut);
                    if (sdf < minDistToObstacle)
                    {
                        minDistToObstacle = sdf;
                        avgOutwardNormal = pushOut;
                    }
                }
            }

            if (avgRestDir.sqrMagnitude < 1e-6f || avgOutwardNormal.sqrMagnitude < 1e-6f)
            {
                rule.limitType = VRCPhysBoneBase.LimitType.Angle;
                rule.maxAngleX = 55f;
                rule.maxAngleZ = 55f;
                rule.limitRotation = Vector3.zero;
                return;
            }

            avgRestDir.Normalize();
            avgSegLen /= Mathf.Max(1, chain.Segments.Count);

            // Compute safe inward swing angle before hitting the collider
            float clearance = Mathf.Max(0.002f, minDistToObstacle);
            float safeInwardDeg = Mathf.Atan2(clearance, Mathf.Max(0.03f, avgSegLen)) * Mathf.Rad2Deg;
            safeInwardDeg = Mathf.Clamp(safeInwardDeg - settings.limitSafetyMarginDeg, 4f, 45f);

            // Desired outward swing budget depending on category
            float outwardSwingDeg = rule.detectedCategory == PhysBoneCategory.Skirt ? 75f :
                                    rule.detectedCategory == PhysBoneCategory.CapeOrCoat ? 70f :
                                    rule.detectedCategory == PhysBoneCategory.Hair ? 65f : 55f;

            // Tilt the limit cone center outward by (outward - inward) / 2 so inward is tightly clamped
            // while outward retains full movement!
            float halfPitch = Mathf.Clamp((outwardSwingDeg + safeInwardDeg) * 0.5f, 15f, 85f);
            float tiltOutDeg = Mathf.Clamp((outwardSwingDeg - safeInwardDeg) * 0.5f, 0f, 45f);

            // Project outward normal perpendicular to rest direction to find tilt axis in root local space
            Vector3 perpOut = avgOutwardNormal - avgRestDir * Vector3.Dot(avgOutwardNormal, avgRestDir);
            if (perpOut.sqrMagnitude > 1e-5f)
            {
                perpOut.Normalize();
                Vector3 worldTiltAxis = Vector3.Cross(avgRestDir, perpOut).normalized;
                Vector3 localTiltAxis = chain.Root.InverseTransformDirection(worldTiltAxis);
                Quaternion localTilt = Quaternion.AngleAxis(tiltOutDeg, localTiltAxis.normalized);
                Vector3 euler = localTilt.eulerAngles;
                euler.x = NormalizeSignedAngle(euler.x);
                euler.y = NormalizeSignedAngle(euler.y);
                euler.z = NormalizeSignedAngle(euler.z);

                rule.limitType = VRCPhysBoneBase.LimitType.Polar;
                rule.maxAngleX = Mathf.Round(halfPitch);
                rule.maxAngleZ = Mathf.Round(Mathf.Clamp(outwardSwingDeg * 0.8f, 25f, 75f));
                rule.limitRotation = new Vector3(
                    Mathf.Round(euler.x),
                    Mathf.Round(euler.y),
                    Mathf.Round(euler.z));
            }
            else
            {
                rule.limitType = VRCPhysBoneBase.LimitType.Angle;
                rule.maxAngleX = Mathf.Round(Mathf.Clamp(safeInwardDeg + 20f, 15f, 65f));
                rule.maxAngleZ = rule.maxAngleX;
                rule.limitRotation = Vector3.zero;
            }
        }

        private static float NormalizeSignedAngle(float deg)
        {
            deg %= 360f;
            if (deg > 180f) deg -= 360f;
            if (deg < -180f) deg += 360f;
            return deg;
        }

        public static PhysBoneCategory DetectCategory(VRCPhysBone pb, PhysBoneChainData chain)
        {
            string combined = ((pb != null ? pb.name : "") + " " +
                               (chain?.Root != null ? chain.Root.name : "")).ToLowerInvariant();

            if (combined.Contains("breast") || combined.Contains("bust") || combined.Contains("oppai") ||
                combined.Contains("mune") || combined.Contains("boob"))
                return PhysBoneCategory.Breast;

            if (combined.Contains("hair") || combined.Contains("kami") || combined.Contains("bang") ||
                combined.Contains("maegami") || combined.Contains("ahoge") || combined.Contains("twin") ||
                combined.Contains("pony") || combined.Contains("side_hair") || combined.Contains("back_hair"))
                return PhysBoneCategory.Hair;

            if (combined.Contains("skirt") || combined.Contains("dress") || combined.Contains("frill") ||
                combined.Contains("hem") || combined.Contains("apron"))
                return PhysBoneCategory.Skirt;

            if (combined.Contains("cape") || combined.Contains("cloak") || combined.Contains("coat") ||
                combined.Contains("mant") || combined.Contains("jacket") || combined.Contains("hood"))
                return PhysBoneCategory.CapeOrCoat;

            if (combined.Contains("sleeve") || combined.Contains("sode") || combined.Contains("cuff"))
                return PhysBoneCategory.Sleeve;

            if (combined.Contains("tail") || combined.Contains("shippo") || combined.Contains("sippo") ||
                combined.Contains("tentacle") || combined.Contains("shokushu") || combined.Contains("syokushu") ||
                combined.Contains("syokusyu") || combined.Contains("feeler") || combined.Contains("antenna") ||
                combined.Contains("wing") || combined.Contains("hane") || combined.Contains("whip") ||
                combined.Contains("cord") || combined.Contains("cable") ||
                combined.Contains("ear") || combined.Contains("mimi") || combined.Contains("kemono") ||
                combined.Contains("しっぽ") || combined.Contains("尻尾") || combined.Contains("触手") || combined.Contains("翼") || combined.Contains("羽"))
                return PhysBoneCategory.TailOrEar;

            if (combined.Contains("ribbon") || combined.Contains("tie") || combined.Contains("string") ||
                combined.Contains("belt") || combined.Contains("strap") || combined.Contains("charm") ||
                combined.Contains("bow") || combined.Contains("necktie") || combined.Contains("scarf"))
                return PhysBoneCategory.RibbonOrAccessory;

            return PhysBoneCategory.Unknown;
        }

        /// <summary>
        /// Estimates VRChat PC Avatar Performance Rank for PhysBone Colliders & Collision Check Count.
        /// Official VRChat PC limits:
        ///   Colliders: Excellent<=4, Good<=8, Medium<=16, Poor<=32, VeryPoor>32
        ///   Collision Checks: Excellent<=16, Good<=32, Medium<=64, Poor<=128, VeryPoor>128
        /// </summary>
        public static PerformanceBudgetReport EstimatePerformanceStats(PhysBonePenetrationGuard guard)
        {
            var report = new PerformanceBudgetReport();
            if (guard == null) return report;

            Transform avatarRoot = guard.GetAvatarRoot();
            if (avatarRoot == null) return report;

            var existingColliders = avatarRoot.GetComponentsInChildren<VRCPhysBoneColliderBase>(true);
            report.ExistingSceneColliders = existingColliders.Length;

            var enabledSpecIds = new HashSet<string>();
            if (guard.colliderSpecs != null)
            {
                foreach (var s in guard.colliderSpecs)
                {
                    if (s != null && s.enabled && s.rootTransform != null)
                    {
                        enabledSpecIds.Add(s.id);
                    }
                }
            }

            // Only count generated colliders actually referenced by enabled PhysBone rules (matches NDMF build!)
            var usedSpecIds = new HashSet<string>();
            var ruleByPb = new Dictionary<VRCPhysBone, PhysBoneGuardRule>();
            if (guard.physBoneRules != null)
            {
                foreach (var r in guard.physBoneRules)
                {
                    if (r == null || r.targetPhysBone == null) continue;
                    if (!ruleByPb.ContainsKey(r.targetPhysBone))
                    {
                        ruleByPb[r.targetPhysBone] = r;
                    }
                    if (r.enabled && r.assignedColliderIds != null)
                    {
                        foreach (var cid in r.assignedColliderIds)
                        {
                            if (enabledSpecIds.Contains(cid)) usedSpecIds.Add(cid);
                        }
                    }
                }
            }

            report.GeneratedColliders = usedSpecIds.Count;
            report.TotalColliders = report.ExistingSceneColliders + report.GeneratedColliders;

            var allPbs = avatarRoot.GetComponentsInChildren<VRCPhysBone>(true);
            var allRoots = new HashSet<Transform>(allPbs.Where(p => p != null).Select(p => p.rootTransform != null ? p.rootTransform : p.transform));

            int totalChecks = 0;
            foreach (var pb in allPbs)
            {
                if (pb == null || !pb.enabled) continue;
                var chain = ExtractPhysBoneChain(pb, allRoots);
                int affectedTransforms = Mathf.Max(1, chain.AllTransforms.Count - 1 + (pb.endpointPosition.sqrMagnitude > 1e-6f ? 1 : 0));

                int colCount = pb.colliders != null ? pb.colliders.Count(c => c != null) : 0;
                if (ruleByPb.TryGetValue(pb, out var rule) && rule.enabled)
                {
                    int addedCols = 0;
                    if (rule.assignedColliderIds != null)
                    {
                        foreach (var id in rule.assignedColliderIds)
                        {
                            if (usedSpecIds.Contains(id)) addedCols++;
                        }
                    }
                    if (rule.extraSceneColliders != null)
                    {
                        addedCols += rule.extraSceneColliders.Count(c => c != null);
                    }
                    colCount = rule.keepExistingColliders ? colCount + addedCols : addedCols;
                }

                totalChecks += affectedTransforms * colCount;
            }

            report.TotalCollisionChecks = totalChecks;
            report.ColliderRank = RankFromThresholds(report.TotalColliders, 4, 8, 16, 32);
            report.CollisionCheckRank = RankFromThresholds(report.TotalCollisionChecks, 16, 32, 64, 128);
            report.OverallDynamicsRank = WorstRank(report.ColliderRank, report.CollisionCheckRank);
            return report;
        }

        private static string RankFromThresholds(int val, int exc, int good, int med, int poor)
        {
            if (val <= exc) return "Excellent";
            if (val <= good) return "Good";
            if (val <= med) return "Medium";
            if (val <= poor) return "Poor";
            return "Very Poor";
        }

        private static string WorstRank(string a, string b)
        {
            int Score(string r) => r == "Excellent" ? 0 : r == "Good" ? 1 : r == "Medium" ? 2 : r == "Poor" ? 3 : 4;
            return Score(a) >= Score(b) ? a : b;
        }
    }
}
