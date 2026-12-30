using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace GTagFemaleModel
{
    /// <summary>
    /// Reads non-readable Unity 6000 meshes (isReadable == false — such as official Gorilla Tag shirts,
    /// jackets, coats, sweaters, and non-readable .gshirt bundles) from GPU vertex, index, AND bone-weight
    /// buffers via AsyncGPUReadback so jackets & shirts can be conformed cleanly!
    /// Guarantees we never produce an unskinned clone for a SkinnedMeshRenderer (prevents invisible jackets!).
    /// </summary>
    public static class GpuMeshExtractor
    {
        private sealed class PendingReadback
        {
            public Mesh Source;
            public int SourceId;
            public string SourceName;
            public int VertexCount;
            public int StreamCount;
            public bool NeedsBoneWeights;
            public int BoneWeightStride;
            public int[] StreamStrides;
            public GraphicsBuffer[] VertexBuffers;
            public GraphicsBuffer IndexBuffer;
            public GraphicsBuffer BoneWeightBuffer;
            public byte[][] VertexBytes;
            public byte[] IndexBytes;
            public byte[] BoneWeightBytes;
            public int Remaining;
            public bool Failed;
            public Action OnCompleted;
        }

        private static readonly Dictionary<int, Mesh> ReadableCache = new Dictionary<int, Mesh>();
        private static readonly HashSet<int> FailedIds = new HashSet<int>();
        private static readonly Dictionary<int, PendingReadback> InFlight = new Dictionary<int, PendingReadback>();

        public static bool TryGetReadableMesh(Mesh src, out Mesh readable, out bool pending, Action onReady = null)
        {
            readable = null;
            pending = false;

            if (src == null) return false;
            if (src.isReadable)
            {
                readable = src;
                return true;
            }

            int id = src.GetInstanceID();
            if (ReadableCache.TryGetValue(id, out Mesh cached) && cached != null)
            {
                readable = cached;
                return true;
            }

            if (FailedIds.Contains(id))
            {
                return false;
            }

            if (InFlight.TryGetValue(id, out PendingReadback existing))
            {
                if (onReady != null) existing.OnCompleted += onReady;
                pending = true;
                return false;
            }

            if (!StartReadback(src, id, onReady))
            {
                FailedIds.Add(id);
                return false;
            }

            pending = true;
            return false;
        }

        private static bool StartReadback(Mesh src, int id, Action onReady)
        {
            GraphicsBuffer[] vbs = null;
            GraphicsBuffer ib = null;
            GraphicsBuffer bwb = null;
            try
            {
                int vCount = src.vertexCount;
                int streamCount = src.vertexBufferCount;
                if (vCount <= 0 || vCount > 28000 || streamCount <= 0 || streamCount > 4)
                    return false;

                if (!src.HasVertexAttribute(VertexAttribute.Position))
                {
                    Plugin.Log?.LogWarning($"[GpuMeshExtractor] '{src.name}' missing Position attribute; skipping.");
                    return false;
                }

                // NEVER mutate src.vertexBufferTarget or src.indexBufferTarget on non-readable meshes!
                // On Unity 6000 meshes with m_KeepVertices==0 / m_KeepIndices==0 (like GorillaShirts Hoodie.gshirt,
                // Pride Hoodies, and official jackets), mutating buffer target flags DESTROYS the GPU buffers
                // with no CPU copy to re-upload, throwing "index buffer is null" and making the shirt vanish!
                int[] strides = new int[streamCount];
                vbs = new GraphicsBuffer[streamCount];
                int activeStreams = 0;

                for (int s = 0; s < streamCount; s++)
                {
                    strides[s] = src.GetVertexBufferStride(s);
                    if (strides[s] <= 0) continue;
                    GraphicsBuffer gb = src.GetVertexBuffer(s);
                    if (gb == null || !gb.IsValid())
                    {
                        Plugin.Log?.LogWarning($"[GpuMeshExtractor] '{src.name}' GetVertexBuffer({s}) returned null/invalid (readable={src.isReadable}, streams={streamCount}).");
                        DisposeBuffers(vbs, ib, bwb);
                        return false;
                    }
                    vbs[s] = gb;
                    activeStreams++;
                }

                ib = src.GetIndexBuffer();
                if (activeStreams == 0 || ib == null || !ib.IsValid())
                {
                    Plugin.Log?.LogWarning($"[GpuMeshExtractor] '{src.name}' GetIndexBuffer returned null/invalid (activeStreams={activeStreams}).");
                    DisposeBuffers(vbs, ib, bwb);
                    return false;
                }

                // Check if this is a skinned mesh (has bindposes) whose weights are NOT in the vertex streams!
                bool hasBindposes = false;
                try { hasBindposes = src.bindposes != null && src.bindposes.Length > 0; } catch (Exception) { }
                bool hasStreamWeights = src.HasVertexAttribute(VertexAttribute.BlendWeight)
                                        && src.HasVertexAttribute(VertexAttribute.BlendIndices);

                int extraReqs = 0;
                int bwStride = 0;
                if (hasBindposes && !hasStreamWeights)
                {
                    // Try 4-bone normalized layout first, then the mesh's native skinWeightBufferLayout (e.g. TwoBones/OneBone on official jackets!)
                    try { bwb = src.GetBoneWeightBuffer(SkinWeights.FourBones); } catch (Exception) { bwb = null; }
                    if (bwb == null || !bwb.IsValid())
                    {
                        try
                        {
                            SkinWeights nativeLayout = src.skinWeightBufferLayout;
                            if (nativeLayout != SkinWeights.Unlimited && nativeLayout != SkinWeights.FourBones)
                                bwb = src.GetBoneWeightBuffer(nativeLayout);
                        }
                        catch (Exception) { bwb = null; }
                    }
                    if (bwb != null && bwb.IsValid())
                    {
                        bwStride = bwb.stride;
                        extraReqs = 1;
                    }
                }

                PendingReadback job = new PendingReadback
                {
                    Source = src,
                    SourceId = id,
                    SourceName = src.name ?? "mesh",
                    VertexCount = vCount,
                    StreamCount = streamCount,
                    NeedsBoneWeights = hasBindposes,
                    BoneWeightStride = bwStride,
                    StreamStrides = strides,
                    VertexBuffers = vbs,
                    IndexBuffer = ib,
                    BoneWeightBuffer = bwb,
                    VertexBytes = new byte[streamCount][],
                    Remaining = activeStreams + 1 + extraReqs,
                    OnCompleted = onReady
                };
                InFlight[id] = job;

                for (int s = 0; s < streamCount; s++)
                {
                    if (vbs[s] == null) continue;
                    int streamIndex = s;
                    AsyncGPUReadback.Request(vbs[streamIndex], req => OnVertexBufferDone(job, streamIndex, req));
                }
                AsyncGPUReadback.Request(ib, req => OnIndexBufferDone(job, req));
                if (bwb != null)
                {
                    AsyncGPUReadback.Request(bwb, req => OnBoneWeightBufferDone(job, req));
                }
                return true;
            }
            catch (Exception ex)
            {
                DisposeBuffers(vbs, ib, bwb);
                InFlight.Remove(id);
                Plugin.Log?.LogWarning($"[GpuMeshExtractor] GPU readback unavailable for '{src.name}': {ex.Message}");
                return false;
            }
        }

        private static byte[] TrySyncBufferReadFallback(GraphicsBuffer gb)
        {
            if (gb == null || !gb.IsValid()) return null;
            int byteLen = gb.count * gb.stride;
            if (byteLen <= 0 || byteLen > 32 * 1024 * 1024) return null;

            // Attempt 1: direct GetData (works on CPU-readable/staging-capable buffers)
            try
            {
                byte[] arr = new byte[byteLen];
                gb.GetData(arr);
                return arr;
            }
            catch (Exception) { }

            // Attempt 2: GPU-to-GPU Graphics.CopyBuffer into a temporary staging-readable GraphicsBuffer
            // (100% read-only on the source Mesh buffer -> can NEVER damage or hide the original garment!)
            GraphicsBuffer staging = null;
            try
            {
                int dwordCount = (byteLen + 3) / 4;
                staging = new GraphicsBuffer(GraphicsBuffer.Target.CopyDestination | GraphicsBuffer.Target.Raw, dwordCount, 4);
                Graphics.CopyBuffer(gb, staging);
                byte[] padded = new byte[dwordCount * 4];
                staging.GetData(padded);
                if (padded.Length == byteLen) return padded;
                byte[] trimmed = new byte[byteLen];
                Buffer.BlockCopy(padded, 0, trimmed, 0, byteLen);
                return trimmed;
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                if (staging != null) staging.Dispose();
            }
        }

        private static void OnVertexBufferDone(PendingReadback job, int streamIdx, AsyncGPUReadbackRequest req)
        {
            try
            {
                if (!req.hasError)
                {
                    job.VertexBytes[streamIdx] = req.GetData<byte>(0).ToArray();
                }
                else
                {
                    // Fallback to synchronous GraphicsBuffer.GetData on D3D11/DXVK if AsyncGPUReadback rejects raw vertex buffer!
                    byte[] sync = TrySyncBufferReadFallback(job.VertexBuffers != null && streamIdx < job.VertexBuffers.Length ? job.VertexBuffers[streamIdx] : null);
                    if (sync != null) job.VertexBytes[streamIdx] = sync;
                    else job.Failed = true;
                }
            }
            catch (Exception) { job.Failed = true; }
            finally
            {
                if (job.VertexBuffers != null && streamIdx < job.VertexBuffers.Length && job.VertexBuffers[streamIdx] != null)
                {
                    job.VertexBuffers[streamIdx].Dispose();
                    job.VertexBuffers[streamIdx] = null;
                }
                CheckJobCompletion(job);
            }
        }

        private static void OnIndexBufferDone(PendingReadback job, AsyncGPUReadbackRequest req)
        {
            try
            {
                if (!req.hasError)
                {
                    job.IndexBytes = req.GetData<byte>(0).ToArray();
                }
                else
                {
                    byte[] sync = TrySyncBufferReadFallback(job.IndexBuffer);
                    if (sync != null) job.IndexBytes = sync;
                    else job.Failed = true;
                }
            }
            catch (Exception) { job.Failed = true; }
            finally
            {
                if (job.IndexBuffer != null)
                {
                    job.IndexBuffer.Dispose();
                    job.IndexBuffer = null;
                }
                CheckJobCompletion(job);
            }
        }

        private static void OnBoneWeightBufferDone(PendingReadback job, AsyncGPUReadbackRequest req)
        {
            try
            {
                if (!req.hasError) job.BoneWeightBytes = req.GetData<byte>(0).ToArray();
                else job.BoneWeightBytes = TrySyncBufferReadFallback(job.BoneWeightBuffer);
            }
            catch (Exception) { }
            finally
            {
                if (job.BoneWeightBuffer != null)
                {
                    job.BoneWeightBuffer.Dispose();
                    job.BoneWeightBuffer = null;
                }
                CheckJobCompletion(job);
            }
        }

        private static void CheckJobCompletion(PendingReadback job)
        {
            job.Remaining--;
            if (job.Remaining > 0) return;

            InFlight.Remove(job.SourceId);

            if (job.Failed || job.Source == null || job.IndexBytes == null)
            {
                FailedIds.Add(job.SourceId);
                Plugin.Log?.LogWarning($"[GpuMeshExtractor] Readback failed for non-readable mesh '{job.SourceName}' (falling back to safe anti-clip).");
                job.OnCompleted?.Invoke();
                return;
            }

            try
            {
                Mesh built = BuildReadableMesh(job);
                if (built != null)
                {
                    built.hideFlags = HideFlags.HideAndDontSave;
                    ReadableCache[job.SourceId] = built;
                    Plugin.Log?.LogInfo($"[GpuMeshExtractor] Extracted non-readable garment '{job.SourceName}' ({built.vertexCount}v, skinned={built.boneWeights != null && built.boneWeights.Length > 0}).");
                }
                else
                {
                    FailedIds.Add(job.SourceId);
                    Plugin.Log?.LogWarning($"[GpuMeshExtractor] Could not reconstruct '{job.SourceName}' (skinned={job.NeedsBoneWeights}); falling back to safe anti-clip.");
                }
            }
            catch (Exception ex)
            {
                FailedIds.Add(job.SourceId);
                Plugin.Log?.LogWarning($"[GpuMeshExtractor] Decode error for '{job.SourceName}': {ex.Message}");
            }

            job.OnCompleted?.Invoke();
        }

        private static Mesh BuildReadableMesh(PendingReadback job)
        {
            Mesh src = job.Source;
            int vCount = job.VertexCount;

            Vector3[] verts = ReadVector3Attr(job, VertexAttribute.Position);
            if (verts == null || verts.Length != vCount) return null;

            Vector3[] normals = src.HasVertexAttribute(VertexAttribute.Normal) ? ReadVector3Attr(job, VertexAttribute.Normal) : null;
            Vector4[] tangents = src.HasVertexAttribute(VertexAttribute.Tangent) ? ReadVector4Attr(job, VertexAttribute.Tangent) : null;
            Color32[] colors = src.HasVertexAttribute(VertexAttribute.Color) ? ReadColor32Attr(job, VertexAttribute.Color) : null;
            Vector2[] uv0 = src.HasVertexAttribute(VertexAttribute.TexCoord0) ? ReadVector2Attr(job, VertexAttribute.TexCoord0) : null;
            Vector2[] uv1 = src.HasVertexAttribute(VertexAttribute.TexCoord1) ? ReadVector2Attr(job, VertexAttribute.TexCoord1) : null;
            Vector2[] uv2 = src.HasVertexAttribute(VertexAttribute.TexCoord2) ? ReadVector2Attr(job, VertexAttribute.TexCoord2) : null;
            Vector2[] uv3 = src.HasVertexAttribute(VertexAttribute.TexCoord3) ? ReadVector2Attr(job, VertexAttribute.TexCoord3) : null;

            BoneWeight[] boneWeights = null;
            if (src.HasVertexAttribute(VertexAttribute.BlendWeight) && src.HasVertexAttribute(VertexAttribute.BlendIndices))
            {
                Vector4[] bw = ReadVector4Attr(job, VertexAttribute.BlendWeight);
                int[] bi = ReadInt4Attr(job, VertexAttribute.BlendIndices);
                if (bw != null && bi != null && bi.Length == vCount * 4)
                {
                    boneWeights = new BoneWeight[vCount];
                    for (int i = 0; i < vCount; i++)
                    {
                        float w0 = Mathf.Max(0f, bw[i].x);
                        float w1 = Mathf.Max(0f, bw[i].y);
                        float w2 = Mathf.Max(0f, bw[i].z);
                        float w3 = Mathf.Max(0f, bw[i].w);
                        float sum = w0 + w1 + w2 + w3;
                        if (sum > 1e-6f) { w0 /= sum; w1 /= sum; w2 /= sum; w3 /= sum; }
                        else { w0 = 1f; w1 = w2 = w3 = 0f; }

                        int bBase = i * 4;
                        boneWeights[i] = new BoneWeight
                        {
                            weight0 = w0, weight1 = w1, weight2 = w2, weight3 = w3,
                            boneIndex0 = Mathf.Max(0, bi[bBase + 0]),
                            boneIndex1 = Mathf.Max(0, bi[bBase + 1]),
                            boneIndex2 = Mathf.Max(0, bi[bBase + 2]),
                            boneIndex3 = Mathf.Max(0, bi[bBase + 3])
                        };
                    }
                }
            }
            else if (job.BoneWeightBytes != null && job.BoneWeightBytes.Length >= vCount * 4)
            {
                byte[] b = job.BoneWeightBytes;
                int bwStride = job.BoneWeightStride > 0 ? job.BoneWeightStride : (b.Length / vCount);
                boneWeights = new BoneWeight[vCount];
                if (bwStride >= 32 && b.Length >= vCount * 32)
                {
                    // FourBones layout: 4 floats (weights) + 4 ints (indices) = 32 bytes/vertex
                    for (int i = 0; i < vCount; i++)
                    {
                        int o = i * bwStride;
                        float w0 = Mathf.Max(0f, BitConverter.ToSingle(b, o + 0));
                        float w1 = Mathf.Max(0f, BitConverter.ToSingle(b, o + 4));
                        float w2 = Mathf.Max(0f, BitConverter.ToSingle(b, o + 8));
                        float w3 = Mathf.Max(0f, BitConverter.ToSingle(b, o + 12));
                        float sum = w0 + w1 + w2 + w3;
                        if (sum > 1e-6f) { w0 /= sum; w1 /= sum; w2 /= sum; w3 /= sum; }
                        else { w0 = 1f; w1 = w2 = w3 = 0f; }

                        boneWeights[i] = new BoneWeight
                        {
                            weight0 = w0, weight1 = w1, weight2 = w2, weight3 = w3,
                            boneIndex0 = Mathf.Max(0, BitConverter.ToInt32(b, o + 16)),
                            boneIndex1 = Mathf.Max(0, BitConverter.ToInt32(b, o + 20)),
                            boneIndex2 = Mathf.Max(0, BitConverter.ToInt32(b, o + 24)),
                            boneIndex3 = Mathf.Max(0, BitConverter.ToInt32(b, o + 28))
                        };
                    }
                }
                else if (bwStride >= 16 && b.Length >= vCount * 16)
                {
                    // TwoBones layout: 2 floats (weights) + 2 ints (indices) = 16 bytes/vertex
                    for (int i = 0; i < vCount; i++)
                    {
                        int o = i * bwStride;
                        float w0 = Mathf.Max(0f, BitConverter.ToSingle(b, o + 0));
                        float w1 = Mathf.Max(0f, BitConverter.ToSingle(b, o + 4));
                        float sum = w0 + w1;
                        if (sum > 1e-6f) { w0 /= sum; w1 /= sum; }
                        else { w0 = 1f; w1 = 0f; }

                        boneWeights[i] = new BoneWeight
                        {
                            weight0 = w0, weight1 = w1, weight2 = 0f, weight3 = 0f,
                            boneIndex0 = Mathf.Max(0, BitConverter.ToInt32(b, o + 8)),
                            boneIndex1 = Mathf.Max(0, BitConverter.ToInt32(b, o + 12)),
                            boneIndex2 = 0, boneIndex3 = 0
                        };
                    }
                }
                else if (bwStride == 8 && b.Length >= vCount * 8)
                {
                    // OneBone (weight + index) layout: 8 bytes/vertex
                    for (int i = 0; i < vCount; i++)
                    {
                        int o = i * 8;
                        boneWeights[i] = new BoneWeight
                        {
                            weight0 = 1f,
                            boneIndex0 = Mathf.Max(0, BitConverter.ToInt32(b, o + 4))
                        };
                    }
                }
                else
                {
                    // OneBone (index only) layout: 4 bytes/vertex
                    for (int i = 0; i < vCount; i++)
                    {
                        boneWeights[i] = new BoneWeight
                        {
                            weight0 = 1f,
                            boneIndex0 = Mathf.Max(0, BitConverter.ToInt32(b, i * 4))
                        };
                    }
                }
            }

            // NEVER return an unskinned clone for a SkinnedMeshRenderer (would make the jacket disappear!)
            if (job.NeedsBoneWeights && (boneWeights == null || boneWeights.Length != vCount))
                return null;

            Mesh dst = new Mesh { name = src.name + "_GFM_Readable" };
            dst.indexFormat = src.indexFormat;
            dst.vertices = verts;
            if (normals != null) dst.normals = normals;
            if (tangents != null) dst.tangents = tangents;
            if (colors != null) dst.colors32 = colors;
            if (uv0 != null) dst.uv = uv0;
            if (uv1 != null) dst.uv2 = uv1;
            if (uv2 != null) dst.uv3 = uv2;
            if (uv3 != null) dst.uv4 = uv3;
            if (boneWeights != null) dst.boneWeights = boneWeights;

            try
            {
                Matrix4x4[] bps = src.bindposes;
                if (bps != null && bps.Length > 0) dst.bindposes = bps;
            }
            catch (Exception) { }

            int subCount = src.subMeshCount;
            dst.subMeshCount = subCount;
            bool idx32 = src.indexFormat == IndexFormat.UInt32;
            int idxStride = idx32 ? 4 : 2;
            byte[] ib = job.IndexBytes;
            int totalIndices = 0;

            for (int s = 0; s < subCount; s++)
            {
                SubMeshDescriptor sm = src.GetSubMesh(s);
                if (sm.topology != MeshTopology.Triangles)
                {
                    UnityEngine.Object.Destroy(dst);
                    return null;
                }
                int count = sm.indexCount;
                int startByte = sm.indexStart * idxStride;
                if (count <= 0 || startByte < 0 || startByte + count * idxStride > ib.Length) continue;

                int[] tris = new int[count];
                int baseV = sm.baseVertex;
                for (int k = 0; k < count; k++)
                {
                    int off = startByte + k * idxStride;
                    int rawIdx = idx32 ? (int)BitConverter.ToUInt32(ib, off) : BitConverter.ToUInt16(ib, off);
                    int vi = rawIdx + baseV;
                    tris[k] = (vi >= 0 && vi < vCount) ? vi : 0;
                }
                dst.SetTriangles(tris, s);
                totalIndices += count;
            }

            if (totalIndices < 3)
            {
                UnityEngine.Object.Destroy(dst);
                return null;
            }

            if (normals == null) dst.RecalculateNormals();
            dst.RecalculateBounds();
            Bounds bnd = dst.bounds;
            if (float.IsNaN(bnd.size.x) || float.IsInfinity(bnd.size.x) || bnd.size.sqrMagnitude < 1e-10f)
            {
                UnityEngine.Object.Destroy(dst);
                return null;
            }
            return dst;
        }

        private static bool GetAttrInfo(PendingReadback job, VertexAttribute attr, out byte[] bytes, out int stride, out int offset, out VertexAttributeFormat fmt, out int dim)
        {
            bytes = null; stride = 0; offset = 0; fmt = VertexAttributeFormat.Float32; dim = 0;
            if (job.Source == null || !job.Source.HasVertexAttribute(attr)) return false;

            int stream = job.Source.GetVertexAttributeStream(attr);
            if (stream < 0 || stream >= job.StreamCount || job.VertexBytes[stream] == null) return false;

            bytes = job.VertexBytes[stream];
            stride = job.StreamStrides[stream];
            offset = job.Source.GetVertexAttributeOffset(attr);
            fmt = job.Source.GetVertexAttributeFormat(attr);
            dim = job.Source.GetVertexAttributeDimension(attr);
            return stride > 0 && dim > 0 && (job.VertexCount - 1) * stride + offset + dim * FormatSize(fmt) <= bytes.Length;
        }

        private static Vector2[] ReadVector2Attr(PendingReadback job, VertexAttribute attr)
        {
            if (!GetAttrInfo(job, attr, out byte[] buf, out int stride, out int off, out VertexAttributeFormat fmt, out int dim)) return null;
            int step = FormatSize(fmt);
            Vector2[] outArr = new Vector2[job.VertexCount];
            for (int i = 0; i < job.VertexCount; i++)
            {
                int p = i * stride + off;
                outArr[i] = new Vector2(ReadFloatComponent(buf, p, fmt), dim >= 2 ? ReadFloatComponent(buf, p + step, fmt) : 0f);
            }
            return outArr;
        }

        private static Vector3[] ReadVector3Attr(PendingReadback job, VertexAttribute attr)
        {
            if (!GetAttrInfo(job, attr, out byte[] buf, out int stride, out int off, out VertexAttributeFormat fmt, out int dim)) return null;
            int step = FormatSize(fmt);
            Vector3[] outArr = new Vector3[job.VertexCount];
            for (int i = 0; i < job.VertexCount; i++)
            {
                int p = i * stride + off;
                outArr[i] = new Vector3(
                    ReadFloatComponent(buf, p, fmt),
                    dim >= 2 ? ReadFloatComponent(buf, p + step, fmt) : 0f,
                    dim >= 3 ? ReadFloatComponent(buf, p + step * 2, fmt) : 0f);
            }
            return outArr;
        }

        private static Vector4[] ReadVector4Attr(PendingReadback job, VertexAttribute attr)
        {
            if (!GetAttrInfo(job, attr, out byte[] buf, out int stride, out int off, out VertexAttributeFormat fmt, out int dim)) return null;
            int step = FormatSize(fmt);
            Vector4[] outArr = new Vector4[job.VertexCount];
            for (int i = 0; i < job.VertexCount; i++)
            {
                int p = i * stride + off;
                outArr[i] = new Vector4(
                    ReadFloatComponent(buf, p, fmt),
                    dim >= 2 ? ReadFloatComponent(buf, p + step, fmt) : 0f,
                    dim >= 3 ? ReadFloatComponent(buf, p + step * 2, fmt) : 0f,
                    dim >= 4 ? ReadFloatComponent(buf, p + step * 3, fmt) : 0f);
            }
            return outArr;
        }

        private static Color32[] ReadColor32Attr(PendingReadback job, VertexAttribute attr)
        {
            if (!GetAttrInfo(job, attr, out byte[] buf, out int stride, out int off, out VertexAttributeFormat fmt, out int dim)) return null;
            int step = FormatSize(fmt);
            Color32[] outArr = new Color32[job.VertexCount];
            for (int i = 0; i < job.VertexCount; i++)
            {
                int p = i * stride + off;
                if (fmt == VertexAttributeFormat.UNorm8 && dim >= 4)
                    outArr[i] = new Color32(buf[p], buf[p + 1], buf[p + 2], buf[p + 3]);
                else
                    outArr[i] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(ReadFloatComponent(buf, p, fmt) * 255f), 0, 255),
                        dim >= 2 ? (byte)Mathf.Clamp(Mathf.RoundToInt(ReadFloatComponent(buf, p + step, fmt) * 255f), 0, 255) : (byte)255,
                        dim >= 3 ? (byte)Mathf.Clamp(Mathf.RoundToInt(ReadFloatComponent(buf, p + step * 2, fmt) * 255f), 0, 255) : (byte)255,
                        dim >= 4 ? (byte)Mathf.Clamp(Mathf.RoundToInt(ReadFloatComponent(buf, p + step * 3, fmt) * 255f), 0, 255) : (byte)255);
            }
            return outArr;
        }

        private static int[] ReadInt4Attr(PendingReadback job, VertexAttribute attr)
        {
            if (!GetAttrInfo(job, attr, out byte[] buf, out int stride, out int off, out VertexAttributeFormat fmt, out int dim)) return null;
            int step = FormatSize(fmt);
            int[] outArr = new int[job.VertexCount * 4];
            for (int i = 0; i < job.VertexCount; i++)
            {
                int p = i * stride + off;
                int bBase = i * 4;
                for (int c = 0; c < 4; c++)
                    outArr[bBase + c] = c < dim ? ReadIntComponent(buf, p + c * step, fmt) : 0;
            }
            return outArr;
        }

        private static int FormatSize(VertexAttributeFormat fmt)
        {
            switch (fmt)
            {
                case VertexAttributeFormat.Float32:
                case VertexAttributeFormat.UInt32:
                case VertexAttributeFormat.SInt32:
                    return 4;
                case VertexAttributeFormat.Float16:
                case VertexAttributeFormat.UNorm16:
                case VertexAttributeFormat.SNorm16:
                case VertexAttributeFormat.UInt16:
                case VertexAttributeFormat.SInt16:
                    return 2;
                default:
                    return 1;
            }
        }

        private static float ReadFloatComponent(byte[] buf, int p, VertexAttributeFormat fmt)
        {
            switch (fmt)
            {
                case VertexAttributeFormat.Float32: return BitConverter.ToSingle(buf, p);
                case VertexAttributeFormat.Float16: return Mathf.HalfToFloat(BitConverter.ToUInt16(buf, p));
                case VertexAttributeFormat.UNorm8:  return buf[p] / 255f;
                case VertexAttributeFormat.SNorm8:  return Mathf.Max(-1f, ((sbyte)buf[p]) / 127f);
                case VertexAttributeFormat.UNorm16: return BitConverter.ToUInt16(buf, p) / 65535f;
                case VertexAttributeFormat.SNorm16: return Mathf.Max(-1f, BitConverter.ToInt16(buf, p) / 32767f);
                case VertexAttributeFormat.UInt8:   return buf[p];
                case VertexAttributeFormat.SInt8:   return (sbyte)buf[p];
                case VertexAttributeFormat.UInt16:  return BitConverter.ToUInt16(buf, p);
                case VertexAttributeFormat.SInt16:  return BitConverter.ToInt16(buf, p);
                case VertexAttributeFormat.UInt32:  return BitConverter.ToUInt32(buf, p);
                case VertexAttributeFormat.SInt32:  return BitConverter.ToInt32(buf, p);
                default: return 0f;
            }
        }

        private static int ReadIntComponent(byte[] buf, int p, VertexAttributeFormat fmt)
        {
            switch (fmt)
            {
                case VertexAttributeFormat.UInt8:   return buf[p];
                case VertexAttributeFormat.SInt8:   return (sbyte)buf[p];
                case VertexAttributeFormat.UInt16:  return BitConverter.ToUInt16(buf, p);
                case VertexAttributeFormat.SInt16:  return BitConverter.ToInt16(buf, p);
                case VertexAttributeFormat.UInt32:  return (int)BitConverter.ToUInt32(buf, p);
                case VertexAttributeFormat.SInt32:  return BitConverter.ToInt32(buf, p);
                default: return Mathf.RoundToInt(ReadFloatComponent(buf, p, fmt));
            }
        }

        private static void DisposeBuffers(GraphicsBuffer[] vbs, GraphicsBuffer ib, GraphicsBuffer bwb)
        {
            if (vbs != null)
            {
                for (int i = 0; i < vbs.Length; i++)
                    if (vbs[i] != null) vbs[i].Dispose();
            }
            if (ib != null) ib.Dispose();
            if (bwb != null) bwb.Dispose();
        }
    }
}
