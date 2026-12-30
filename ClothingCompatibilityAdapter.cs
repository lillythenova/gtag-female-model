using System;
using System.Collections.Generic;
using GorillaNetworking;
using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Automatically fits ALL in-game shirts, jackets, coats, sweaters, vests, GorillaShirts,
    /// chest nameplates, and chest badges cleanly onto the female Gorilla model:
    /// 1. Conforms both readable AND non-readable SkinnedMeshRenderer jackets/coats/sweaters
    ///    (via GpuMeshExtractor + IntersectsTorsoEnvelope so wide-sleeved jackets are NEVER skipped!).
    /// 2. Conforms MeshFilter shirts, GorillaShirts, pockets/collars/buttons, and upper-arm sleeves.
    /// 3. Guarantees zero bust poke-through: tucks bare chest cleanly inside conformed shirts (78%)
    ///    and completely flush (0%) behind unreadable/rigid jackets or armor.
    /// 4. Drives synchronized subtle jiggle physics on conformed shirts & jackets.
    /// 5. Keeps chest NAMEPLATES (VRRigAnchorOverrides.nameTransform / nameTagAnchor) AND chest
    ///    BADGES (CurrentBadgeTransform / SHE/HE/THEY pronoun badges) cleanly in front every LateUpdate.
    /// </summary>
    public sealed class ClothingCompatibilityAdapter
    {
        public bool HasInGameShirt { get; private set; }
        public bool HasInGameShirtOrChest { get; private set; }
        public bool HasInGameBadge { get; private set; }
        public bool HasUnreadable3DTorsoGarment { get; private set; }
        public bool HasConformed3DShirt { get; private set; }

        /// <summary>
        /// Safe bare-body chest scale multiplier beneath clothing:
        /// - Unreadable jacket / armor / cardboard: 0.0 (bare chest stays flush inside -> ZERO clipping!)
        /// - In-game Shirt not yet conformed (loading / non-standard mount): 0.0 (ZERO clipping!)
        /// - Conformed shirt / jacket: 0.62 (garment shows full 100% Cup Size outside; bare body stays ~2.5cm safely tucked inside!)
        /// - Bare chest: 1.0 (full Cup Size!)
        /// </summary>
        public float BodyChestClearanceMultiplier
        {
            get
            {
                if (HasUnreadable3DTorsoGarment) return 0.0f;
                if (HasInGameShirt && !HasConformed3DShirt) return 0.0f;
                if (HasConformed3DShirt) return 0.62f;
                return 1.0f;
            }
        }

        private sealed class ConformedMeshEntry
        {
            public MeshFilter MeshFilter;
            public SkinnedMeshRenderer SkinnedRenderer;
            public Mesh OriginalMesh;
            public ConformedClothingResult Result;
            public Mesh SimpleMesh;
            public bool IsSleeve;
            public bool JiggleDirty;
            public Mesh ActiveMesh => Result != null ? Result.Mesh : SimpleMesh;
        }

        private sealed class AnchorOffsetState
        {
            public Transform LastParent;
            public Vector3 BaseLocalPos;
            public Vector3 LastWrittenLocalPos;
            public bool HasWritten;
        }

        private readonly Dictionary<int, ConformedMeshEntry> _conformedEntries = new Dictionary<int, ConformedMeshEntry>();
        private readonly Dictionary<Transform, AnchorOffsetState> _anchorOffsets = new Dictionary<Transform, AnchorOffsetState>();
        private readonly HashSet<Transform> _activeAnchorsThisFrame = new HashSet<Transform>();
        private readonly HashSet<MeshRenderer> _hiddenBelowCropRenderers = new HashSet<MeshRenderer>();
        private readonly HashSet<MeshRenderer> _keepHiddenThisScan = new HashSet<MeshRenderer>();
        private readonly List<MeshRenderer> _restoreRenderersScratch = new List<MeshRenderer>();
        private readonly List<int> _staleIds = new List<int>();
        private readonly List<Transform> _staleAnchors = new List<Transform>();
        private readonly HashSet<string> _loggedGarments = new HashSet<string>();

        private float _nextScanTime;
        private FemaleModelProfile _lastAdaptedProfile;
        private bool _hasLastProfile;

        public void ForceRescanSoon()
        {
            _nextScanTime = 0f;
        }

        public void UpdateCompatibility(
            ResolvedRigRefs refs,
            RigCalibration cal,
            FemaleModelProfile profile)
        {
            if (refs == null || refs.Rig == null || cal == null) return;

            bool profileSculptChanged = !_hasLastProfile || !_lastAdaptedProfile.SameBodySculptAs(profile);
            if (!profileSculptChanged && Time.time < _nextScanTime)
            {
                return;
            }
            _nextScanTime = Time.time + 0.35f;
            _lastAdaptedProfile = profile;
            _hasLastProfile = true;

            RefreshCosmeticCategories(refs.Rig);

            if (!profile.Enabled)
            {
                RestoreAll();
                return;
            }

            if (refs.BodyBone != null)
            {
                ScanAndConformAllClothing(refs, cal, profile, profileSculptChanged);
            }
        }

        /// <summary>
        /// Runs EVERY LateUpdate AFTER Gorilla Tag's UpdateName / UpdateBadge / GorillaShirts so the chest
        /// nameplate and chest badges always sit cleanly ON TOP of the chest, shirts, and jackets without drifting!
        /// </summary>
        public void ApplyAnchorOffsetsLateUpdate(ResolvedRigRefs refs, RigCalibration cal, FemaleModelProfile profile)
        {
            if (refs == null || refs.Rig == null || refs.BodyBone == null || cal == null) return;

            if (!profile.Enabled || profile.ChestSize <= 0.02f || BodyChestClearanceMultiplier <= 0.02f)
            {
                RestoreAllAnchors();
                return;
            }

            bool wearingGarment = HasConformed3DShirt || HasInGameShirtOrChest;
            // Exact millimeter clearance for Blender v16b teardrop bust + conformed shirt/jacket/hoodie fabric!
            float cupProj = BodyMeshSculptor.EvalExactCupProjection(profile.ChestSize);
            float badgePush = Mathf.Clamp(cupProj + (wearingGarment ? 0.022f : 0.010f), 0f, 0.088f);
            float namePush  = Mathf.Clamp(cupProj + (wearingGarment ? 0.025f : 0.012f), 0f, 0.092f);

            _activeAnchorsThisFrame.Clear();
            VRRigAnchorOverrides overrides = refs.Rig.GetComponent<VRRigAnchorOverrides>();

            // 1. CHEST NAMEPLATE (VRRigAnchorOverrides.nameTransform + VRRig.playerText1 + VRRig.nameTagAnchor)
            if (overrides != null)
            {
                if (overrides.nameTransform != null && overrides.nameTransform.gameObject.activeInHierarchy)
                {
                    _activeAnchorsThisFrame.Add(overrides.nameTransform);
                    ApplyTrackedForwardOffset(overrides.nameTransform, refs.BodyBone, cal.BodyFwd, namePush);
                }

                // 2. CURRENT CHEST BADGE (VRRigAnchorOverrides.CurrentBadgeTransform — covers SHE/HE/THEY & ALL badges!)
                Transform curBadge = overrides.CurrentBadgeTransform;
                if (curBadge != null && curBadge.gameObject.activeInHierarchy)
                {
                    _activeAnchorsThisFrame.Add(curBadge);
                    ApplyTrackedForwardOffset(curBadge, refs.BodyBone, cal.BodyFwd, badgePush);
                }

                // Catch any active small badge child directly under chestDefaultTransform not already tracked
                if (overrides.chestDefaultTransform != null)
                {
                    Transform chestAnchor = overrides.chestDefaultTransform;
                    float rigScale = Mathf.Max(0.25f, refs.BodyBone.lossyScale.y);
                    for (int i = 0; i < chestAnchor.childCount; i++)
                    {
                        Transform child = chestAnchor.GetChild(i);
                        if (child == null || !child.gameObject.activeInHierarchy) continue;
                        if (IsRelatedToAnyTracked(child)) continue;
                        string low = child.name.ToLowerInvariant();
                        if (low.Contains("slingshot") || low.Contains("collider") || low.Contains("trigger")) continue;
                        Renderer r = child.GetComponentInChildren<Renderer>(false);
                        if (r != null)
                        {
                            float dim = Mathf.Max(r.bounds.size.x, Mathf.Max(r.bounds.size.y, r.bounds.size.z)) / rigScale;
                            if (dim > 0.22f) continue;
                        }
                        _activeAnchorsThisFrame.Add(child);
                        ApplyTrackedForwardOffset(child, refs.BodyBone, cal.BodyFwd, badgePush);
                    }
                }
            }

            // Explicit VRRig.playerText1 fallback if not already parented under overrides.nameTransform!
            if (refs.PlayerNameTextTransform != null && refs.PlayerNameTextTransform.gameObject.activeInHierarchy)
            {
                Transform pt = refs.PlayerNameTextTransform;
                if (!IsRelatedToAnyTracked(pt) && pt != refs.BodyBone)
                {
                    _activeAnchorsThisFrame.Add(pt);
                    ApplyTrackedForwardOffset(pt, refs.BodyBone, cal.BodyFwd, namePush);
                }
            }

            // Fallback if nameTagAnchor on VRRig is distinct from overrides.nameTransform & playerText1
            if (refs.Rig.nameTagAnchor != null && refs.Rig.nameTagAnchor.activeInHierarchy)
            {
                Transform nt = refs.Rig.nameTagAnchor.transform;
                if (!IsRelatedToAnyTracked(nt) && nt != refs.BodyBone)
                {
                    _activeAnchorsThisFrame.Add(nt);
                    ApplyTrackedForwardOffset(nt, refs.BodyBone, cal.BodyFwd, namePush);
                }
            }

            // Restore any unequipped/inactive anchor cleanly
            _staleAnchors.Clear();
            foreach (var kv in _anchorOffsets)
            {
                if (kv.Key == null || !_activeAnchorsThisFrame.Contains(kv.Key))
                    _staleAnchors.Add(kv.Key);
            }
            for (int i = 0; i < _staleAnchors.Count; i++)
            {
                Transform tf = _staleAnchors[i];
                if (tf != null && _anchorOffsets.TryGetValue(tf, out AnchorOffsetState st))
                    tf.localPosition = st.BaseLocalPos;
                _anchorOffsets.Remove(tf);
            }
        }

        private bool IsRelatedToAnyTracked(Transform candidate)
        {
            foreach (Transform t in _activeAnchorsThisFrame)
            {
                if (t == null) continue;
                if (candidate == t || candidate.IsChildOf(t) || t.IsChildOf(candidate)) return true;
            }
            return false;
        }

        private void ApplyTrackedForwardOffset(Transform target, Transform bodyBone, Vector3 bodyFwdLocal, float meters)
        {
            if (target == null || target.parent == null || bodyBone == null) return;

            if (!_anchorOffsets.TryGetValue(target, out AnchorOffsetState st))
            {
                st = new AnchorOffsetState
                {
                    LastParent = target.parent,
                    BaseLocalPos = target.localPosition,
                    LastWrittenLocalPos = target.localPosition,
                    HasWritten = false
                };
                _anchorOffsets[target] = st;
            }
            else if (st.LastParent != target.parent
                     || (st.HasWritten && (target.localPosition - st.LastWrittenLocalPos).sqrMagnitude > 1e-7f))
            {
                // Gorilla Tag or GorillaShirts reparented or moved this anchor -> capture fresh base cleanly!
                st.LastParent = target.parent;
                st.BaseLocalPos = target.localPosition;
            }

            // Scale-exact offset: InverseTransformVector accounts for parent lossyScale (e.g. 0.01 FBX / Canvas)!
            float rigScale = Mathf.Max(0.25f, bodyBone.lossyScale.y);
            Vector3 worldOffset = bodyBone.TransformDirection(bodyFwdLocal).normalized * (meters * rigScale);
            Vector3 parentLocalOffset = target.parent.InverseTransformVector(worldOffset);
            Vector3 desired = st.BaseLocalPos + parentLocalOffset;
            target.localPosition = desired;
            st.LastWrittenLocalPos = desired;
            st.HasWritten = true;
        }

        /// <summary>
        /// Drives synchronized subtle jiggle physics on ALL conformed shirts & jackets
        /// (GPU BlendShapes for SkinnedMeshRenderers + sparse chest vertex offset for MeshFilter GorillaShirts).
        /// </summary>
        public void ApplyLiveJiggle(BlendShapeJiggleSolver solver, bool enabled)
        {
            if (solver == null || _conformedEntries.Count == 0) return;

            bool hasMotion = enabled && solver.HasActiveMotion;
            Vector2 dL = hasMotion ? solver.NormalizedOffsetL : Vector2.zero;
            Vector2 dR = hasMotion ? solver.NormalizedOffsetR : Vector2.zero;

            const float jVert = BlendShapeJiggleSolver.BlendShapeVertMeters;
            const float jLat = BlendShapeJiggleSolver.BlendShapeLatMeters;
            const float jFwd = BlendShapeJiggleSolver.BlendShapeFwdMeters;

            foreach (var kv in _conformedEntries)
            {
                ConformedMeshEntry entry = kv.Value;
                if (entry == null || entry.IsSleeve || entry.Result == null) continue;

                if (entry.SkinnedRenderer != null && entry.Result.HasJiggleBlendShapes)
                {
                    if (entry.SkinnedRenderer.sharedMesh == entry.Result.Mesh)
                        solver.ApplyToRenderer(entry.SkinnedRenderer, startBlendShapeIndex: 0);
                    continue;
                }

                if (entry.MeshFilter != null && entry.Result.HasLiveMeshFilterJiggle && entry.MeshFilter.sharedMesh == entry.Result.Mesh)
                {
                    if (!hasMotion && !entry.JiggleDirty) continue;

                    ConformedClothingResult r = entry.Result;
                    int[] idxs = r.JiggleIndices;
                    float[] mL = r.JiggleMaskL;
                    float[] mR = r.JiggleMaskR;
                    Vector3[] rest = r.RestVerts;
                    Vector3[] work = r.WorkVerts;

                    Vector3 shiftL = r.RightInMesh * (dL.x * jLat) + r.UpInMesh * (dL.y * jVert) + r.FwdInMesh * (Mathf.Max(0f, dL.y) * jFwd);
                    Vector3 shiftR = r.RightInMesh * (dR.x * jLat) + r.UpInMesh * (dR.y * jVert) + r.FwdInMesh * (Mathf.Max(0f, dR.y) * jFwd);

                    for (int k = 0; k < idxs.Length; k++)
                    {
                        int vi = idxs[k];
                        work[vi] = rest[vi] + shiftL * mL[k] + shiftR * mR[k];
                    }

                    r.Mesh.vertices = work;
                    entry.JiggleDirty = hasMotion;
                }
            }
        }

        private void RefreshCosmeticCategories(VRRig rig)
        {
            HasInGameShirt = false;
            HasInGameShirtOrChest = false;
            HasInGameBadge = false;
            try
            {
                CosmeticsController.CosmeticSet set = rig.inTryOnRoom ? rig.tryOnSet : rig.mergedSet;
                if (set == null) set = rig.cosmeticSet;
                if (set == null) return;

                HasInGameBadge = set.HasItemOfCategory(CosmeticsController.CosmeticCategory.Badge);
                HasInGameShirt = set.HasItemOfCategory(CosmeticsController.CosmeticCategory.Shirt);
                HasInGameShirtOrChest = HasInGameShirt
                                        || set.HasItemOfCategory(CosmeticsController.CosmeticCategory.Chest);
            }
            catch (Exception) { }
        }

        private void ScanAndConformAllClothing(
            ResolvedRigRefs refs,
            RigCalibration cal,
            FemaleModelProfile profile,
            bool forceRebuild)
        {
            HasUnreadable3DTorsoGarment = false;
            HasConformed3DShirt = false;

            HashSet<int> seenIds = new HashSet<int>();
            HashSet<Transform> croppedCosmeticRoots = new HashSet<Transform>();
            _keepHiddenThisScan.Clear();
            Transform bodyBone = refs.BodyBone;

            // Compute exact world-space torso bounds box for clean intersection tests (handles wide-sleeved jackets!)
            float rigScale = Mathf.Max(0.25f, bodyBone.lossyScale.y);
            Vector3 torsoWorldCenter = bodyBone.TransformPoint(cal.BodySpaceToLocal(0f, cal.TorsoCenter.y, cal.TorsoCenter.z + 0.02f));
            Bounds torsoWorldBounds = new Bounds(torsoWorldCenter, new Vector3(0.46f, 0.48f, 0.46f) * rigScale);

            // 1. Scan ALL SkinnedMeshRenderers on VRRig FIRST (ALL official Gorilla Tag jackets, coats, hoodies,
            //    sweaters, shirts, dresses, Santa/CyberClaus, scarves — even if parented under head or rig!)
            SkinnedMeshRenderer[] skins = refs.Rig.GetComponentsInChildren<SkinnedMeshRenderer>(false);
            for (int i = 0; i < skins.Length; i++)
            {
                SkinnedMeshRenderer smr = skins[i];
                if (smr == null || smr.sharedMesh == null || !smr.enabled) continue;
                if (smr == refs.BodyDefault || smr == refs.BodyNoHead || smr == refs.Rig.mainSkin) continue;

                // Match if it's rigged to the Gorilla's body bone OR its world bounds intersect the torso (handles wide-sleeved jackets!)
                bool riggedToBody = IsSkinnedToBody(smr, bodyBone);
                if (IsExcludedTorsoTransform(smr.transform, refs, smr.sharedMesh.name, allowHeadParentIfSkinnedToBody: riggedToBody))
                    continue;

                float maxDim = Mathf.Max(smr.bounds.size.x, Mathf.Max(smr.bounds.size.y, smr.bounds.size.z)) / rigScale;
                if (!riggedToBody && !IntersectsTorso(smr.bounds, torsoWorldBounds, rigScale, minAllowedDim: 0.03f, maxAllowedDim: 2.6f))
                    continue;
                if (riggedToBody && !smr.bounds.Intersects(torsoWorldBounds))
                    continue;

                if (IsRigidBoxCostume(smr.name, smr.sharedMesh.name))
                {
                    HasUnreadable3DTorsoGarment = true;
                    continue;
                }

                bool allowCrop = ShouldAllowCropTop(smr.transform, smr.sharedMesh.name);
                bool cropped = ProcessTorsoEntry(smr.GetInstanceID(), null, smr, smr.transform, bodyBone, cal, profile, forceRebuild, seenIds, maxDim, allowCrop);
                if (cropped && smr.transform.parent != null && smr.transform.parent != refs.BodyBone && smr.transform.parent != refs.Rig.transform)
                    croppedCosmeticRoots.Add(smr.transform.parent);
            }

            // 2. Scan ALL MeshFilters on VRRig (catches official MeshFilter shirts/vests/straps/bowties/belts/lights,
            //    GorillaShirts, AND Monke Cosmetics!)
            MeshFilter[] filters = refs.Rig.GetComponentsInChildren<MeshFilter>(false);
            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null) continue;
                if (IsExcludedTorsoTransform(mf.transform, refs, mf.sharedMesh.name, allowHeadParentIfSkinnedToBody: false)) continue;

                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null) continue;
                bool hiddenByUs = _hiddenBelowCropRenderers.Contains(mr);
                if (!mr.enabled && !hiddenByUs) continue;
                if (mr == refs.FaceRenderer) continue;

                float maxDim = Mathf.Max(mr.bounds.size.x, Mathf.Max(mr.bounds.size.y, mr.bounds.size.z)) / rigScale;

                // Cleanly hide tiny belly/belt UI ornaments attached directly to a coat that was just cropped
                // (e.g., CyberClausCoat_BeltUI sitting below the crop hem so it never floats on bare belly!)
                if (profile.CropTopShirts && maxDim < 0.14f && croppedCosmeticRoots.Count > 0 && IsUnderAnyRoot(mf.transform, croppedCosmeticRoots))
                {
                    Vector3 bCenter = bodyBone.InverseTransformPoint(mr.bounds.center);
                    float cRy = Vector3.Dot(bCenter, cal.BodyUp);
                    float cZm = (cRy - cal.TorsoMin.y) - 0.2641f;
                    if (cZm < BodyMeshSculptor.CropTopCutZ - 0.005f)
                    {
                        if (mr.enabled) mr.enabled = false;
                        _hiddenBelowCropRenderers.Add(mr);
                        _keepHiddenThisScan.Add(mr);
                        continue;
                    }
                }

                if (!mr.enabled) continue;
                if (!IntersectsTorso(mr.bounds, torsoWorldBounds, rigScale, minAllowedDim: 0.025f, maxAllowedDim: 2.2f)) continue;

                if (IsRigidBoxCostume(mf.name, mf.sharedMesh.name))
                {
                    HasUnreadable3DTorsoGarment = true;
                    continue;
                }

                bool allowCrop = ShouldAllowCropTop(mf.transform, mf.sharedMesh.name);
                ProcessTorsoEntry(mf.GetInstanceID(), mf, null, mf.transform, bodyBone, cal, profile, forceRebuild, seenIds, maxDim, allowCrop);
            }

            // Restore any previously hidden below-crop ornament when CropTopShirts is turned OFF or coat is removed!
            RestoreStaleHiddenRenderers();

            // 3. Scan upper-arm sleeves (GorillaShirts LeftUpper/RightUpper & ALL official arm cosmetics/sleeves!)
            if (profile.ShoulderSlim > 0.05f)
            {
                ScanArmSleeves(refs.LeftUpperArm, refs, profile.ShoulderSlim, forceRebuild, seenIds);
                ScanArmSleeves(refs.RightUpperArm, refs, profile.ShoulderSlim, forceRebuild, seenIds);
            }

            // 4. Prune & restore any unequipped clothing cleanly
            _staleIds.Clear();
            foreach (var kv in _conformedEntries)
            {
                if (!seenIds.Contains(kv.Key)) _staleIds.Add(kv.Key);
            }
            for (int i = 0; i < _staleIds.Count; i++)
            {
                int id = _staleIds[i];
                RestoreEntry(_conformedEntries[id]);
                _conformedEntries.Remove(id);
            }
        }

        private bool ProcessTorsoEntry(
            int id,
            MeshFilter mf,
            SkinnedMeshRenderer smr,
            Transform tf,
            Transform bodyBone,
            RigCalibration cal,
            FemaleModelProfile profile,
            bool forceRebuild,
            HashSet<int> seenIds,
            float maxDim,
            bool allowCropTop)
        {
            seenIds.Add(id);
            Mesh currentMesh = mf != null ? mf.sharedMesh : smr.sharedMesh;
            bool isLargeGarment = maxDim >= 0.20f;

            if (_conformedEntries.TryGetValue(id, out ConformedMeshEntry entry))
            {
                if (currentMesh != entry.ActiveMesh && !BodyMeshSculptor.IsSculptedMesh(currentMesh))
                {
                    DestroyMeshSafe(entry.ActiveMesh);
                    entry.OriginalMesh = currentMesh;
                    entry.Result = null;
                    forceRebuild = true;
                }

                if (forceRebuild || entry.Result == null)
                {
                    if (GpuMeshExtractor.TryGetReadableMesh(entry.OriginalMesh, out Mesh readable, out bool pending, ForceRescanSoon))
                    {
                        DestroyMeshSafe(entry.ActiveMesh);
                        entry.Result = BodyMeshSculptor.BuildConformedClothing(readable, tf, bodyBone, cal, profile, smr, allowCropTop);
                        if (entry.Result != null && entry.Result.Mesh != null)
                        {
                            AssignMesh(mf, smr, entry.Result.Mesh);
                            if (isLargeGarment) HasConformed3DShirt = true;
                            return entry.Result.WasCropped;
                        }
                        else if (isLargeGarment)
                        {
                            // Large torso garment couldn't be deformed -> flatten chest behind it so boobs never poke out!
                            HasUnreadable3DTorsoGarment = true;
                        }
                    }
                    else
                    {
                        if (isLargeGarment) HasUnreadable3DTorsoGarment = true;
                        if (pending) _nextScanTime = Time.time + 0.08f;
                    }
                }
                else
                {
                    if (currentMesh != entry.Result.Mesh) AssignMesh(mf, smr, entry.Result.Mesh);
                    if (isLargeGarment) HasConformed3DShirt = true;
                    return entry.Result.WasCropped;
                }
                return false;
            }
            else
            {
                if (BodyMeshSculptor.IsSculptedMesh(currentMesh)) return false;

                if (GpuMeshExtractor.TryGetReadableMesh(currentMesh, out Mesh readable, out bool pending, ForceRescanSoon))
                {
                    ConformedClothingResult res = BodyMeshSculptor.BuildConformedClothing(readable, tf, bodyBone, cal, profile, smr, allowCropTop);
                    if (res != null && res.Mesh != null)
                    {
                        AssignMesh(mf, smr, res.Mesh);
                        _conformedEntries[id] = new ConformedMeshEntry
                        {
                            MeshFilter = mf,
                            SkinnedRenderer = smr,
                            OriginalMesh = currentMesh,
                            Result = res
                        };
                        if (isLargeGarment) HasConformed3DShirt = true;
                        string gKey = (smr != null ? "SMR:" : "MF:") + currentMesh.name;
                        if (_loggedGarments.Add(gKey))
                            Plugin.Log?.LogInfo($"[Clothing] Conformed {gKey} (origReadable={currentMesh.isReadable}, cropped={res.WasCropped}, outVerts={res.Mesh.vertexCount}).");
                        return res.WasCropped;
                    }
                    else if (isLargeGarment)
                    {
                        // Large torso garment returned null -> safe anti-clip so boobs stay tucked!
                        HasUnreadable3DTorsoGarment = true;
                        string gKey = "SKIP:" + currentMesh.name;
                        if (_loggedGarments.Add(gKey))
                            Plugin.Log?.LogInfo($"[Clothing] Anti-clip fallback on '{currentMesh.name}' (verts={readable.vertexCount}, smr={smr != null}).");
                    }
                }
                else
                {
                    if (isLargeGarment) HasUnreadable3DTorsoGarment = true;
                    if (pending) _nextScanTime = Time.time + 0.08f;
                }
                return false;
            }
        }

        private void ScanArmSleeves(
            Transform armBone,
            ResolvedRigRefs refs,
            float shoulderSlim,
            bool forceRebuild,
            HashSet<int> seenIds)
        {
            if (armBone == null) return;

            MeshFilter[] filters = armBone.GetComponentsInChildren<MeshFilter>(false);
            for (int i = 0; i < filters.Length; i++)
            {
                MeshFilter mf = filters[i];
                if (mf == null || mf.sharedMesh == null) continue;
                if (refs.LeftLowerArm != null && mf.transform.IsChildOf(refs.LeftLowerArm)) continue;
                if (refs.RightLowerArm != null && mf.transform.IsChildOf(refs.RightLowerArm)) continue;
                if (!LooksLikeSleeve(mf.transform, mf.sharedMesh.name)) continue;

                MeshRenderer mr = mf.GetComponent<MeshRenderer>();
                if (mr == null || !mr.enabled) continue;

                int id = mf.GetInstanceID();
                seenIds.Add(id);

                if (_conformedEntries.TryGetValue(id, out ConformedMeshEntry entry))
                {
                    if (mf.sharedMesh != entry.SimpleMesh && !BodyMeshSculptor.IsSculptedMesh(mf.sharedMesh))
                    {
                        DestroyMeshSafe(entry.SimpleMesh);
                        entry.OriginalMesh = mf.sharedMesh;
                        entry.SimpleMesh = null;
                        forceRebuild = true;
                    }
                    if (forceRebuild || entry.SimpleMesh == null)
                    {
                        if (GpuMeshExtractor.TryGetReadableMesh(entry.OriginalMesh, out Mesh readable, out bool pending, ForceRescanSoon))
                        {
                            DestroyMeshSafe(entry.SimpleMesh);
                            entry.SimpleMesh = BodyMeshSculptor.BuildSlimmedSleeveMesh(readable, mf.transform, armBone, shoulderSlim);
                            if (entry.SimpleMesh != null) mf.sharedMesh = entry.SimpleMesh;
                        }
                        else if (pending) _nextScanTime = Time.time + 0.08f;
                    }
                    else if (mf.sharedMesh != entry.SimpleMesh)
                    {
                        mf.sharedMesh = entry.SimpleMesh;
                    }
                }
                else
                {
                    Mesh orig = mf.sharedMesh;
                    if (BodyMeshSculptor.IsSculptedMesh(orig)) continue;
                    if (GpuMeshExtractor.TryGetReadableMesh(orig, out Mesh readable, out bool pending, ForceRescanSoon))
                    {
                        Mesh fitted = BodyMeshSculptor.BuildSlimmedSleeveMesh(readable, mf.transform, armBone, shoulderSlim);
                        if (fitted != null)
                        {
                            mf.sharedMesh = fitted;
                            _conformedEntries[id] = new ConformedMeshEntry
                            {
                                MeshFilter = mf,
                                OriginalMesh = orig,
                                SimpleMesh = fitted,
                                IsSleeve = true
                            };
                        }
                    }
                    else if (pending) _nextScanTime = Time.time + 0.08f;
                }
            }
        }

        private static bool IsSkinnedToBody(SkinnedMeshRenderer smr, Transform bodyBone)
        {
            if (smr == null || smr.bones == null || bodyBone == null) return false;
            Transform bodyParent = bodyBone.parent;
            Transform[] bones = smr.bones;
            for (int i = 0; i < bones.Length; i++)
            {
                Transform b = bones[i];
                if (b == null) continue;
                if (b == bodyBone || b == bodyParent
                    || b.name.Equals("body", StringComparison.OrdinalIgnoreCase)
                    || b.name.Equals("body_nhd", StringComparison.OrdinalIgnoreCase)
                    || b.name.Equals("body_pivot", StringComparison.OrdinalIgnoreCase)
                    || b.name.Equals("torso", StringComparison.OrdinalIgnoreCase)
                    || b.name.Equals("spine", StringComparison.OrdinalIgnoreCase)
                    || b.name.Equals("chest", StringComparison.OrdinalIgnoreCase)
                    || (b.name.IndexOf("body", StringComparison.OrdinalIgnoreCase) >= 0
                        && b.name.IndexOf("head", StringComparison.OrdinalIgnoreCase) < 0)
                    || b.name.IndexOf("spine", StringComparison.OrdinalIgnoreCase) >= 0
                    || b.name.IndexOf("torso", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        private static bool IntersectsTorso(Bounds worldBounds, Bounds torsoWorldBounds, float rigScale, float minAllowedDim, float maxAllowedDim)
        {
            if (!worldBounds.Intersects(torsoWorldBounds)) return false;
            float maxDim = Mathf.Max(worldBounds.size.x, Mathf.Max(worldBounds.size.y, worldBounds.size.z)) / rigScale;
            return maxDim >= minAllowedDim && maxDim <= maxAllowedDim;
        }

        private static bool IsUnderAnyRoot(Transform tf, HashSet<Transform> roots)
        {
            if (tf == null || roots == null || roots.Count == 0) return false;
            Transform cur = tf.parent;
            for (int d = 0; d < 5 && cur != null; d++)
            {
                if (roots.Contains(cur)) return true;
                cur = cur.parent;
            }
            return false;
        }

        private static bool ShouldAllowCropTop(Transform tf, string meshName)
        {
            string n = (tf != null ? tf.name : "") + " " + (tf != null && tf.parent != null ? tf.parent.name : "") + " " + (meshName ?? "");

            // NEVER crop jackets, coats, overcoats, parkas, vests, suits, robes, dresses, costumes,
            // already-cropped tops, or non-shirt chest/waist/neck accessories (even if their internal
            // asset name starts with "Shirt*", like ShirtVarsityJacket, ShirtNavyPeacoatBlue, or OpenShirt)!
            if (n.IndexOf("jacket", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("coat", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("parka", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("blazer", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("cardigan", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("trench", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("windbreaker", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("openshirt", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("vest", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("suit", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("tux", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("robe", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("dress", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("poncho", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("apron", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("overalls", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("santa", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("claus", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("monkus", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("croptop", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("shawl", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("cape", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("cloak", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("backpack", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("strap", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("wing", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("scarf", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("bowtie", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("necklace", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("choker", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("belt", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("skirt", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("pants", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("tutu", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("bulb", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("armor", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("shield", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("belly", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("innertube", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("floatie", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }
            return true;
        }

        private void RestoreStaleHiddenRenderers()
        {
            if (_hiddenBelowCropRenderers.Count == 0) return;
            _restoreRenderersScratch.Clear();
            foreach (MeshRenderer mr in _hiddenBelowCropRenderers)
            {
                if (mr == null || !_keepHiddenThisScan.Contains(mr))
                    _restoreRenderersScratch.Add(mr);
            }
            for (int i = 0; i < _restoreRenderersScratch.Count; i++)
            {
                MeshRenderer mr = _restoreRenderersScratch[i];
                if (mr != null) mr.enabled = true;
                _hiddenBelowCropRenderers.Remove(mr);
            }
        }

        private static void AssignMesh(MeshFilter mf, SkinnedMeshRenderer smr, Mesh mesh)
        {
            if (mf != null) mf.sharedMesh = mesh;
            if (smr != null)
            {
                smr.sharedMesh = mesh;
                smr.localBounds = mesh.bounds;
            }
        }

        private static bool IsRigidBoxCostume(string objName, string meshName)
        {
            string a = (objName ?? "") + " " + (meshName ?? "");
            return a.IndexOf("cardboard", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool LooksLikeSleeve(Transform tf, string meshName)
        {
            string n = (tf.name ?? "") + " " + (tf.parent != null ? tf.parent.name : "") + " " + (meshName ?? "");
            if (n.IndexOf("holdable", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("watch", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("bracelet", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("glove", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("ring", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("sling", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;

            return n.IndexOf("sleeve", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("shirt", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("arm", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("upper", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("hoodie", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("coat", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("jacket", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("sweater", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("parka", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("santa", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("claus", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("suit", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("tux", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("vest", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("dress", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("flannel", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("jersey", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("warmer", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("pauldron", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("shoulder", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsExcludedTorsoTransform(Transform tf, ResolvedRigRefs refs, string meshName = null, bool allowHeadParentIfSkinnedToBody = false)
        {
            if (tf == null) return true;
            if (!allowHeadParentIfSkinnedToBody && refs.HeadBone != null && (tf == refs.HeadBone || tf.IsChildOf(refs.HeadBone))) return true;
            if (refs.LeftUpperArm != null && tf.IsChildOf(refs.LeftUpperArm)) return true;
            if (refs.RightUpperArm != null && tf.IsChildOf(refs.RightUpperArm)) return true;
            if (refs.LeftLowerArm != null && tf.IsChildOf(refs.LeftLowerArm)) return true;
            if (refs.RightLowerArm != null && tf.IsChildOf(refs.RightLowerArm)) return true;
            if (refs.FaceRenderer != null && (tf == refs.FaceRenderer.transform || tf.IsChildOf(refs.FaceRenderer.transform))) return true;
            if (refs.PlayerNameTextTransform != null && (tf == refs.PlayerNameTextTransform || tf.IsChildOf(refs.PlayerNameTextTransform))) return true;

            if (!string.IsNullOrEmpty(meshName) && IsExcludedName(meshName)) return true;

            // Never deform UI / TextMeshPro / Canvas nameplates!
            if (tf.GetComponent("TMP_Text") != null || tf.GetComponent("TextMeshPro") != null) return true;

            // Never treat the nameplate or current badge itself as a shirt to deform!
            VRRigAnchorOverrides ov = refs.Rig.GetComponent<VRRigAnchorOverrides>();
            if (ov != null)
            {
                if (ov.nameTransform != null && (tf == ov.nameTransform || tf.IsChildOf(ov.nameTransform))) return true;
                if (ov.CurrentBadgeTransform != null && (tf == ov.CurrentBadgeTransform || tf.IsChildOf(ov.CurrentBadgeTransform))) return true;
            }
            if (refs.Rig.nameTagAnchor != null && (tf == refs.Rig.nameTagAnchor.transform || tf.IsChildOf(refs.Rig.nameTagAnchor.transform)))
                return true;

            Transform cur = tf;
            for (int depth = 0; depth < 8 && cur != null && cur != refs.BodyBone && cur != refs.Rig.transform; depth++)
            {
                if (IsExcludedName(cur.name)) return true;
                cur = cur.parent;
            }
            return false;
        }

        private static bool IsExcludedName(string n)
        {
            if (string.IsNullOrEmpty(n)) return false;
            return n.IndexOf("watch", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("banana", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("wrist", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("bracelet", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("glove", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("ring", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("bark", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("pointer", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("cursor", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("menu", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("button", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("keyboard", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("computer", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("laser", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("bucket", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("slingshot", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("nametag", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("nameplate", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("playertext", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("badge", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("pronoun", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("skeleton", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("collider", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("trigger", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("icecube", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("frozen", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("belly", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("innertube", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("floatie", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("hoverboard", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("holdable", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("balloon", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("guitar", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("umbrella", StringComparison.OrdinalIgnoreCase) >= 0
                || n.IndexOf("canvas", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public void RestoreAll()
        {
            RestoreAllConformedClothing();
            RestoreAllAnchors();
            _keepHiddenThisScan.Clear();
            RestoreStaleHiddenRenderers();
            HasInGameShirt = false;
            HasInGameShirtOrChest = false;
            HasUnreadable3DTorsoGarment = false;
            HasConformed3DShirt = false;
        }

        private void RestoreAllConformedClothing()
        {
            foreach (var kv in _conformedEntries) RestoreEntry(kv.Value);
            _conformedEntries.Clear();
        }

        private void RestoreAllAnchors()
        {
            foreach (var kv in _anchorOffsets)
            {
                if (kv.Key != null) kv.Key.localPosition = kv.Value.BaseLocalPos;
            }
            _anchorOffsets.Clear();
        }

        private static void RestoreEntry(ConformedMeshEntry entry)
        {
            if (entry == null) return;
            Mesh active = entry.ActiveMesh;
            if (entry.MeshFilter != null && entry.OriginalMesh != null && entry.MeshFilter.sharedMesh == active)
            {
                entry.MeshFilter.sharedMesh = entry.OriginalMesh;
            }
            if (entry.SkinnedRenderer != null && entry.OriginalMesh != null && entry.SkinnedRenderer.sharedMesh == active)
            {
                entry.SkinnedRenderer.sharedMesh = entry.OriginalMesh;
                entry.SkinnedRenderer.localBounds = entry.OriginalMesh.bounds;
            }
            DestroyMeshSafe(active);
        }

        private static void DestroyMeshSafe(Mesh m)
        {
            if (m != null) UnityEngine.Object.Destroy(m);
        }
    }
}
