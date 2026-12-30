using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Silky-smooth world-space point-mass spring solver (VRChat PhysBone style) for GPU BlendShape jiggle physics.
    /// Drives independent Left & Right simulated world-space mass centers onto the 8 positive BlendShape pairs
    /// (Jiggle_L_Up/Down/Right/Left & Jiggle_R_Up/Down/Right/Left).
    ///
    /// Why world-space spring instead of acceleration differentiation:
    /// - ZERO double-differentiation (1/dt^2) VR tracking noise -> 0.00 mm rock-steady stillness when standing still.
    /// - Real physical momentum on jumps, landings, arm swings, climbing, and body turns (Left & Right anchors sit
    ///   at each breast's actual offset, so turning naturally induces authentic tangential sway!).
    /// - VRChat-style mobility factor gives a slow, soft, weighty ~3 Hz natural settle without twitching or cartoonish flopping.
    /// - Soft hyperbolic tanh envelope smoothly cushions extreme drops or teleports with zero sudden hard stops.
    /// </summary>
    public sealed class BlendShapeJiggleSolver
    {
        // Simulated world-space mass points and velocities (Left & Right)
        private Vector3 _simPosL;
        private Vector3 _simVelL;
        private Vector3 _simPosR;
        private Vector3 _simVelR;

        // Previous frame rest targets for VRChat-style immobile carry
        private Vector3 _prevTargetL;
        private Vector3 _prevTargetR;
        private bool _hasPrev;

        // Normalized BlendShape offsets in [-1, +1] (X = right/left, Y = up/down)
        private Vector2 _dispL;
        private Vector2 _dispR;

        // BlendShape full-scale travel in meters (must match Blender v16b + BodyMeshSculptor + ClothingCompatibilityAdapter!)
        public const float BlendShapeVertMeters = 0.016f;
        public const float BlendShapeLatMeters  = 0.012f;
        public const float BlendShapeFwdMeters  = 0.005f;

        public Vector2 NormalizedOffsetL => _dispL;
        public Vector2 NormalizedOffsetR => _dispR;
        public bool HasActiveMotion => _dispL.sqrMagnitude > 1e-6f || _dispR.sqrMagnitude > 1e-6f;

        public void ResetImmediate()
        {
            _dispL = Vector2.zero;
            _dispR = Vector2.zero;
            _simVelL = Vector3.zero;
            _simVelR = Vector3.zero;
            _hasPrev = false;
        }

        public void Step(
            float dt,
            bool enabled,
            float strength,
            float chestScaleFactor,
            Transform bodyBone,
            Vector3 basisRight,
            Vector3 basisUp,
            Vector3 basisFwd,
            Vector3 localAnchorL,
            Vector3 localAnchorR)
        {
            if (bodyBone == null) return;

            if (!enabled || strength <= 0.01f || chestScaleFactor <= 0.05f)
            {
                float decay = Mathf.Exp(-14f * Mathf.Clamp(dt, 0.001f, 0.05f));
                _dispL *= decay;
                _dispR *= decay;
                _simVelL *= decay;
                _simVelR *= decay;
                if (_dispL.sqrMagnitude < 1e-6f) _dispL = Vector2.zero;
                if (_dispR.sqrMagnitude < 1e-6f) _dispR = Vector2.zero;
                _hasPrev = false;
                return;
            }

            dt = Mathf.Clamp(dt, 0.001f, 0.033f);
            float rigScale = Mathf.Max(0.25f, bodyBone.lossyScale.y);

            Vector3 targetL = bodyBone.TransformPoint(localAnchorL);
            Vector3 targetR = bodyBone.TransformPoint(localAnchorR);

            if (!_hasPrev)
            {
                _simPosL = targetL;
                _simPosR = targetR;
                _simVelL = Vector3.zero;
                _simVelR = Vector3.zero;
                _prevTargetL = targetL;
                _prevTargetR = targetR;
                _dispL = Vector2.zero;
                _dispR = Vector2.zero;
                _hasPrev = true;
                return;
            }

            Vector3 moveL = targetL - _prevTargetL;
            Vector3 moveR = targetR - _prevTargetR;
            _prevTargetL = targetL;
            _prevTargetR = targetR;

            // Teleport / respawn guard (> 0.85m jump in a single frame)
            if (moveL.sqrMagnitude > 0.72f * rigScale * rigScale)
            {
                _simPosL = targetL;
                _simPosR = targetR;
                _simVelL = Vector3.zero;
                _simVelR = Vector3.zero;
                _dispL *= 0.25f;
                _dispR *= 0.25f;
                return;
            }

            float pwr = Mathf.Clamp01(strength);
            // Scales smoothly with cup size: AA/A very firm & subtle, C natural, D/DD/E softer with gentle weight
            float cupT = Mathf.Clamp01((chestScaleFactor - 0.15f) / 1.25f);
            float cupMass = Mathf.Lerp(0.38f, 1.15f, cupT);

            // VRChat-style immobile carry: moves part of the mass rigidly with the torso so slow natural ~3 Hz
            // oscillations feel soft and weighty without huge rubbery lag!
            float mobility = Mathf.Clamp(Mathf.Lerp(0.14f, 0.44f, pwr) * Mathf.Lerp(0.55f, 1.15f, cupT), 0.08f, 0.52f);
            float immobile = 1f - mobility;
            _simPosL += moveL * immobile;
            _simPosR += moveR * immobile;

            // Soft natural bounce frequency (~3.8 Hz on small/firm -> ~2.7 Hz on fuller/softer)
            // Damping ratio zeta ~ 0.34..0.44 -> 1.5 smooth, organic settles (never buzzing, never endless jelly!)
            float omegaL = Mathf.Lerp(24.5f, 17.5f, pwr * 0.65f + cupT * 0.35f);
            float zetaL  = Mathf.Lerp(0.46f, 0.31f, pwr);
            float kL = omegaL * omegaL;
            float cL = 2f * zetaL * omegaL;

            // Subtle natural L/R asymmetry (4%) so both sides feel alive and organic, not mirrored pistons
            float omegaR = omegaL * 0.96f;
            float zetaR  = zetaL * 1.03f;
            float kR = omegaR * omegaR;
            float cR = 2f * zetaR * omegaR;

            // 4-substep semi-implicit Euler integration (unconditionally smooth across 30-144 Hz!)
            const int substeps = 4;
            float subDt = dt / substeps;
            float maxWorldLag = 0.032f * rigScale;

            for (int s = 0; s < substeps; s++)
            {
                Vector3 dL = targetL - _simPosL;
                _simVelL += (dL * kL - _simVelL * cL) * subDt;
                _simPosL += _simVelL * subDt;

                Vector3 dR = targetR - _simPosR;
                _simVelR += (dR * kR - _simVelR * cR) * subDt;
                _simPosR += _simVelR * subDt;
            }

            // Hard safety clamp on simulated world lag so spring can never diverge after extreme lag spikes
            ClampLag(ref _simPosL, ref _simVelL, targetL, maxWorldLag);
            ClampLag(ref _simPosR, ref _simVelR, targetR, maxWorldLag);

            // Project world lag into canonical body local space (normalized by rigScale -> meters)
            Vector3 localLagL = bodyBone.InverseTransformVector(_simPosL - targetL) / rigScale;
            Vector3 localLagR = bodyBone.InverseTransformVector(_simPosR - targetR) / rigScale;

            // Convert physical lag (meters) into BlendShape normalized space [-1..+1] with soft tanh cushion!
            // Also blend subtle forward-inertia vertical dip (stopping abruptly gently bounces downward/upward)
            float maxNorm = Mathf.Clamp(Mathf.Lerp(0.38f, 0.92f, pwr) * cupMass, 0.18f, 0.95f);

            _dispL = ProjectAndSoftClamp(localLagL, basisRight, basisUp, basisFwd, maxNorm);
            _dispR = ProjectAndSoftClamp(localLagR, basisRight, basisUp, basisFwd, maxNorm);
        }

        private static Vector2 ProjectAndSoftClamp(
            Vector3 localLagMeters,
            Vector3 basisRight,
            Vector3 basisUp,
            Vector3 basisFwd,
            float maxNorm)
        {
            float latM = Vector3.Dot(localLagMeters, basisRight);
            float vertM = Vector3.Dot(localLagMeters, basisUp);
            float fwdM = Vector3.Dot(localLagMeters, basisFwd);

            // Subtle forward-back inertia coupling (forward/back stops softly couple into vertical bounce)
            float nx = latM / BlendShapeLatMeters;
            float ny = (vertM + fwdM * 0.28f) / BlendShapeVertMeters;

            // Smooth hyperbolic tanh soft-knee clamping (no harsh wall hit!)
            float mag = Mathf.Sqrt(nx * nx + ny * ny);
            if (mag > 1e-5f && maxNorm > 1e-4f)
            {
                float ratio = mag / maxNorm;
                // Smooth tanh: linear near 0, asymptotically approaches maxNorm smoothly
                float e2 = Mathf.Exp(Mathf.Min(10f, 2f * ratio));
                float tanhVal = (e2 - 1f) / (e2 + 1f);
                float scaledMag = maxNorm * tanhVal;
                float scale = scaledMag / mag;
                nx *= scale;
                ny *= scale;
            }
            else
            {
                nx = 0f;
                ny = 0f;
            }

            return new Vector2(nx, ny);
        }

        private static void ClampLag(ref Vector3 simPos, ref Vector3 simVel, Vector3 target, float maxDist)
        {
            Vector3 diff = simPos - target;
            float sq = diff.sqrMagnitude;
            if (sq > maxDist * maxDist)
            {
                simPos = target + diff * (maxDist / Mathf.Sqrt(sq));
                simVel *= 0.65f;
            }
        }

        public void ApplyToRenderer(SkinnedMeshRenderer smr, int startBlendShapeIndex = EditedGorillaMeshLoader.BsJiggleLUp)
        {
            if (smr == null || smr.sharedMesh == null || smr.sharedMesh.blendShapeCount < startBlendShapeIndex + 8)
                return;

            float lUp = Mathf.Clamp(_dispL.y * 100f, 0f, 100f);
            float lDn = Mathf.Clamp(-_dispL.y * 100f, 0f, 100f);
            float lRt = Mathf.Clamp(_dispL.x * 100f, 0f, 100f);
            float lLt = Mathf.Clamp(-_dispL.x * 100f, 0f, 100f);

            float rUp = Mathf.Clamp(_dispR.y * 100f, 0f, 100f);
            float rDn = Mathf.Clamp(-_dispR.y * 100f, 0f, 100f);
            float rRt = Mathf.Clamp(_dispR.x * 100f, 0f, 100f);
            float rLt = Mathf.Clamp(-_dispR.x * 100f, 0f, 100f);

            smr.SetBlendShapeWeight(startBlendShapeIndex + 0, lUp);
            smr.SetBlendShapeWeight(startBlendShapeIndex + 1, lDn);
            smr.SetBlendShapeWeight(startBlendShapeIndex + 2, lRt);
            smr.SetBlendShapeWeight(startBlendShapeIndex + 3, lLt);

            smr.SetBlendShapeWeight(startBlendShapeIndex + 4, rUp);
            smr.SetBlendShapeWeight(startBlendShapeIndex + 5, rDn);
            smr.SetBlendShapeWeight(startBlendShapeIndex + 6, rRt);
            smr.SetBlendShapeWeight(startBlendShapeIndex + 7, rLt);
        }
    }
}
