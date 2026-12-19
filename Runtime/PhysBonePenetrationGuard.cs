using System.Collections.Generic;
using nadena.dev.ndmf;
using UnityEngine;

namespace PenetrationPrevention
{
    [DisallowMultipleComponent]
    [AddComponentMenu("貫通防止ツール/PhysBone 貫通ガード (NDMF)")]
    public class PhysBonePenetrationGuard : MonoBehaviour, INDMFEditorOnly
    {
        public GuardTuningPreset activePreset = GuardTuningPreset.Natural;
        public GuardGlobalSettings settings = new GuardGlobalSettings();
        public List<ColliderFitSpec> colliderSpecs = new List<ColliderFitSpec>();
        public List<PhysBoneGuardRule> physBoneRules = new List<PhysBoneGuardRule>();

        [Header("SceneView 表示設定")]
        public bool showColliderGizmos = true;
        public bool showPhysBoneGizmos = true;
        public bool showLimitGizmos = false;
        public bool showOnlySelectedRuleColliders = false;
        public int selectedColliderIndex = -1;
        public int selectedRuleIndex = -1;

        public ColliderFitSpec FindColliderById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            for (int i = 0; i < colliderSpecs.Count; i++)
            {
                if (colliderSpecs[i] != null && colliderSpecs[i].id == id)
                {
                    return colliderSpecs[i];
                }
            }
            return null;
        }

        public Animator FindAvatarAnimator()
        {
            var anim = GetComponent<Animator>();
            if (anim != null && anim.isHuman) return anim;

            anim = GetComponentInParent<Animator>();
            if (anim != null && anim.isHuman) return anim;

            anim = GetComponentInChildren<Animator>(true);
            if (anim != null && anim.isHuman) return anim;

            return GetComponentInParent<Animator>() ?? GetComponentInChildren<Animator>(true);
        }

        public Transform GetAvatarRoot()
        {
            var anim = FindAvatarAnimator();
            return anim != null ? anim.transform : transform;
        }
    }
}
