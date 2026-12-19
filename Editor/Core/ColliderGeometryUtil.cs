using System;
using System.Collections.Generic;
using UnityEngine;
using VRC.Dynamics;

namespace PenetrationPrevention.Editor
{
    public struct WorldColliderShape
    {
        public string Id;
        public string Label;
        public Transform RootTransform;
        public VRCPhysBoneColliderBase.ShapeType ShapeType;
        public Vector3 Center;
        public Quaternion Rotation;
        public float Radius;
        public float Height;
        public bool InsideBounds;

        // Precomputed capsule endpoints (for Capsule) or center (for Sphere)
        public Vector3 P0;
        public Vector3 P1;
        public Vector3 Axis;

        public static WorldColliderShape FromSpec(ColliderFitSpec spec, float globalPadding = 0f)
        {
            var root = spec.rootTransform;
            float scale = GetUniformScale(root);
            float r = Mathf.Max(0.002f, (spec.radius + spec.padding + globalPadding) * scale);
            float h = spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule
                ? Mathf.Max(r * 2f, (spec.height + (spec.padding + globalPadding) * 2f) * scale)
                : 0f;

            Vector3 center = root != null ? root.TransformPoint(spec.position) : spec.position;
            Quaternion rot = root != null ? root.rotation * spec.rotation : spec.rotation;
            Vector3 axis = rot * Vector3.up;
            float halfCyl = spec.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule
                ? Mathf.Max(0f, h * 0.5f - r)
                : 0f;

            return new WorldColliderShape
            {
                Id = spec.id,
                Label = spec.label,
                RootTransform = root,
                ShapeType = spec.shapeType,
                Center = center,
                Rotation = rot,
                Radius = r,
                Height = h,
                InsideBounds = spec.insideBounds,
                Axis = axis,
                P0 = center - axis * halfCyl,
                P1 = center + axis * halfCyl
            };
        }

        public static WorldColliderShape FromVrcCollider(VRCPhysBoneColliderBase col)
        {
            var root = col.rootTransform != null ? col.rootTransform : col.transform;
            float scale = GetUniformScale(root);
            float r = Mathf.Max(0.001f, col.radius * scale);
            float h = col.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule
                ? Mathf.Max(r * 2f, col.height * scale)
                : 0f;
            Vector3 center = root.TransformPoint(col.position);
            Quaternion rot = root.rotation * col.rotation;
            Vector3 axis = rot * Vector3.up;
            float halfCyl = col.shapeType == VRCPhysBoneColliderBase.ShapeType.Capsule
                ? Mathf.Max(0f, h * 0.5f - r)
                : 0f;

            return new WorldColliderShape
            {
                Id = col.GetInstanceID().ToString(),
                Label = col.name,
                RootTransform = root,
                ShapeType = col.shapeType,
                Center = center,
                Rotation = rot,
                Radius = r,
                Height = h,
                InsideBounds = col.insideBounds,
                Axis = axis,
                P0 = center - axis * halfCyl,
                P1 = center + axis * halfCyl
            };
        }

        public static float GetUniformScale(Transform t)
        {
            if (t == null) return 1f;
            Vector3 s = t.lossyScale;
            float max = Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
            return max > 1e-5f ? max : 1f;
        }

        /// <summary>
        /// Signed distance from world point q to the collider surface.
        /// Positive = outside (safe), Negative = penetrating inside.
        /// </summary>
        public float SignedDistance(Vector3 q, out Vector3 pushOutNormal)
        {
            if (ShapeType == VRCPhysBoneColliderBase.ShapeType.Plane)
            {
                Vector3 n = Axis.sqrMagnitude > 1e-6f ? Axis.normalized : Vector3.up;
                float d = Vector3.Dot(q - Center, n);
                pushOutNormal = n;
                return d;
            }

            Vector3 closestAxis = ShapeType == VRCPhysBoneColliderBase.ShapeType.Capsule
                ? ColliderGeometryUtil.ClosestPointOnSegment(P0, P1, q)
                : Center;

            Vector3 delta = q - closestAxis;
            float dist = delta.magnitude;
            if (dist > 1e-6f)
            {
                pushOutNormal = delta / dist;
            }
            else
            {
                pushOutNormal = Vector3.up;
            }

            float sdf = dist - Radius;
            if (InsideBounds)
            {
                sdf = -sdf;
                pushOutNormal = -pushOutNormal;
            }

            return sdf;
        }

        /// <summary>
        /// Minimum signed distance from segment (a, b) with segmentRadius to this collider surface.
        /// </summary>
        public float SegmentSignedDistance(Vector3 a, Vector3 b, float segmentRadius, out Vector3 closestOnSeg, out Vector3 pushOutNormal)
        {
            if (ShapeType == VRCPhysBoneColliderBase.ShapeType.Plane)
            {
                float da = SignedDistance(a, out var na);
                float db = SignedDistance(b, out var nb);
                if (da <= db)
                {
                    closestOnSeg = a;
                    pushOutNormal = na;
                    return da - segmentRadius;
                }
                closestOnSeg = b;
                pushOutNormal = nb;
                return db - segmentRadius;
            }

            if (ShapeType == VRCPhysBoneColliderBase.ShapeType.Capsule)
            {
                ColliderGeometryUtil.ClosestPointsBetweenSegments(a, b, P0, P1, out closestOnSeg, out Vector3 closestOnCol);
                Vector3 delta = closestOnSeg - closestOnCol;
                float dist = delta.magnitude;
                pushOutNormal = dist > 1e-6f ? delta / dist : Vector3.up;
                float sdf = dist - Radius - segmentRadius;
                if (InsideBounds)
                {
                    sdf = Radius - dist - segmentRadius;
                    pushOutNormal = -pushOutNormal;
                }
                return sdf;
            }
            else
            {
                closestOnSeg = ColliderGeometryUtil.ClosestPointOnSegment(a, b, Center);
                Vector3 delta = closestOnSeg - Center;
                float dist = delta.magnitude;
                pushOutNormal = dist > 1e-6f ? delta / dist : Vector3.up;
                float sdf = dist - Radius - segmentRadius;
                if (InsideBounds)
                {
                    sdf = Radius - dist - segmentRadius;
                    pushOutNormal = -pushOutNormal;
                }
                return sdf;
            }
        }
    }

    public static class ColliderGeometryUtil
    {
        public static Vector3 ClosestPointOnSegment(Vector3 a, Vector3 b, Vector3 p)
        {
            Vector3 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq < 1e-10f) return a;
            float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / lenSq);
            return a + ab * t;
        }

        public static void ClosestPointsBetweenSegments(
            Vector3 p1, Vector3 q1,
            Vector3 p2, Vector3 q2,
            out Vector3 c1, out Vector3 c2)
        {
            Vector3 d1 = q1 - p1;
            Vector3 d2 = q2 - p2;
            Vector3 r = p1 - p2;
            float a = Vector3.Dot(d1, d1);
            float e = Vector3.Dot(d2, d2);
            float f = Vector3.Dot(d2, r);

            float s, t;
            if (a <= 1e-10f && e <= 1e-10f)
            {
                c1 = p1;
                c2 = p2;
                return;
            }
            if (a <= 1e-10f)
            {
                s = 0f;
                t = Mathf.Clamp01(f / e);
            }
            else
            {
                float c = Vector3.Dot(d1, r);
                if (e <= 1e-10f)
                {
                    t = 0f;
                    s = Mathf.Clamp01(-c / a);
                }
                else
                {
                    float b = Vector3.Dot(d1, d2);
                    float denom = a * e - b * b;
                    if (denom > 1e-10f)
                    {
                        s = Mathf.Clamp01((b * f - c * e) / denom);
                    }
                    else
                    {
                        s = 0f;
                    }
                    t = (b * s + f) / e;
                    if (t < 0f)
                    {
                        t = 0f;
                        s = Mathf.Clamp01(-c / a);
                    }
                    else if (t > 1f)
                    {
                        t = 1f;
                        s = Mathf.Clamp01((b - c) / a);
                    }
                }
            }

            c1 = p1 + d1 * s;
            c2 = p2 + d2 * t;
        }

        public static float Quantile(List<float> values, float q)
        {
            if (values == null || values.Count == 0) return 0f;
            values.Sort();
            float idx = Mathf.Clamp01(q) * (values.Count - 1);
            int lo = Mathf.FloorToInt(idx);
            int hi = Mathf.Min(values.Count - 1, lo + 1);
            float frac = idx - lo;
            return Mathf.Lerp(values[lo], values[hi], frac);
        }

        /// <summary>
        /// Computes the dominant eigenvector (principal axis) of a 3D point cloud via power iteration on the covariance matrix.
        /// </summary>
        public static Vector3 ComputePrincipalAxis(IReadOnlyList<Vector3> points, Vector3 centroid, Vector3 fallbackAxis)
        {
            if (points == null || points.Count < 3) return fallbackAxis.normalized;

            double cxx = 0, cxy = 0, cxz = 0, cyy = 0, cyz = 0, czz = 0;
            for (int i = 0; i < points.Count; i++)
            {
                Vector3 d = points[i] - centroid;
                cxx += d.x * d.x;
                cxy += d.x * d.y;
                cxz += d.x * d.z;
                cyy += d.y * d.y;
                cyz += d.y * d.z;
                czz += d.z * d.z;
            }

            Vector3 v = fallbackAxis.sqrMagnitude > 1e-6f ? fallbackAxis.normalized : Vector3.up;
            for (int iter = 0; iter < 20; iter++)
            {
                Vector3 next = new Vector3(
                    (float)(cxx * v.x + cxy * v.y + cxz * v.z),
                    (float)(cxy * v.x + cyy * v.y + cyz * v.z),
                    (float)(cxz * v.x + cyz * v.y + czz * v.z)
                );
                float mag = next.magnitude;
                if (mag < 1e-8f) break;
                v = next / mag;
            }

            if (Vector3.Dot(v, fallbackAxis) < 0f) v = -v;
            return v.sqrMagnitude > 1e-6f ? v.normalized : fallbackAxis.normalized;
        }

        /// <summary>
        /// Bakes world-space vertices of a SkinnedMeshRenderer accurately regardless of lossyScale.
        /// </summary>
        public static Vector3[] BakeWorldVertices(SkinnedMeshRenderer smr, Mesh reusableTempMesh)
        {
            if (smr == null || smr.sharedMesh == null) return Array.Empty<Vector3>();

            // BakeMesh(mesh, true) bakes vertices in renderer's rotated space WITH lossyScale already applied.
            smr.BakeMesh(reusableTempMesh, true);
            var localVerts = reusableTempMesh.vertices;
            var worldVerts = new Vector3[localVerts.Length];

            Transform t = smr.transform;
            Vector3 pos = t.position;
            Quaternion rot = t.rotation;

            for (int i = 0; i < localVerts.Length; i++)
            {
                worldVerts[i] = pos + rot * localVerts[i];
            }

            return worldVerts;
        }
    }
}
