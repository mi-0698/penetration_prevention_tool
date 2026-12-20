using VRC.Dynamics;

namespace PenetrationPrevention.Editor
{
    public static class GuardLabelsJa
    {
        public static string RegionName(BodyRegion region)
        {
            switch (region)
            {
                case BodyRegion.Head: return "頭";
                case BodyRegion.Neck: return "首";
                case BodyRegion.UpperChest: return "上胸";
                case BodyRegion.Chest: return "胸";
                case BodyRegion.Spine: return "胴（背骨）";
                case BodyRegion.Hips: return "腰";
                case BodyRegion.LeftUpperArm: return "左上腕";
                case BodyRegion.LeftLowerArm: return "左前腕";
                case BodyRegion.LeftHand: return "左手";
                case BodyRegion.RightUpperArm: return "右上腕";
                case BodyRegion.RightLowerArm: return "右前腕";
                case BodyRegion.RightHand: return "右手";
                case BodyRegion.LeftUpperLeg: return "左太もも";
                case BodyRegion.LeftLowerLeg: return "左すね";
                case BodyRegion.LeftFoot: return "左足";
                case BodyRegion.RightUpperLeg: return "右太もも";
                case BodyRegion.RightLowerLeg: return "右すね";
                case BodyRegion.RightFoot: return "右足";
                case BodyRegion.LeftBreast: return "左胸（バスト）";
                case BodyRegion.RightBreast: return "右胸（バスト）";
                default: return "カスタム";
            }
        }

        public static string CategoryName(PhysBoneCategory category)
        {
            switch (category)
            {
                case PhysBoneCategory.Hair: return "髪";
                case PhysBoneCategory.Skirt: return "スカート";
                case PhysBoneCategory.Sleeve: return "袖";
                case PhysBoneCategory.RibbonOrAccessory: return "リボン・小物";
                case PhysBoneCategory.TailOrEar: return "しっぽ・触手・耳";
                case PhysBoneCategory.Breast: return "胸";
                case PhysBoneCategory.CapeOrCoat: return "マント・上着";
                default: return "その他";
            }
        }

        public static string PoseName(TestPosePreset pose)
        {
            switch (pose)
            {
                case TestPosePreset.Rest: return "元姿勢";
                case TestPosePreset.Stand: return "立ち";
                case TestPosePreset.Sit: return "座り";
                case TestPosePreset.Crouch: return "しゃがみ";
                case TestPosePreset.LeanForward: return "前傾";
                case TestPosePreset.LeanBack: return "のけぞり";
                case TestPosePreset.ArmsUp: return "腕上げ";
                case TestPosePreset.Stride: return "歩行";
                default: return pose.ToString();
            }
        }

        public static string ShapeShortName(VRCPhysBoneColliderBase.ShapeType shape)
        {
            switch (shape)
            {
                case VRCPhysBoneColliderBase.ShapeType.Sphere: return "球";
                case VRCPhysBoneColliderBase.ShapeType.Capsule: return "カプセル";
                case VRCPhysBoneColliderBase.ShapeType.Plane: return "平面";
                default: return shape.ToString();
            }
        }

        public static string LimitName(VRCPhysBoneBase.LimitType limit)
        {
            switch (limit)
            {
                case VRCPhysBoneBase.LimitType.None: return "なし";
                case VRCPhysBoneBase.LimitType.Angle: return "円錐 (Angle)";
                case VRCPhysBoneBase.LimitType.Hinge: return "ヒンジ (Hinge)";
                case VRCPhysBoneBase.LimitType.Polar: return "極座標 (Polar)";
                default: return limit.ToString();
            }
        }
    }
}
