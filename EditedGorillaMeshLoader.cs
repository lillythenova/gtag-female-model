using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using UnityEngine;

namespace GTagFemaleModel
{
    /// <summary>
    /// Loads the real extracted & edited Gorilla Tag female player meshes (full 32-bone gorilla
    /// + 38-bone gorilla_Headless, complete with exact submeshes, UVs, bone weights, bindposes,
    /// and 17 sparse GPU BlendShapes: 7 individually modeled cup shapes AA-E + Waist + Shoulders + 8 Jiggle)
    /// from embedded resources or optional user-edited .gfmesh overrides.
    /// </summary>
    public static class EditedGorillaMeshLoader
    {
        public const int BsCupAA = 0;
        public const int BsCupA = 1;
        public const int BsCupB = 2;
        public const int BsCupC = 3;
        public const int BsCupD = 4;
        public const int BsCupDD = 5;
        public const int BsCupE = 6;
        public const int CupBlendShapeCount = 7;

        public const int BsWaistCurve = 7;
        public const int BsShoulderSlim = 8;
        public const int BsJiggleLUp = 9;
        public const int BsJiggleLDown = 10;
        public const int BsJiggleLRight = 11;
        public const int BsJiggleLLeft = 12;
        public const int BsJiggleRUp = 13;
        public const int BsJiggleRDown = 14;
        public const int BsJiggleRRight = 15;
        public const int BsJiggleRLeft = 16;

        public const int ExpectedDefaultBones = 32;
        public const int ExpectedDefaultSubmeshes = 3;
        public const int ExpectedHeadlessBones = 38;
        public const int ExpectedHeadlessSubmeshes = 2;

        private const string ResDefault = "GTagFemaleModel.Resources.GorillaFemale_Default.gfmesh";
        private const string ResHeadless = "GTagFemaleModel.Resources.GorillaFemale_Headless.gfmesh";

        public static Mesh FemaleDefaultMesh { get; private set; }
        public static Mesh FemaleHeadlessMesh { get; private set; }
        public static bool Loaded { get; private set; }

        public static bool IsEditedFemaleMesh(Mesh m)
        {
            if (m == null) return false;
            return m == FemaleDefaultMesh || m == FemaleHeadlessMesh;
        }

        public static void EnsureLoaded()
        {
            if (Loaded && FemaleDefaultMesh != null && FemaleHeadlessMesh != null) return;
            Loaded = true;

            FemaleDefaultMesh = LoadWithOptionalOverride("GorillaFemale_Default.gfmesh", ResDefault, "GorillaPlayer_Female");
            FemaleHeadlessMesh = LoadWithOptionalOverride("GorillaFemale_Headless.gfmesh", ResHeadless, "GorillaPlayer_Female_Headless");

            if (Plugin.Log != null)
            {
                Plugin.Log.LogInfo(
                    $"[EditedMesh] Loaded edited Gorilla FBX meshes: " +
                    $"Default={(FemaleDefaultMesh != null ? FemaleDefaultMesh.vertexCount + "v/" + FemaleDefaultMesh.blendShapeCount + "bs" : "null")}, " +
                    $"Headless={(FemaleHeadlessMesh != null ? FemaleHeadlessMesh.vertexCount + "v/" + FemaleHeadlessMesh.blendShapeCount + "bs" : "null")}");
            }
        }

        private static Mesh LoadWithOptionalOverride(string customFileName, string resourceName, string meshName)
        {
            try
            {
                // Optional drop-in override folder if user exports a custom .gfmesh from Models/GorillaPlayer_Female.fbx
                string asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (!string.IsNullOrEmpty(asmDir))
                {
                    string customPath = Path.Combine(asmDir, "GTagFemaleModel_Custom", customFileName);
                    if (File.Exists(customPath))
                    {
                        using (FileStream fs = File.OpenRead(customPath))
                        {
                            Mesh custom = ParseGfMeshStream(fs, meshName);
                            if (custom != null) return custom;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[EditedMesh] Custom override load failed ({customFileName}): {ex.Message}");
            }

            try
            {
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(resourceName))
                {
                    if (s == null)
                    {
                        Plugin.Log?.LogError($"[EditedMesh] Embedded resource missing: {resourceName}");
                        return null;
                    }
                    return ParseGfMeshStream(s, meshName);
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogError($"[EditedMesh] Failed to load {resourceName}: {ex.Message}");
                return null;
            }
        }

        private static Mesh ParseGfMeshStream(Stream input, string meshName)
        {
            byte[] header = new byte[8];
            ReadExact(input, header, 8);
            if (header[0] != (byte)'G' || header[1] != (byte)'F' || header[2] != (byte)'M' || header[3] != (byte)'D')
            {
                throw new InvalidDataException("Invalid .gfmesh magic header");
            }

            int rawSize = BitConverter.ToInt32(header, 4);
            if (rawSize <= 0 || rawSize > 32 * 1024 * 1024)
            {
                throw new InvalidDataException("Invalid .gfmesh uncompressed size: " + rawSize);
            }

            byte[] raw = new byte[rawSize];
            using (DeflateStream ds = new DeflateStream(input, CompressionMode.Decompress, leaveOpen: true))
            {
                ReadExact(ds, raw, rawSize);
            }

            using (MemoryStream ms = new MemoryStream(raw, writable: false))
            using (BinaryReader br = new BinaryReader(ms, Encoding.UTF8))
            {
                byte[] magic = br.ReadBytes(4);
                if (magic[0] != (byte)'G' || magic[1] != (byte)'F' || magic[2] != (byte)'M' || magic[3] != (byte)'2')
                {
                    throw new InvalidDataException("Invalid .gfmesh payload magic");
                }

                int vCount = (int)br.ReadUInt32();
                int subCount = (int)br.ReadUInt32();
                int bpCount = (int)br.ReadUInt32();
                int bsCount = (int)br.ReadUInt32();

                Vector3[] verts = new Vector3[vCount];
                for (int i = 0; i < vCount; i++)
                    verts[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

                Vector3[] normals = new Vector3[vCount];
                for (int i = 0; i < vCount; i++)
                    normals[i] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

                Vector4[] tangents = new Vector4[vCount];
                for (int i = 0; i < vCount; i++)
                    tangents[i] = new Vector4(br.ReadSingle(), br.ReadSingle(), br.ReadSingle(), br.ReadSingle());

                Color32[] colors = new Color32[vCount];
                for (int i = 0; i < vCount; i++)
                    colors[i] = new Color32(br.ReadByte(), br.ReadByte(), br.ReadByte(), br.ReadByte());

                Vector2[] uv0 = new Vector2[vCount];
                for (int i = 0; i < vCount; i++)
                    uv0[i] = new Vector2(br.ReadSingle(), br.ReadSingle());

                Vector2[] uv1 = new Vector2[vCount];
                for (int i = 0; i < vCount; i++)
                    uv1[i] = new Vector2(br.ReadSingle(), br.ReadSingle());

                BoneWeight[] bws = new BoneWeight[vCount];
                for (int i = 0; i < vCount; i++)
                {
                    BoneWeight bw = new BoneWeight
                    {
                        weight0 = br.ReadSingle(),
                        weight1 = br.ReadSingle(),
                        weight2 = br.ReadSingle(),
                        weight3 = br.ReadSingle(),
                        boneIndex0 = br.ReadUInt16(),
                        boneIndex1 = br.ReadUInt16(),
                        boneIndex2 = br.ReadUInt16(),
                        boneIndex3 = br.ReadUInt16()
                    };
                    bws[i] = bw;
                }

                Matrix4x4[] bindposes = new Matrix4x4[bpCount];
                for (int i = 0; i < bpCount; i++)
                {
                    Matrix4x4 m = new Matrix4x4();
                    // Unity serialized assets & our Blender .gfmesh exporter store Matrix4x4 ROW-MAJOR (row0..row3)!
                    m.m00 = br.ReadSingle(); m.m01 = br.ReadSingle(); m.m02 = br.ReadSingle(); m.m03 = br.ReadSingle();
                    m.m10 = br.ReadSingle(); m.m11 = br.ReadSingle(); m.m12 = br.ReadSingle(); m.m13 = br.ReadSingle();
                    m.m20 = br.ReadSingle(); m.m21 = br.ReadSingle(); m.m22 = br.ReadSingle(); m.m23 = br.ReadSingle();
                    m.m30 = br.ReadSingle(); m.m31 = br.ReadSingle(); m.m32 = br.ReadSingle(); m.m33 = br.ReadSingle();
                    bindposes[i] = m;
                }

                if (bpCount > 0)
                {
                    Matrix4x4 b0 = bindposes[0];
                    if (Mathf.Abs(b0.m33 - 1f) > 0.02f || Mathf.Abs(b0.m30) > 0.02f || Mathf.Abs(b0.m31) > 0.02f || Mathf.Abs(b0.m32) > 0.02f)
                    {
                        throw new InvalidDataException($"Corrupt/transposed bindpose[0] detected in {meshName}: row3=({b0.m30},{b0.m31},{b0.m32},{b0.m33})");
                    }
                }

                Mesh mesh = new Mesh { name = meshName };
                mesh.hideFlags = HideFlags.HideAndDontSave;
                mesh.indexFormat = vCount > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                mesh.vertices = verts;
                mesh.normals = normals;
                mesh.tangents = tangents;
                mesh.colors32 = colors;
                mesh.uv = uv0;
                mesh.uv2 = uv1;
                mesh.boneWeights = bws;
                mesh.bindposes = bindposes;

                mesh.subMeshCount = subCount;
                for (int s = 0; s < subCount; s++)
                {
                    int idxCount = (int)br.ReadUInt32();
                    int[] tris = new int[idxCount];
                    for (int k = 0; k < idxCount; k++) tris[k] = (int)br.ReadUInt32();
                    mesh.SetTriangles(tris, s);
                }

                // Reusable scratch buffers for sparse GPU BlendShape loading
                Vector3[] dv = new Vector3[vCount];
                Vector3[] dn = new Vector3[vCount];
                for (int b = 0; b < bsCount; b++)
                {
                    int nameLen = br.ReadUInt16();
                    string bsName = Encoding.UTF8.GetString(br.ReadBytes(nameLen));
                    int nzCount = (int)br.ReadUInt32();

                    Array.Clear(dv, 0, vCount);
                    Array.Clear(dn, 0, vCount);
                    for (int k = 0; k < nzCount; k++)
                    {
                        int vi = (int)br.ReadUInt32();
                        float dx = br.ReadSingle(), dy = br.ReadSingle(), dz = br.ReadSingle();
                        float nx = br.ReadSingle(), ny = br.ReadSingle(), nz = br.ReadSingle();
                        if (vi >= 0 && vi < vCount)
                        {
                            dv[vi] = new Vector3(dx, dy, dz);
                            dn[vi] = new Vector3(nx, ny, nz);
                        }
                    }

                    mesh.AddBlendShapeFrame(bsName, 100f, dv, dn, null);
                }

                mesh.RecalculateBounds();
                // Pad local bounds slightly so GPU BlendShape expansion never clips frustum culling
                Bounds bnd = mesh.bounds;
                bnd.Expand(bnd.size * 0.16f);
                mesh.bounds = bnd;

                return mesh;
            }
        }

        private static void ReadExact(Stream stream, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, total, count - total);
                if (n <= 0) throw new EndOfStreamException("Unexpected EOF while reading .gfmesh");
                total += n;
            }
        }
    }
}
