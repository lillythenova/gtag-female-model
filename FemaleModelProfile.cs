using System;
using UnityEngine;

namespace GTagFemaleModel
{
    public enum HairStyle : byte
    {
        None = 0,
        LongFlowing = 1,
        HighPonytail = 2,
        TwinPigtails = 3,
        CuteBob = 4,
        TwinBuns = 5,
        SideBraid = 6
    }

    public enum LashStyle : byte
    {
        None = 0,
        Natural = 1,
        Winged = 2,
        Glam = 3
    }

    public enum NetworkSafetyScope : byte
    {
        ModdedOnly = 0,
        ModdedAndPrivate = 1,
        DisabledLocalOnly = 2,
        AllLobbies = 3
    }

    /// <summary>
    /// Compact, strictly validated appearance profile for a player's female Gorilla model.
    /// Packs cleanly into 28 bytes for safe GorillaLibrary NetChannel synchronization
    /// (zero CustomProperties, zero strings, strict bounds clamping on decode).
    /// </summary>
    [Serializable]
    public struct FemaleModelProfile : IEquatable<FemaleModelProfile>
    {
        public const int WireByteLength = 28;
        public const byte ProtocolVersion = 1;
        public const uint MagicHeader = 0x314D4647u; // "GFM1"

        // Master toggle
        public bool Enabled;

        // Body sculpt & silhouette proportions (all clamped to safe aesthetic ranges)
        public float ChestSize;           // 0.0 .. 1.4
        public float WaistTaper;          // 0.0 .. 1.0
        public float HipCurve;            // 0.0 .. 1.0
        public float ShoulderSlim;        // 0.0 .. 1.0
        public bool JigglePhysicsEnabled; // Dedicated jiggle physics toggle!
        public float PhysicsStrength;     // 0.0 .. 1.0
        public bool CropTopShirts;        // Turns all conformed shirts/jackets into clean crop tops!

        // Face & hair
        public HairStyle Hair;
        public LashStyle Lashes;
        public bool CheekBlush;
        public float BlushIntensity;   // 0.0 .. 1.0
        public bool HairMatchFur;
        public Color32 HairColor;

        // Accessories
        public bool HairBow;
        public bool PleatedSkirt;
        public bool NeckChoker;
        public Color32 AccentColor;

        public static readonly string[] CupSizeNames = { "Flat", "AA", "A", "B", "C", "D", "DD", "E" };
        public static readonly float[] CupSizeValues = { 0.00f, 0.22f, 0.40f, 0.58f, 0.78f, 0.98f, 1.18f, 1.38f };

        public static int GetCupSizeIndex(float chestSize)
        {
            int best = 0;
            float bestDiff = float.MaxValue;
            for (int i = 0; i < CupSizeValues.Length; i++)
            {
                float d = Mathf.Abs(chestSize - CupSizeValues[i]);
                if (d < bestDiff) { bestDiff = d; best = i; }
            }
            return best;
        }

        public static string GetCupSizeName(float chestSize)
        {
            return CupSizeNames[GetCupSizeIndex(chestSize)];
        }

        public static float StepCupSize(float chestSize, int dir)
        {
            int cur = GetCupSizeIndex(chestSize);
            int next = Mathf.Clamp(cur + dir, 0, CupSizeValues.Length - 1);
            return CupSizeValues[next];
        }

        public static float CycleCupSize(float chestSize)
        {
            int next = (GetCupSizeIndex(chestSize) + 1) % CupSizeValues.Length;
            return CupSizeValues[next];
        }

        public static FemaleModelProfile CreateDefault()
        {
            return new FemaleModelProfile
            {
                Enabled = true,
                ChestSize = 0.78f, // Cup C
                WaistTaper = 0.70f,
                HipCurve = 0.55f,
                ShoulderSlim = 0.48f,
                JigglePhysicsEnabled = true,
                PhysicsStrength = 0.55f,
                CropTopShirts = false,
                Hair = HairStyle.None,
                Lashes = LashStyle.None,
                CheekBlush = false,
                BlushIntensity = 0.0f,
                HairMatchFur = true,
                HairColor = new Color32(48, 30, 26, 255),
                HairBow = false,
                PleatedSkirt = false,
                NeckChoker = false,
                AccentColor = new Color32(242, 118, 168, 255)
            };
        }

        public static FemaleModelProfile GetPreset(int index)
        {
            FemaleModelProfile p = CreateDefault();
            switch (index)
            {
                case 0: // Pure Edited GTag Fem (edited Gorilla mesh + Gorilla-Tag pixel eyes/lashes!)
                    p.Hair = HairStyle.None;
                    p.Lashes = LashStyle.Natural;
                    p.ChestSize = 0.70f;
                    p.WaistTaper = 0.72f;
                    p.HipCurve = 0.58f;
                    p.ShoulderSlim = 0.48f;
                    p.JigglePhysicsEnabled = true;
                    p.PhysicsStrength = 0.65f;
                    p.HairMatchFur = true;
                    p.HairBow = false;
                    p.PleatedSkirt = false;
                    p.NeckChoker = false;
                    p.CheekBlush = false;
                    p.BlushIntensity = 0.50f;
                    p.AccentColor = new Color32(244, 122, 174, 255);
                    break;

                case 1: // Sporty Ponytail
                    p.Hair = HairStyle.HighPonytail;
                    p.Lashes = LashStyle.Natural;
                    p.ChestSize = 0.70f;
                    p.WaistTaper = 0.65f;
                    p.HipCurve = 0.45f;
                    p.ShoulderSlim = 0.35f;
                    p.HairMatchFur = false;
                    p.HairColor = new Color32(214, 166, 92, 255);
                    p.HairBow = true;
                    p.PleatedSkirt = false;
                    p.NeckChoker = false;
                    p.CheekBlush = true;
                    p.BlushIntensity = 0.45f;
                    p.AccentColor = new Color32(82, 194, 240, 255);
                    break;

                case 2: // Sakura Pigtails
                    p.Hair = HairStyle.TwinPigtails;
                    p.Lashes = LashStyle.Glam;
                    p.ChestSize = 0.90f;
                    p.WaistTaper = 0.78f;
                    p.HipCurve = 0.65f;
                    p.ShoulderSlim = 0.52f;
                    p.HairMatchFur = false;
                    p.HairColor = new Color32(245, 168, 202, 255);
                    p.HairBow = true;
                    p.PleatedSkirt = true;
                    p.NeckChoker = true;
                    p.CheekBlush = true;
                    p.BlushIntensity = 0.80f;
                    p.AccentColor = new Color32(255, 232, 244, 255);
                    break;

                case 3: // Goth Bob
                    p.Hair = HairStyle.CuteBob;
                    p.Lashes = LashStyle.Glam;
                    p.ChestSize = 0.95f;
                    p.WaistTaper = 0.80f;
                    p.HipCurve = 0.62f;
                    p.ShoulderSlim = 0.50f;
                    p.HairMatchFur = false;
                    p.HairColor = new Color32(26, 24, 30, 255);
                    p.HairBow = false;
                    p.PleatedSkirt = true;
                    p.NeckChoker = true;
                    p.CheekBlush = true;
                    p.BlushIntensity = 0.40f;
                    p.AccentColor = new Color32(158, 36, 78, 255);
                    break;

                case 4: // Cozy Space Buns
                    p.Hair = HairStyle.TwinBuns;
                    p.Lashes = LashStyle.Winged;
                    p.ChestSize = 0.80f;
                    p.WaistTaper = 0.70f;
                    p.HipCurve = 0.55f;
                    p.ShoulderSlim = 0.45f;
                    p.HairMatchFur = false;
                    p.HairColor = new Color32(168, 128, 224, 255);
                    p.HairBow = true;
                    p.PleatedSkirt = true;
                    p.NeckChoker = true;
                    p.CheekBlush = true;
                    p.BlushIntensity = 0.70f;
                    p.AccentColor = new Color32(138, 226, 212, 255);
                    break;

                case 5: // Natural Monke
                    p.Hair = HairStyle.SideBraid;
                    p.Lashes = LashStyle.Natural;
                    p.ChestSize = 0.75f;
                    p.WaistTaper = 0.60f;
                    p.HipCurve = 0.48f;
                    p.ShoulderSlim = 0.38f;
                    p.HairMatchFur = true;
                    p.HairColor = new Color32(90, 62, 46, 255);
                    p.HairBow = false;
                    p.PleatedSkirt = false;
                    p.NeckChoker = false;
                    p.CheekBlush = true;
                    p.BlushIntensity = 0.50f;
                    p.AccentColor = new Color32(236, 178, 92, 255);
                    break;
            }
            return p.Sanitize();
        }

        public FemaleModelProfile Sanitize()
        {
            FemaleModelProfile c = this;
            c.ChestSize = ClampFinite(c.ChestSize, 0f, 1.4f, 0.85f);
            c.WaistTaper = ClampFinite(c.WaistTaper, 0f, 1.0f, 0.72f);
            c.HipCurve = ClampFinite(c.HipCurve, 0f, 1.0f, 0.55f);
            c.ShoulderSlim = ClampFinite(c.ShoulderSlim, 0f, 1.0f, 0.45f);
            c.PhysicsStrength = ClampFinite(c.PhysicsStrength, 0f, 1.0f, 0.65f);
            c.BlushIntensity = ClampFinite(c.BlushIntensity, 0f, 1.0f, 0.65f);

            if ((byte)c.Hair > (byte)HairStyle.SideBraid) c.Hair = HairStyle.HighPonytail;
            if ((byte)c.Lashes > (byte)LashStyle.Glam) c.Lashes = LashStyle.Winged;

            c.Hair = HairStyle.None;
            c.Lashes = LashStyle.None;
            c.CheekBlush = false;
            c.BlushIntensity = 0f;
            c.HairBow = false;
            c.PleatedSkirt = false;
            c.NeckChoker = false;
            c.HairColor.a = 255;
            c.AccentColor.a = 255;
            return c;
        }

        private static float ClampFinite(float v, float min, float max, float fallback)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return fallback;
            return Mathf.Clamp(v, min, max);
        }

        /// <summary>
        /// Quantizes and packs the full profile + packet op + sequence into a 28-byte array.
        /// Layout:
        /// [0..3]   MagicHeader "GFM1" (uint32 LE)
        /// [4]      ProtocolVersion (1)
        /// [5]      OpCode (1 = Hello, 2 = HelloAck, 3 = ProfileUpdate)
        /// [6..9]   Sequence (uint32 LE)
        /// [10]     Flags bitfield (bit0:Enabled, bit1:CheekBlush, bit2:HairMatchFur, bit3:HairBow, bit4:PleatedSkirt, bit5:NeckChoker)
        /// [11]     HairStyle (byte)
        /// [12]     LashStyle (byte)
        /// [13]     ChestSize quantized [0..255] -> [0..1.4]
        /// [14]     WaistTaper quantized [0..255] -> [0..1.0]
        /// [15]     HipCurve quantized [0..255] -> [0..1.0]
        /// [16]     ShoulderSlim quantized [0..255] -> [0..1.0]
        /// [17]     PhysicsStrength quantized [0..255] -> [0..1.0]
        /// [18]     BlushIntensity quantized [0..255] -> [0..1.0]
        /// [19..21] HairColor RGB
        /// [22..24] AccentColor RGB
        /// [25..27] Reserved / checksum
        /// </summary>
        public byte[] EncodePacket(byte opCode, uint seq)
        {
            FemaleModelProfile s = Sanitize();
            byte[] buf = new byte[WireByteLength];

            buf[0] = (byte)(MagicHeader & 0xFF);
            buf[1] = (byte)((MagicHeader >> 8) & 0xFF);
            buf[2] = (byte)((MagicHeader >> 16) & 0xFF);
            buf[3] = (byte)((MagicHeader >> 24) & 0xFF);
            buf[4] = ProtocolVersion;
            buf[5] = opCode;

            buf[6] = (byte)(seq & 0xFF);
            buf[7] = (byte)((seq >> 8) & 0xFF);
            buf[8] = (byte)((seq >> 16) & 0xFF);
            buf[9] = (byte)((seq >> 24) & 0xFF);

            byte flags = 0;
            if (s.Enabled) flags |= 1 << 0;
            if (s.CheekBlush) flags |= 1 << 1;
            if (s.HairMatchFur) flags |= 1 << 2;
            if (s.HairBow) flags |= 1 << 3;
            if (s.PleatedSkirt) flags |= 1 << 4;
            if (s.NeckChoker) flags |= 1 << 5;
            if (s.JigglePhysicsEnabled) flags |= 1 << 6;
            if (s.CropTopShirts) flags |= 1 << 7;
            buf[10] = flags;

            buf[11] = (byte)s.Hair;
            buf[12] = (byte)s.Lashes;
            buf[13] = Quantize(s.ChestSize, 1.4f);
            buf[14] = Quantize(s.WaistTaper, 1.0f);
            buf[15] = Quantize(s.HipCurve, 1.0f);
            buf[16] = Quantize(s.ShoulderSlim, 1.0f);
            buf[17] = Quantize(s.PhysicsStrength, 1.0f);
            buf[18] = Quantize(s.BlushIntensity, 1.0f);

            buf[19] = s.HairColor.r;
            buf[20] = s.HairColor.g;
            buf[21] = s.HairColor.b;

            buf[22] = s.AccentColor.r;
            buf[23] = s.AccentColor.g;
            buf[24] = s.AccentColor.b;

            // Simple integrity checksum in bytes 25..26 (helps ignore unrelated/corrupted payloads)
            ushort sum = ComputeChecksum(buf, 0, 25);
            buf[25] = (byte)(sum & 0xFF);
            buf[26] = (byte)((sum >> 8) & 0xFF);
            buf[27] = 0;

            return buf;
        }

        public static bool TryDecodePacket(byte[] buf, out byte opCode, out uint seq, out FemaleModelProfile profile)
        {
            opCode = 0;
            seq = 0;
            profile = default;

            if (buf == null || buf.Length != WireByteLength) return false;

            uint magic = (uint)(buf[0] | (buf[1] << 8) | (buf[2] << 16) | (buf[3] << 24));
            if (magic != MagicHeader) return false;
            if (buf[4] != ProtocolVersion) return false;

            ushort expected = ComputeChecksum(buf, 0, 25);
            ushort got = (ushort)(buf[25] | (buf[26] << 8));
            if (expected != got) return false;

            opCode = buf[5];
            seq = (uint)(buf[6] | (buf[7] << 8) | (buf[8] << 16) | (buf[9] << 24));

            byte flags = buf[10];
            FemaleModelProfile p = new FemaleModelProfile
            {
                Enabled = (flags & (1 << 0)) != 0,
                CheekBlush = (flags & (1 << 1)) != 0,
                HairMatchFur = (flags & (1 << 2)) != 0,
                HairBow = (flags & (1 << 3)) != 0,
                PleatedSkirt = (flags & (1 << 4)) != 0,
                NeckChoker = (flags & (1 << 5)) != 0,
                JigglePhysicsEnabled = (flags & (1 << 6)) != 0,
                CropTopShirts = (flags & (1 << 7)) != 0,
                Hair = (HairStyle)buf[11],
                Lashes = (LashStyle)buf[12],
                ChestSize = Dequantize(buf[13], 1.4f),
                WaistTaper = Dequantize(buf[14], 1.0f),
                HipCurve = Dequantize(buf[15], 1.0f),
                ShoulderSlim = Dequantize(buf[16], 1.0f),
                PhysicsStrength = Dequantize(buf[17], 1.0f),
                BlushIntensity = Dequantize(buf[18], 1.0f),
                HairColor = new Color32(buf[19], buf[20], buf[21], 255),
                AccentColor = new Color32(buf[22], buf[23], buf[24], 255)
            };

            profile = p.Sanitize();
            return true;
        }

        private static byte Quantize(float val, float max)
        {
            float t = Mathf.Clamp01(val / max);
            return (byte)Mathf.RoundToInt(t * 255f);
        }

        private static float Dequantize(byte b, float max)
        {
            return (b / 255f) * max;
        }

        private static ushort ComputeChecksum(byte[] data, int offset, int length)
        {
            uint a = 1;
            uint b = 0;
            for (int i = offset; i < offset + length; i++)
            {
                a = (a + data[i]) % 251u;
                b = (b + a) % 251u;
            }
            return (ushort)((b << 8) | a);
        }

        /// <summary>
        /// Structural equality check for whether the sculpted Gorilla body mesh needs regenerating.
        /// </summary>
        public bool SameBodySculptAs(FemaleModelProfile other)
        {
            return Enabled == other.Enabled
                && CropTopShirts == other.CropTopShirts
                && Mathf.Abs(WaistTaper - other.WaistTaper) < 0.008f
                && Mathf.Abs(HipCurve - other.HipCurve) < 0.008f
                && Mathf.Abs(ShoulderSlim - other.ShoulderSlim) < 0.008f
                && Mathf.Abs(ChestSize - other.ChestSize) < 0.008f;
        }

        public bool Equals(FemaleModelProfile other)
        {
            return Enabled == other.Enabled
                && JigglePhysicsEnabled == other.JigglePhysicsEnabled
                && CropTopShirts == other.CropTopShirts
                && Hair == other.Hair
                && Lashes == other.Lashes
                && CheekBlush == other.CheekBlush
                && HairMatchFur == other.HairMatchFur
                && HairBow == other.HairBow
                && PleatedSkirt == other.PleatedSkirt
                && NeckChoker == other.NeckChoker
                && HairColor.r == other.HairColor.r && HairColor.g == other.HairColor.g && HairColor.b == other.HairColor.b
                && AccentColor.r == other.AccentColor.r && AccentColor.g == other.AccentColor.g && AccentColor.b == other.AccentColor.b
                && Mathf.Abs(ChestSize - other.ChestSize) < 0.005f
                && Mathf.Abs(WaistTaper - other.WaistTaper) < 0.005f
                && Mathf.Abs(HipCurve - other.HipCurve) < 0.005f
                && Mathf.Abs(ShoulderSlim - other.ShoulderSlim) < 0.005f
                && Mathf.Abs(PhysicsStrength - other.PhysicsStrength) < 0.005f
                && Mathf.Abs(BlushIntensity - other.BlushIntensity) < 0.005f;
        }
    }
}
