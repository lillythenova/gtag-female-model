using System;
using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Clean per-VRRig controller that swaps Gorilla Tag's stock SkinnedMeshRenderer meshes
    /// (bodyDefault + bodyNoHead) to our Blender-edited female Gorilla Tag mesh, drives Cup Size /
    /// Waist / subtle GPU BlendShape Jiggle Physics, conforms all in-game shirts, jackets & GorillaShirts,
    /// and keeps the chest nameplate & chest badges cleanly in front.
    /// Zero procedural add-on meshes, zero face modifications.
    /// </summary>
    public sealed class FemaleModelRig : MonoBehaviour
    {
        private VRRig _rig;
        private ResolvedRigRefs _refs;
        private RigCalibration _cal;
        private FemaleModelProfile _profile = FemaleModelProfile.CreateDefault();
        private bool _hasAppliedProfile;
        private bool _isInitialized;

        // Saved untouched original meshes for 100% clean restoration
        private Mesh _origBodyDefaultMesh;
        private Mesh _origBodyNoHeadMesh;
        private Mesh _appliedBodyDefaultMesh;
        private Mesh _appliedBodyNoHeadMesh;
        private bool _usingEditedDefaultFbx;
        private bool _usingEditedHeadlessFbx;
        private bool _loggedDefaultSwap;
        private bool _loggedHeadlessSwap;
        private bool _subscribedCosmeticsEvent;

        private readonly BlendShapeJiggleSolver _jiggleSolver = new BlendShapeJiggleSolver();
        private readonly ClothingCompatibilityAdapter _clothing = new ClothingCompatibilityAdapter();

        public FemaleModelProfile CurrentProfile => _profile;
        public bool IsLocalRig => _refs != null && _refs.IsLocalRig;

        public void Initialize(VRRig rig)
        {
            if (_isInitialized && _rig == rig) return;
            _rig = rig;
            _refs = RigGeometryCalibrator.ResolveRig(rig);
            if (_refs == null || _refs.BodyBone == null) return;

            _cal = RigGeometryCalibrator.EnsureCalibrated(_refs);
            EditedGorillaMeshLoader.EnsureLoaded();

            if (!_subscribedCosmeticsEvent && _rig != null)
            {
                try
                {
                    _rig.OnCosmeticsActivated += OnRigCosmeticsActivated;
                    _subscribedCosmeticsEvent = true;
                }
                catch (Exception) { }
            }

            _isInitialized = true;
            ApplyProfile(_profile, forceRebuild: true);
        }

        private void OnRigCosmeticsActivated(VRRig _)
        {
            _clothing.ForceRescanSoon();
        }

        public void ApplyProfile(FemaleModelProfile profile, bool forceRebuild = false)
        {
            FemaleModelProfile clean = profile.Sanitize();
            bool sculptChanged = forceRebuild || !_hasAppliedProfile || !_profile.SameBodySculptAs(clean);
            _profile = clean;
            _hasAppliedProfile = true;

            if (!_isInitialized)
            {
                if (_rig != null) Initialize(_rig);
                if (!_isInitialized) return;
            }

            if (!_profile.Enabled)
            {
                RestoreBaseMeshes();
                _clothing.RestoreAll();
                ResetJiggle();
                return;
            }

            EnsureFemaleMeshesAssigned(forceRebuild: sculptChanged);
            ApplyMorphBlendShapes();
            _clothing.ForceRescanSoon();
        }

        public void OnRigColorUpdated(Color newColor)
        {
            // Stock Gorilla Tag / GorillaSkin materials tint our edited mesh natively!
        }

        public void OnCosmeticsChanged()
        {
            _clothing.ForceRescanSoon();
        }

        private void LateUpdate()
        {
            if (!_isInitialized || _rig == null || _refs == null) return;
            if (!_rig.gameObject.activeInHierarchy) return;
            if (!_profile.Enabled) return;

            // 1. Keep our Blender-edited female Gorilla meshes active (or sculpt custom GorillaSkin body meshes!)
            EnsureFemaleMeshesAssigned(forceRebuild: false);

            // 2. Automatically fit all shirts, jackets, GorillaShirts, and sleeves
            _clothing.UpdateCompatibility(_refs, _cal, _profile);

            // 3. Keep chest nameplate & chest badges cleanly on top EVERY frame after Gorilla Tag updates anchors
            _clothing.ApplyAnchorOffsetsLateUpdate(_refs, _cal, _profile);

            // 4. Drive Cup Size / Waist / Shoulders BlendShapes (with automatic anti-clip under garments)
            ApplyMorphBlendShapes();

            // 5. Step subtle natural GPU BlendShape Jiggle Physics (bodyDefault + first-person bodyNoHead + conformed shirts!)
            float dt = Time.deltaTime;
            bool jiggleOn = _profile.JigglePhysicsEnabled;
            float strength = _profile.PhysicsStrength;
            float clearance = _clothing.BodyChestClearanceMultiplier;
            // Suppress jiggle completely when bare chest is hidden behind a rigid/unreadable garment;
            // keep full natural subtle travel when bare OR wearing a conformed shirt/jacket (body & shirt move in lockstep!)
            float jiggleChestFactor = clearance <= 0.05f ? 0f : _profile.ChestSize;

            float bustY = _cal.TorsoMin.y + 0.240f; // Matches exact Blender v16b bust center (z = -0.024)
            float bustZ = _cal.ChestFrontZ + 0.025f;
            Vector3 anchorL = _cal.BodySpaceToLocal(-0.056f, bustY, bustZ);
            Vector3 anchorR = _cal.BodySpaceToLocal(+0.056f, bustY, bustZ);

            _jiggleSolver.Step(
                dt,
                enabled: jiggleOn,
                strength: strength,
                chestScaleFactor: jiggleChestFactor,
                bodyBone: _refs.BodyBone,
                basisRight: _cal.BodyRight,
                basisUp: _cal.BodyUp,
                basisFwd: _cal.BodyFwd,
                localAnchorL: anchorL,
                localAnchorR: anchorR);

            if (_usingEditedDefaultFbx && _refs.BodyDefault != null)
                _jiggleSolver.ApplyToRenderer(_refs.BodyDefault);
            if (_usingEditedHeadlessFbx && _refs.BodyNoHead != null)
                _jiggleSolver.ApplyToRenderer(_refs.BodyNoHead);

            _clothing.ApplyLiveJiggle(_jiggleSolver, jiggleOn && strength > 0.01f);
        }

        private void EnsureFemaleMeshesAssigned(bool forceRebuild)
        {
            if (_refs == null || _cal == null) return;

            ApplyToSkin(
                _refs.BodyDefault,
                EditedGorillaMeshLoader.FemaleDefaultMesh,
                EditedGorillaMeshLoader.ExpectedDefaultBones,
                EditedGorillaMeshLoader.ExpectedDefaultSubmeshes,
                ref _origBodyDefaultMesh,
                ref _appliedBodyDefaultMesh,
                ref _usingEditedDefaultFbx,
                ref _loggedDefaultSwap,
                forceRebuild);

            if (_refs.BodyNoHead != null && _refs.BodyNoHead != _refs.BodyDefault)
            {
                ApplyToSkin(
                    _refs.BodyNoHead,
                    EditedGorillaMeshLoader.FemaleHeadlessMesh,
                    EditedGorillaMeshLoader.ExpectedHeadlessBones,
                    EditedGorillaMeshLoader.ExpectedHeadlessSubmeshes,
                    ref _origBodyNoHeadMesh,
                    ref _appliedBodyNoHeadMesh,
                    ref _usingEditedHeadlessFbx,
                    ref _loggedHeadlessSwap,
                    forceRebuild);
            }
        }

        private void ApplyToSkin(
            SkinnedMeshRenderer skin,
            Mesh editedFbxMesh,
            int expectedBones,
            int expectedSubmeshes,
            ref Mesh origMesh,
            ref Mesh appliedMesh,
            ref bool usingEditedFbx,
            ref bool loggedFlag,
            bool forceRebuild)
        {
            if (skin == null || skin.sharedMesh == null) return;

            Mesh current = skin.sharedMesh;
            if (current != appliedMesh && !EditedGorillaMeshLoader.IsEditedFemaleMesh(current) && !BodyMeshSculptor.IsSculptedMesh(current))
            {
                origMesh = current;
                appliedMesh = null;
                usingEditedFbx = false;
                forceRebuild = true;
            }

            if (origMesh == null) return;

            bool isStockGorillaMesh = editedFbxMesh != null
                && skin.bones != null && skin.bones.Length == expectedBones
                && origMesh.subMeshCount == expectedSubmeshes
                && (origMesh.name.IndexOf("gorilla", StringComparison.OrdinalIgnoreCase) >= 0);

            if (isStockGorillaMesh)
            {
                if (skin.sharedMesh != editedFbxMesh)
                {
                    skin.sharedMesh = editedFbxMesh;
                    skin.localBounds = editedFbxMesh.bounds;
                    if (IsLocalRig && !loggedFlag)
                    {
                        loggedFlag = true;
                        Plugin.Log?.LogInfo($"[FemaleModelRig] Applied '{editedFbxMesh.name}' to '{skin.name}' (bones={skin.bones.Length}, submeshes={editedFbxMesh.subMeshCount}, bs={editedFbxMesh.blendShapeCount}).");
                    }
                }
                appliedMesh = editedFbxMesh;
                usingEditedFbx = true;
                return;
            }

            // Custom full-body GorillaSkin mesh swap (e.g. full-body jacket/suit cosmetic!)
            usingEditedFbx = false;
            if (forceRebuild || appliedMesh == null || EditedGorillaMeshLoader.IsEditedFemaleMesh(appliedMesh))
            {
                if (GpuMeshExtractor.TryGetReadableMesh(origMesh, out Mesh readable, out bool pending))
                {
                    Mesh sculpted = BodyMeshSculptor.GetOrCreateSculptedBodyMesh(readable, skin.bones, _refs, _cal, _profile);
                    if (sculpted != null)
                    {
                        appliedMesh = sculpted;
                        skin.sharedMesh = sculpted;
                        skin.localBounds = sculpted.bounds;
                    }
                }
            }
            else if (skin.sharedMesh != appliedMesh)
            {
                skin.sharedMesh = appliedMesh;
            }
        }

        private void ApplyMorphBlendShapes()
        {
            float clearance = _clothing.BodyChestClearanceMultiplier;
            float effectiveChest = Mathf.Clamp(_profile.ChestSize * clearance, 0f, 1.38f);
            // Drive WaistCurve directly 0..100% from the user's Waist slider so 0% = vanilla straight & 100% = full hourglass!
            float waistW = Mathf.Clamp(_profile.WaistTaper * 100f, 0f, 100f);
            float slimW = Mathf.Clamp(_profile.ShoulderSlim * 100f, 0f, 100f);

            if (_usingEditedDefaultFbx && _refs.BodyDefault != null)
                SetMorphWeights(_refs.BodyDefault, effectiveChest, waistW, slimW);
            if (_usingEditedHeadlessFbx && _refs.BodyNoHead != null)
                SetMorphWeights(_refs.BodyNoHead, effectiveChest, waistW, slimW);
        }

        private static void SetMorphWeights(SkinnedMeshRenderer smr, float effectiveChest, float waistW, float slimW)
        {
            if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount <= EditedGorillaMeshLoader.BsShoulderSlim)
                return;

            // Zero all 7 individually modeled cup BlendShapes (Cup_AA .. Cup_E), then drive the exact
            // cup shape (or smooth piecewise blend between adjacent modeled cups when tucked under clothing).
            for (int c = 0; c < EditedGorillaMeshLoader.CupBlendShapeCount; c++)
                smr.SetBlendShapeWeight(EditedGorillaMeshLoader.BsCupAA + c, 0f);

            float[] knots = FemaleModelProfile.CupSizeValues; // [0:Flat, 1:AA, 2:A, 3:B, 4:C, 5:D, 6:DD, 7:E]
            if (effectiveChest > 0.001f)
            {
                if (effectiveChest >= knots[knots.Length - 1] - 0.001f)
                {
                    smr.SetBlendShapeWeight(EditedGorillaMeshLoader.BsCupE, 100f);
                }
                else
                {
                    // Find bracketing interval [knots[k], knots[k+1]]
                    int k = 0;
                    while (k < knots.Length - 2 && effectiveChest > knots[k + 1])
                        k++;

                    float span = Mathf.Max(0.0001f, knots[k + 1] - knots[k]);
                    float t = Mathf.Clamp01((effectiveChest - knots[k]) / span);

                    // knot index 0 is Flat (Basis = no cup shape key); knot index i >= 1 maps to BsCupAA + (i - 1)
                    if (k >= 1)
                        smr.SetBlendShapeWeight(EditedGorillaMeshLoader.BsCupAA + (k - 1), (1f - t) * 100f);
                    smr.SetBlendShapeWeight(EditedGorillaMeshLoader.BsCupAA + k, t * 100f);
                }
            }

            smr.SetBlendShapeWeight(EditedGorillaMeshLoader.BsWaistCurve, waistW);
            smr.SetBlendShapeWeight(EditedGorillaMeshLoader.BsShoulderSlim, slimW);
        }

        private void RestoreBaseMeshes()
        {
            if (_refs == null) return;
            if (_refs.BodyDefault != null && _origBodyDefaultMesh != null
                && (_refs.BodyDefault.sharedMesh == _appliedBodyDefaultMesh
                    || EditedGorillaMeshLoader.IsEditedFemaleMesh(_refs.BodyDefault.sharedMesh)
                    || BodyMeshSculptor.IsSculptedMesh(_refs.BodyDefault.sharedMesh)))
            {
                _refs.BodyDefault.sharedMesh = _origBodyDefaultMesh;
                _refs.BodyDefault.localBounds = _origBodyDefaultMesh.bounds;
            }
            if (_refs.BodyNoHead != null && _origBodyNoHeadMesh != null
                && (_refs.BodyNoHead.sharedMesh == _appliedBodyNoHeadMesh
                    || EditedGorillaMeshLoader.IsEditedFemaleMesh(_refs.BodyNoHead.sharedMesh)
                    || BodyMeshSculptor.IsSculptedMesh(_refs.BodyNoHead.sharedMesh)))
            {
                _refs.BodyNoHead.sharedMesh = _origBodyNoHeadMesh;
                _refs.BodyNoHead.localBounds = _origBodyNoHeadMesh.bounds;
            }
            _appliedBodyDefaultMesh = null;
            _appliedBodyNoHeadMesh = null;
            _usingEditedDefaultFbx = false;
            _usingEditedHeadlessFbx = false;
        }

        private void ResetJiggle()
        {
            _jiggleSolver.ResetImmediate();
            if (_usingEditedDefaultFbx && _refs != null && _refs.BodyDefault != null)
                _jiggleSolver.ApplyToRenderer(_refs.BodyDefault);
            if (_usingEditedHeadlessFbx && _refs != null && _refs.BodyNoHead != null)
                _jiggleSolver.ApplyToRenderer(_refs.BodyNoHead);
        }

        public void RestoreAndDestroy()
        {
            RestoreBaseMeshes();
            _clothing.RestoreAll();
            _isInitialized = false;
            Destroy(this);
        }

        private void OnDestroy()
        {
            if (_subscribedCosmeticsEvent && _rig != null)
            {
                try { _rig.OnCosmeticsActivated -= OnRigCosmeticsActivated; } catch (Exception) { }
                _subscribedCosmeticsEvent = false;
            }
            RestoreBaseMeshes();
            _clothing.RestoreAll();
        }
    }
}
