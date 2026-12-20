using System.Collections.Generic;
using nadena.dev.ndmf;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

[assembly: ExportsPlugin(typeof(PenetrationPrevention.Editor.PenetrationPreventionPlugin))]

namespace PenetrationPrevention.Editor
{
    [RunsOnPlatforms(WellKnownPlatforms.VRChatAvatar30)]
    public sealed class PenetrationPreventionPlugin : Plugin<PenetrationPreventionPlugin>
    {
        public override string QualifiedName => "local.penetration-prevention.physbone-guard";
        public override string DisplayName => "PhysBone 貫通ガード";

        protected override void Configure()
        {
            InPhase(BuildPhase.Transforming)
                .AfterPlugin("nadena.dev.modular-avatar")
                .AfterPlugin("nadena.dev.modular-avatar.late-transform-stages")
                .Run("PhysBone 貫通ガードを適用", ctx =>
                {
                    var guards = ctx.AvatarRootObject.GetComponentsInChildren<PhysBonePenetrationGuard>(true);
                    if (guards == null || guards.Length == 0) return;

                    foreach (var guard in guards)
                    {
                        if (guard == null) continue;
                        if (guard.enabled && guard.gameObject.activeInHierarchy)
                        {
                            ApplyGuardNonDestructive(guard);
                        }
                        Object.DestroyImmediate(guard);
                    }
                });
        }

        public static void ApplyGuardNonDestructive(PhysBonePenetrationGuard guard)
        {
            if (guard == null) return;

            // Optional build-time refit (especially helpful when Modular Avatar merges outfits during Transforming)
            if (guard.settings.autoRefitOnBuild || (guard.colliderSpecs.Count == 0 && guard.physBoneRules.Count == 0))
            {
                MeshColliderFitter.AutoFitColliders(guard, preserveManualOverrides: true);
                PhysBoneAnalyzer.AnalyzeAllPhysBones(guard, preserveExistingManualRules: true);
            }

            // Collect only the collider IDs actually referenced by at least one enabled PhysBone rule
            var referencedColliderIds = new HashSet<string>();
            bool anyEnabledRule = false;
            if (guard.physBoneRules != null)
            {
                foreach (var rule in guard.physBoneRules)
                {
                    if (rule == null || !rule.enabled || rule.targetPhysBone == null) continue;
                    anyEnabledRule = true;
                    if (rule.assignedColliderIds != null)
                    {
                        foreach (var cid in rule.assignedColliderIds)
                        {
                            if (!string.IsNullOrEmpty(cid)) referencedColliderIds.Add(cid);
                        }
                    }
                }
            }

            if (!anyEnabledRule) return;

            var createdCollidersById = new Dictionary<string, VRCPhysBoneCollider>();
            float globalPad = guard.settings.globalPadding;

            // 1. Instantiate ONLY the VRCPhysBoneColliders actually used by selected PhysBones
            if (guard.colliderSpecs != null)
            {
                for (int i = 0; i < guard.colliderSpecs.Count; i++)
                {
                    var spec = guard.colliderSpecs[i];
                    if (spec == null || !spec.enabled || spec.rootTransform == null) continue;
                    if (!referencedColliderIds.Contains(spec.id)) continue;

                    string safeName = string.IsNullOrWhiteSpace(spec.label) ? $"Collider_{i}" : spec.label.Trim();
                    var holder = new GameObject($"PPGuard_Col_{safeName}");

                    // If this collider belongs to a toggleable outfit, parent it under the outfit GameObject
                    // while keeping col.rootTransform pointing at the avatar bone!
                    // When the outfit is toggled OFF in VRChat (m_IsActive=false), VRCPhysBoneCollider.OnDisable
                    // automatically removes it from PhysBoneManager so only slim base body colliders remain.
                    Transform parentTf = spec.toggleHostObject != null
                        ? spec.toggleHostObject.transform
                        : spec.rootTransform;
                    holder.transform.SetParent(parentTf, false);
                    holder.transform.localPosition = Vector3.zero;
                    holder.transform.localRotation = Quaternion.identity;
                    holder.transform.localScale = Vector3.one;

                    var col = holder.AddComponent<VRCPhysBoneCollider>();
                    col.rootTransform = spec.rootTransform;
                    col.shapeType = spec.shapeType;
                    col.position = spec.position;
                    col.rotation = spec.rotation;
                    col.insideBounds = spec.insideBounds;

                    float effectiveR = Mathf.Max(0.002f, spec.radius + spec.padding + globalPad);
                    col.radius = effectiveR;
                    col.height = spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule
                        ? Mathf.Max(effectiveR * 2f, spec.height + (spec.padding + globalPad) * 2f)
                        : 0f;

                    col.UpdateShape();
                    if (!string.IsNullOrEmpty(spec.id) && !createdCollidersById.ContainsKey(spec.id))
                    {
                        createdCollidersById[spec.id] = col;
                    }
                }
            }

            // 2. Apply PhysBone rules (Collider assignment, Radius/Curve, Limit, Endpoint)
            if (guard.physBoneRules != null)
            {
                foreach (var rule in guard.physBoneRules)
                {
                    if (rule == null || !rule.enabled || rule.targetPhysBone == null) continue;
                    var pb = rule.targetPhysBone;

                    if (pb.colliders == null)
                    {
                        pb.colliders = new List<VRCPhysBoneColliderBase>();
                    }

                    if (!rule.keepExistingColliders)
                    {
                        pb.colliders.Clear();
                    }
                    else
                    {
                        pb.colliders.RemoveAll(c => c == null);
                    }

                    var seen = new HashSet<VRCPhysBoneColliderBase>(pb.colliders);

                    if (rule.assignedColliderIds != null)
                    {
                        foreach (var colId in rule.assignedColliderIds)
                        {
                            if (createdCollidersById.TryGetValue(colId, out var createdCol) && seen.Add(createdCol))
                            {
                                pb.colliders.Add(createdCol);
                            }
                        }
                    }

                    if (rule.extraSceneColliders != null)
                    {
                        foreach (var extra in rule.extraSceneColliders)
                        {
                            if (extra != null && seen.Add(extra))
                            {
                                pb.colliders.Add(extra);
                            }
                        }
                    }

                    if (pb.colliders.Count > 0 && pb.allowCollision == VRCPhysBoneBase.AdvancedBool.False)
                    {
                        pb.allowCollision = VRCPhysBoneBase.AdvancedBool.True;
                    }

                    if (rule.overrideRadius)
                    {
                        pb.radius = Mathf.Max(0.001f, rule.computedRadius);
                        if (rule.computedRadiusCurve != null && rule.computedRadiusCurve.length > 0)
                        {
                            pb.radiusCurve = new AnimationCurve(rule.computedRadiusCurve.keys);
                        }
                    }

                    // Limit (Angle / Hinge / Polar) is intentionally left untouched so original motion is preserved.

                    if (rule.autoFillEndpoint &&
                        pb.endpointPosition.sqrMagnitude < 1e-6f &&
                        rule.computedEndpoint.sqrMagnitude > 1e-6f)
                    {
                        pb.endpointPosition = rule.computedEndpoint;
                    }

                    pb.configHasUpdated = true;
                    pb.collidersHaveUpdated = true;
                }
            }
        }
    }
}
