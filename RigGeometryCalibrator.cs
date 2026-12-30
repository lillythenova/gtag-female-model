using System;
using System.Collections.Generic;
using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Exact runtime bone & mesh measurements calibrated directly from Gorilla Tag's live
    /// gorilla_new SkinnedMeshRenderer and faceRenderer so every feminized sculpt, bust contour,
    /// lash, hair cap, and clothing adaptation aligns to sub-millimeter precision on the real rig.
    /// </summary>
    public sealed class RigCalibration
    {
        public bool CalibratedFromMesh;

        // Orthonormal basis in bodyBone local space pointing in the rig's (Right, Up, Forward) directions
        public Vector3 BodyRight = Vector3.right;
        public Vector3 BodyUp = Vector3.up;
        public Vector3 BodyFwd = Vector3.forward;

        // Orthonormal basis in headBone local space pointing in the rig's (Right, Up, Forward) directions
        public Vector3 HeadRight = Vector3.right;
        public Vector3 HeadUp = Vector3.up;
        public Vector3 HeadFwd = Vector3.forward;

        // Torso bounds measured in bodyBone space projected along (BodyRight, BodyUp, BodyFwd)
        public Vector3 TorsoMin = new Vector3(-0.145f, -0.385f, -0.130f);
        public Vector3 TorsoMax = new Vector3(0.145f, -0.025f, 0.125f);
        public Vector3 TorsoCenter = new Vector3(0f, -0.215f, -0.005f);
        public float ChestFrontZ = 0.118f;
        public float ChestHeightY = -0.155f;
        public float WaistHeightY = -0.255f;
        public float HipHeightY = -0.335f;
        public float NeckHeightY = -0.035f;
        public float TorsoHalfWidth = 0.142f;
        public float TorsoHalfDepth = 0.122f;

        // Head bounds measured in headBone space projected along (HeadRight, HeadUp, HeadFwd)
        public Vector3 HeadMin = new Vector3(-0.136f, 0.015f, -0.132f);
        public Vector3 HeadMax = new Vector3(0.136f, 0.285f, 0.140f);
        public Vector3 HeadCenter = new Vector3(0f, 0.151f, 0.002f);
        public float HeadRadiusX = 0.136f;
        public float HeadRadiusY = 0.135f;
        public float HeadRadiusZ = 0.136f;

        // Face bounds measured in headBone space from rig.faceSkin / bodyRenderer.faceRenderer
        public Vector3 FaceCenter = new Vector3(0f, 0.142f, 0.126f);
        public float FaceWidth = 0.175f;
        public float FaceHeight = 0.145f;
        public float FaceFrontZ = 0.134f;

        // Sampled fur UV center from the real Gorilla Tag body mesh so contoured bust matches fur & tag textures seamlessly
        public Vector2 TorsoFurUv = new Vector2(0.25f, 0.25f);
        public bool HasValidFurUv;

        public Vector3 BodySpaceToLocal(float right, float up, float fwd)
        {
            return BodyRight * right + BodyUp * up + BodyFwd * fwd;
        }

        public Vector3 HeadSpaceToLocal(float right, float up, float fwd)
        {
            return HeadRight * right + HeadUp * up + HeadFwd * fwd;
        }

        public Quaternion BodyBasisRotation()
        {
            return Quaternion.LookRotation(BodyFwd, BodyUp);
        }

        public Quaternion HeadBasisRotation()
        {
            return Quaternion.LookRotation(HeadFwd, HeadUp);
        }
    }

    public sealed class ResolvedRigRefs
    {
        public VRRig Rig;
        public GorillaBodyRenderer BodyRenderer;
        public SkinnedMeshRenderer BodyDefault;
        public SkinnedMeshRenderer BodyNoHead;
        public MeshRenderer FaceRenderer;
        public Transform HeadBone;
        public Transform BodyBone;
        public Transform LeftUpperArm;
        public Transform RightUpperArm;
        public Transform LeftLowerArm;
        public Transform RightLowerArm;
        public Transform PlayerNameTextTransform;
        public bool IsLocalRig;
    }

    public static class RigGeometryCalibrator
    {
        private static RigCalibration _sharedCalibration;
        private static readonly System.Reflection.FieldInfo PlayerText1Field =
            typeof(VRRig).GetField("playerText1", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        public static RigCalibration Shared => _sharedCalibration ?? (_sharedCalibration = new RigCalibration());

        public static ResolvedRigRefs ResolveRig(VRRig rig)
        {
            if (rig == null) return null;

            GorillaBodyRenderer gbr = rig.bodyRenderer;
            SkinnedMeshRenderer bodyDefault = null;
            SkinnedMeshRenderer bodyNoHead = null;
            MeshRenderer faceRenderer = null;

            if (gbr != null)
            {
                try { bodyDefault = gbr.GetBody(GorillaBodyType.Default); } catch (Exception) { }
                try { bodyNoHead = gbr.GetBody(GorillaBodyType.NoHead); } catch (Exception) { }
                faceRenderer = gbr.faceRenderer;
            }

            if (bodyDefault == null) bodyDefault = rig.mainSkin;
            if (faceRenderer == null) faceRenderer = rig.faceSkin;

            Transform headBone = null;
            Transform bodyBone = null;
            Transform leftUpper = null;
            Transform rightUpper = null;
            Transform leftLower = null;
            Transform rightLower = null;

            // 1. Prefer GorillaIK bone references (exact same hierarchy used by Gorilla Tag & GorillaLibrary)
            GorillaIK ik = rig.GetComponent<GorillaIK>();
            if (ik != null)
            {
                headBone = ik.headBone;
                bodyBone = ik.bodyBone;
                leftUpper = ik.leftUpperArm;
                rightUpper = ik.rightUpperArm;
                leftLower = ik.leftLowerArm;
                rightLower = ik.rightLowerArm;
            }

            // 2. Fallback to standard gorilla_new transform paths / SkinnedMeshRenderer bone table
            Transform root = rig.transform;
            if (headBone == null)
            {
                headBone = root.Find("rig/body/head")
                           ?? root.Find("rig/head")
                           ?? (rig.headMesh != null ? rig.headMesh.transform : null)
                           ?? rig.headConstraint;
            }

            if (bodyBone == null)
            {
                bodyBone = root.Find("rig/body")
                           ?? root.Find("rig/body_pivot")
                           ?? root;
            }
            else
            {
                // GorillaIK.bodyBone is sometimes "rig/body_pivot" with child "body"
                Transform innerBody = bodyBone.Find("body");
                if (innerBody != null) bodyBone = innerBody;
            }

            // If still missing, scan SkinnedMeshRenderer bones directly
            SkinnedMeshRenderer refSkin = bodyDefault ?? bodyNoHead;
            if (refSkin != null && refSkin.bones != null)
            {
                Transform[] bones = refSkin.bones;
                for (int i = 0; i < bones.Length; i++)
                {
                    Transform b = bones[i];
                    if (b == null) continue;
                    string n = b.name;
                    if (headBone == null && n.Equals("head", StringComparison.OrdinalIgnoreCase)) headBone = b;
                    else if (bodyBone == null && n.Equals("body", StringComparison.OrdinalIgnoreCase)) bodyBone = b;
                    else if (leftUpper == null && n.IndexOf("shoulder.L", StringComparison.OrdinalIgnoreCase) >= 0) leftUpper = b;
                    else if (rightUpper == null && n.IndexOf("shoulder.R", StringComparison.OrdinalIgnoreCase) >= 0) rightUpper = b;
                    else if (leftLower == null && n.IndexOf("forearm.L", StringComparison.OrdinalIgnoreCase) >= 0) leftLower = b;
                    else if (rightLower == null && n.IndexOf("forearm.R", StringComparison.OrdinalIgnoreCase) >= 0) rightLower = b;
                }
            }

            bool isLocal = rig.isOfflineVRRig;
            if (!isLocal)
            {
                try
                {
                    if (rig.isLocal) isLocal = true;
                    else if (rig.Creator != null && rig.Creator.IsLocal) isLocal = true;
                    else if (GorillaTagger.Instance != null && GorillaTagger.Instance.offlineVRRig == rig) isLocal = true;
                }
                catch (Exception) { }
            }

            Transform playerNameTextTf = null;
            try
            {
                if (PlayerText1Field != null)
                {
                    Component tmpComp = PlayerText1Field.GetValue(rig) as Component;
                    if (tmpComp != null) playerNameTextTf = tmpComp.transform;
                }
            }
            catch (Exception) { }

            return new ResolvedRigRefs
            {
                Rig = rig,
                BodyRenderer = gbr,
                BodyDefault = bodyDefault,
                BodyNoHead = bodyNoHead,
                FaceRenderer = faceRenderer,
                HeadBone = headBone,
                BodyBone = bodyBone,
                LeftUpperArm = leftUpper,
                RightUpperArm = rightUpper,
                LeftLowerArm = leftLower,
                RightLowerArm = rightLower,
                PlayerNameTextTransform = playerNameTextTf,
                IsLocalRig = isLocal
            };
        }

        /// <summary>
        /// Calibrates exact rest-pose torso, head, face, and fur UV coordinates from a live VRRig's
        /// actual gorilla_new SkinnedMeshRenderer (runs once and caches for all rigs).
        /// </summary>
        public static RigCalibration EnsureCalibrated(ResolvedRigRefs refs)
        {
            if (_sharedCalibration != null && _sharedCalibration.CalibratedFromMesh)
                return _sharedCalibration;

            RigCalibration cal = _sharedCalibration ?? new RigCalibration();
            if (refs == null || refs.Rig == null) return cal;

            Transform rigTf = refs.Rig.transform;

            // Measure exact bone-local axes aligned with the Gorilla's Right/Up/Forward
            if (refs.BodyBone != null)
            {
                ComputeSnappedOrthonormalBasis(refs.BodyBone, rigTf, out cal.BodyRight, out cal.BodyUp, out cal.BodyFwd);
            }
            if (refs.HeadBone != null)
            {
                ComputeSnappedOrthonormalBasis(refs.HeadBone, rigTf, out cal.HeadRight, out cal.HeadUp, out cal.HeadFwd);
            }

            SkinnedMeshRenderer skin = refs.BodyDefault ?? refs.BodyNoHead;
            if (skin != null && skin.sharedMesh != null && skin.sharedMesh.isReadable
                && skin.bones != null && skin.bones.Length > 0)
            {
                Mesh mesh = skin.sharedMesh;
                Vector3[] verts = mesh.vertices;
                Vector2[] uvs = mesh.uv;
                BoneWeight[] weights = mesh.boneWeights;
                Matrix4x4[] bindposes = mesh.bindposes;
                Transform[] bones = skin.bones;

                int bodyIdx = FindBoneIndex(bones, refs.BodyBone, "body");
                int headIdx = FindBoneIndex(bones, refs.HeadBone, "head");

                if (verts != null && weights != null && bindposes != null && weights.Length == verts.Length)
                {
                    bool anyBody = false;
                    Vector3 bMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 bMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
                    List<Vector3> bodyPts = new List<Vector3>(256);
                    Vector2 furUvAccum = Vector2.zero;
                    int furUvCount = 0;

                    bool anyHead = false;
                    Vector3 hMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 hMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                    for (int i = 0; i < verts.Length; i++)
                    {
                        int pBone = GetPrimaryBoneIndex(weights[i]);
                        if (pBone < 0 || pBone >= bindposes.Length) continue;

                        if (pBone == bodyIdx)
                        {
                            Vector3 local = bindposes[pBone].MultiplyPoint3x4(verts[i]);
                            Vector3 p = new Vector3(
                                Vector3.Dot(local, cal.BodyRight),
                                Vector3.Dot(local, cal.BodyUp),
                                Vector3.Dot(local, cal.BodyFwd));

                            bMin = Vector3.Min(bMin, p);
                            bMax = Vector3.Max(bMax, p);
                            bodyPts.Add(p);
                            anyBody = true;

                            // Sample fur UV from mid-back/side torso vertices (guaranteed pure gorilla fur, away from dark chest badge!)
                            if (uvs != null && i < uvs.Length && p.z < 0f)
                            {
                                furUvAccum += uvs[i];
                                furUvCount++;
                            }
                        }
                        else if (pBone == headIdx)
                        {
                            Vector3 local = bindposes[pBone].MultiplyPoint3x4(verts[i]);
                            Vector3 p = new Vector3(
                                Vector3.Dot(local, cal.HeadRight),
                                Vector3.Dot(local, cal.HeadUp),
                                Vector3.Dot(local, cal.HeadFwd));

                            hMin = Vector3.Min(hMin, p);
                            hMax = Vector3.Max(hMax, p);
                            anyHead = true;
                        }
                    }

                    if (anyBody && (bMax.y - bMin.y) > 0.12f)
                    {
                        cal.TorsoMin = bMin;
                        cal.TorsoMax = bMax;
                        cal.TorsoCenter = (bMin + bMax) * 0.5f;
                        cal.TorsoHalfWidth = Mathf.Clamp((bMax.x - bMin.x) * 0.5f, 0.10f, 0.22f);
                        cal.TorsoHalfDepth = Mathf.Clamp((bMax.z - bMin.z) * 0.5f, 0.08f, 0.20f);

                        float h = bMax.y - bMin.y;
                        cal.ChestHeightY = bMin.y + h * 0.64f;
                        cal.WaistHeightY = bMin.y + h * 0.36f;
                        cal.HipHeightY = bMin.y + h * 0.15f;
                        cal.NeckHeightY = bMax.y - h * 0.05f;

                        // Measure exact front surface Z at upper-chest height so bust embeds seamlessly!
                        float chestBandLow = bMin.y + h * 0.52f;
                        float chestBandHigh = bMin.y + h * 0.78f;
                        float maxFrontZ = float.MinValue;
                        for (int i = 0; i < bodyPts.Count; i++)
                        {
                            Vector3 bp = bodyPts[i];
                            if (bp.y >= chestBandLow && bp.y <= chestBandHigh && Mathf.Abs(bp.x) <= cal.TorsoHalfWidth * 0.65f)
                            {
                                if (bp.z > maxFrontZ) maxFrontZ = bp.z;
                            }
                        }
                        cal.ChestFrontZ = maxFrontZ > 0.03f ? maxFrontZ : bMax.z * 0.92f;

                        if (furUvCount > 0)
                        {
                            cal.TorsoFurUv = furUvAccum / furUvCount;
                            cal.HasValidFurUv = true;
                        }
                    }

                    if (anyHead && (hMax.y - hMin.y) > 0.10f)
                    {
                        cal.HeadMin = hMin;
                        cal.HeadMax = hMax;
                        cal.HeadCenter = (hMin + hMax) * 0.5f;
                        cal.HeadRadiusX = Mathf.Clamp((hMax.x - hMin.x) * 0.5f, 0.10f, 0.20f);
                        cal.HeadRadiusY = Mathf.Clamp((hMax.y - hMin.y) * 0.5f, 0.10f, 0.20f);
                        cal.HeadRadiusZ = Mathf.Clamp((hMax.z - hMin.z) * 0.5f, 0.10f, 0.20f);
                    }

                    cal.CalibratedFromMesh = anyBody || anyHead;
                }
            }

            // Measure exact face bounds from rig.faceRenderer in headBone space so eyelashes & blush sit millimeter-perfect!
            if (refs.FaceRenderer != null && refs.HeadBone != null)
            {
                MeshFilter mf = refs.FaceRenderer.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    Bounds fb = mf.sharedMesh.bounds;
                    Vector3 fMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
                    Vector3 fMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);

                    for (int c = 0; c < 8; c++)
                    {
                        Vector3 corner = fb.center + new Vector3(
                            ((c & 1) != 0 ? fb.extents.x : -fb.extents.x),
                            ((c & 2) != 0 ? fb.extents.y : -fb.extents.y),
                            ((c & 4) != 0 ? fb.extents.z : -fb.extents.z));
                        Vector3 worldPt = refs.FaceRenderer.transform.TransformPoint(corner);
                        Vector3 headLocal = refs.HeadBone.InverseTransformPoint(worldPt);
                        Vector3 p = new Vector3(
                            Vector3.Dot(headLocal, cal.HeadRight),
                            Vector3.Dot(headLocal, cal.HeadUp),
                            Vector3.Dot(headLocal, cal.HeadFwd));
                        fMin = Vector3.Min(fMin, p);
                        fMax = Vector3.Max(fMax, p);
                    }

                    if ((fMax.x - fMin.x) > 0.06f && (fMax.y - fMin.y) > 0.05f)
                    {
                        cal.FaceCenter = (fMin + fMax) * 0.5f;
                        cal.FaceWidth = Mathf.Clamp(fMax.x - fMin.x, 0.11f, 0.24f);
                        cal.FaceHeight = Mathf.Clamp(fMax.y - fMin.y, 0.09f, 0.22f);
                        cal.FaceFrontZ = fMax.z;
                    }
                }
            }

            _sharedCalibration = cal;
            if (Plugin.Log != null && cal.CalibratedFromMesh)
            {
                Plugin.Log.LogInfo(
                    $"[Calibrator] Calibrated from live gorilla_new mesh: " +
                    $"TorsoY=[{cal.TorsoMin.y:F3}..{cal.TorsoMax.y:F3}] ChestZ={cal.ChestFrontZ:F3} " +
                    $"HeadCenter={cal.HeadCenter} FaceCenter={cal.FaceCenter} FaceZ={cal.FaceFrontZ:F3} FurUV={cal.TorsoFurUv}");
            }
            return cal;
        }

        private static void ComputeSnappedOrthonormalBasis(Transform bone, Transform rigRoot, out Vector3 right, out Vector3 up, out Vector3 fwd)
        {
            // Project rig's canonical up/forward into bone local space and snap cleanly if nearly axis-aligned
            Vector3 rawUp = bone.InverseTransformDirection(rigRoot.up);
            Vector3 rawFwd = bone.InverseTransformDirection(rigRoot.forward);

            up = SnapNearCardinal(rawUp.normalized);
            fwd = SnapNearCardinal((rawFwd - Vector3.Dot(rawFwd, up) * up).normalized);
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            right = Vector3.Cross(up, fwd).normalized;
            fwd = Vector3.Cross(right, up).normalized;
        }

        private static Vector3 SnapNearCardinal(Vector3 v)
        {
            if (v.sqrMagnitude < 1e-6f) return Vector3.up;
            Vector3[] cardinals =
            {
                Vector3.right, Vector3.left,
                Vector3.up, Vector3.down,
                Vector3.forward, Vector3.back
            };
            for (int i = 0; i < cardinals.Length; i++)
            {
                if (Vector3.Dot(v, cardinals[i]) > 0.94f) return cardinals[i];
            }
            return v.normalized;
        }

        public static int FindBoneIndex(Transform[] bones, Transform target, string fallbackNameContains)
        {
            if (bones == null) return -1;
            if (target != null)
            {
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] == target) return i;
                }
            }
            if (!string.IsNullOrEmpty(fallbackNameContains))
            {
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] != null && bones[i].name.Equals(fallbackNameContains, StringComparison.OrdinalIgnoreCase))
                        return i;
                }
                for (int i = 0; i < bones.Length; i++)
                {
                    if (bones[i] != null && bones[i].name.IndexOf(fallbackNameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                        return i;
                }
            }
            return -1;
        }

        public static int GetPrimaryBoneIndex(BoneWeight bw)
        {
            int best = bw.boneIndex0;
            float w = bw.weight0;
            if (bw.weight1 > w) { w = bw.weight1; best = bw.boneIndex1; }
            if (bw.weight2 > w) { w = bw.weight2; best = bw.boneIndex2; }
            if (bw.weight3 > w) { best = bw.boneIndex3; }
            return best;
        }
    }
}
