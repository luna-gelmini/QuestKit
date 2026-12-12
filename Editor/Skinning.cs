using UnityEngine;

namespace QuestKit
{
    // SkinnedMeshRenderer.BakeMesh in edit mode can hand back the unskinned bind pose when the
    // renderer hasn't been skinned since a reload (seen on an armature scaled x100: the baked body
    // came out 1 cm tall). Bake checks a few vertices against the bones and skins on the CPU when
    // they disagree. Output space matches BakeMesh(mesh, true): the renderer's position and
    // rotation, no scale.
    public static class Skinning
    {
        public static void Bake(SkinnedMeshRenderer smr, Mesh dst)
        {
            smr.BakeMesh(dst, true);
            var src = smr.sharedMesh;
            if (src == null || !src.isReadable || src.bindposes.Length == 0 || dst.vertexCount != src.vertexCount) return;
            var bones = smr.bones;
            var bp = src.bindposes;
            var bw = src.boneWeights;
            if (bw.Length != src.vertexCount) return;
            var toLocal = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one).inverse;
            var skin = new Matrix4x4[bp.Length];
            for (int b = 0; b < bp.Length; b++)
                skin[b] = toLocal * (b < bones.Length && bones[b] != null ? bones[b].localToWorldMatrix * bp[b] : smr.transform.localToWorldMatrix);

            var v = src.vertices;
            ApplyShapes(smr, src, v);
            if (!Stale(dst.vertices, v, bw, skin, src.bounds.size.magnitude)) return;

            var n = src.normals;
            var outV = new Vector3[v.Length];
            var outN = n.Length == v.Length ? new Vector3[v.Length] : null;
            for (int i = 0; i < v.Length; i++)
            {
                var m = Blend(bw[i], skin);
                outV[i] = m.MultiplyPoint3x4(v[i]);
                if (outN != null) outN[i] = m.MultiplyVector(n[i]).normalized;
            }
            dst.vertices = outV;
            if (outN != null) dst.normals = outN;
            dst.RecalculateBounds();
        }

        static bool Stale(Vector3[] baked, Vector3[] v, BoneWeight[] bw, Matrix4x4[] skin, float size)
        {
            float tol = Mathf.Max(1e-5f, size * 0.01f);
            int step = Mathf.Max(1, v.Length / 16), bad = 0, checkedN = 0;
            for (int i = 0; i < v.Length; i += step)
            {
                checkedN++;
                if ((Blend(bw[i], skin).MultiplyPoint3x4(v[i]) - baked[i]).magnitude > tol * 10f) bad++;
            }
            return bad * 2 > checkedN;
        }

        static Matrix4x4 Blend(BoneWeight w, Matrix4x4[] skin)
        {
            var m = new Matrix4x4();
            Add(ref m, skin, w.boneIndex0, w.weight0);
            Add(ref m, skin, w.boneIndex1, w.weight1);
            Add(ref m, skin, w.boneIndex2, w.weight2);
            Add(ref m, skin, w.boneIndex3, w.weight3);
            return m;
        }

        static void Add(ref Matrix4x4 m, Matrix4x4[] skin, int b, float w)
        {
            if (w <= 0 || b < 0 || b >= skin.Length) return;
            for (int k = 0; k < 16; k++) m[k] += skin[b][k] * w;
        }

        static void ApplyShapes(SkinnedMeshRenderer smr, Mesh src, Vector3[] v)
        {
            Vector3[] d = null;
            for (int s = 0; s < src.blendShapeCount; s++)
            {
                float w = smr.GetBlendShapeWeight(s);
                if (Mathf.Abs(w) < 1e-4f) continue;
                int frames = src.GetBlendShapeFrameCount(s);
                if (frames == 0) continue;
                if (d == null) d = new Vector3[v.Length];
                // Linear between the frames around the weight; below the first frame, scale from zero.
                int f = 0;
                while (f < frames - 1 && src.GetBlendShapeFrameWeight(s, f) < w) f++;
                float fw = src.GetBlendShapeFrameWeight(s, f);
                if (f == 0 || fw <= w)
                {
                    src.GetBlendShapeFrameVertices(s, f, d, null, null);
                    float k = Mathf.Abs(fw) > 1e-6f ? w / fw : 0f;
                    for (int i = 0; i < v.Length; i++) v[i] += d[i] * k;
                }
                else
                {
                    float pw = src.GetBlendShapeFrameWeight(s, f - 1);
                    float t = (w - pw) / Mathf.Max(1e-6f, fw - pw);
                    src.GetBlendShapeFrameVertices(s, f - 1, d, null, null);
                    for (int i = 0; i < v.Length; i++) v[i] += d[i] * (1 - t);
                    src.GetBlendShapeFrameVertices(s, f, d, null, null);
                    for (int i = 0; i < v.Length; i++) v[i] += d[i] * t;
                }
            }
        }
    }
}
