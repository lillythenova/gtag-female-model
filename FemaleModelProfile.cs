using System;
using UnityEngine;

namespace GTagFemaleModel
{
    public enum NetworkSafetyScope : byte
    {
        ModdedOnly = 0,
        ModdedAndPrivate = 1,
        DisabledLocalOnly = 2,
        AllLobbies = 3
    }

    /// <summary>
    /// Compact validated appearance profile packed into a 28-byte GFM1 packet for
    /// GorillaLibrary NetChannel sync (zero CustomProperties, checksummed, bounds-clamped).
    /// </summary>
    [Serializable]
    public struct FemaleModelProfile : IEquatable<FemaleModelProfile>
    {
        public const int WireByteLength = 28;
        public const byte ProtocolVersion = 1;
        public const uint MagicHeader = 0x314D4647u; // "GFM1"

        public bool Enabled;
        public float ChestSize;           // 0.0 .. 1.4 (Flat .. E)
        public float WaistTaper;          // 0.0 .. 1.0
        public float ShoulderSlim;        // 0.0 .. 1.0
        public bool JigglePhysicsEnabled;
        public float PhysicsStrength;     // 0.1 .. 1.0
        public bool CropTopShirts;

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

        public static string GetCupSizeName(float chestSize) => CupSizeNames[GetCupSizeIndex(chestSize)];

        public static float StepCupSize(float chestSize, int dir)
        {
            int next = Mathf.Clamp(GetCupSizeIndex(chestSize) + dir, 0, CupSizeValues.Length - 1);
            return CupSizeValues[next];
        }

        public static float CycleCupSize(float chestSize)
        {
            return CupSizeValues[(GetCupSizeIndex(chestSize) + 1) % CupSizeValues.Length];
        }

        public static FemaleModelProfile CreateDefault()
        {
            return new FemaleModelProfile
            {
                Enabled = true,
                ChestSize = 0.78f, // Cup C
                WaistTaper = 0.70f,
                ShoulderSlim = 0.48f,
                JigglePhysicsEnabled = true,
                PhysicsStrength = 0.55f,
                CropTopShirts = false
            };
        }

        public FemaleModelProfile Sanitize()
        {
            FemaleModelProfile c = this;
            c.ChestSize = ClampFinite(c.ChestSize, 0f, 1.4f, 0.78f);
            c.WaistTaper = ClampFinite(c.WaistTaper, 0f, 1.0f, 0.70f);
            c.ShoulderSlim = ClampFinite(c.ShoulderSlim, 0f, 1.0f, 0.48f);
            c.PhysicsStrength = ClampFinite(c.PhysicsStrength, 0f, 1.0f, 0.55f);
            return c;
        }

        private static float ClampFinite(float v, float min, float max, float fallback)
        {
            if (float.IsNaN(v) || float.IsInfinity(v)) return fallback;
            return Mathf.Clamp(v, min, max);
        }

        /// <summary>
        /// Packs the profile + opcode + sequence into a 28-byte GFM1 packet.
        /// Layout preserves backwards compatibility with all GFM1 peers:
        /// [0..3] Magic "GFM1", [4] Version, [5] OpCode, [6..9] Seq,
        /// [10] Flags (bit0:Enabled, bit6:Jiggle, bit7:CropTopShirts),
        /// [13] ChestSize, [14] WaistTaper, [15] WaistTaper (legacy hip slot),
        /// [16] ShoulderSlim, [17] PhysicsStrength, [25..26] Checksum.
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
            if (s.JigglePhysicsEnabled) flags |= 1 << 6;
            if (s.CropTopShirts) flags |= 1 << 7;
            buf[10] = flags;

            buf[13] = Quantize(s.ChestSize, 1.4f);
            buf[14] = Quantize(s.WaistTaper, 1.0f);
            buf[15] = buf[14];
            buf[16] = Quantize(s.ShoulderSlim, 1.0f);
            buf[17] = Quantize(s.PhysicsStrength, 1.0f);

            ushort sum = ComputeChecksum(buf, 0, 25);
            buf[25] = (byte)(sum & 0xFF);
            buf[26] = (byte)((sum >> 8) & 0xFF);
            return buf;
        }

        public static bool TryDecodePacket(byte[] buf, out byte opCode, out uint seq, out FemaleModelProfile profile)
        {
            opCode = 0;
            seq = 0;
            profile = default;

            if (buf == null || buf.Length != WireByteLength) return false;

            uint magic = (uint)(buf[0] | (buf[1] << 8) | (buf[2] << 16) | (buf[3] << 24));
            if (magic != MagicHeader || buf[4] != ProtocolVersion) return false;

            ushort expected = ComputeChecksum(buf, 0, 25);
            ushort got = (ushort)(buf[25] | (buf[26] << 8));
            if (expected != got) return false;

            opCode = buf[5];
            seq = (uint)(buf[6] | (buf[7] << 8) | (buf[8] << 16) | (buf[9] << 24));

            byte flags = buf[10];
            FemaleModelProfile p = new FemaleModelProfile
            {
                Enabled = (flags & (1 << 0)) != 0,
                JigglePhysicsEnabled = (flags & (1 << 6)) != 0,
                CropTopShirts = (flags & (1 << 7)) != 0,
                ChestSize = Dequantize(buf[13], 1.4f),
                WaistTaper = Dequantize(buf[14], 1.0f),
                ShoulderSlim = Dequantize(buf[16], 1.0f),
                PhysicsStrength = Dequantize(buf[17], 1.0f)
            };

            profile = p.Sanitize();
            return true;
        }

        private static byte Quantize(float val, float max) => (byte)Mathf.RoundToInt(Mathf.Clamp01(val / max) * 255f);
        private static float Dequantize(byte b, float max) => (b / 255f) * max;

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

        public bool SameBodySculptAs(FemaleModelProfile other)
        {
            return Enabled == other.Enabled
                && CropTopShirts == other.CropTopShirts
                && Mathf.Abs(WaistTaper - other.WaistTaper) < 0.008f
                && Mathf.Abs(ShoulderSlim - other.ShoulderSlim) < 0.008f
                && Mathf.Abs(ChestSize - other.ChestSize) < 0.008f;
        }

        public bool Equals(FemaleModelProfile other)
        {
            return Enabled == other.Enabled
                && JigglePhysicsEnabled == other.JigglePhysicsEnabled
                && CropTopShirts == other.CropTopShirts
                && Mathf.Abs(ChestSize - other.ChestSize) < 0.005f
                && Mathf.Abs(WaistTaper - other.WaistTaper) < 0.005f
                && Mathf.Abs(ShoulderSlim - other.ShoulderSlim) < 0.005f
                && Mathf.Abs(PhysicsStrength - other.PhysicsStrength) < 0.005f;
        }
    }
}
