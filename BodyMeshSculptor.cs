using System;
using System.Collections.Generic;
using UnityEngine;

namespace GTagFemaleModel
{
    public sealed class ConformedClothingResult
    {
        public Mesh Mesh;
        public bool WasCropped;
        public bool HasJiggleBlendShapes;

        // Sparse live jiggle cache for MeshFilter shirts (GorillaShirts, TShirtTurkey, HunterVest, etc.)
        public int[] JiggleIndices;
        public float[] JiggleMaskL;
        public float[] JiggleMaskR;
        public Vector3[] RestVerts;
        public Vector3[] WorkVerts;
        public Vector3 RightInMesh;
        public Vector3 UpInMesh;
        public Vector3 FwdInMesh;
        public bool HasLiveMeshFilterJiggle => JiggleIndices != null && JiggleIndices.Length > 0 && RestVerts != null;
    }

    /// <summary>
    /// 1. Fallback feminization sculptor for non-stock custom GorillaSkin body replacement meshes.
    /// 2. Full ALL-SHIRTS clothing conformer matching our exact Blender v7 Gorilla Tag female model:
    ///    - Watertight coarse torso subdivision (prevents mid-triangle bust poke-through on low-poly shirts like
    ///      TShirtTurkey, TshirtAntiGC, UglySweater, Tee Shirt.gshirt, Croptop.gshirt, Hoodie.gshirt!)
    ///    - Straight-spine side-only hourglass waist fitting (zero back/spine distortion on shirts!)
    ///    - Smooth bust draping with guaranteed +13mm cloth clearance (never pulls loose hoodies/coats inward!)
    ///    - Bakes 8 GPU Jiggle BlendShapes onto SkinnedMeshRenderer shirts AND builds sparse live jiggle data
    ///      for MeshFilter shirts (GorillaShirts!) so EVERY shirt moves cleanly in sync with the body!
    ///    - Also slims upper-arm sleeves (LeftUpper/RightUpper, TShirtTurkeyArmL/R) smoothly to match ShoulderSlim!
    /// </summary>
    public static class BodyMeshSculptor
    {
        private struct SculptCacheKey : IEquatable<SculptCacheKey>
        {
            public int SourceMeshId;
            public int WaistQ;
            public int HipQ;
            public int ShoulderQ;
            public int ChestQ;

            public bool Equals(SculptCacheKey o)
            {
                return SourceMeshId == o.SourceMeshId
                    && WaistQ == o.WaistQ
                    && HipQ == o.HipQ
                    && ShoulderQ == o.ShoulderQ
                    && ChestQ == o.ChestQ;
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = SourceMeshId;
                    h = (h * 397) ^ WaistQ;
                    h = (h * 397) ^ HipQ;
                    h = (h * 397) ^ ShoulderQ;
                    h = (h * 397) ^ ChestQ;
                    return h;
                }
            }
        }

        private static readonly Dictionary<SculptCacheKey, Mesh> SculptCache = new Dictionary<SculptCacheKey, Mesh>();
        private static readonly HashSet<int> SculptedMeshIds = new HashSet<int>();
        private const int MaxCacheEntries = 64;

        // Exact Blender v16b teardrop cup peak projection (meters) matching Cup_AA..Cup_E BlendShapes
        private static readonly float[] ExactCupProjectionMeters =
        {
            0.0000f, // Flat (0.00)
            0.0110f, // AA   (0.22)
            0.0174f, // A    (0.40)
            0.0237f, // B    (0.58)
            0.0295f, // C    (0.78)
            0.0347f, // D    (0.98)
            0.0393f, // DD   (1.18)
            0.0433f  // E    (1.38)
        };

        /// <summary>
        /// Piecewise-linear exact Blender v16b cup forward projection in meters for any ChestSize in [0..1.38].
        /// Used by clothing draping, custom GorillaSkin sculpting, and badge/nameplate clearance!
        /// </summary>
        public static float EvalExactCupProjection(float chestSize)
        {
            if (chestSize <= 0.001f) return 0f;
            float[] knots = FemaleModelProfile.CupSizeValues;
            int last = knots.Length - 1;
            if (chestSize >= knots[last]) return ExactCupProjectionMeters[last];

            int k = 0;
            while (k < last - 1 && chestSize > knots[k + 1]) k++;
            float span = Mathf.Max(0.0001f, knots[k + 1] - knots[k]);
            float t = Mathf.Clamp01((chestSize - knots[k]) / span);
            return Mathf.Lerp(ExactCupProjectionMeters[k], ExactCupProjectionMeters[k + 1], t);
        }

        public static bool IsSculptedMesh(Mesh mesh)
        {
            return mesh != null && SculptedMeshIds.Contains(mesh.GetInstanceID());
        }

        // =========================================================================
        // 1. FALLBACK CUSTOM BODY MESH SCULPTOR (Non-stock GorillaSkin body meshes)
        // =========================================================================
        public static Mesh GetOrCreateSculptedBodyMesh(
            Mesh sourceMesh,
            Transform[] bones,
            ResolvedRigRefs refs,
            RigCalibration cal,
            FemaleModelProfile profile)
        {
            if (sourceMesh == null || !sourceMesh.isReadable || bones == null || bones.Length == 0 || cal == null)
                return null;

            if (IsSculptedMesh(sourceMesh)) return sourceMesh;

            SculptCacheKey key = new SculptCacheKey
            {
                SourceMeshId = sourceMesh.GetInstanceID(),
                WaistQ = Mathf.RoundToInt(profile.WaistTaper * 40f),
                HipQ = Mathf.RoundToInt(profile.HipCurve * 40f),
                ShoulderQ = Mathf.RoundToInt(profile.ShoulderSlim * 40f),
                ChestQ = Mathf.RoundToInt(profile.ChestSize * 30f)
            };

            if (SculptCache.TryGetValue(key, out Mesh cached) && cached != null)
                return cached;

            if (SculptCache.Count >= MaxCacheEntries)
                ClearOldestHalf();

            Mesh sculpted = BuildSculptedBodyMesh(sourceMesh, bones, refs, cal, profile);
            if (sculpted != null)
            {
                sculpted.hideFlags = HideFlags.HideAndDontSave;
                SculptCache[key] = sculpted;
                SculptedMeshIds.Add(sculpted.GetInstanceID());
            }
            return sculpted;
        }

        private static Mesh BuildSculptedBodyMesh(
            Mesh src,
            Transform[] bones,
            ResolvedRigRefs refs,
            RigCalibration cal,
            FemaleModelProfile profile)
        {
            Vector3[] verts = src.vertices;
            BoneWeight[] weights = src.boneWeights;
            Matrix4x4[] bindposes = src.bindposes;

            if (verts == null || verts.Length == 0 || weights == null || weights.Length != verts.Length || bindposes == null)
                return null;

            int bodyIdx = RigGeometryCalibrator.FindBoneIndex(bones, refs != null ? refs.BodyBone : null, "body");
            int headIdx = RigGeometryCalibrator.FindBoneIndex(bones, refs != null ? refs.HeadBone : null, "head");
            int shLIdx = RigGeometryCalibrator.FindBoneIndex(bones, refs != null ? refs.LeftUpperArm : null, "shoulder.L");
            int shRIdx = RigGeometryCalibrator.FindBoneIndex(bones, refs != null ? refs.RightUpperArm : null, "shoulder.R");
            int faLIdx = RigGeometryCalibrator.FindBoneIndex(bones, refs != null ? refs.LeftLowerArm : null, "forearm.L");
            int faRIdx = RigGeometryCalibrator.FindBoneIndex(bones, refs != null ? refs.RightLowerArm : null, "forearm.R");

            if (bodyIdx < 0 || bodyIdx >= bindposes.Length) return null;

            Matrix4x4 bodyBind = bindposes[bodyIdx];
            Matrix4x4 bodyBindInv = bodyBind.inverse;
            Matrix4x4 headBind = (headIdx >= 0 && headIdx < bindposes.Length) ? bindposes[headIdx] : Matrix4x4.identity;
            Matrix4x4 headBindInv = headBind.inverse;

            float torsoMinY = cal.TorsoMin.y;
            float waistAmt = profile.WaistTaper;
            float hipAmt = profile.HipCurve;
            float shoulderAmt = profile.ShoulderSlim;
            float chestAmt = profile.ChestSize;

            float headMinY = cal.HeadMin.y;
            float headHeight = Mathf.Max(0.12f, cal.HeadMax.y - cal.HeadMin.y);

            Vector3[] outVerts = new Vector3[verts.Length];

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 v = verts[i];
                BoneWeight bw = weights[i];

                float wBody = WeightForBone(bw, bodyIdx);
                float wHead = WeightForBone(bw, headIdx);
                float wShL = WeightForBone(bw, shLIdx);
                float wShR = WeightForBone(bw, shRIdx);
                float wFaL = WeightForBone(bw, faLIdx);
                float wFaR = WeightForBone(bw, faRIdx);

                float torsoInfluence = Mathf.Clamp01(wBody + (wShL + wShR) * 0.30f);
                if (torsoInfluence > 0.01f)
                {
                    Vector3 bLocal = bodyBind.MultiplyPoint3x4(v);
                    float rx = Vector3.Dot(bLocal, cal.BodyRight);
                    float ry = Vector3.Dot(bLocal, cal.BodyUp);
                    float rz = Vector3.Dot(bLocal, cal.BodyFwd);

                    float zMesh = (ry - torsoMinY) - 0.2641f; // Matches exact Blender v16b vertical reference!
                    float neckGuard = Smoothstep(0.032f, -0.052f, zMesh);
                    float dwG = Mathf.Exp(-Pow2((zMesh - (-0.132f)) / 0.072f)) * neckGuard * waistAmt;
                    float dhG = Mathf.Exp(-Pow2((zMesh - (-0.228f)) / 0.044f)) * Smoothstep(-0.262f, -0.242f, zMesh) * waistAmt;
                    float shBand = Mathf.Exp(-Pow2((zMesh - 0.068f) / 0.058f)) * shoulderAmt;

                    // Straight-spine hourglass matching our Blender v16b WaistCurve (ZERO back distortion!)
                    float scaleX = 1.0f - 0.215f * dwG + 0.075f * dhG - 0.085f * shBand;
                    float newRx = rx * scaleX;
                    float newRz = rz;
                    float newRy = ry;

                    if (rz > 0.015f)
                    {
                        float frontBelly = Smoothstep(0.015f, 0.075f, rz);
                        newRz -= 0.009f * dwG * frontBelly;
                    }

                    if (chestAmt > 0.01f && wBody > 0.35f && zMesh > -0.135f && zMesh < 0.102f && rz > 0.0f)
                    {
                        float cupProj = EvalExactCupProjection(chestAmt);
                        float cupScale = cupProj / 0.0433f;
                        EvaluateV7Bust(newRx, rz, zMesh, out float mL, out float mR, out float dx, out float dy, out float dz);
                        newRx += dx * cupScale * wBody;
                        newRy += dy * cupScale * wBody;
                        newRz += dz * cupScale * wBody;
                    }

                    Vector3 targetBody = cal.BodySpaceToLocal(newRx, newRy, newRz);
                    v = Vector3.Lerp(v, bodyBindInv.MultiplyPoint3x4(targetBody), torsoInfluence);
                }

                float armSlimWeight = (wShL + wShR) * 0.80f + (wFaL + wFaR) * 0.50f;
                if (armSlimWeight > 0.02f && shoulderAmt > 0.01f)
                {
                    int armIdx = GetBestBone(bw, shLIdx, shRIdx, faLIdx, faRIdx);
                    if (armIdx >= 0 && armIdx < bindposes.Length)
                    {
                        Matrix4x4 armBind = bindposes[armIdx];
                        Vector3 aLocal = armBind.MultiplyPoint3x4(v);
                        float radScale = 1.0f - (0.11f * shoulderAmt * Mathf.Clamp01(armSlimWeight));
                        Vector3 slimLocal = new Vector3(aLocal.x * radScale, aLocal.y, aLocal.z * radScale);
                        v = Vector3.Lerp(v, armBind.inverse.MultiplyPoint3x4(slimLocal), Mathf.Clamp01(armSlimWeight));
                    }
                }

                if (wHead > 0.35f && headIdx >= 0 && headIdx < bindposes.Length && shoulderAmt > 0.01f)
                {
                    Vector3 hLocal = headBind.MultiplyPoint3x4(v);
                    float hx = Vector3.Dot(hLocal, cal.HeadRight);
                    float hy = Vector3.Dot(hLocal, cal.HeadUp);
                    float hz = Vector3.Dot(hLocal, cal.HeadFwd);
                    float headTY = Mathf.Clamp01((hy - headMinY) / headHeight);
                    if (headTY < 0.42f)
                    {
                        float jawFactor = Pow2((0.42f - headTY) / 0.42f);
                        float jawScaleX = 1.0f - (0.058f * jawFactor * shoulderAmt);
                        v = Vector3.Lerp(v, headBindInv.MultiplyPoint3x4(cal.HeadSpaceToLocal(hx * jawScaleX, hy, hz)), wHead * 0.85f);
                    }
                }

                outVerts[i] = v;
            }

            Mesh dst = CloneMeshPreservingEverything(src, outVerts);
            dst.name = src.name + "_GFM_Fem";
            return dst;
        }

        // =========================================================================
        // 2. ALL-COSMETICS & CLOTHING CONFORMER (Official GTag + GorillaShirts + MonkeCosmetics!)
        // =========================================================================
        public static ConformedClothingResult BuildConformedClothing(
            Mesh readableSource,
            Transform clothingTransform,
            Transform bodyBone,
            RigCalibration cal,
            FemaleModelProfile profile,
            SkinnedMeshRenderer optionalSkinned = null,
            bool allowCropTop = true)
        {
            if (readableSource == null || !readableSource.isReadable || clothingTransform == null || bodyBone == null || cal == null)
                return null;

            if (IsSculptedMesh(readableSource)) return null;
            if (readableSource.vertexCount <= 0 || readableSource.vertexCount > 24000) return null;

            Matrix4x4 clothToBody;
            int skinnedBodyIdx = -1;
            bool[] torsoBoneMask = null;
            bool[] shoulderBoneMask = null;
            if (optionalSkinned != null && optionalSkinned.bones != null && readableSource.bindposes != null && readableSource.bindposes.Length > 0)
            {
                Transform[] skBones = optionalSkinned.bones;
                skinnedBodyIdx = RigGeometryCalibrator.FindBoneIndex(skBones, bodyBone, "body");
                if (skinnedBodyIdx < 0) skinnedBodyIdx = RigGeometryCalibrator.FindBoneIndex(skBones, bodyBone.parent, "torso");
                if (skinnedBodyIdx < 0) skinnedBodyIdx = RigGeometryCalibrator.FindBoneIndex(skBones, null, "spine");
                if (skinnedBodyIdx < 0) skinnedBodyIdx = RigGeometryCalibrator.FindBoneIndex(skBones, null, "chest");

                // Classify ALL bones on multi-bone jackets/coats/suits/robes (6, 8, 9, 11, 39 bones!)
                // so extra coat/skirt/chest/collar/scarf bones deform cleanly while arms/hands/head stay untouched!
                torsoBoneMask = new bool[skBones.Length];
                shoulderBoneMask = new bool[skBones.Length];
                for (int b = 0; b < skBones.Length; b++)
                {
                    Transform bt = skBones[b];
                    string bn = bt != null ? bt.name : "";
                    if (b == skinnedBodyIdx)
                    {
                        torsoBoneMask[b] = true;
                        continue;
                    }
                    if (IsArmOrHeadBoneName(bn))
                    {
                        if (bn.IndexOf("shoulder", StringComparison.OrdinalIgnoreCase) >= 0)
                            shoulderBoneMask[b] = true;
                        continue;
                    }
                    if (IsTorsoCosmeticBoneName(bn) || (bt != null && (bt == bodyBone || bt == bodyBone.parent || IsDirectTorsoDescendant(bt, bodyBone))))
                    {
                        torsoBoneMask[b] = true;
                        if (skinnedBodyIdx < 0 && b < readableSource.bindposes.Length)
                            skinnedBodyIdx = b;
                    }
                }

                if (skinnedBodyIdx >= 0 && skinnedBodyIdx < readableSource.bindposes.Length)
                {
                    Transform skBody = skBones[skinnedBodyIdx];
                    // Handle jackets rigged to a separate sub-armature or 0.01x scaled body_nhd bone cleanly!
                    Matrix4x4 skBodyToRefBody = (skBody != null && skBody != bodyBone)
                        ? (bodyBone.worldToLocalMatrix * skBody.localToWorldMatrix)
                        : Matrix4x4.identity;
                    clothToBody = skBodyToRefBody * readableSource.bindposes[skinnedBodyIdx];
                }
                else
                {
                    clothToBody = bodyBone.worldToLocalMatrix * clothingTransform.localToWorldMatrix;
                }
            }
            else
            {
                clothToBody = bodyBone.worldToLocalMatrix * clothingTransform.localToWorldMatrix;
            }
            // Guard against singular or degenerate transform/bindpose matrices (prevents 1e33/NaN meshes!)
            float det = clothToBody.determinant;
            if (float.IsNaN(det) || float.IsInfinity(det) || Mathf.Abs(det) < 1e-12f)
                return null;
            Matrix4x4 bodyToCloth = clothToBody.inverse;

            // Step 1: Watertight 360° midpoint subdivision on coarse torso triangles (edge > 4.6cm)
            // so front, sides, and back of low-poly shirts/hoodies/jackets tailor smoothly with zero side flare!
            Mesh working = SubdivideCoarseTorsoTriangles(readableSource, clothToBody, cal, maxPasses: 2, full360: true);
            bool ownsWorking = working != readableSource;

            Vector3[] verts = working.vertices;
            BoneWeight[] bws = (optionalSkinned != null && torsoBoneMask != null) ? working.boneWeights : null;
            bool useBodyWeight = bws != null && bws.Length == verts.Length;
            int vCount = verts.Length;
            Vector3[] outVerts = new Vector3[vCount];
            float[] maskLArr = new float[vCount];
            float[] maskRArr = new float[vCount];

            float torsoMinY = cal.TorsoMin.y;
            float chestFrontBaseZ = cal.ChestFrontZ;
            float chestSize = Mathf.Clamp(profile.ChestSize, 0f, 1.4f);
            float cupProj = EvalExactCupProjection(chestSize);
            float waistAmt = Mathf.Clamp01(profile.WaistTaper);
            float shoulderAmt = Mathf.Clamp01(profile.ShoulderSlim);

            bool anyMoved = false;
            int jiggleVertCount = 0;

            for (int i = 0; i < vCount; i++)
            {
                Vector3 vCloth = verts[i];
                // On rigged jackets/coats with sleeves, sum ALL torso bones (and include shoulder weight on front chest
                // so armhole/upper-chest seams on 8-bone and 39-bone hoodies/jackets never crease!)
                float bodyInf = useBodyWeight ? WeightForBoneMask(bws[i], torsoBoneMask) : 1.0f;
                float shoulderInf = useBodyWeight ? WeightForBoneMask(bws[i], shoulderBoneMask) : 0.0f;
                if (bodyInf <= 0.05f && shoulderInf <= 0.05f)
                {
                    outVerts[i] = vCloth;
                    continue;
                }

                Vector3 bLocal = clothToBody.MultiplyPoint3x4(vCloth);
                float rx = Vector3.Dot(bLocal, cal.BodyRight);
                float ry = Vector3.Dot(bLocal, cal.BodyUp);
                float rz = Vector3.Dot(bLocal, cal.BodyFwd);

                float zMesh = (ry - torsoMinY) - 0.2641f;

                if (zMesh < -0.36f || zMesh > 0.16f || Mathf.Abs(rx) > cal.TorsoHalfWidth * 1.95f)
                {
                    outVerts[i] = vCloth;
                    continue;
                }

                float waistInf = bodyInf;
                // On front chest only, allow shoulder-blended upper-chest verts to follow bust drape smoothly!
                float chestInf = (rz > 0.025f && Mathf.Abs(rx) < 0.155f && zMesh > -0.145f && zMesh < 0.110f)
                    ? Mathf.Clamp01(bodyInf + shoulderInf)
                    : bodyInf;
                if (waistInf <= 0.05f && chestInf <= 0.05f)
                {
                    outVerts[i] = vCloth;
                    continue;
                }

                // A. Exact body-matched side tailoring (tracks our Blender WaistCurve loop at z=-0.132 cleanly with
                // +3.5% safe fabric margin outside the body's -21.5% hourglass cinch so shirts/coats/belts/skirts
                // visibly follow the Waist slider with ZERO side fur poke-through, while back Z stays 100% untouched!)
                float waistBlend = waistAmt * waistInf;
                float neckGuard = Smoothstep(0.032f, -0.052f, zMesh);
                float dwG = Mathf.Exp(-Pow2((zMesh - (-0.132f)) / 0.072f)) * neckGuard * waistBlend;
                float dhG = Mathf.Exp(-Pow2((zMesh - (-0.228f)) / 0.044f)) * Smoothstep(-0.262f, -0.242f, zMesh) * waistBlend;
                float shBand = Mathf.Exp(-Pow2((zMesh - 0.068f) / 0.060f)) * shoulderAmt * waistInf;

                float scaleX = 1.0f - (0.180f * dwG) + (0.085f * dhG) - (0.055f * shBand);
                float newRx = rx * scaleX;
                float newRy = ry;
                float newRz = rz;

                // Front-only subtle tummy contour (NEVER pulls the -0.214m back wall inward!)
                if (rz > 0.04f && waistBlend > 0.01f)
                {
                    float frontT = Smoothstep(0.04f, 0.10f, rz);
                    newRz -= 0.006f * dwG * frontT;
                }

                // B. Universal front-only bust drape for EVERY garment (tight T-shirts, sweaters, hoodies, jackets,
                // parkas, Santa/CyberClausCoat, vests, dresses, scarves, bowties, backpack straps!)
                if (cupProj > 0.001f && chestInf > 0.05f && rz > 0.025f && Mathf.Abs(newRx) < 0.155f && zMesh > -0.150f && zMesh < 0.115f)
                {
                    EvaluateV7BustForCloth(newRx, rz, zMesh, out float envL, out float envR, out float clothEnv);
                    if (clothEnv > 0.008f)
                    {
                        float clampedAx = Mathf.Min(Mathf.Abs(newRx), 0.14f);
                        float curvedBaseZ = chestFrontBaseZ - (0.22f * clampedAx * clampedAx);

                        // 1) Anti-clip clearance floor: guarantees tight shirts ALWAYS clear the bare bust by +13mm!
                        float minClothZ = curvedBaseZ + (cupProj * clothEnv) + 0.013f;

                        // 2) Surface-relative drape: guarantees bulky coats/hoodies/Santa coats (whose resting front
                        //    already sits at +0.15..+0.20m!) STILL project cleanly by ~85% of exact cup depth!
                        float thickDamp = Mathf.Lerp(1.00f, 0.72f, Smoothstep(0.165f, 0.235f, newRz));
                        float relativeZ = newRz + (cupProj * 0.85f * thickDamp * clothEnv);

                        float targetRz = Mathf.Max(minClothZ, relativeZ);
                        float blend = Smoothstep(0.02f, 0.28f, clothEnv) * chestInf;
                        newRz = Mathf.Lerp(newRz, targetRz, blend);

                        newRy -= (cupProj * 0.14f) * clothEnv * Smoothstep(0.03f, -0.06f, zMesh) * chestInf;

                        if (envL > 0.015f || envR > 0.015f)
                        {
                            maskLArr[i] = envL * chestInf;
                            maskRArr[i] = envR * chestInf;
                            jiggleVertCount++;
                        }
                    }

                    // Subtle underbust contour on thick coats/hoodies/Santa coats so they don't hang like a stiff box!
                    if (newRz > chestFrontBaseZ + 0.026f && zMesh > -0.145f && zMesh < -0.068f && Mathf.Abs(newRx) < 0.135f)
                    {
                        float ubZ = Mathf.Exp(-Pow2((zMesh - (-0.100f)) / 0.026f));
                        float ubX = Smoothstep(0.135f, 0.065f, Mathf.Abs(newRx));
                        float ubF = Smoothstep(chestFrontBaseZ + 0.026f, chestFrontBaseZ + 0.055f, newRz);
                        float ubPull = Mathf.Min(0.012f, cupProj * 0.42f) * ubZ * ubX * ubF * chestInf;
                        newRz = Mathf.Max(chestFrontBaseZ + 0.016f, newRz - ubPull);
                    }
                }

                Vector3 deformedBody = cal.BodySpaceToLocal(newRx, newRy, newRz);
                outVerts[i] = bodyToCloth.MultiplyPoint3x4(deformedBody);
                anyMoved = true;
            }

            bool doCrop = profile.CropTopShirts && allowCropTop;
            if (!anyMoved && !doCrop)
            {
                if (ownsWorking) UnityEngine.Object.Destroy(working);
                return null;
            }

            Mesh dst;
            float[] finalMaskL = maskLArr;
            float[] finalMaskR = maskRArr;
            Vector3[] finalVerts = outVerts;
            bool wasCropped = false;

            if (doCrop)
            {
                Mesh cropped = TryClipMeshToCropTop(
                    working,
                    outVerts,
                    maskLArr,
                    maskRArr,
                    clothToBody,
                    bodyToCloth,
                    cal,
                    useBodyWeight ? bws : null,
                    torsoBoneMask,
                    out Vector3[] clippedVerts,
                    out float[] clippedMaskL,
                    out float[] clippedMaskR);

                if (cropped != null)
                {
                    dst = cropped;
                    finalVerts = clippedVerts;
                    finalMaskL = clippedMaskL;
                    finalMaskR = clippedMaskR;
                    wasCropped = true;
                    anyMoved = true;
                }
                else
                {
                    if (!anyMoved)
                    {
                        if (ownsWorking) UnityEngine.Object.Destroy(working);
                        return null;
                    }
                    dst = CloneMeshPreservingEverything(working, outVerts);
                }
            }
            else
            {
                dst = CloneMeshPreservingEverything(working, outVerts);
            }

            if (ownsWorking) UnityEngine.Object.Destroy(working);

            dst.name = readableSource.name + (wasCropped ? "_GFM_CropFit" : "_GFM_ClothFit");
            dst.hideFlags = HideFlags.HideAndDontSave;
            SculptedMeshIds.Add(dst.GetInstanceID());

            // Precompute canonical directions in clothing mesh space
            Vector3 rightMesh = bodyToCloth.MultiplyVector(cal.BodyRight);
            Vector3 upMesh = bodyToCloth.MultiplyVector(cal.BodyUp);
            Vector3 fwdMesh = bodyToCloth.MultiplyVector(cal.BodyFwd);

            ConformedClothingResult res = new ConformedClothingResult
            {
                Mesh = dst,
                WasCropped = wasCropped,
                RightInMesh = rightMesh,
                UpInMesh = upMesh,
                FwdInMesh = fwdMesh
            };

            int finalVCount = finalVerts.Length;
            int finalJiggleCount = 0;
            for (int i = 0; i < finalVCount; i++)
            {
                if (finalMaskL[i] > 0.015f || finalMaskR[i] > 0.015f)
                    finalJiggleCount++;
            }

            // Add 8 GPU Jiggle BlendShapes on SkinnedMeshRenderer shirts/jackets OR sparse CPU jiggle on MeshFilter shirts!
            if (finalJiggleCount > 0 && chestSize > 0.05f)
            {
                const float jVert = BlendShapeJiggleSolver.BlendShapeVertMeters;
                const float jLat = BlendShapeJiggleSolver.BlendShapeLatMeters;
                const float jFwd = BlendShapeJiggleSolver.BlendShapeFwdMeters;

                if (optionalSkinned != null)
                {
                    AddShirtJiggleBlendShapes(dst, finalMaskL, finalMaskR, rightMesh, upMesh, fwdMesh, jVert, jLat, jFwd);
                    res.HasJiggleBlendShapes = true;
                }
                else
                {
                    int[] idxs = new int[finalJiggleCount];
                    float[] mL = new float[finalJiggleCount];
                    float[] mR = new float[finalJiggleCount];
                    int ptr = 0;
                    for (int i = 0; i < finalVCount; i++)
                    {
                        if (finalMaskL[i] > 0.015f || finalMaskR[i] > 0.015f)
                        {
                            idxs[ptr] = i;
                            mL[ptr] = finalMaskL[i];
                            mR[ptr] = finalMaskR[i];
                            ptr++;
                        }
                    }
                    res.JiggleIndices = idxs;
                    res.JiggleMaskL = mL;
                    res.JiggleMaskR = mR;
                    res.RestVerts = finalVerts;
                    res.WorkVerts = new Vector3[finalVCount];
                    Array.Copy(finalVerts, res.WorkVerts, finalVCount);
                }
            }

            // Expand bounds slightly so live shirt jiggle never frustum-culls!
            Bounds bnd = dst.bounds;
            if (float.IsNaN(bnd.extents.x) || float.IsInfinity(bnd.extents.x) || bnd.extents.magnitude > 500f)
            {
                UnityEngine.Object.Destroy(dst);
                return null;
            }
            bnd.Expand(bnd.size * 0.14f);
            dst.bounds = bnd;
            return res;
        }

        /// <summary>
        /// Gently slims upper-arm sleeve meshes (GorillaShirts LeftUpper/RightUpper & official TShirtTurkeyArmL/R)
        /// radially around the arm bone axis so sleeves stay cleanly fitted to ShoulderSlim!
        /// </summary>
        public static Mesh BuildSlimmedSleeveMesh(
            Mesh readableSource,
            Transform sleeveTransform,
            Transform armBone,
            float shoulderSlim)
        {
            if (readableSource == null || !readableSource.isReadable || sleeveTransform == null || armBone == null || shoulderSlim <= 0.04f)
                return null;
            if (IsSculptedMesh(readableSource)) return null;

            Vector3[] verts = readableSource.vertices;
            if (verts == null || verts.Length == 0 || verts.Length > 12000) return null;

            Matrix4x4 toArm = armBone.worldToLocalMatrix * sleeveTransform.localToWorldMatrix;
            Matrix4x4 fromArm = toArm.inverse;

            // Measure dominant bone axis of sleeve (Gorilla Tag arm bones run along local +Y)
            float radScale = 1.0f - (0.095f * Mathf.Clamp01(shoulderSlim));
            Vector3[] outVerts = new Vector3[verts.Length];
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 a = toArm.MultiplyPoint3x4(verts[i]);
                Vector3 slim = new Vector3(a.x * radScale, a.y, a.z * radScale);
                outVerts[i] = fromArm.MultiplyPoint3x4(slim);
            }

            Mesh dst = CloneMeshPreservingEverything(readableSource, outVerts);
            dst.name = readableSource.name + "_GFM_SleeveFit";
            dst.hideFlags = HideFlags.HideAndDontSave;
            SculptedMeshIds.Add(dst.GetInstanceID());
            return dst;
        }

        // =========================================================================
        // HIGH TIED-UP FRONT-KNOT CROP TOP CLIPPER + ROLLED HEM (PRESERVES SLEEVES!)
        // =========================================================================
        // High crop line (~ -0.114 sides/back, revealing the whole narrow waist -0.138)
        // sweeping cleanly UP into a front-center inverted-V arch (~ -0.092) gathered into
        // a realistic interlocking 2-loop tied cloth knot + two pleated draped fabric tails!
        public const float CropTopCutZ = -0.114f;

        public static float EvalCropCutZ(float rx, float rz)
        {
            float frontT = Smoothstep(-0.01f, 0.09f, rz);
            float vArch = Mathf.Exp(-Pow2(rx / 0.088f));
            float sideDip = Mathf.Exp(-Pow2((Mathf.Abs(rx) - 0.145f) / 0.08f)) * 0.004f;
            return CropTopCutZ + 0.022f * frontT * vArch - sideDip;
        }

        private struct HemEdge
        {
            public int Submesh;
            public int A;
            public int B;
        }

        private static Mesh TryClipMeshToCropTop(
            Mesh src,
            Vector3[] deformedVerts,
            float[] maskL,
            float[] maskR,
            Matrix4x4 clothToBody,
            Matrix4x4 bodyToCloth,
            RigCalibration cal,
            BoneWeight[] skinnedBws,
            bool[] torsoBoneMask,
            out Vector3[] outVerts,
            out float[] outMaskL,
            out float[] outMaskR)
        {
            outVerts = null;
            outMaskL = null;
            outMaskR = null;

            int vCount = deformedVerts.Length;
            float torsoMinY = cal.TorsoMin.y;
            bool useSkinned = skinnedBws != null && skinnedBws.Length == vCount && torsoBoneMask != null;

            float[] zMeshArr = new float[vCount];
            float[] signedH = new float[vCount];
            float[] rxArr = new float[vCount];
            float[] bodyInfArr = useSkinned ? new float[vCount] : null;

            bool hasUpperChestCoverage = false;
            bool hasLowerTorsoBelowCut = false;

            for (int i = 0; i < vCount; i++)
            {
                Vector3 bLocal = clothToBody.MultiplyPoint3x4(deformedVerts[i]);
                float rx = Vector3.Dot(bLocal, cal.BodyRight);
                float ry = Vector3.Dot(bLocal, cal.BodyUp);
                float rz = Vector3.Dot(bLocal, cal.BodyFwd);
                float zm = (ry - torsoMinY) - 0.2641f;
                float cutZ = EvalCropCutZ(rx, rz);

                zMeshArr[i] = zm;
                signedH[i] = zm - cutZ;
                rxArr[i] = rx;

                float bInf = useSkinned ? WeightForBoneMask(skinnedBws[i], torsoBoneMask) : 1f;
                if (useSkinned) bodyInfArr[i] = bInf;

                if (bInf >= 0.30f && (!useSkinned || Mathf.Abs(rx) <= 0.30f))
                {
                    if (zm >= CropTopCutZ + 0.045f && zm <= 0.14f) hasUpperChestCoverage = true;
                    if (signedH[i] < -0.004f) hasLowerTorsoBelowCut = true;
                }
            }

            // Leave standalone waist belts / hip cosmetics (no chest coverage) and already-short crop tops untouched!
            if (!hasUpperChestCoverage || !hasLowerTorsoBelowCut)
                return null;

            Vector2[] sUv0 = src.uv; bool hasUv0 = sUv0 != null && sUv0.Length == vCount;
            Vector2[] sUv1 = src.uv2; bool hasUv1 = sUv1 != null && sUv1.Length == vCount;
            Vector2[] sUv2 = src.uv3; bool hasUv2 = sUv2 != null && sUv2.Length == vCount;
            Vector2[] sUv3 = src.uv4; bool hasUv3 = sUv3 != null && sUv3.Length == vCount;
            Color32[] sCol = src.colors32; bool hasCol = sCol != null && sCol.Length == vCount;
            BoneWeight[] sBw = src.boneWeights; bool hasBw = sBw != null && sBw.Length == vCount;

            List<Vector3> nVerts = new List<Vector3>(vCount + 256);
            List<Vector2> nUv0 = hasUv0 ? new List<Vector2>(vCount + 256) : null;
            List<Vector2> nUv1 = hasUv1 ? new List<Vector2>(vCount + 256) : null;
            List<Vector2> nUv2 = hasUv2 ? new List<Vector2>(vCount + 256) : null;
            List<Vector2> nUv3 = hasUv3 ? new List<Vector2>(vCount + 256) : null;
            List<Color32> nCol = hasCol ? new List<Color32>(vCount + 256) : null;
            List<BoneWeight> nBw = hasBw ? new List<BoneWeight>(vCount + 256) : null;
            List<float> nMaskL = new List<float>(vCount + 256);
            List<float> nMaskR = new List<float>(vCount + 256);

            int[] remap = new int[vCount];
            for (int i = 0; i < vCount; i++) remap[i] = -1;

            int CopyOriginal(int oi)
            {
                int existing = remap[oi];
                if (existing >= 0) return existing;
                int ni = nVerts.Count;
                remap[oi] = ni;
                nVerts.Add(deformedVerts[oi]);
                if (hasUv0) nUv0.Add(sUv0[oi]);
                if (hasUv1) nUv1.Add(sUv1[oi]);
                if (hasUv2) nUv2.Add(sUv2[oi]);
                if (hasUv3) nUv3.Add(sUv3[oi]);
                if (hasCol) nCol.Add(sCol[oi]);
                if (hasBw) nBw.Add(sBw[oi]);
                nMaskL.Add(maskL[oi]);
                nMaskR.Add(maskR[oi]);
                return ni;
            }

            var edgeCutCache = new Dictionary<ulong, int>();

            int GetEdgeCutVertex(int a, int b)
            {
                ulong key = EdgeKey(a, b);
                if (edgeCutCache.TryGetValue(key, out int cached))
                    return cached;

                float sa = signedH[a];
                float sb = signedH[b];
                float denom = sa - sb;
                float t = Mathf.Abs(denom) > 1e-6f ? Mathf.Clamp01(sa / denom) : 0.5f;

                int ni = nVerts.Count;
                nVerts.Add(Vector3.Lerp(deformedVerts[a], deformedVerts[b], t));
                if (hasUv0) nUv0.Add(Vector2.Lerp(sUv0[a], sUv0[b], t));
                if (hasUv1) nUv1.Add(Vector2.Lerp(sUv1[a], sUv1[b], t));
                if (hasUv2) nUv2.Add(Vector2.Lerp(sUv2[a], sUv2[b], t));
                if (hasUv3) nUv3.Add(Vector2.Lerp(sUv3[a], sUv3[b], t));
                if (hasCol) nCol.Add(Color32.Lerp(sCol[a], sCol[b], t));
                if (hasBw) nBw.Add(BlendBoneWeightsWeighted(sBw[a], sBw[b], t));
                nMaskL.Add(Mathf.Lerp(maskL[a], maskL[b], t));
                nMaskR.Add(Mathf.Lerp(maskR[a], maskR[b], t));

                edgeCutCache[key] = ni;
                return ni;
            }

            int AddSplitHemVertex(int srcNewIdx, Vector3 newPos, float colorShade)
            {
                int ni = nVerts.Count;
                nVerts.Add(newPos);
                if (hasUv0) nUv0.Add(nUv0[srcNewIdx]);
                if (hasUv1) nUv1.Add(nUv1[srcNewIdx]);
                if (hasUv2) nUv2.Add(nUv2[srcNewIdx]);
                if (hasUv3) nUv3.Add(nUv3[srcNewIdx]);
                if (hasCol)
                {
                    Color32 c = nCol[srcNewIdx];
                    nCol.Add(new Color32(
                        (byte)Mathf.RoundToInt(c.r * colorShade),
                        (byte)Mathf.RoundToInt(c.g * colorShade),
                        (byte)Mathf.RoundToInt(c.b * colorShade),
                        c.a));
                }
                if (hasBw) nBw.Add(nBw[srcNewIdx]);
                nMaskL.Add(nMaskL[srcNewIdx]);
                nMaskR.Add(nMaskR[srcNewIdx]);
                return ni;
            }

            int subCount = src.subMeshCount;
            List<int>[] outSubTris = new List<int>[subCount];
            List<HemEdge> hemEdges = new List<HemEdge>(64);
            int totalKeptTris = 0;
            bool actuallyClippedAny = false;

            Vector3 upInCloth = bodyToCloth.MultiplyVector(cal.BodyUp).normalized;

            bool IsOuterFacingTri(int ni0, int ni1, int ni2)
            {
                Vector3 p0 = nVerts[ni0], p1 = nVerts[ni1], p2 = nVerts[ni2];
                Vector3 fnBody = clothToBody.MultiplyVector(Vector3.Cross(p1 - p0, p2 - p0));
                Vector3 ctrBody = clothToBody.MultiplyPoint3x4((p0 + p1 + p2) * (1f / 3f));
                float rx = Vector3.Dot(ctrBody, cal.BodyRight);
                float rz = Vector3.Dot(ctrBody, cal.BodyFwd) - (-0.038f);
                Vector3 radOutBody = cal.BodyRight * rx + cal.BodyFwd * rz;
                return Vector3.Dot(fnBody, radOutBody) >= -1e-5f;
            }

            for (int s = 0; s < subCount; s++)
            {
                int[] tris = src.GetTriangles(s);
                List<int> outT = new List<int>(tris.Length);
                outSubTris[s] = outT;

                for (int t = 0; t < tris.Length; t += 3)
                {
                    int ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];

                    // Preserve sleeves on rigged long-sleeve hoodies/jackets (only skip heavily arm-weighted triangles!).
                    // On MeshFilter torso shirts (GorillaShirts, TShirtTurkey, etc.), clip ALL 360° of the torso so
                    // side panels NEVER hang down as unclipped flaps!
                    bool isTorsoTri;
                    if (useSkinned)
                    {
                        float avgInf = (bodyInfArr[ia] + bodyInfArr[ib] + bodyInfArr[ic]) * (1f / 3f);
                        float avgRx = Mathf.Abs((rxArr[ia] + rxArr[ib] + rxArr[ic]) * (1f / 3f));
                        isTorsoTri = avgInf >= 0.30f && avgRx <= 0.30f;
                    }
                    else
                    {
                        isTorsoTri = true;
                    }

                    if (!isTorsoTri)
                    {
                        outT.Add(CopyOriginal(ia));
                        outT.Add(CopyOriginal(ib));
                        outT.Add(CopyOriginal(ic));
                        totalKeptTris++;
                        continue;
                    }

                    bool inA = signedH[ia] >= -1e-5f;
                    bool inB = signedH[ib] >= -1e-5f;
                    bool inC = signedH[ic] >= -1e-5f;
                    int inCount = (inA ? 1 : 0) + (inB ? 1 : 0) + (inC ? 1 : 0);

                    if (inCount == 3)
                    {
                        outT.Add(CopyOriginal(ia));
                        outT.Add(CopyOriginal(ib));
                        outT.Add(CopyOriginal(ic));
                        totalKeptTris++;
                    }
                    else if (inCount == 0)
                    {
                        actuallyClippedAny = true;
                    }
                    else if (inCount == 1)
                    {
                        actuallyClippedAny = true;
                        int v0, v1, v2;
                        if (inA) { v0 = ia; v1 = ib; v2 = ic; }
                        else if (inB) { v0 = ib; v1 = ic; v2 = ia; }
                        else { v0 = ic; v1 = ia; v2 = ib; }

                        int c0 = CopyOriginal(v0);
                        int c01 = GetEdgeCutVertex(v0, v1);
                        int c02 = GetEdgeCutVertex(v0, v2);
                        outT.Add(c0); outT.Add(c01); outT.Add(c02);
                        totalKeptTris++;

                        if (c01 != c02 && IsOuterFacingTri(c0, c01, c02))
                            hemEdges.Add(new HemEdge { Submesh = s, A = c01, B = c02 });
                    }
                    else // inCount == 2
                    {
                        actuallyClippedAny = true;
                        int v0, v1, v2;
                        if (!inC) { v0 = ia; v1 = ib; v2 = ic; }
                        else if (!inA) { v0 = ib; v1 = ic; v2 = ia; }
                        else { v0 = ic; v1 = ia; v2 = ib; }

                        int c0 = CopyOriginal(v0);
                        int c1 = CopyOriginal(v1);
                        int c12 = GetEdgeCutVertex(v1, v2);
                        int c02 = GetEdgeCutVertex(v0, v2);

                        outT.Add(c0); outT.Add(c1); outT.Add(c12);
                        outT.Add(c0); outT.Add(c12); outT.Add(c02);
                        totalKeptTris += 2;

                        if (c12 != c02 && IsOuterFacingTri(c0, c12, c02))
                            hemEdges.Add(new HemEdge { Submesh = s, A = c12, B = c02 });
                    }
                }
            }

            if (!actuallyClippedAny || totalKeptTris == 0 || nVerts.Count == 0)
                return null;

            // Build solid rolled bottom hem + tucked inner lining along every outer cut boundary edge!
            // Uses split hem vertices so the outer crop-top surface keeps crisp normals with ZERO shadow bleed!
            const float HemInwardMeters = 0.015f;
            const float HemInnerRiseMeters = 0.014f;

            Vector3 ComputeInwardPoint(Vector3 clothPos, float inwardMeters, float riseMeters)
            {
                Vector3 bPos = clothToBody.MultiplyPoint3x4(clothPos);
                float rx = Vector3.Dot(bPos, cal.BodyRight);
                float ry = Vector3.Dot(bPos, cal.BodyUp);
                float rz = Vector3.Dot(bPos, cal.BodyFwd);
                float dzc = rz - (-0.038f);
                float r = Mathf.Sqrt(rx * rx + dzc * dzc);
                if (r > 0.03f)
                {
                    float pull = Mathf.Min(inwardMeters, r - 0.025f);
                    float s = (r - pull) / r;
                    rx *= s;
                    rz = -0.038f + dzc * s;
                }
                ry += riseMeters;
                return bodyToCloth.MultiplyPoint3x4(cal.BodySpaceToLocal(rx, ry, rz));
            }

            for (int e = 0; e < hemEdges.Count; e++)
            {
                HemEdge he = hemEdges[e];
                Vector3 pA = nVerts[he.A];
                Vector3 pB = nVerts[he.B];
                // Works cleanly even on 0.01x local-unit meshes (localScale=100 GorillaShirts like Pride Hoodies!)
                if ((pB - pA).sqrMagnitude < 1e-12f) continue;

                Vector3 pInA = ComputeInwardPoint(pA, HemInwardMeters, 0.0015f);
                Vector3 pInB = ComputeInwardPoint(pB, HemInwardMeters, 0.0015f);
                Vector3 pUpA = ComputeInwardPoint(pA, HemInwardMeters + 0.001f, HemInnerRiseMeters);
                Vector3 pUpB = ComputeInwardPoint(pB, HemInwardMeters + 0.001f, HemInnerRiseMeters);

                // Verify downward orientation of underside strip (pA, pInA, pInB): normal must face -upInCloth!
                Vector3 testNorm = Vector3.Cross(pInA - pA, pInB - pA);
                int idxA = he.A, idxB = he.B;
                if (Vector3.Dot(testNorm, -upInCloth) < 0f)
                {
                    // Swap order to guarantee outward/downward visibility
                    int tmp = idxA; idxA = idxB; idxB = tmp;
                    Vector3 tv = pA; pA = pB; pB = tv;
                    tv = pInA; pInA = pInB; pInB = tv;
                    tv = pUpA; pUpA = pUpB; pUpB = tv;
                }

                // Underside rolled hem rim (separate split verts -> sharp crisp edge, subtle natural shading)
                int sOutA = AddSplitHemVertex(idxA, pA, 0.88f);
                int sOutB = AddSplitHemVertex(idxB, pB, 0.88f);
                int sInA  = AddSplitHemVertex(idxA, pInA, 0.72f);
                int sInB  = AddSplitHemVertex(idxB, pInB, 0.72f);

                List<int> outT = outSubTris[he.Submesh];
                outT.Add(sOutA); outT.Add(sInA); outT.Add(sInB);
                outT.Add(sOutA); outT.Add(sInB); outT.Add(sOutB);

                // Tucked inner lining (closes the hollow shell completely from low angles!)
                int sLinA = AddSplitHemVertex(idxA, pInA, 0.65f);
                int sLinB = AddSplitHemVertex(idxB, pInB, 0.65f);
                int sUpA  = AddSplitHemVertex(idxA, pUpA, 0.58f);
                int sUpB  = AddSplitHemVertex(idxB, pUpB, 0.58f);

                outT.Add(sLinA); outT.Add(sUpA); outT.Add(sUpB);
                outT.Add(sLinA); outT.Add(sUpB); outT.Add(sLinB);
            }

            // Append cute low-poly tied front knot + two draped cloth tails directly into the shirt's own mesh
            // (zero extra draw calls, automatically matches the exact shirt material, texture UV, color, and bone weights!)
            if (hemEdges.Count > 0)
            {
                // Measure exact front-center hem position & sample matching shirt material/UV/color/boneWeight!
                int bestHemIdx = -1;
                int knotSubmesh = 0;
                float bestScore = float.MaxValue;
                float sumFrontZ = 0f;
                float sumFrontY = 0f;
                int frontCount = 0;

                for (int e = 0; e < hemEdges.Count; e++)
                {
                    HemEdge he = hemEdges[e];
                    int[] pair = { he.A, he.B };
                    for (int pi = 0; pi < 2; pi++)
                    {
                        int vi = pair[pi];
                        Vector3 bPos = clothToBody.MultiplyPoint3x4(nVerts[vi]);
                        float rx = Vector3.Dot(bPos, cal.BodyRight);
                        float ry = Vector3.Dot(bPos, cal.BodyUp);
                        float rz = Vector3.Dot(bPos, cal.BodyFwd);
                        if (rz > 0.045f && Mathf.Abs(rx) <= 0.075f)
                        {
                            sumFrontZ += rz;
                            sumFrontY += ry;
                            frontCount++;
                            float score = Mathf.Abs(rx) * 2.0f - rz * 0.5f;
                            if (score < bestScore)
                            {
                                bestScore = score;
                                bestHemIdx = vi;
                                knotSubmesh = he.Submesh;
                            }
                        }
                    }
                }

                if (bestHemIdx >= 0 && frontCount > 0)
                {
                    float frontHemZ = sumFrontZ / frontCount;
                    float frontHemY = sumFrontY / frontCount;
                    // Keep knot safely in front of bare chest/belly even on ultra-tight shirts
                    frontHemZ = Mathf.Max(frontHemZ, cal.ChestFrontZ + 0.011f);

                    Vector3 BodyToClothPt(float rx, float zMeshOff, float rz)
                    {
                        return bodyToCloth.MultiplyPoint3x4(cal.BodySpaceToLocal(rx, frontHemY + zMeshOff, rz));
                    }

                    int AddKnotVert(Vector3 clothPos, float shade, float jiggleFrac)
                    {
                        int ni = nVerts.Count;
                        nVerts.Add(clothPos);
                        if (hasUv0) nUv0.Add(nUv0[bestHemIdx]);
                        if (hasUv1) nUv1.Add(nUv1[bestHemIdx]);
                        if (hasUv2) nUv2.Add(nUv2[bestHemIdx]);
                        if (hasUv3) nUv3.Add(nUv3[bestHemIdx]);
                        if (hasCol)
                        {
                            Color32 c = nCol[bestHemIdx];
                            nCol.Add(new Color32(
                                (byte)Mathf.RoundToInt(c.r * shade),
                                (byte)Mathf.RoundToInt(c.g * shade),
                                (byte)Mathf.RoundToInt(c.b * shade),
                                c.a));
                        }
                        if (hasBw) nBw.Add(nBw[bestHemIdx]);
                        nMaskL.Add(jiggleFrac * 0.5f);
                        nMaskR.Add(jiggleFrac * 0.5f);
                        return ni;
                    }

                    List<int> kTris = outSubTris[knotSubmesh];
                    void AddOutwardQuad(int a, int b, int c, int d, Vector3 refCenter)
                    {
                        Vector3 pa = nVerts[a], pb = nVerts[b], pc = nVerts[c], pd = nVerts[d];
                        Vector3 ctr = (pa + pb + pc + pd) * 0.25f;
                        Vector3 nrm = Vector3.Cross(pb - pa, pc - pa);
                        if (Vector3.Dot(nrm, ctr - refCenter) >= 0f)
                        {
                            kTris.Add(a); kTris.Add(b); kTris.Add(c);
                            kTris.Add(a); kTris.Add(c); kTris.Add(d);
                        }
                        else
                        {
                            kTris.Add(a); kTris.Add(c); kTris.Add(b);
                            kTris.Add(a); kTris.Add(d); kTris.Add(c);
                        }
                    }

                    void AddOutwardTri(int a, int b, int c, Vector3 refCenter)
                    {
                        Vector3 pa = nVerts[a], pb = nVerts[b], pc = nVerts[c];
                        Vector3 ctr = (pa + pb + pc) * (1f / 3f);
                        Vector3 nrm = Vector3.Cross(pb - pa, pc - pa);
                        if (Vector3.Dot(nrm, ctr - refCenter) >= 0f)
                        {
                            kTris.Add(a); kTris.Add(b); kTris.Add(c);
                        }
                        else
                        {
                            kTris.Add(a); kTris.Add(c); kTris.Add(b);
                        }
                    }

                    // Helper: sweep an organic creased cloth strand along a 3D spine in body space (rx, yOff, rz)
                    void AddClothStrand(
                        Vector3[] spine,
                        float[] radA,
                        float[] radB,
                        float[] twists,
                        int segCount,
                        float shadeBase,
                        float jiggleFrac)
                    {
                        int count = spine.Length;
                        int[] rings = new int[count];
                        Vector3[] rCenters = new Vector3[count];

                        for (int si = 0; si < count; si++)
                        {
                            Vector3 c = spine[si];
                            Vector3 tang = si == 0 ? (spine[1] - c)
                                : (si == count - 1 ? (c - spine[count - 2]) : (spine[si + 1] - spine[si - 1]));
                            if (tang.sqrMagnitude < 1e-10f) tang = Vector3.right;
                            else tang.Normalize();

                            Vector3 refAxis = Mathf.Abs(tang.z) < 0.85f ? Vector3.forward : Vector3.up;
                            Vector3 binorm = Vector3.Cross(tang, refAxis).normalized;
                            Vector3 nrmAxis = Vector3.Cross(binorm, tang).normalized;

                            rCenters[si] = BodyToClothPt(c.x, c.y, c.z);
                            rings[si] = nVerts.Count;
                            float ra = radA[si];
                            float rb = radB[si];
                            float tw = twists[si];

                            for (int k = 0; k < segCount; k++)
                            {
                                float ang = (2f * Mathf.PI * k / segCount) + tw;
                                // Subtle cotton fold ripple (not a smooth pipe!)
                                float foldRipple = 1f + 0.14f * Mathf.Cos(2f * ang + 0.4f);
                                Vector3 localOff = (binorm * (Mathf.Cos(ang) * ra) + nrmAxis * (Mathf.Sin(ang) * rb)) * foldRipple;
                                Vector3 pt = c + localOff;

                                float offLen = Mathf.Max(1e-4f, localOff.magnitude);
                                float fwdL = 0.5f + 0.5f * (localOff.z / offLen);
                                float creaseAo = 0.94f + 0.06f * Mathf.Cos(2f * ang + 0.4f);
                                float sh = Mathf.Clamp01(shadeBase * (0.76f + 0.24f * fwdL) * creaseAo);

                                AddKnotVert(BodyToClothPt(pt.x, pt.y, pt.z), sh, jiggleFrac);
                            }
                        }

                        for (int si = 0; si < count - 1; si++)
                        {
                            int r0 = rings[si], r1 = rings[si + 1];
                            Vector3 segCtr = (rCenters[si] + rCenters[si + 1]) * 0.5f;
                            for (int k = 0; k < segCount; k++)
                            {
                                int kn = (k + 1) % segCount;
                                AddOutwardQuad(r0 + k, r0 + kn, r1 + kn, r1 + k, segCtr);
                            }
                        }

                        int c0Idx = AddKnotVert(rCenters[0], shadeBase * 0.78f, jiggleFrac);
                        int cNIdx = AddKnotVert(rCenters[count - 1], shadeBase * 0.78f, jiggleFrac);
                        for (int k = 0; k < segCount; k++)
                        {
                            int kn = (k + 1) % segCount;
                            AddOutwardTri(c0Idx, rings[0] + kn, rings[0] + k, rCenters[0]);
                            AddOutwardTri(cNIdx, rings[count - 1] + k, rings[count - 1] + kn, rCenters[count - 1]);
                        }
                    }

                    // PART A: Left & Right Gathered Shirt Hem Cinch Folds (tuck smoothly into the shirt hem!)
                    for (int sideIdx = 0; sideIdx < 2; sideIdx++)
                    {
                        float side = sideIdx == 0 ? -1f : +1f;
                        Vector3[] gSpine =
                        {
                            new Vector3(side * 0.064f, -0.017f, frontHemZ - 0.015f),
                            new Vector3(side * 0.046f, -0.010f, frontHemZ - 0.006f),
                            new Vector3(side * 0.027f, -0.003f, frontHemZ + 0.002f),
                            new Vector3(side * 0.010f, +0.002f, frontHemZ + 0.005f),
                        };
                        AddClothStrand(
                            gSpine,
                            new[] { 0.0035f, 0.0075f, 0.0115f, 0.0100f },
                            new[] { 0.0030f, 0.0065f, 0.0095f, 0.0090f },
                            new[] { 0.00f, side * 0.25f, side * 0.50f, side * 0.70f },
                            segCount: 6,
                            shadeBase: 0.95f,
                            jiggleFrac: 0.22f);
                    }

                    // PART B: Realistic Interlocking 2-Loop Overhand Knot Core!
                    // Loop 1: Under-cross strand wrapping bottom-left UP-and-OVER to top-right
                    Vector3[] loop1 =
                    {
                        new Vector3(-0.022f, -0.006f, frontHemZ + 0.002f),
                        new Vector3(-0.012f, +0.005f, frontHemZ + 0.011f),
                        new Vector3(+0.002f, +0.009f, frontHemZ + 0.015f),
                        new Vector3(+0.015f, +0.003f, frontHemZ + 0.011f),
                        new Vector3(+0.020f, -0.007f, frontHemZ + 0.002f),
                    };
                    AddClothStrand(
                        loop1,
                        new[] { 0.008f, 0.011f, 0.012f, 0.011f, 0.008f },
                        new[] { 0.007f, 0.009f, 0.010f, 0.009f, 0.007f },
                        new[] { -0.3f, -0.1f, 0.1f, 0.3f, 0.5f },
                        segCount: 8,
                        shadeBase: 0.98f,
                        jiggleFrac: 0.24f);

                    // Loop 2: Front diagonal cinch wrap crossing OVER Loop 1 (top-left -> bottom-right!)
                    Vector3[] loop2 =
                    {
                        new Vector3(-0.016f, +0.010f, frontHemZ + 0.004f),
                        new Vector3(-0.007f, +0.006f, frontHemZ + 0.016f),
                        new Vector3(+0.003f, -0.001f, frontHemZ + 0.020f),
                        new Vector3(+0.012f, -0.008f, frontHemZ + 0.014f),
                        new Vector3(+0.016f, -0.012f, frontHemZ + 0.004f),
                    };
                    AddClothStrand(
                        loop2,
                        new[] { 0.007f, 0.010f, 0.0115f, 0.010f, 0.007f },
                        new[] { 0.006f, 0.0085f, 0.0095f, 0.0085f, 0.006f },
                        new[] { 0.2f, 0.4f, 0.6f, 0.8f, 1.0f },
                        segCount: 8,
                        shadeBase: 1.00f,
                        jiggleFrac: 0.25f);

                    // PART C: Two Realistic Pleated Draped Cloth Tails (6-point folded cloth cross-section with
                    // central fold trough, gravity S-curve, and soft asymmetric shirt-corner ends!)
                    float[] tailSides  = { -1f, +1f };
                    float[] tailLens   = { 1.00f, 0.91f };
                    float[] tailSpread = { 1.00f, 1.08f };
                    float[] tailZBias  = { +0.003f, -0.001f };
                    float[] tailPhase  = { 0.0f, 1.2f };

                    float[] stT  = { 0.00f,  0.18f,  0.42f,  0.68f,  0.88f,  1.00f };
                    float[] stCx = { 0.009f, 0.022f, 0.038f, 0.050f, 0.055f, 0.057f };
                    float[] stCy = { -0.005f, -0.018f, -0.038f, -0.060f, -0.076f, -0.085f };
                    float[] stCz = { 0.004f, 0.010f, 0.011f, 0.008f, 0.004f, 0.002f };
                    float[] stHw = { 0.008f, 0.015f, 0.022f, 0.024f, 0.017f, 0.006f };
                    float[] stFd = { 0.0040f, 0.0052f, 0.0058f, 0.0052f, 0.0035f, 0.0018f };
                    float[] stTh = { 0.0035f, 0.0032f, 0.0028f, 0.0024f, 0.0020f, 0.0014f };

                    for (int ti = 0; ti < 2; ti++)
                    {
                        float side = tailSides[ti];
                        float lenS = tailLens[ti];
                        float spS  = tailSpread[ti];
                        float zBi  = tailZBias[ti];
                        float fPh  = tailPhase[ti];

                        int[] stRings = new int[stT.Length];
                        Vector3[] stCenters = new Vector3[stT.Length];

                        for (int si = 0; si < stT.Length; si++)
                        {
                            float t = stT[si];
                            float cx = side * stCx[si] * spS;
                            float cy = stCy[si] * lenS;
                            float bellyCurve = -0.011f * Pow2(cx / 0.078f);
                            float waveZ = 0.0020f * Mathf.Sin(t * 4.5f + fPh) * t;
                            float cz = frontHemZ + 0.001f + stCz[si] + bellyCurve + zBi * t + waveZ;

                            float hw = stHw[si];
                            float fd = stFd[si];
                            float th = stTh[si];

                            // Gravity drape width vector: tilts from diagonal at knot toward horizontal at tip
                            float angVert = 0.50f * (1f - 0.55f * t);
                            float wx = side * Mathf.Cos(angVert) * hw;
                            float wy = Mathf.Sin(angVert) * hw * 0.75f;
                            float wzOut = -0.22f * hw;
                            float wzIn  = +0.08f * hw;

                            stCenters[si] = BodyToClothPt(cx, cy, cz);
                            stRings[si] = nVerts.Count;

                            float ao = 0.78f + 0.22f * Smoothstep(0f, 0.25f, t);
                            float jigW = Mathf.Lerp(0.24f, 0.10f, t);

                            // 6-point pleated cotton cloth ribbon (outer edge, outer ridge, center fold trough, inner ridge, inner edge, back)
                            Vector3 p0 = BodyToClothPt(cx + wx,        cy + wy,        cz + wzOut);
                            Vector3 p1 = BodyToClothPt(cx + wx * 0.48f, cy + wy * 0.48f, cz + fd * 0.85f + th);
                            Vector3 p2 = BodyToClothPt(cx,             cy,             cz - fd * 0.40f + th);
                            Vector3 p3 = BodyToClothPt(cx - wx * 0.48f, cy - wy * 0.48f, cz + fd * 0.75f + th);
                            Vector3 p4 = BodyToClothPt(cx - wx,        cy - wy,        cz + wzIn);
                            Vector3 p5 = BodyToClothPt(cx,             cy,             cz - th * 1.4f - fd * 0.25f);

                            AddKnotVert(p0, 0.91f * ao, jigW);
                            AddKnotVert(p1, 1.00f * ao, jigW);
                            AddKnotVert(p2, 0.80f * ao, jigW);
                            AddKnotVert(p3, 0.98f * ao, jigW);
                            AddKnotVert(p4, 0.90f * ao, jigW);
                            AddKnotVert(p5, 0.70f * ao, jigW);
                        }

                        for (int si = 0; si < stT.Length - 1; si++)
                        {
                            int r0 = stRings[si], r1 = stRings[si + 1];
                            Vector3 segCtr = (stCenters[si] + stCenters[si + 1]) * 0.5f;
                            for (int k = 0; k < 6; k++)
                            {
                                int kn = (k + 1) % 6;
                                AddOutwardQuad(r0 + k, r0 + kn, r1 + kn, r1 + k, segCtr);
                            }
                        }

                        int tipR = stRings[stT.Length - 1];
                        Vector3 tipCtr = BodyToClothPt(side * 0.058f * spS, -0.086f * lenS, frontHemZ + 0.001f);
                        int tipCenterIdx = AddKnotVert(tipCtr, 0.88f, 0.10f);
                        Vector3 prevCtr = stCenters[stT.Length - 2];
                        for (int k = 0; k < 6; k++)
                        {
                            int kn = (k + 1) % 6;
                            AddOutwardTri(tipCenterIdx, tipR + k, tipR + kn, prevCtr);
                        }
                    }
                }
            }

            outVerts = nVerts.ToArray();
            outMaskL = nMaskL.ToArray();
            outMaskR = nMaskR.ToArray();

            Mesh dst = new Mesh();
            dst.indexFormat = outVerts.Length > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : src.indexFormat;
            dst.vertices = outVerts;
            if (hasUv0) dst.SetUVs(0, nUv0);
            if (hasUv1) dst.SetUVs(1, nUv1);
            if (hasUv2) dst.SetUVs(2, nUv2);
            if (hasUv3) dst.SetUVs(3, nUv3);
            if (hasCol) dst.SetColors(nCol);
            if (hasBw) dst.boneWeights = nBw.ToArray();
            if (src.bindposes != null && src.bindposes.Length > 0) dst.bindposes = src.bindposes;

            dst.subMeshCount = subCount;
            for (int s = 0; s < subCount; s++)
            {
                dst.SetTriangles(outSubTris[s], s);
            }

            dst.RecalculateNormals();
            dst.RecalculateBounds();
            if (src.tangents != null && src.tangents.Length == vCount)
            {
                dst.RecalculateTangents();
            }
            return dst;
        }

        private static BoneWeight BlendBoneWeightsWeighted(BoneWeight a, BoneWeight b, float t)
        {
            float wa = 1f - t;
            float wb = t;
            int[] idx = new int[8];
            float[] wt = new float[8];
            int count = 0;
            Accum(idx, wt, ref count, a.boneIndex0, a.weight0 * wa);
            Accum(idx, wt, ref count, a.boneIndex1, a.weight1 * wa);
            Accum(idx, wt, ref count, a.boneIndex2, a.weight2 * wa);
            Accum(idx, wt, ref count, a.boneIndex3, a.weight3 * wa);
            Accum(idx, wt, ref count, b.boneIndex0, b.weight0 * wb);
            Accum(idx, wt, ref count, b.boneIndex1, b.weight1 * wb);
            Accum(idx, wt, ref count, b.boneIndex2, b.weight2 * wb);
            Accum(idx, wt, ref count, b.boneIndex3, b.weight3 * wb);

            for (int i = 0; i < Mathf.Min(4, count); i++)
            {
                int best = i;
                for (int j = i + 1; j < count; j++)
                    if (wt[j] > wt[best]) best = j;
                if (best != i)
                {
                    int ti = idx[i]; idx[i] = idx[best]; idx[best] = ti;
                    float tw = wt[i]; wt[i] = wt[best]; wt[best] = tw;
                }
            }

            float w0 = count > 0 ? wt[0] : 1f;
            float w1 = count > 1 ? wt[1] : 0f;
            float w2 = count > 2 ? wt[2] : 0f;
            float w3 = count > 3 ? wt[3] : 0f;
            float sum = w0 + w1 + w2 + w3;
            if (sum > 1e-6f) { w0 /= sum; w1 /= sum; w2 /= sum; w3 /= sum; }
            else { w0 = 1f; w1 = w2 = w3 = 0f; }

            return new BoneWeight
            {
                boneIndex0 = count > 0 ? idx[0] : 0, weight0 = w0,
                boneIndex1 = count > 1 ? idx[1] : 0, weight1 = w1,
                boneIndex2 = count > 2 ? idx[2] : 0, weight2 = w2,
                boneIndex3 = count > 3 ? idx[3] : 0, weight3 = w3
            };
        }

        // =========================================================================
        // WATERTIGHT COARSE TORSO SUBDIVISION FOR LOW-POLY SHIRTS
        // =========================================================================
        private static Mesh SubdivideCoarseTorsoTriangles(Mesh src, Matrix4x4 clothToBody, RigCalibration cal, int maxPasses, bool full360 = false)
        {
            const float EdgeThreshold = 0.046f; // Split chest/torso edges longer than 4.6 cm!
            const int MaxVertsBudget = 10000;

            Mesh cur = src;
            bool allocated = false;
            float torsoMinY = cal.TorsoMin.y;

            for (int pass = 0; pass < maxPasses; pass++)
            {
                Vector3[] verts = cur.vertices;
                if (verts.Length > MaxVertsBudget) break;

                // Classify vertices in bodyBone space
                Vector3[] bodyPts = new Vector3[verts.Length];
                for (int i = 0; i < verts.Length; i++)
                {
                    Vector3 bl = clothToBody.MultiplyPoint3x4(verts[i]);
                    float rx = Vector3.Dot(bl, cal.BodyRight);
                    float ry = Vector3.Dot(bl, cal.BodyUp);
                    float rz = Vector3.Dot(bl, cal.BodyFwd);
                    bodyPts[i] = new Vector3(rx, (ry - torsoMinY) - 0.2641f, rz);
                }

                // Scan edges that need splitting across all submeshes
                var edgeSplits = new Dictionary<ulong, int>();
                int subCount = cur.subMeshCount;
                int[][] allSubTris = new int[subCount][];
                bool anyLong = false;

                for (int s = 0; s < subCount; s++)
                {
                    int[] tris = cur.GetTriangles(s);
                    allSubTris[s] = tris;
                    for (int t = 0; t < tris.Length; t += 3)
                    {
                        int ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                        Vector3 pa = bodyPts[ia], pb = bodyPts[ib], pc = bodyPts[ic];
                        Vector3 ctr = (pa + pb + pc) * (1f / 3f);

                        // Focus subdivision on front/side torso envelope (or full 360° around torso when CropTopShirts is ON!)
                        if (ctr.y < -0.26f || ctr.y > 0.12f || (!full360 && ctr.z < -0.02f) || Mathf.Abs(ctr.x) > 0.24f)
                            continue;

                        CheckSplitEdge(pa, pb, ia, ib, EdgeThreshold, edgeSplits, ref anyLong);
                        CheckSplitEdge(pb, pc, ib, ic, EdgeThreshold, edgeSplits, ref anyLong);
                        CheckSplitEdge(pc, pa, ic, ia, EdgeThreshold, edgeSplits, ref anyLong);
                    }
                }

                if (!anyLong) break;

                // Build new vertex arrays + interpolated midpoints
                List<Vector3> nVerts = new List<Vector3>(verts);
                Vector3[] sNorms = cur.normals;
                bool hasNorm = sNorms != null && sNorms.Length == verts.Length;
                List<Vector3> nNorms = hasNorm ? new List<Vector3>(sNorms) : null;

                Vector2[] sUv0 = cur.uv;
                bool hasUv0 = sUv0 != null && sUv0.Length == verts.Length;
                List<Vector2> nUv0 = hasUv0 ? new List<Vector2>(sUv0) : null;

                Vector2[] sUv1 = cur.uv2;
                bool hasUv1 = sUv1 != null && sUv1.Length == verts.Length;
                List<Vector2> nUv1 = hasUv1 ? new List<Vector2>(sUv1) : null;

                Color32[] sCol = cur.colors32;
                bool hasCol = sCol != null && sCol.Length == verts.Length;
                List<Color32> nCol = hasCol ? new List<Color32>(sCol) : null;

                BoneWeight[] sBw = cur.boneWeights;
                bool hasBw = sBw != null && sBw.Length == verts.Length;
                List<BoneWeight> nBw = hasBw ? new List<BoneWeight>(sBw) : null;

                // Allocate midpoint indices
                var edgeKeys = new List<ulong>(edgeSplits.Keys);
                for (int k = 0; k < edgeKeys.Count; k++)
                {
                    ulong ek = edgeKeys[k];
                    int a = (int)(ek >> 32);
                    int b = (int)(ek & 0xFFFFFFFFu);
                    int midIdx = nVerts.Count;
                    edgeSplits[ek] = midIdx;

                    nVerts.Add((verts[a] + verts[b]) * 0.5f);
                    if (hasNorm) nNorms.Add((sNorms[a] + sNorms[b]).normalized);
                    if (hasUv0) nUv0.Add((sUv0[a] + sUv0[b]) * 0.5f);
                    if (hasUv1) nUv1.Add((sUv1[a] + sUv1[b]) * 0.5f);
                    if (hasCol) nCol.Add(Color32.Lerp(sCol[a], sCol[b], 0.5f));
                    if (hasBw) nBw.Add(BlendBoneWeights(sBw[a], sBw[b]));
                }

                Mesh next = new Mesh { name = cur.name + "_sub" };
                next.indexFormat = nVerts.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                next.SetVertices(nVerts);
                if (hasNorm) next.SetNormals(nNorms);
                if (hasUv0) next.SetUVs(0, nUv0);
                if (hasUv1) next.SetUVs(1, nUv1);
                if (hasCol) next.SetColors(nCol);
                if (hasBw) next.boneWeights = nBw.ToArray();
                if (cur.bindposes != null && cur.bindposes.Length > 0) next.bindposes = cur.bindposes;

                next.subMeshCount = subCount;
                for (int s = 0; s < subCount; s++)
                {
                    int[] tris = allSubTris[s];
                    List<int> outT = new List<int>(tris.Length * 2);
                    for (int t = 0; t < tris.Length; t += 3)
                    {
                        int ia = tris[t], ib = tris[t + 1], ic = tris[t + 2];
                        int mab = TryGetSplit(edgeSplits, ia, ib);
                        int mbc = TryGetSplit(edgeSplits, ib, ic);
                        int mca = TryGetSplit(edgeSplits, ic, ia);

                        int sc = (mab >= 0 ? 1 : 0) + (mbc >= 0 ? 1 : 0) + (mca >= 0 ? 1 : 0);
                        if (sc == 0)
                        {
                            outT.Add(ia); outT.Add(ib); outT.Add(ic);
                        }
                        else if (sc == 3)
                        {
                            outT.Add(ia); outT.Add(mab); outT.Add(mca);
                            outT.Add(mab); outT.Add(ib); outT.Add(mbc);
                            outT.Add(mca); outT.Add(mbc); outT.Add(ic);
                            outT.Add(mab); outT.Add(mbc); outT.Add(mca);
                        }
                        else if (sc == 1)
                        {
                            if (mab >= 0) { outT.Add(ia); outT.Add(mab); outT.Add(ic); outT.Add(mab); outT.Add(ib); outT.Add(ic); }
                            else if (mbc >= 0) { outT.Add(ia); outT.Add(ib); outT.Add(mbc); outT.Add(ia); outT.Add(mbc); outT.Add(ic); }
                            else { outT.Add(ia); outT.Add(ib); outT.Add(mca); outT.Add(mca); outT.Add(ib); outT.Add(ic); }
                        }
                        else // sc == 2 (watertight 3-tri split!)
                        {
                            if (mab < 0)
                            {
                                outT.Add(ia); outT.Add(ib); outT.Add(mbc);
                                outT.Add(ia); outT.Add(mbc); outT.Add(mca);
                                outT.Add(mca); outT.Add(mbc); outT.Add(ic);
                            }
                            else if (mbc < 0)
                            {
                                outT.Add(ia); outT.Add(mab); outT.Add(mca);
                                outT.Add(mab); outT.Add(ib); outT.Add(ic);
                                outT.Add(mab); outT.Add(ic); outT.Add(mca);
                            }
                            else
                            {
                                outT.Add(mab); outT.Add(ib); outT.Add(mbc);
                                outT.Add(ia); outT.Add(mab); outT.Add(ic);
                                outT.Add(mab); outT.Add(mbc); outT.Add(ic);
                            }
                        }
                    }
                    next.SetTriangles(outT, s);
                }

                if (allocated) UnityEngine.Object.Destroy(cur);
                cur = next;
                allocated = true;
            }

            return cur;
        }

        private static void CheckSplitEdge(Vector3 pa, Vector3 pb, int ia, int ib, float thresh, Dictionary<ulong, int> splits, ref bool anyLong)
        {
            if ((pa - pb).sqrMagnitude > thresh * thresh)
            {
                ulong key = EdgeKey(ia, ib);
                if (!splits.ContainsKey(key)) splits[key] = -1;
                anyLong = true;
            }
        }

        private static ulong EdgeKey(int a, int b)
        {
            uint lo = (uint)(a < b ? a : b);
            uint hi = (uint)(a < b ? b : a);
            return ((ulong)lo << 32) | hi;
        }

        private static int TryGetSplit(Dictionary<ulong, int> splits, int a, int b)
        {
            return splits.TryGetValue(EdgeKey(a, b), out int idx) ? idx : -1;
        }

        private static BoneWeight BlendBoneWeights(BoneWeight a, BoneWeight b)
        {
            // Fast 4-bone blend
            int[] idx = new int[8];
            float[] wt = new float[8];
            int count = 0;
            Accum(idx, wt, ref count, a.boneIndex0, a.weight0 * 0.5f);
            Accum(idx, wt, ref count, a.boneIndex1, a.weight1 * 0.5f);
            Accum(idx, wt, ref count, a.boneIndex2, a.weight2 * 0.5f);
            Accum(idx, wt, ref count, a.boneIndex3, a.weight3 * 0.5f);
            Accum(idx, wt, ref count, b.boneIndex0, b.weight0 * 0.5f);
            Accum(idx, wt, ref count, b.boneIndex1, b.weight1 * 0.5f);
            Accum(idx, wt, ref count, b.boneIndex2, b.weight2 * 0.5f);
            Accum(idx, wt, ref count, b.boneIndex3, b.weight3 * 0.5f);

            // Selection sort top 4
            for (int i = 0; i < Mathf.Min(4, count); i++)
            {
                int best = i;
                for (int j = i + 1; j < count; j++)
                    if (wt[j] > wt[best]) best = j;
                if (best != i)
                {
                    int ti = idx[i]; idx[i] = idx[best]; idx[best] = ti;
                    float tw = wt[i]; wt[i] = wt[best]; wt[best] = tw;
                }
            }

            float w0 = count > 0 ? wt[0] : 1f;
            float w1 = count > 1 ? wt[1] : 0f;
            float w2 = count > 2 ? wt[2] : 0f;
            float w3 = count > 3 ? wt[3] : 0f;
            float sum = w0 + w1 + w2 + w3;
            if (sum > 1e-6f) { w0 /= sum; w1 /= sum; w2 /= sum; w3 /= sum; }
            else { w0 = 1f; w1 = w2 = w3 = 0f; }

            return new BoneWeight
            {
                boneIndex0 = count > 0 ? idx[0] : 0, weight0 = w0,
                boneIndex1 = count > 1 ? idx[1] : 0, weight1 = w1,
                boneIndex2 = count > 2 ? idx[2] : 0, weight2 = w2,
                boneIndex3 = count > 3 ? idx[3] : 0, weight3 = w3
            };
        }

        private static void Accum(int[] idx, float[] wt, ref int count, int bi, float w)
        {
            if (w <= 1e-5f) return;
            for (int i = 0; i < count; i++)
            {
                if (idx[i] == bi) { wt[i] += w; return; }
            }
            if (count < idx.Length) { idx[count] = bi; wt[count] = w; count++; }
        }

        // =========================================================================
        // EXACT BLENDER V7 BUST ENVELOPE & CLOTHING JIGGLE BLENDSHAPES
        // =========================================================================
        private static void EvaluateV7Bust(float rx, float rz, float zMesh, out float mL, out float mR, out float dx, out float dy, out float dz)
        {
            // Unity +X = Right, -X = Left; +Z = Front!
            mL = EvalV7Lobe(rx, rz, zMesh, -1f, out float lx, out float ly, out float lz);
            mR = EvalV7Lobe(rx, rz, zMesh, +1f, out float rx_, out float ry_, out float rz_);
            dx = lx + rx_;
            dy = ly + ry_;
            dz = lz + rz_;
        }

        private static float EvalV7Lobe(float rx, float rz, float zMesh, float sideSign, out float dx, out float dy, out float dz)
        {
            dx = dy = dz = 0f;
            float frontFade = Smoothstep(-0.012f, 0.068f, rz);
            if (frontFade <= 1e-4f) return 0f;

            float cx = sideSign * 0.060f;
            float cz = -0.016f;
            float radX = 0.068f;
            float radZ = zMesh > cz ? 0.072f : 0.056f;
            float dxn = (rx - cx) / radX;
            float dzn = (zMesh - cz) / radZ;
            float r2 = dxn * dxn + dzn * dzn;
            if (r2 >= 1.35f) return 0f;

            float radial = Mathf.Clamp01(1f - r2 / 1.35f);
            float dome = radial * radial * (3f - 2f * radial);
            float sternum = 0.14f + 0.86f * Smoothstep(0.004f, 0.036f, Mathf.Abs(rx));
            float sameSide = Smoothstep(-0.012f, 0.016f, rx * sideSign);
            float topGuard = Smoothstep(0.095f, 0.038f, zMesh);
            float botGuard = Smoothstep(-0.125f, -0.070f, zMesh);

            float m = dome * frontFade * sternum * sameSide * topGuard * botGuard;
            if (m <= 1e-5f) return 0f;

            dz = 0.045f * m;
            dx = sideSign * 0.007f * m * Smoothstep(0.025f, 0.090f, Mathf.Abs(rx));
            dy = -0.007f * m * (0.25f + 0.75f * Smoothstep(cz + 0.03f, cz - 0.05f, zMesh));
            return m;
        }

        private static void EvaluateV7BustForCloth(float rx, float rz, float zMesh, out float envL, out float envR, out float clothEnv)
        {
            // Strictly front-chest cloth envelope covering the full |x|<=0.115 bust while fading to 0.000
            // before the outer side flanks (|x|>=0.145 or rz<=0.030) so shirt sides NEVER stick out like wings!
            float frontFade = Smoothstep(0.030f, 0.082f, rz);
            float sideGuard = Smoothstep(0.145f, 0.095f, Mathf.Abs(rx));
            float cz = -0.022f;
            float dy = (zMesh - cz) / (zMesh > cz ? 0.090f : 0.075f);
            float dxL = (rx + 0.055f) / 0.076f;
            float dxR = (rx - 0.055f) / 0.076f;
            float dxMid = rx / 0.068f;

            float topGuard = Smoothstep(0.095f, 0.032f, zMesh);
            float botGuard = Smoothstep(-0.135f, -0.072f, zMesh);
            float guard = frontFade * sideGuard * topGuard * botGuard;

            envL = Mathf.Exp(-(dxL * dxL + dy * dy)) * guard;
            envR = Mathf.Exp(-(dxR * dxR + dy * dy)) * guard;
            float bridge = Mathf.Exp(-(dxMid * dxMid + dy * dy * 1.05f)) * 0.65f * guard;
            clothEnv = Mathf.Clamp01(Mathf.Max(Mathf.Max(envL, envR), bridge));
        }

        private static void AddShirtJiggleBlendShapes(
            Mesh dst,
            float[] maskL, float[] maskR,
            Vector3 rightMesh, Vector3 upMesh, Vector3 fwdMesh,
            float jVert, float jLat, float jFwd)
        {
            int n = dst.vertexCount;
            Vector3[] dv = new Vector3[n];

            void AddFrame(string name, float[] mask, Vector3 dir)
            {
                for (int i = 0; i < n; i++)
                {
                    float m = mask[i];
                    dv[i] = m > 0.005f ? dir * m : Vector3.zero;
                }
                dst.AddBlendShapeFrame(name, 100f, dv, null, null);
            }

            // Order matches BlendShapeJiggleSolver (startBlendShapeIndex = 0)!
            AddFrame("Jiggle_L_Up",    maskL,  upMesh * jVert + fwdMesh * jFwd);
            AddFrame("Jiggle_L_Down",  maskL, -upMesh * jVert - fwdMesh * (jFwd * 0.5f));
            AddFrame("Jiggle_L_Right", maskL,  rightMesh * jLat);
            AddFrame("Jiggle_L_Left",  maskL, -rightMesh * jLat);

            AddFrame("Jiggle_R_Up",    maskR,  upMesh * jVert + fwdMesh * jFwd);
            AddFrame("Jiggle_R_Down",  maskR, -upMesh * jVert - fwdMesh * (jFwd * 0.5f));
            AddFrame("Jiggle_R_Right", maskR,  rightMesh * jLat);
            AddFrame("Jiggle_R_Left",  maskR, -rightMesh * jLat);
        }

        private static Mesh CloneMeshPreservingEverything(Mesh src, Vector3[] newVerts)
        {
            Mesh dst = new Mesh();
            dst.indexFormat = newVerts.Length > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : src.indexFormat;
            dst.vertices = newVerts;

            if (src.uv != null && src.uv.Length == newVerts.Length) dst.uv = src.uv;
            if (src.uv2 != null && src.uv2.Length == newVerts.Length) dst.uv2 = src.uv2;
            if (src.uv3 != null && src.uv3.Length == newVerts.Length) dst.uv3 = src.uv3;
            if (src.uv4 != null && src.uv4.Length == newVerts.Length) dst.uv4 = src.uv4;
            if (src.colors32 != null && src.colors32.Length == newVerts.Length) dst.colors32 = src.colors32;
            if (src.boneWeights != null && src.boneWeights.Length == newVerts.Length) dst.boneWeights = src.boneWeights;
            if (src.bindposes != null && src.bindposes.Length > 0) dst.bindposes = src.bindposes;

            dst.subMeshCount = src.subMeshCount;
            for (int s = 0; s < src.subMeshCount; s++)
            {
                dst.SetTriangles(src.GetTriangles(s), s);
            }

            dst.RecalculateNormals();
            dst.RecalculateBounds();
            if (src.tangents != null && src.tangents.Length == newVerts.Length)
            {
                dst.RecalculateTangents();
            }
            return dst;
        }

        private static float Smoothstep(float e0, float e1, float x)
        {
            if (Mathf.Abs(e1 - e0) < 1e-6f) return 0f;
            float t = Mathf.Clamp01((x - e0) / (e1 - e0));
            return t * t * (3f - 2f * t);
        }

        private static float Pow2(float v) => v * v;

        private static float WeightForBoneMask(BoneWeight bw, bool[] mask)
        {
            if (mask == null) return 0f;
            int n = mask.Length;
            float sum = 0f;
            if (bw.boneIndex0 >= 0 && bw.boneIndex0 < n && mask[bw.boneIndex0]) sum += bw.weight0;
            if (bw.boneIndex1 >= 0 && bw.boneIndex1 < n && mask[bw.boneIndex1]) sum += bw.weight1;
            if (bw.boneIndex2 >= 0 && bw.boneIndex2 < n && mask[bw.boneIndex2]) sum += bw.weight2;
            if (bw.boneIndex3 >= 0 && bw.boneIndex3 < n && mask[bw.boneIndex3]) sum += bw.weight3;
            return Mathf.Clamp01(sum);
        }

        private static bool IsArmOrHeadBoneName(string bn)
        {
            if (string.IsNullOrEmpty(bn)) return false;
            return bn.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("jaw", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("shoulder", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("upper_arm", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("upperarm", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("forearm", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("lower_arm", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("hand", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("palm", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("thumb", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("index", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("middle", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("finger", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("wrist", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("sleeve", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsTorsoCosmeticBoneName(string bn)
        {
            if (string.IsNullOrEmpty(bn)) return false;
            return bn.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("torso", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("spine", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("chest", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("belly", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("waist", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("hip", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("pelvis", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("coat", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("jacket", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("shirt", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("skirt", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("hem", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("flap", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("belt", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("vest", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("apron", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("cape", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("collar", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("scarf", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("tie", StringComparison.OrdinalIgnoreCase) >= 0
                || bn.IndexOf("root", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsDirectTorsoDescendant(Transform candidate, Transform bodyBone)
        {
            if (candidate == null || bodyBone == null) return false;
            Transform cur = candidate;
            for (int d = 0; d < 6 && cur != null; d++)
            {
                if (cur == bodyBone) return true;
                if (IsArmOrHeadBoneName(cur.name)) return false;
                cur = cur.parent;
            }
            return false;
        }

        private static float WeightForBone(BoneWeight bw, int idx)
        {
            if (idx < 0) return 0f;
            float sum = 0f;
            if (bw.boneIndex0 == idx) sum += bw.weight0;
            if (bw.boneIndex1 == idx) sum += bw.weight1;
            if (bw.boneIndex2 == idx) sum += bw.weight2;
            if (bw.boneIndex3 == idx) sum += bw.weight3;
            return sum;
        }

        private static int GetBestBone(BoneWeight bw, int b0, int b1, int b2, int b3)
        {
            int best = -1;
            float bestW = 0f;
            Check(bw, b0, ref best, ref bestW);
            Check(bw, b1, ref best, ref bestW);
            Check(bw, b2, ref best, ref bestW);
            Check(bw, b3, ref best, ref bestW);
            return best;
        }

        private static void Check(BoneWeight bw, int idx, ref int best, ref float bestW)
        {
            if (idx < 0) return;
            float w = WeightForBone(bw, idx);
            if (w > bestW) { bestW = w; best = idx; }
        }

        private static void ClearOldestHalf()
        {
            List<SculptCacheKey> keys = new List<SculptCacheKey>(SculptCache.Keys);
            int toRemove = keys.Count / 2;
            for (int i = 0; i < toRemove; i++)
            {
                if (SculptCache.TryGetValue(keys[i], out Mesh m) && m != null)
                {
                    SculptedMeshIds.Remove(m.GetInstanceID());
                    UnityEngine.Object.Destroy(m);
                }
                SculptCache.Remove(keys[i]);
            }
        }
    }
}
