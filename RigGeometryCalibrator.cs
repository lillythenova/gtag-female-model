using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Runtime bone and torso bounds calibrated once from Gorilla Tag's live gorilla_new mesh.
    /// </summary>
    public sealed class RigCalibration
    {
        public bool CalibratedFromMesh;

        public Vector3 BodyRight = Vector3.right;
        public Vector3 BodyUp = Vector3.up;
        public Vector3 BodyFwd = Vector3.forward;

        public Vector3 HeadRight = Vector3.right;
        public Vector3 HeadUp = Vector3.up;
        public Vector3 HeadFwd = Vector3.forward;

        public Vector3 TorsoMin = new Vector3(-0.145f, -0.385f, -0.130f);
        public Vector3 TorsoMax = new Vector3(0.145f, -0.025f, 0.125f);
        public Vector3 TorsoCenter = new Vector3(0f, -0.215f, -0.005f);
        public float ChestFrontZ = 0.118f;
        public float TorsoHalfWidth = 0.142f;

        public Vector3 HeadMin = new Vector3(-0.136f, 0.015f, -0.132f);
        public Vector3 HeadMax = new Vector3(0.136f, 0.285f, 0.140f);

        public Vector3 BodySpaceToLocal(float right, float up, float fwd)
        {
            return BodyRight * right + BodyUp * up + BodyFwd * fwd;
        }

        public Vector3 HeadSpaceToLocal(float right, float up, float fwd)
        {
            return HeadRight * right + HeadUp * up + HeadFwd * fwd;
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
        private static readonly FieldInfo PlayerText1Field =
            typeof(VRRig).GetField("playerText1", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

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
                Transform innerBody = bodyBone.Find("body");
                if (innerBody != null) bodyBone = innerBody;
            }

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
                if (PlayerText1Field != null && PlayerText1Field.GetValue(rig) is Component tmpComp)
                    playerNameTextTf = tmpComp.transform;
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

        public static RigCalibration EnsureCalibrated(ResolvedRigRefs refs)
        {
            if (_sharedCalibration != null && _sharedCalibration.CalibratedFromMesh)
                return _sharedCalibration;

            RigCalibration cal = _sharedCalibration ?? new RigCalibration();
            if (refs == null || refs.Rig == null) return cal;

            Transform rigTf = refs.Rig.transform;
            if (refs.BodyBone != null)
                ComputeSnappedOrthonormalBasis(refs.BodyBone, rigTf, out cal.BodyRight, out cal.BodyUp, out cal.BodyFwd);
            if (refs.HeadBone != null)
                ComputeSnappedOrthonormalBasis(refs.HeadBone, rigTf, out cal.HeadRight, out cal.HeadUp, out cal.HeadFwd);

            SkinnedMeshRenderer skin = refs.BodyDefault ?? refs.BodyNoHead;
            if (skin != null && skin.sharedMesh != null && skin.sharedMesh.isReadable
                && skin.bones != null && skin.bones.Length > 0)
            {
                Mesh mesh = skin.sharedMesh;
                Vector3[] verts = mesh.vertices;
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

                        float h = bMax.y - bMin.y;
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
                    }

                    if (anyHead && (hMax.y - hMin.y) > 0.10f)
                    {
                        cal.HeadMin = hMin;
                        cal.HeadMax = hMax;
                    }

                    cal.CalibratedFromMesh = anyBody || anyHead;
                }
            }

            _sharedCalibration = cal;
            if (Plugin.Log != null && cal.CalibratedFromMesh)
            {
                Plugin.Log.LogInfo(
                    $"[Calibrator] TorsoY=[{cal.TorsoMin.y:F3}..{cal.TorsoMax.y:F3}] ChestZ={cal.ChestFrontZ:F3}");
            }
            return cal;
        }

        private static void ComputeSnappedOrthonormalBasis(Transform bone, Transform rigRoot, out Vector3 right, out Vector3 up, out Vector3 fwd)
        {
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
            Vector3[] cardinals = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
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
                    if (bones[i] == target) return i;
            }
            if (!string.IsNullOrEmpty(fallbackNameContains))
            {
                for (int i = 0; i < bones.Length; i++)
                    if (bones[i] != null && bones[i].name.Equals(fallbackNameContains, StringComparison.OrdinalIgnoreCase))
                        return i;
                for (int i = 0; i < bones.Length; i++)
                    if (bones[i] != null && bones[i].name.IndexOf(fallbackNameContains, StringComparison.OrdinalIgnoreCase) >= 0)
                        return i;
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
