using System;
using System.Collections.Generic;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace PenetrationPrevention
{
    public enum BodyRegion
    {
        Head,
        Neck,
        UpperChest,
        Chest,
        Spine,
        Hips,
        LeftUpperArm,
        LeftLowerArm,
        LeftHand,
        RightUpperArm,
        RightLowerArm,
        RightHand,
        LeftUpperLeg,
        LeftLowerLeg,
        LeftFoot,
        RightUpperLeg,
        RightLowerLeg,
        RightFoot,
        LeftBreast,
        RightBreast,
        Custom
    }

    public enum PhysBoneCategory
    {
        Unknown,
        Hair,
        Skirt,
        Sleeve,
        RibbonOrAccessory,
        TailOrEar,
        Breast,
        CapeOrCoat
    }

    public enum TestPosePreset
    {
        Rest,
        Stand,
        Sit,
        Crouch,
        LeanForward,
        LeanBack,
        ArmsUp,
        Stride
    }

    public enum GuardTuningPreset
    {
        Natural,
        Balanced,
        Strict
    }

    [Serializable]
    public class ColliderFitSpec
    {
        public string id = Guid.NewGuid().ToString("N");
        public bool enabled = true;
        public string label = "コライダー";
        public BodyRegion region = BodyRegion.Custom;
        public Transform rootTransform;
        [Tooltip("衣装連動コライダーの場合、このオブジェクトの Active 状態（服の着脱）に連動してコライダーが自動 ON/OFF されます。null なら素体用（常時 ON）。")]
        public GameObject toggleHostObject;
        public VRCPhysBoneColliderBase.ShapeType shapeType = VRCPhysBoneColliderBase.ShapeType.Capsule;
        public Vector3 position = Vector3.zero;
        public Quaternion rotation = Quaternion.identity;
        public float radius = 0.06f;
        public float height = 0.2f;
        public bool insideBounds = false;
        public float padding = 0.0f;
        public bool manualOverride = false;
        public int fittedVertexCount = 0;

        public ColliderFitSpec Clone()
        {
            return new ColliderFitSpec
            {
                id = Guid.NewGuid().ToString("N"),
                enabled = enabled,
                label = label,
                region = region,
                rootTransform = rootTransform,
                toggleHostObject = toggleHostObject,
                shapeType = shapeType,
                position = position,
                rotation = rotation,
                radius = radius,
                height = height,
                insideBounds = insideBounds,
                padding = padding,
                manualOverride = manualOverride,
                fittedVertexCount = fittedVertexCount
            };
        }

        public float EffectiveRadius => Mathf.Max(0.002f, radius + padding);

        public float EffectiveHeight => shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule
            ? Mathf.Max(EffectiveRadius * 2f, height + padding * 2f)
            : 0f;
    }

    [Serializable]
    public class PhysBoneGuardRule
    {
        public VRCPhysBone targetPhysBone;
        public bool enabled = true;
        public PhysBoneCategory detectedCategory = PhysBoneCategory.Unknown;

        [Header("コライダー紐づけ")]
        public bool autoAssignColliders = true;
        public bool keepExistingColliders = true;
        public List<string> assignedColliderIds = new List<string>();
        public List<VRCPhysBoneColliderBase> extraSceneColliders = new List<VRCPhysBoneColliderBase>();

        [Header("衝突半径 (Radius) 自動算出")]
        public bool overrideRadius = true;
        public float computedRadius = 0.010f;
        public AnimationCurve computedRadiusCurve = new AnimationCurve(
            new Keyframe(0f, 0f),
            new Keyframe(0.25f, 0.45f),
            new Keyframe(0.65f, 1f),
            new Keyframe(1f, 0.9f));
        public float radiusMultiplier = 1.0f;
        public float radiusPadding = 0.0f;

        [Header("角度制限 (Limit) 自動算出")]
        public bool overrideLimit = false;
        public bool onlyApplyLimitIfUnset = true;
        public VRCPhysBoneBase.LimitType limitType = VRCPhysBoneBase.LimitType.None;
        public float maxAngleX = 45f;
        public float maxAngleZ = 45f;
        public Vector3 limitRotation = Vector3.zero;

        [Header("先端位置 (Endpoint)")]
        public bool autoFillEndpoint = true;
        public Vector3 computedEndpoint = Vector3.zero;

        [Header("診断情報")]
        public int chainBoneCount = 0;
        public bool hasRestPoseOverlapWarning = false;
        public string overlapWarningDetail = "";
    }

    [Serializable]
    public class GuardGlobalSettings
    {
        [Tooltip("素体コライダーと衣装コライダーを自動で分離し、衣装コライダーを服の GameObject に連動配置します。VRChat で服を脱ぐとその服用のコライダーも自動で消えます。")]
        public bool separateOutfitColliders = true;

        [Tooltip("衣装が素体よりこの厚み（メートル）以上大きい部位だけ衣装連動コライダーを作ります（タイトな服の無駄な重複生成を防ぎます）。")]
        [Range(0.002f, 0.03f)]
        public float outfitThicknessThreshold = 0.006f;

        [Tooltip("シーン上で現在非表示になっている着脱衣装（FX Animator で切り替えられる服）にも衣装連動コライダーを事前生成します。")]
        public bool includeInactiveToggleOutfits = false;

        [Tooltip("PhysBone の付け根（生え際・ウエスト等）にコライダーが重ならないよう、付け根ボーンの紐づけ回避と隣接コライダー端の自動調整を行います。")]
        public bool avoidPhysBoneRoots = true;

        [Tooltip("PhysBone の付け根からコライダーを離す安全距離（メートル）。")]
        [Range(0.0f, 0.04f)]
        public float rootAvoidanceMargin = 0.010f;

        [Tooltip("設定を変更した際に、自動でコライダー再フィット・PhysBone 再解析を実行します（毎回ボタンを押す必要がなくなります）。")]
        public bool autoUpdateOnEdit = true;

        [Tooltip("肘・膝・肩・股関節・背骨のつなぎ目を球関節のように重ねて隙間を埋める割合（0.0〜0.40）。曲げた時の関節貫通を防ぎます。")]
        [Range(0.0f, 0.40f)]
        public float jointBridgeOverlap = 0.18f;

        [Tooltip("胸や腰など横長の楕円部位を、前後厚みに合わせた左右2本のスリムカプセルでフィットします（前後の見えない壁をなくし、髪やスカートの暴れを劇的に減らします）。")]
        public bool useEllipticalDualCapsules = true;

        [Tooltip("自動フィットした全コライダーに追加する余白（メートル）。0 または少しマイナス（-0.002）にすると元の揺れを邪魔しにくくなります。")]
        [Range(-0.02f, 0.03f)]
        public float globalPadding = 0.0f;

        [Tooltip("メッシュ頂点にフィットさせる際の半径パーセンタイル。0.82〜0.86 で素体・衣装表面にちょうど収まり、過剰干渉を防ぎます。")]
        [Range(0.70f, 0.98f)]
        public float fitQuantile = 0.84f;

        [Tooltip("そのボーンのコライダー計算に含める最小スキニングウェイト。")]
        [Range(0.15f, 0.85f)]
        public float minBoneWeight = 0.45f;

        [Tooltip("素体・衣装コライダーの計算時に、PhysBone で揺れる頂点を除外します。")]
        public bool excludePhysBoneVertices = true;

        [Tooltip("Humanoid 以外の胸ボーン（Breast_L/R 等）を自動検出し、球コライダーをフィットします。")]
        public bool detectBreastBones = true;

        [Tooltip("首・手・足のコライダーも生成します（通常は負荷と干渉を減らすためオフ推奨）。")]
        public bool includeExtremities = false;

        [Tooltip("PhysBone の可動範囲からこの距離（メートル）以内にあるコライダーだけを自動紐づけします。")]
        [Range(0.0f, 0.25f)]
        public float proximityMargin = 0.035f;

        [Tooltip("1つの PhysBone に自動紐づけするコライダーの最大数（3〜4 に抑えるとコライダー間の挟み撃ち振動を防げます）。")]
        [Range(0, 16)]
        public int maxCollidersPerPhysBone = 4;

        [Tooltip("通常姿勢の時点で PhysBone の根元〜手前ボーンがコライダー内側に入っている場合、暴れ防止のため自動紐づけをスキップします。")]
        public bool preventRestPoseInsideOverlap = true;

        [Tooltip("PhysBone の根元（t=0）の衝突半径を 0 にして先端へ向かって滑らかに立ち上げます（生え際のブルブル振動や浮きを防ぎます）。")]
        public bool rootRadiusTaper = true;

        [Tooltip("通常姿勢でコライダーと干渉しないように、PhysBone の自動半径を静止時の隙間以下に自動制限します（ボーンとメッシュが離れている場合はオフ推奨）。")]
        public bool clampRadiusToRestClearance = false;

        [Tooltip("ボーンにウェイトが乗っているメッシュ頂点のうち、何割までを Radius の範囲内に収めるか（0.95 で外れ値を除いたメッシュ全体を包含します）。")]
        [Range(0.75f, 1.0f)]
        public float meshRadiusCoverageQuantile = 0.95f;

        [Tooltip("算出したメッシュ包含半径に対する倍率（1.0 でボーンから離れたメッシュ表面までそのまま半径範囲内に収めます）。")]
        [Range(0.20f, 1.50f)]
        public float radiusThicknessRatio = 1.0f;

        [Tooltip("NDMF ビルド時（Modular Avatar による衣装統合後）に、手動ロック以外のコライダーを自動で再フィットします。")]
        public bool autoRefitOnBuild = true;

        [Tooltip("自動算出する PhysBone の最小・最大半径（メートル）。ボーンとメッシュが離れている衣装にも対応できるよう広めに設定しています。")]
        public float minPhysBoneRadius = 0.004f;
        public float maxPhysBoneRadius = 0.20f;

        [Tooltip("角度制限（Limit）自動算出時に、最寄りコライダー表面から確保する安全角度（度）。")]
        [Range(0f, 25f)]
        public float limitSafetyMarginDeg = 5f;

        [Tooltip("障害物（素体・衣装）として明示指定するレンダラー。空のままにすると素体・衣装を自動検出します。")]
        public List<Renderer> obstacleRenderers = new List<Renderer>();

        [Tooltip("コライダー自動フィットの計算から除外したいレンダラー（髪、エフェクト、小物など）。")]
        public List<Renderer> excludedObstacleRenderers = new List<Renderer>();

        public void ApplyPreset(GuardTuningPreset preset)
        {
            switch (preset)
            {
                case GuardTuningPreset.Natural:
                    avoidPhysBoneRoots = true;
                    rootAvoidanceMargin = 0.012f;
                    useEllipticalDualCapsules = true;
                    jointBridgeOverlap = 0.18f;
                    globalPadding = -0.001f;
                    fitQuantile = 0.83f;
                    proximityMargin = 0.030f;
                    maxCollidersPerPhysBone = 4;
                    preventRestPoseInsideOverlap = true;
                    rootRadiusTaper = true;
                    clampRadiusToRestClearance = false;
                    meshRadiusCoverageQuantile = 0.95f;
                    radiusThicknessRatio = 0.95f;
                    minPhysBoneRadius = 0.004f;
                    maxPhysBoneRadius = 0.20f;
                    break;

                case GuardTuningPreset.Balanced:
                    avoidPhysBoneRoots = true;
                    rootAvoidanceMargin = 0.010f;
                    useEllipticalDualCapsules = true;
                    jointBridgeOverlap = 0.22f;
                    globalPadding = 0.001f;
                    fitQuantile = 0.87f;
                    proximityMargin = 0.045f;
                    maxCollidersPerPhysBone = 5;
                    preventRestPoseInsideOverlap = true;
                    rootRadiusTaper = true;
                    clampRadiusToRestClearance = false;
                    meshRadiusCoverageQuantile = 0.96f;
                    radiusThicknessRatio = 1.00f;
                    minPhysBoneRadius = 0.005f;
                    maxPhysBoneRadius = 0.20f;
                    break;

                case GuardTuningPreset.Strict:
                    avoidPhysBoneRoots = true;
                    rootAvoidanceMargin = 0.008f;
                    useEllipticalDualCapsules = true;
                    jointBridgeOverlap = 0.28f;
                    globalPadding = 0.004f;
                    fitQuantile = 0.92f;
                    proximityMargin = 0.065f;
                    maxCollidersPerPhysBone = 6;
                    preventRestPoseInsideOverlap = true;
                    rootRadiusTaper = true;
                    clampRadiusToRestClearance = false;
                    meshRadiusCoverageQuantile = 0.98f;
                    radiusThicknessRatio = 1.08f;
                    minPhysBoneRadius = 0.006f;
                    maxPhysBoneRadius = 0.25f;
                    break;
            }
        }
    }
}
