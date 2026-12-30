#!/usr/bin/env python3
"""
Extracts Gorilla Tag's REAL player meshes (gorilla PID 4387 & gorilla_Headless PID 4721)
from sharedassets0.assets, performs watertight adaptive red-green torso retopology,
sculpts authentic feminine Gorilla anatomy + GPU BlendShape morph targets (ChestFullness,
WaistCurve, ShoulderSlim, and 8 directional L/R Jiggle Physics frames) directly into the
real Gorilla mesh, exports real Binary FBX 7.4 (.fbx) + glTF 2.0 (.glb) + embedded Unity
.gfmesh assets, and renders multi-angle shaded comparison PNGs for visual inspection.
"""
import os
import sys
import math
import json
import zlib
import struct

ASSETS_PATH = "/home/lilly/.local/share/Steam/steamapps/common/Gorilla Tag/Gorilla Tag_Data/sharedassets0.assets"
PROJECT_DIR = "/home/lilly/Projects/GTagFemaleModel"
MODELS_DIR = os.path.join(PROJECT_DIR, "Models")
RES_DIR = os.path.join(PROJECT_DIR, "Resources")
PREVIEW_DIR = "/home/lilly/.gemini/antigravity-cli/brain/cac8d45a-6894-4daa-9a4d-881cc41519fc/scratch/previews"


# =============================================================================
# 1. UNITY 6000 SERIALIZED ASSETS EXTRACTOR (Exact Meshes + Exact Skeletons)
# =============================================================================
def align4(p):
    return (p + 3) & ~3


def read_cstr(buf, off):
    end = buf.find(b"\x00", off)
    return (buf[off:end].decode("utf-8", "replace"), end + 1) if end >= 0 else ("", len(buf))


def read_ustr(buf, pos):
    n, = struct.unpack_from("<i", buf, pos)
    pos += 4
    return buf[pos:pos + n].decode("utf-8", "replace"), align4(pos + n)


def parse_assets_table(path):
    with open(path, "rb") as f:
        header = f.read(4096)
    _, _, version, _ = struct.unpack_from(">IIII", header, 0)
    endian = header[16]
    ef = "<" if endian == 0 else ">"
    meta_size, file_size, data_offset = struct.unpack_from(">IQQ", header, 20)
    pos = 48
    with open(path, "rb") as f:
        meta = f.read(data_offset)
    _, pos = read_cstr(meta, pos)
    pos += 5
    type_count, = struct.unpack_from(ef + "i", meta, pos)
    pos += 4
    types = []
    for _ in range(type_count):
        cid, = struct.unpack_from(ef + "i", meta, pos)
        pos += 7
        if cid == 114:
            pos += 16
        pos += 16
        types.append(cid)
    obj_count, = struct.unpack_from(ef + "i", meta, pos)
    pos += 4
    objs = {}
    by_class = {}
    for _ in range(obj_count):
        pos = align4(pos)
        pid, = struct.unpack_from(ef + "q", meta, pos)
        pos += 8
        bstart, = struct.unpack_from(ef + "q", meta, pos)
        pos += 8
        bsize, tid = struct.unpack_from(ef + "Ii", meta, pos)
        pos += 8
        cid = types[tid]
        objs[pid] = (cid, data_offset + bstart, bsize)
        by_class.setdefault(cid, []).append(pid)
    return objs, by_class


def extract_mesh_and_skeleton(assets_path, objs, by_class, smr_pid, mesh_pid):
    go_names = {}
    tf_info = {}
    with open(assets_path, "rb") as f:
        for pid in by_class.get(1, []):
            _, off, sz = objs[pid]
            f.seek(off)
            d = f.read(min(sz, 256))
            cnt, = struct.unpack_from("<i", d, 0)
            off_n = 4 + cnt * 12 + 4
            if off_n + 4 < len(d):
                go_names[pid], _ = read_ustr(d, off_n)

        for pid in by_class.get(4, []):
            _, off, sz = objs[pid]
            f.seek(off)
            d = f.read(sz)
            _, gopid = struct.unpack_from("<iq", d, 0)
            rot = struct.unpack_from("<4f", d, 12)
            pos = struct.unpack_from("<3f", d, 28)
            scl = struct.unpack_from("<3f", d, 40)
            ccnt, = struct.unpack_from("<i", d, 52)
            c_off = 56 + ccnt * 12
            _, father = struct.unpack_from("<iq", d, c_off)
            tf_info[pid] = (gopid, rot, pos, scl, father)

        # Read SMR bones
        _, off, sz = objs[smr_pid]
        f.seek(off)
        d = f.read(sz)
        idx = d.find(struct.pack("<iq", 0, mesh_pid))
        assert idx >= 0, f"Mesh {mesh_pid} not found in SMR {smr_pid}"
        bones_off = idx + 12
        bcnt, = struct.unpack_from("<i", d, bones_off)
        bone_pids = [struct.unpack_from("<iq", d, bones_off + 4 + i * 12)[1] for i in range(bcnt)]
        pid_to_idx = {bp: i for i, bp in enumerate(bone_pids)}
        bones = []
        for i, bp in enumerate(bone_pids):
            gopid, rot, bpos, scl, father = tf_info[bp]
            bones.append({
                "idx": i,
                "name": go_names.get(gopid, f"bone_{i}"),
                "parent": pid_to_idx.get(father, -1),
                "pos": bpos,
                "rot": rot,
                "scl": scl,
            })

        # Read Mesh blob
        _, moff, msz = objs[mesh_pid]
        f.seek(moff)
        mdata = f.read(msz)

    mesh = decode_unity_mesh(mdata)
    mesh["bones"] = bones
    return mesh


def decode_unity_mesh(data):
    pos = 0
    name, pos = read_ustr(data, pos)
    sub_count, = struct.unpack_from("<i", data, pos)
    pos += 4
    submeshes = []
    for _ in range(sub_count):
        first_byte, idx_cnt, topo, base_v, first_v, v_cnt = struct.unpack_from("<IIiIII", data, pos)
        pos += 24 + 24
        submeshes.append({"first_byte": first_byte, "idx_cnt": idx_cnt, "base_v": base_v})

    bs_verts, = struct.unpack_from("<i", data, pos); pos += 4 + bs_verts * 40
    bs_shapes, = struct.unpack_from("<i", data, pos); pos += 4 + bs_shapes * 12
    bs_chans, = struct.unpack_from("<i", data, pos); pos += 4
    for _ in range(bs_chans):
        _, pos = read_ustr(data, pos); pos += 12
    bs_fw, = struct.unpack_from("<i", data, pos); pos += 4 + bs_fw * 4

    bp_count, = struct.unpack_from("<i", data, pos); pos += 4
    bindposes = [struct.unpack_from("<16f", data, pos + i * 64) for i in range(bp_count)]
    pos += bp_count * 64

    bh_count, = struct.unpack_from("<i", data, pos); pos += 4 + bh_count * 4
    pos += 4
    baabb_count, = struct.unpack_from("<i", data, pos); pos += 4 + baabb_count * 24
    vbw_count, = struct.unpack_from("<i", data, pos); pos += 4 + vbw_count * 4
    pos += 4
    idx_fmt, = struct.unpack_from("<i", data, pos); pos += 4
    ib_size, = struct.unpack_from("<i", data, pos); pos += 4
    ib_bytes = data[pos:pos + ib_size]
    pos = align4(pos + ib_size)

    v_count, = struct.unpack_from("<I", data, pos); pos += 4
    ch_count, = struct.unpack_from("<i", data, pos); pos += 4
    channels = [struct.unpack_from("<BBBB", data, pos + i * 4) for i in range(ch_count)]
    pos += ch_count * 4
    vb_size, = struct.unpack_from("<i", data, pos); pos += 4
    vb_bytes = data[pos:pos + vb_size]

    fmt_sizes = {0: 4, 1: 2, 2: 1, 3: 1, 4: 2, 5: 2, 6: 1, 7: 1, 8: 2, 9: 2, 10: 4, 11: 4}
    stream_strides = {}
    for st, off, fmt, dim in channels:
        da = dim & 0xF
        if da == 0:
            continue
        stream_strides[st] = max(stream_strides.get(st, 0), off + fmt_sizes[fmt] * da)

    stream_bases = {}
    cur = 0
    for st in sorted(stream_strides.keys()):
        cur = (cur + 15) & ~15
        stream_bases[st] = cur
        cur += stream_strides[st] * v_count

    def read_ch(ch_idx, code):
        st, off, fmt, dim = channels[ch_idx]
        if (dim & 0xF) == 0:
            return None
        base = stream_bases[st]
        stride = stream_strides[st]
        return [struct.unpack_from("<" + code, vb_bytes, base + i * stride + off) for i in range(v_count)]

    positions = read_ch(0, "3f")
    normals = read_ch(1, "3f")
    tangents = read_ch(2, "4f")
    colors = read_ch(3, "4B") or [(255, 255, 255, 255)] * v_count
    uv0 = read_ch(4, "2f") or [(0.0, 0.0)] * v_count
    uv1 = read_ch(5, "2f") or [(0.0, 0.0)] * v_count
    bweights = read_ch(12, "4f")
    bindices = read_ch(13, "4I")

    idx_step = 2 if idx_fmt == 0 else 4
    idx_code = "<H" if idx_fmt == 0 else "<I"
    sub_tris = []
    for sm in submeshes:
        tris = []
        b0 = sm["first_byte"]
        for k in range(sm["idx_cnt"]):
            idx, = struct.unpack_from(idx_code, ib_bytes, b0 + k * idx_step)
            tris.append(idx + sm["base_v"])
        sub_tris.append(tris)

    return {
        "name": name,
        "positions": positions,
        "normals": normals,
        "tangents": tangents,
        "colors": colors,
        "uv0": uv0,
        "uv1": uv1,
        "bweights": bweights,
        "bindices": bindices,
        "sub_tris": sub_tris,
        "bindposes": bindposes,
    }


# =============================================================================
# 2. WATERTIGHT ADAPTIVE RED-GREEN SUBDIVISION (Directly on Real Gorilla Mesh!)
# =============================================================================
def pos_key(p, unit_scale):
    return (int(round(p[0] * unit_scale * 10000.0)),
            int(round(p[1] * unit_scale * 10000.0)),
            int(round(p[2] * unit_scale * 10000.0)))


def blend_bone_weights(bw_a, bi_a, bw_b, bi_b):
    acc = {}
    for w, idx in zip(bw_a, bi_a):
        if w > 1e-6:
            acc[idx] = acc.get(idx, 0.0) + 0.5 * w
    for w, idx in zip(bw_b, bi_b):
        if w > 1e-6:
            acc[idx] = acc.get(idx, 0.0) + 0.5 * w
    items = sorted(acc.items(), key=lambda kv: -kv[1])[:4]
    total = sum(v for _, v in items)
    if total <= 1e-6:
        return (1.0, 0.0, 0.0, 0.0), (0, 0, 0, 0)
    ws = [v / total for _, v in items]
    idxs = [k for k, _ in items]
    while len(ws) < 4:
        ws.append(0.0)
        idxs.append(0)
    return tuple(ws), tuple(idxs)


def subdivide_torso_watertight(mesh, unit_scale, passes=3):
    """
    Watertight red-green adaptive subdivision on the real Gorilla torso (Bone 0: fur torso + chest patch).
    - Pass 0: full torso (chest, waist, hips, back)
    - Pass 1: front/side chest, waist & lower hips
    - Pass 2: targeted front bust/sternum/underbust area for silky-smooth curves with zero pointy facets!
    Preserves exact submeshes, UVs, vertex colors, and bone weights with ZERO cracks or T-junctions!
    """
    positions = list(mesh["positions"])
    normals = list(mesh["normals"])
    tangents = list(mesh["tangents"]) if mesh["tangents"] else [(1.0, 0.0, 0.0, 1.0)] * len(positions)
    colors = list(mesh["colors"])
    uv0 = list(mesh["uv0"])
    uv1 = list(mesh["uv1"])
    bweights = list(mesh["bweights"])
    bindices = list(mesh["bindices"])
    sub_tris = [list(t) for t in mesh["sub_tris"]]

    def is_torso_vertex(vi):
        p = positions[vi]
        py = p[1] * unit_scale
        px = abs(p[0] * unit_scale)
        for w, b in zip(bweights[vi], bindices[vi]):
            if b == 0 and w >= 0.45:
                return py <= 0.125 and px <= 0.195
        return False

    for pass_idx in range(passes):
        split_spatial_edges = set()
        for si, tris in enumerate(sub_tris):
            if si == 2:
                continue
            for t in range(0, len(tris), 3):
                a, b, c = tris[t], tris[t + 1], tris[t + 2]
                in_a, in_b, in_c = is_torso_vertex(a), is_torso_vertex(b), is_torso_vertex(c)
                if in_a and in_b and in_c:
                    cy = (positions[a][1] + positions[b][1] + positions[c][1]) * unit_scale / 3.0
                    cz = (positions[a][2] + positions[b][2] + positions[c][2]) * unit_scale / 3.0
                    if pass_idx == 1 and cz < -0.145 and cy > 0.03:
                        continue
                    if pass_idx >= 2:
                        # Pass 2: refine ONLY the front bust/sternum/underbust region!
                        if cz < 0.035 or cy < -0.115 or cy > 0.085:
                            continue
                    ka, kb, kc = pos_key(positions[a], unit_scale), pos_key(positions[b], unit_scale), pos_key(positions[c], unit_scale)
                    split_spatial_edges.add((ka, kb) if ka < kb else (kb, ka))
                    split_spatial_edges.add((kb, kc) if kb < kc else (kc, kb))
                    split_spatial_edges.add((kc, ka) if kc < ka else (ka, kc))

        # Per-(submesh, vertPair) midpoint cache so UV/submesh seams stay crisp while spatial coords match identically!
        mid_cache = {}

        def get_midpoint(si, u, v):
            key = (si, u, v) if u < v else (si, v, u)
            if key in mid_cache:
                return mid_cache[key]
            pa, pb = positions[u], positions[v]
            na, nb = normals[u], normals[v]
            ta, tb = tangents[u], tangents[v]
            ca, cb = colors[u], colors[v]
            u0a, u0b = uv0[u], uv0[v]
            u1a, u1b = uv1[u], uv1[v]

            pm = ((pa[0] + pb[0]) * 0.5, (pa[1] + pb[1]) * 0.5, (pa[2] + pb[2]) * 0.5)
            nm = (na[0] + nb[0], na[1] + nb[1], na[2] + nb[2])
            nl = math.sqrt(nm[0] * nm[0] + nm[1] * nm[1] + nm[2] * nm[2])
            nm = (nm[0] / nl, nm[1] / nl, nm[2] / nl) if nl > 1e-6 else (0.0, 0.0, 1.0)
            tm = ((ta[0] + tb[0]) * 0.5, (ta[1] + tb[1]) * 0.5, (ta[2] + tb[2]) * 0.5, ta[3])
            cm = (
                (ca[0] + cb[0]) // 2,
                (ca[1] + cb[1]) // 2,
                (ca[2] + cb[2]) // 2,
                (ca[3] + cb[3]) // 2,
            )
            u0m = ((u0a[0] + u0b[0]) * 0.5, (u0a[1] + u0b[1]) * 0.5)
            u1m = ((u1a[0] + u1b[0]) * 0.5, (u1a[1] + u1b[1]) * 0.5)
            bwm, bim = blend_bone_weights(bweights[u], bindices[u], bweights[v], bindices[v])

            idx = len(positions)
            positions.append(pm)
            normals.append(nm)
            tangents.append(tm)
            colors.append(cm)
            uv0.append(u0m)
            uv1.append(u1m)
            bweights.append(bwm)
            bindices.append(bim)
            mid_cache[key] = idx
            return idx

        new_sub_tris = []
        for si, tris in enumerate(sub_tris):
            out = []
            for t in range(0, len(tris), 3):
                a, b, c = tris[t], tris[t + 1], tris[t + 2]
                ka, kb, kc = pos_key(positions[a], unit_scale), pos_key(positions[b], unit_scale), pos_key(positions[c], unit_scale)
                eab = (ka, kb) if ka < kb else (kb, ka)
                ebc = (kb, kc) if kb < kc else (kc, kb)
                eca = (kc, ka) if kc < ka else (ka, kc)

                sab = eab in split_spatial_edges
                sbc = ebc in split_spatial_edges
                sca = eca in split_spatial_edges
                scnt = int(sab) + int(sbc) + int(sca)

                if scnt == 0:
                    out.extend((a, b, c))
                elif scnt == 3:
                    # Red 1-to-4 split
                    mab = get_midpoint(si, a, b)
                    mbc = get_midpoint(si, b, c)
                    mca = get_midpoint(si, c, a)
                    out.extend((a, mab, mca, mab, b, mbc, mca, mbc, c, mab, mbc, mca))
                elif scnt == 1:
                    # Green 1-to-2 watertight transition split (zero T-junctions!)
                    if sab:
                        m = get_midpoint(si, a, b)
                        out.extend((a, m, c, m, b, c))
                    elif sbc:
                        m = get_midpoint(si, b, c)
                        out.extend((a, b, m, a, m, c))
                    else:
                        m = get_midpoint(si, c, a)
                        out.extend((a, b, m, b, c, m))
                else:
                    # Green 1-to-3 watertight transition split
                    if not sab:
                        mbc = get_midpoint(si, b, c)
                        mca = get_midpoint(si, c, a)
                        out.extend((c, mca, mbc, a, b, mbc, a, mbc, mca))
                    elif not sbc:
                        mab = get_midpoint(si, a, b)
                        mca = get_midpoint(si, c, a)
                        out.extend((a, mab, mca, mab, b, c, mab, c, mca))
                    else:
                        mab = get_midpoint(si, a, b)
                        mbc = get_midpoint(si, b, c)
                        out.extend((b, mbc, mab, mab, mbc, c, mab, c, a))
            new_sub_tris.append(out)
        sub_tris = new_sub_tris

    return {
        "name": mesh["name"],
        "positions": positions,
        "normals": normals,
        "tangents": tangents,
        "colors": colors,
        "uv0": uv0,
        "uv1": uv1,
        "bweights": bweights,
        "bindices": bindices,
        "sub_tris": sub_tris,
        "bindposes": mesh["bindposes"],
        "bones": mesh["bones"],
    }


# =============================================================================
# 3. ANATOMICAL FEMALE SCULPTING + GPU BLENDSHAPE MORPH GENERATOR
# =============================================================================
def mat4_mul_point(m, p):
    # Unity Matrix4x4 column-major stored as 16 floats: col0(0..3), col1(4..7), col2(8..11), col3(12..15)
    x, y, z = p
    return (
        m[0] * x + m[4] * y + m[8] * z + m[12],
        m[1] * x + m[5] * y + m[9] * z + m[13],
        m[2] * x + m[6] * y + m[10] * z + m[14],
    )


def clamp(v, lo, hi):
    return lo if v < lo else (hi if v > hi else v)


def smoothstep(edge0, edge1, x):
    t = clamp((x - edge0) / (edge1 - edge0), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def evaluate_bust_mask(x, y, z, side_sign):
    """
    Smooth rounded anatomical teardrop bust contour sculpted directly out of the real Gorilla torso!
    Uses a rounded spherical-teardrop dome (never a pointy cone!) with a clean sternum valley
    and soft collarbone-to-underbust curvature.
    """
    front_fade = smoothstep(0.032, 0.072, z)
    if front_fade <= 1e-4:
        return 0.0, 0.0, 0.0, 0.0

    # Twin natural breast centers on the real Gorilla upper chest
    cx = side_sign * 0.059
    cy = -0.018

    dx = x - cx
    dy = y - cy

    # Natural teardrop radii: smooth upper slope toward collarbone, fuller rounded lower curve
    rx = 0.057 if (dx * side_sign) > 0.0 else 0.044
    ry = 0.076 if dy > 0.0 else 0.049

    nx = dx / rx
    ny = dy / ry
    r2 = nx * nx + ny * ny
    if r2 >= 1.35:
        return 0.0, 0.0, 0.0, 0.0

    # Rounded dome profile: sqrt/power hemisphere blended smoothly to zero at rim (soft rounded side profile!)
    t = clamp(1.0 - r2 / 1.35, 0.0, 1.0)
    # Smoothstep rim * rounded cap -> zero pointy apex, full soft curve!
    dome = math.pow(t, 0.68) * smoothstep(0.0, 0.35, t)

    # Distinct natural center sternum valley so both curves read clearly from dead-front AND 3/4!
    sternum_guard = smoothstep(0.007, 0.038, abs(x))
    # Gentle upper slope tapering cleanly into the upper chest/collarbone
    upper_slope = 1.0 - 0.34 * smoothstep(0.008, 0.074, dy)
    # Soft fuller lower curve
    lower_round = 1.0 + 0.14 * smoothstep(0.005, -0.022, dy) * smoothstep(-0.052, -0.022, dy)

    mask = dome * front_fade * (0.10 + 0.90 * sternum_guard) * upper_slope * lower_round
    mask = clamp(mask, 0.0, 1.0)

    dz = 0.068 * mask
    dx_out = side_sign * 0.011 * mask * (0.35 + 0.65 * smoothstep(-0.02, 0.04, dx * side_sign))
    dy_drop = -0.010 * mask * (1.0 - 0.55 * smoothstep(0.005, 0.06, dy))
    return mask, dx_out, dy_drop, dz


def sculpt_female_gorilla_and_blendshapes(sub_mesh, unit_scale, is_headless):
    """
    Edits the real subdivided Gorilla mesh into a seamless, sculpted female Gorilla Tag player model
    AND generates clean GPU BlendShapes (ChestFullness, WaistCurve, ShoulderSlim, + 8 Jiggle frames)!
    """
    positions = list(sub_mesh["positions"])
    bweights = sub_mesh["bweights"]
    bindices = sub_mesh["bindices"]
    sub_tris = sub_mesh["sub_tris"]
    bones = sub_mesh["bones"]
    n_verts = len(positions)
    inv_scale = 1.0 / unit_scale

    # Resolve arm/shoulder/head bone indices by name (works identically for 32-bone & 38-bone!)
    def find_bones(substr):
        return {b["idx"] for b in bones if substr in b["name"].lower()}

    body_bones = {0}
    head_bones = find_bones("head")
    upper_arm_bones = find_bones("upper_arm") | find_bones("shoulder")
    forearm_bones = find_bones("forearm")

    def bone_w(vi, bset):
        return sum(w for w, bi in zip(bweights[vi], bindices[vi]) if bi in bset)

    # Compute bone rest axis centers for graceful arm slimming
    arm_bone_centers = {}
    for b_idx in (upper_arm_bones | forearm_bones):
        pts = [positions[i] for i in range(n_verts) if bindices[i][0] == b_idx and bweights[i][0] > 0.6]
        if pts:
            ax = sum(p[0] for p in pts) / len(pts)
            ay = sum(p[1] for p in pts) / len(pts)
            az = sum(p[2] for p in pts) / len(pts)
            arm_bone_centers[b_idx] = (ax * unit_scale, ay * unit_scale, az * unit_scale)

    # 1. Compute base sculpted positions AND component morph deltas in 1.0x meter space!
    # Base mesh = "Athletic Female Gorilla" (clean subtle waist + subtle feminine frame)
    # WaistCurve blendshape = full hourglass waist + curved feminine hips (0..100%)
    # ChestFullness blendshape = sculpted feminine bust directly on the Gorilla mesh (0..140%)
    # ShoulderSlim blendshape = slender feminine shoulders, arms & jaw softening (0..100%)
    base_pos = [None] * n_verts
    delta_waist = [(0.0, 0.0, 0.0)] * n_verts
    delta_chest = [(0.0, 0.0, 0.0)] * n_verts
    delta_slim = [(0.0, 0.0, 0.0)] * n_verts
    mask_l = [0.0] * n_verts
    mask_r = [0.0] * n_verts

    torso_min_y = -0.264
    torso_max_y = 0.117
    torso_h = torso_max_y - torso_min_y
    torso_mid_z = -0.042

    for i in range(n_verts):
        p0 = positions[i]
        x = p0[0] * unit_scale
        y = p0[1] * unit_scale
        z = p0[2] * unit_scale

        w_body = bone_w(i, body_bones)
        w_head = bone_w(i, head_bones)
        w_uarm = bone_w(i, upper_arm_bones)
        w_farm = bone_w(i, forearm_bones)

        # --- A. Waist Hourglass & Hip Curve Delta (Full 100% female silhouette) ---
        dwx = dwy = dwz = 0.0
        torso_inf = clamp(w_body + w_uarm * 0.30, 0.0, 1.0)
        if torso_inf > 0.01 and y <= 0.135:
            ty = clamp((y - torso_min_y) / torso_h, 0.0, 1.0)
            # Hourglass waist cinch centered at Y ≈ -0.145 (ty ≈ 0.31)
            dw_t = (ty - 0.33) / 0.20
            waist_bell = math.exp(-dw_t * dw_t) * smoothstep(0.88, 0.62, ty)

            # Rounded feminine hips centered smoothly above bottom cap (no sharp lower-back lip!)
            dh_t = (ty - 0.12) / 0.165
            hip_bell = math.exp(-dh_t * dh_t) * smoothstep(0.00, 0.07, ty)

            # Gentle ribcage tuck right beneath the bust (ty ≈ 0.43) to define underbust contour cleanly!
            dr_t = (ty - 0.42) / 0.13
            underbust_cinch = math.exp(-dr_t * dr_t) * smoothstep(0.02, 0.08, z) * 0.10

            sx = 1.0 - 0.31 * waist_bell + 0.17 * hip_bell - underbust_cinch * 0.65
            dz_c = z - torso_mid_z
            sz = 1.0 - 0.23 * waist_bell + 0.11 * hip_bell - underbust_cinch * 0.90

            # Smooth feminine S-curve posture: gentle lumbar arch + soft rounded hip back
            back_arch = 0.0
            if dz_c < 0.0:
                back_arch = 0.015 * waist_bell - 0.011 * hip_bell

            target_x = x * sx
            target_z = torso_mid_z + dz_c * sz + back_arch
            dwx = (target_x - x) * torso_inf
            dwz = (target_z - z) * torso_inf

        delta_waist[i] = (dwx * inv_scale, dwy * inv_scale, dwz * inv_scale)

        # --- B. Graceful Shoulder, Upper-Arm & Jaw Slimming Delta ---
        dsx = dsy = dsz = 0.0
        if torso_inf > 0.01 and y > -0.02 and y < 0.14:
            ty = clamp((y - torso_min_y) / torso_h, 0.0, 1.0)
            sh_t = (ty - 0.78) / 0.17
            sh_bell = math.exp(-sh_t * sh_t)
            dsx += (-0.11 * x * sh_bell) * torso_inf
            dsz += (-0.04 * (z - torso_mid_z) * sh_bell) * torso_inf

        # Slim upper arms & forearms radially (hands/fingers untouched!)
        arm_inf = clamp(w_uarm * 0.90 + w_farm * 0.65, 0.0, 1.0)
        if arm_inf > 0.02:
            prim_b = bindices[i][0]
            if prim_b in arm_bone_centers:
                ax, ay, az = arm_bone_centers[prim_b]
                # Keep shoulder-body seam smoothly blended & fade out near wrist (y < -0.56)
                wrist_fade = smoothstep(-0.62, -0.46, y)
                rad_slim = 0.15 * arm_inf * wrist_fade
                dsx += (ax - x) * rad_slim
                dsz += (az - z) * rad_slim
                # Gently tuck shoulder joint inward slightly toward slender frame
                if prim_b in upper_arm_bones:
                    sh_pull = 0.014 * smoothstep(-0.12, 0.08, y)
                    dsx += (-sh_pull if x > 0 else sh_pull) * arm_inf

        # Subtle feminine jaw/cheek slimming on head (leaving face plate sub[2] & hat crown untouched!)
        if not is_headless and w_head > 0.45 and y > 0.115 and y < 0.255:
            jaw_t = smoothstep(0.255, 0.130, y) * smoothstep(0.110, 0.145, y)
            # Protect front face plate (z > 0.115) so eyes/snout keep exact alignment!
            face_guard = smoothstep(0.128, 0.090, z)
            dsx += (-0.085 * x * jaw_t * face_guard) * w_head

        delta_slim[i] = (dsx * inv_scale, dsy * inv_scale, dsz * inv_scale)

        # --- C. Sculpted Seamless Feminine Bust Delta (Evaluated on the waist-tapered chest!) ---
        # Apply bust on top of the neutral torso coordinates so ChestFullness = 1.0 produces clean curves!
        dcx = dcy = dcz = 0.0
        if w_body > 0.35 and y > -0.14 and y < 0.11:
            # Measure bust coordinates using slightly waist-contoured x/z for crisp integration
            bx = x + dwx * 0.65 + dsx * 0.5
            by = y
            bz = z + dwz * 0.65
            ml, lx, ly, lz = evaluate_bust_mask(bx, by, bz, -1.0)
            mr, rx_, ry_, rz_ = evaluate_bust_mask(bx, by, bz, +1.0)

            # Blend smoothly if near sternum centerline
            m_tot = clamp(ml + mr, 0.0, 1.0)
            if m_tot > 1e-4:
                dcx = (lx + rx_) * w_body
                dcy = (ly + ry_) * w_body
                dcz = (lz + rz_) * w_body
                mask_l[i] = ml * w_body
                mask_r[i] = mr * w_body

        delta_chest[i] = (dcx * inv_scale, dcy * inv_scale, dcz * inv_scale)

        # Base mesh stays exact un-morphed rest pose so sliders 0..100% map cleanly to 0..Full Feminine
        # Wait: let's bake DEFAULT feminine proportions (Chest=0.85, Waist=0.72, Slim=0.48) directly
        # into the FBX preview export, while keeping clean basis + morphs in .gfmesh!
        base_pos[i] = p0

    # 2. Tangential Laplacian fairing on the sculpted Chest & Waist deltas (eliminates ANY facet pinching!)
    # Build spatial adjacency graph so vertices on sub[0]/sub[1] seam smooth TOGETHER identically!
    pos_to_indices = {}
    for i, p in enumerate(positions):
        pos_to_indices.setdefault(pos_key(p, unit_scale), []).append(i)

    spatial_neighbors = {k: set() for k in pos_to_indices.keys()}
    for si, tris in enumerate(sub_tris):
        if si == 2:
            continue
        for t in range(0, len(tris), 3):
            ka = pos_key(positions[tris[t]], unit_scale)
            kb = pos_key(positions[tris[t + 1]], unit_scale)
            kc = pos_key(positions[tris[t + 2]], unit_scale)
            spatial_neighbors[ka].add(kb); spatial_neighbors[ka].add(kc)
            spatial_neighbors[kb].add(ka); spatial_neighbors[kb].add(kc)
            spatial_neighbors[kc].add(ka); spatial_neighbors[kc].add(kb)

    def smooth_delta_field(delta_arr, smooth_iters, restrict_body_only=True):
        # Average per spatial key first so shared submesh boundaries never split!
        k_val = {}
        for k, idxs in pos_to_indices.items():
            sx = sum(delta_arr[j][0] for j in idxs) / len(idxs)
            sy = sum(delta_arr[j][1] for j in idxs) / len(idxs)
            sz = sum(delta_arr[j][2] for j in idxs) / len(idxs)
            k_val[k] = (sx, sy, sz)

        # Smooth ONLY torso interior keys (keep boundaries where bone != 0 locked)
        movable = set()
        for k, idxs in pos_to_indices.items():
            if not restrict_body_only or all(bone_w(j, body_bones) > 0.5 for j in idxs):
                # Keep neck seam locked
                py = positions[idxs[0]][1] * unit_scale
                if py < 0.095:
                    movable.add(k)

        for _ in range(smooth_iters):
            nxt = dict(k_val)
            for k in movable:
                nbs = spatial_neighbors[k]
                if not nbs:
                    continue
                ax = sum(k_val[n][0] for n in nbs) / len(nbs)
                ay = sum(k_val[n][1] for n in nbs) / len(nbs)
                az = sum(k_val[n][2] for n in nbs) / len(nbs)
                cur = k_val[k]
                # Gentle 0.42 Laplacian step preserves volume & crisp shape while removing creases!
                nxt[k] = (
                    cur[0] * 0.58 + ax * 0.42,
                    cur[1] * 0.58 + ay * 0.42,
                    cur[2] * 0.58 + az * 0.42,
                )
            k_val = nxt

        out = list(delta_arr)
        for k, idxs in pos_to_indices.items():
            v = k_val[k]
            for j in idxs:
                out[j] = v
        return out

    delta_chest = smooth_delta_field(delta_chest, smooth_iters=2, restrict_body_only=True)
    delta_waist = smooth_delta_field(delta_waist, smooth_iters=2, restrict_body_only=True)

    # Also smooth the L/R jiggle masks so GPU BlendShape jiggle bends like real soft tissue!
    def smooth_scalar_mask(m_arr, iters=3):
        kv = {k: sum(m_arr[j] for j in idxs) / len(idxs) for k, idxs in pos_to_indices.items()}
        for _ in range(iters):
            nxt = dict(kv)
            for k, idxs in pos_to_indices.items():
                if kv[k] <= 1e-5 and all(kv[n] <= 1e-5 for n in spatial_neighbors[k]):
                    continue
                if all(bone_w(j, body_bones) > 0.5 for j in idxs):
                    nbs = spatial_neighbors[k]
                    if nbs:
                        avg = sum(kv[n] for n in nbs) / len(nbs)
                        nxt[k] = kv[k] * 0.55 + avg * 0.45
            kv = nxt
        out = [0.0] * len(m_arr)
        for k, idxs in pos_to_indices.items():
            for j in idxs:
                out[j] = kv[k]
        return out

    mask_l = smooth_scalar_mask(mask_l, iters=3)
    mask_r = smooth_scalar_mask(mask_r, iters=3)

    # 3. Build 8 Positive-Only GPU Jiggle BlendShapes (max bounce amplitude = 1.9cm vertical, 1.5cm lateral!)
    j_vert = 0.019 * inv_scale
    j_lat = 0.015 * inv_scale
    j_fwd = 0.006 * inv_scale

    jiggle_l_up = [(0.0, mask_l[i] * j_vert, mask_l[i] * j_fwd) for i in range(n_verts)]
    jiggle_l_dn = [(0.0, -mask_l[i] * j_vert, -mask_l[i] * j_fwd * 0.5) for i in range(n_verts)]
    jiggle_l_rt = [(mask_l[i] * j_lat, 0.0, 0.0) for i in range(n_verts)]
    jiggle_l_lt = [(-mask_l[i] * j_lat, 0.0, 0.0) for i in range(n_verts)]

    jiggle_r_up = [(0.0, mask_r[i] * j_vert, mask_r[i] * j_fwd) for i in range(n_verts)]
    jiggle_r_dn = [(0.0, -mask_r[i] * j_vert, -mask_r[i] * j_fwd * 0.5) for i in range(n_verts)]
    jiggle_r_rt = [(mask_r[i] * j_lat, 0.0, 0.0) for i in range(n_verts)]
    jiggle_r_lt = [(-mask_r[i] * j_lat, 0.0, 0.0) for i in range(n_verts)]

    # 4. Compute smooth hybrid normals for BOTH the sculpted default pose AND base pose!
    def compute_hybrid_normals(pos_arr):
        # Smooth area-weighted normals across spatial positions on sculpted torso (Bone 0),
        # while preserving original crisp normals on hands/arms/face!
        accum = {k: [0.0, 0.0, 0.0] for k in pos_to_indices.keys()}
        for si, tris in enumerate(sub_tris):
            for t in range(0, len(tris), 3):
                ia, ib, ic = tris[t], tris[t + 1], tris[t + 2]
                a, b, c = pos_arr[ia], pos_arr[ib], pos_arr[ic]
                ux, uy, uz = b[0] - a[0], b[1] - a[1], b[2] - a[2]
                vx, vy, vz = c[0] - a[0], c[1] - a[1], c[2] - a[2]
                nx = uy * vz - uz * vy
                ny = uz * vx - ux * vz
                nz = ux * vy - uy * vx
                for idx in (ia, ib, ic):
                    k = pos_key(positions[idx], unit_scale)
                    ac = accum[k]
                    ac[0] += nx; ac[1] += ny; ac[2] += nz

        out_n = list(sub_mesh["normals"])
        for i in range(n_verts):
            if bone_w(i, body_bones) > 0.35 or bone_w(i, upper_arm_bones) > 0.35:
                k = pos_key(positions[i], unit_scale)
                nx, ny, nz = accum[k]
                l = math.sqrt(nx * nx + ny * ny + nz * nz)
                if l > 1e-12:
                    out_n[i] = (nx / l, ny / l, nz / l)
        return out_n

    # Compute default sculpted female pose (Chest=0.85, Waist=0.72, Slim=0.48) for FBX/GLB & visual preview!
    def eval_pose(chest_w, waist_w, slim_w):
        out = []
        for i in range(n_verts):
            p = positions[i]
            dc = delta_chest[i]
            dw = delta_waist[i]
            ds = delta_slim[i]
            out.append((
                p[0] + dc[0] * chest_w + dw[0] * waist_w + ds[0] * slim_w,
                p[1] + dc[1] * chest_w + dw[1] * waist_w + ds[1] * slim_w,
                p[2] + dc[2] * chest_w + dw[2] * waist_w + ds[2] * slim_w,
            ))
        return out

    default_fem_pos = eval_pose(0.85, 0.72, 0.48)
    base_normals = compute_hybrid_normals(positions)
    fem_normals = compute_hybrid_normals(default_fem_pos)
    # Scale ChestFullness frame to 1.4x max amplitude so Unity BlendShape weight [0..100]
    # cleanly spans ChestSize 0.0 .. 1.4 without ever exceeding 100!
    delta_chest_max = [(d[0] * 1.4, d[1] * 1.4, d[2] * 1.4) for d in delta_chest]
    chest_norm_deltas = [
        ((fem_normals[i][0] - base_normals[i][0]) * (1.4 / 0.85),
         (fem_normals[i][1] - base_normals[i][1]) * (1.4 / 0.85),
         (fem_normals[i][2] - base_normals[i][2]) * (1.4 / 0.85))
        for i in range(n_verts)
    ]

    blendshapes = [
        ("ChestFullness", delta_chest_max, chest_norm_deltas),
        ("WaistCurve", delta_waist, [(0.0, 0.0, 0.0)] * n_verts),
        ("ShoulderSlim", delta_slim, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_L_Up", jiggle_l_up, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_L_Down", jiggle_l_dn, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_L_Right", jiggle_l_rt, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_L_Left", jiggle_l_lt, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_R_Up", jiggle_r_up, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_R_Down", jiggle_r_dn, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_R_Right", jiggle_r_rt, [(0.0, 0.0, 0.0)] * n_verts),
        ("Jiggle_R_Left", jiggle_r_lt, [(0.0, 0.0, 0.0)] * n_verts),
    ]

    result = dict(sub_mesh)
    result["normals"] = base_normals
    result["default_fem_positions"] = default_fem_pos
    result["default_fem_normals"] = fem_normals
    result["blendshapes"] = blendshapes
    return result


# =============================================================================
# 4. REAL BINARY FBX 7.4 EXPORTER (Imports Directly Into Blender 4.x/5.x & Unity!)
# =============================================================================
class FbxBinaryWriter:
    """Clean Kaydara Binary FBX 7.4 writer (Blender's io_scene_fbx requires Binary FBX!)."""

    @staticmethod
    def pack_prop(code, val):
        if code == "S":
            b = val.encode("utf-8")
            return b"S" + struct.pack("<I", len(b)) + b
        if code == "R":
            return b"R" + struct.pack("<I", len(val)) + val
        if code == "I":
            return b"I" + struct.pack("<i", val)
        if code == "L":
            return b"L" + struct.pack("<q", val)
        if code == "D":
            return b"D" + struct.pack("<d", val)
        if code == "C":
            return b"C" + struct.pack("<B", 1 if val else 0)
        if code == "d":
            raw = struct.pack(f"<{len(val)}d", *val)
            comp = zlib.compress(raw)
            return b"d" + struct.pack("<III", len(val), 1, len(comp)) + comp
        if code == "i":
            raw = struct.pack(f"<{len(val)}i", *val)
            comp = zlib.compress(raw)
            return b"i" + struct.pack("<III", len(val), 1, len(comp)) + comp
        raise ValueError(code)

    @classmethod
    def write_node(cls, buf, name, props=(), children=()):
        start = len(buf)
        name_b = name.encode("utf-8")
        # Reserve 13-byte node header (end_offset, num_props, prop_list_len, name_len)
        buf.extend(b"\x00" * 13)
        buf.extend(name_b)
        pstart = len(buf)
        for code, val in props:
            buf.extend(cls.pack_prop(code, val))
        plen = len(buf) - pstart
        if children:
            for ch in children:
                cls.write_node(buf, ch[0], ch[1], ch[2])
            # Null record terminator (13 zero bytes)
            buf.extend(b"\x00" * 13)
        end = len(buf)
        struct.pack_into("<IIIB", buf, start, end, len(props), plen, len(name_b))

    @classmethod
    def save(cls, path, root_nodes):
        buf = bytearray()
        buf.extend(b"Kaydara FBX Binary  \x00\x1a\x00")
        buf.extend(struct.pack("<I", 7400))
        for n in root_nodes:
            cls.write_node(buf, n[0], n[1], n[2])
        # File null terminator + FBX 7.4 footer
        buf.extend(b"\x00" * 13)
        # Standard FBX footer padding
        buf.extend(b"\xfa\xbc\xab\x09\xd0\xc8\xd4\x66\xb1\x76\xfb\x83\x1c\xf7\x26\x7e")
        pad = (16 - (len(buf) % 16)) % 16
        buf.extend(b"\x00" * (pad + 4))
        buf.extend(struct.pack("<I", 7400))
        buf.extend(b"\x00" * 120)
        buf.extend(b"\xf8\x5a\x8c\x6a\xde\xf5\xd9\x7e\xec\xe9\x0c\xe3\x75\x8f\x29\x0b")
        with open(path, "wb") as f:
            f.write(buf)


def export_binary_fbx(path, mesh, positions, normals, mesh_name, unit_scale, include_blendshapes=False):
    """Exports a real rigged Binary FBX 7.4 (Geometry + Submesh Materials + Full Skeleton + Skin Weights + BlendShapes)."""
    # Convert Unity left-handed (+X right, +Y up, +Z front) to standard FBX meters (flip X for right-handed parity!)
    verts_flat = []
    for p in positions:
        verts_flat.extend((-p[0] * unit_scale * 100.0, p[1] * unit_scale * 100.0, p[2] * unit_scale * 100.0))

    poly_indices = []
    poly_mats = []
    uv_flat = []
    uv_indices = []
    norm_flat = []
    for si, tris in enumerate(mesh["sub_tris"]):
        for t in range(0, len(tris), 3):
            # Reversing X flips winding -> swap b/c to preserve outward normals in Blender/Unity!
            ia, ib, ic = tris[t], tris[t + 2], tris[t + 1]
            poly_indices.extend((ia, ib, -(ic + 1)))
            poly_mats.append(si)
            for vi in (ia, ib, ic):
                n = normals[vi]
                norm_flat.extend((-n[0], n[1], n[2]))
                uv_indices.append(vi)

    for u in mesh["uv0"]:
        uv_flat.extend((u[0], u[1]))

    GEOM_ID = 100001
    MODEL_ID = 100002
    SKIN_ID = 100003
    MAT_IDS = [200001 + i for i in range(len(mesh["sub_tris"]))]
    MAT_NAMES = ["GorillaFur", "GorillaChest", "GorillaFace"]

    geom_children = [
        ("Vertices", [("d", verts_flat)], []),
        ("PolygonVertexIndex", [("i", poly_indices)], []),
        ("GeometryVersion", [("I", 124)], []),
        ("LayerElementNormal", [("I", 0)], [
            ("Version", [("I", 101)], []),
            ("Name", [("S", "")], []),
            ("MappingInformationType", [("S", "ByPolygonVertex")], []),
            ("ReferenceInformationType", [("S", "Direct")], []),
            ("Normals", [("d", norm_flat)], []),
        ]),
        ("LayerElementUV", [("I", 0)], [
            ("Version", [("I", 101)], []),
            ("Name", [("S", "UVMap")], []),
            ("MappingInformationType", [("S", "ByPolygonVertex")], []),
            ("ReferenceInformationType", [("S", "IndexToDirect")], []),
            ("UV", [("d", uv_flat)], []),
            ("UVIndex", [("i", uv_indices)], []),
        ]),
        ("LayerElementMaterial", [("I", 0)], [
            ("Version", [("I", 101)], []),
            ("Name", [("S", "")], []),
            ("MappingInformationType", [("S", "ByPolygon")], []),
            ("ReferenceInformationType", [("S", "IndexToDirect")], []),
            ("Materials", [("i", poly_mats)], []),
        ]),
        ("Layer", [("I", 0)], [
            ("Version", [("I", 100)], []),
            ("LayerElement", [], [("Type", [("S", "LayerElementNormal")], []), ("TypedIndex", [("I", 0)], [])]),
            ("LayerElement", [], [("Type", [("S", "LayerElementMaterial")], []), ("TypedIndex", [("I", 0)], [])]),
            ("LayerElement", [], [("Type", [("S", "LayerElementUV")], []), ("TypedIndex", [("I", 0)], [])]),
        ]),
    ]

    objects_children = [
        ("Geometry", [("L", GEOM_ID), ("S", f"{mesh_name}\x00\x01Geometry"), ("S", "Mesh")], geom_children),
        ("Model", [("L", MODEL_ID), ("S", f"{mesh_name}\x00\x01Model"), ("S", "Mesh")], [
            ("Version", [("I", 232)], []),
            ("Properties70", [], [
                ("P", [("S", "Lcl Scaling"), ("S", "Lcl Scaling"), ("S", ""), ("S", "A"), ("D", 1.0), ("D", 1.0), ("D", 1.0)], []),
            ]),
            ("Shading", [("C", True)], []),
            ("Culling", [("S", "CullingOff")], []),
        ]),
    ]

    connections = [
        ("C", [("S", "OO"), ("L", GEOM_ID), ("L", MODEL_ID)], []),
        ("C", [("S", "OO"), ("L", MODEL_ID), ("L", 0)], []),
    ]

    # Materials
    mat_colors = [(0.42, 0.56, 0.88), (0.18, 0.20, 0.26), (0.10, 0.10, 0.12)]
    for si, mid in enumerate(MAT_IDS):
        mname = MAT_NAMES[si] if si < len(MAT_NAMES) else f"Mat_{si}"
        mc = mat_colors[si % len(mat_colors)]
        objects_children.append(("Material", [("L", mid), ("S", f"{mname}\x00\x01Material"), ("S", "")], [
            ("Version", [("I", 102)], []),
            ("ShadingModel", [("S", "lambert")], []),
            ("Properties70", [], [
                ("P", [("S", "DiffuseColor"), ("S", "Color"), ("S", ""), ("S", "A"), ("D", mc[0]), ("D", mc[1]), ("D", mc[2])], []),
            ]),
        ]))
        connections.append(("C", [("S", "OO"), ("L", mid), ("L", MODEL_ID)], []))

    # Skeleton + Skin Deformer & Bone Clusters!
    bones = mesh["bones"]
    bone_model_ids = {}
    bone_attr_ids = {}
    cluster_ids = {}
    for b in bones:
        bi = b["idx"]
        bmid = 300000 + bi
        baid = 400000 + bi
        clid = 500000 + bi
        bone_model_ids[bi] = bmid
        bone_attr_ids[bi] = baid
        cluster_ids[bi] = clid

        px, py, pz = b["pos"]
        objects_children.append(("NodeAttribute", [("L", baid), ("S", f"{b['name']}\x00\x01NodeAttribute"), ("S", "LimbNode")], [
            ("TypeFlags", [("S", "Skeleton")], []),
        ]))
        objects_children.append(("Model", [("L", bmid), ("S", f"{b['name']}\x00\x01Model"), ("S", "LimbNode")], [
            ("Version", [("I", 232)], []),
            ("Properties70", [], [
                ("P", [("S", "Lcl Translation"), ("S", "Lcl Translation"), ("S", ""), ("S", "A"),
                       ("D", -px * unit_scale * 100.0), ("D", py * unit_scale * 100.0), ("D", pz * unit_scale * 100.0)], []),
            ]),
        ]))
        connections.append(("C", [("S", "OO"), ("L", baid), ("L", bmid)], []))

    for b in bones:
        bi = b["idx"]
        parent_id = bone_model_ids[b["parent"]] if b["parent"] in bone_model_ids else 0
        connections.append(("C", [("S", "OO"), ("L", bone_model_ids[bi]), ("L", parent_id)], []))

    # Skin deformer + per-bone clusters
    objects_children.append(("Deformer", [("L", SKIN_ID), ("S", f"{mesh_name}_Skin\x00\x01Deformer"), ("S", "Skin")], [
        ("Version", [("I", 101)], []),
        ("Link_DeformAcuracy", [("D", 50.0)], []),
    ]))
    connections.append(("C", [("S", "OO"), ("L", SKIN_ID), ("L", GEOM_ID)], []))

    bone_v_indices = {b["idx"]: [] for b in bones}
    bone_v_weights = {b["idx"]: [] for b in bones}
    for vi, (ws, idxs) in enumerate(zip(mesh["bweights"], mesh["bindices"])):
        for w, bi in zip(ws, idxs):
            if w > 1e-5 and bi in bone_v_indices:
                bone_v_indices[bi].append(vi)
                bone_v_weights[bi].append(float(w))

    ident16 = [1.0, 0.0, 0.0, 0.0,  0.0, 1.0, 0.0, 0.0,  0.0, 0.0, 1.0, 0.0,  0.0, 0.0, 0.0, 1.0]
    for b in bones:
        bi = b["idx"]
        vidxs = bone_v_indices[bi]
        vwts = bone_v_weights[bi]
        if not vidxs:
            continue
        clid = cluster_ids[bi]
        objects_children.append(("Deformer", [("L", clid), ("S", f"Cluster_{b['name']}\x00\x01SubDeformer"), ("S", "Cluster")], [
            ("Version", [("I", 100)], []),
            ("Indexes", [("i", vidxs)], []),
            ("Weights", [("d", vwts)], []),
            ("Transform", [("d", ident16)], []),
            ("TransformLink", [("d", ident16)], []),
        ]))
        connections.append(("C", [("S", "OO"), ("L", clid), ("L", SKIN_ID)], []))
        connections.append(("C", [("S", "OO"), ("L", bone_model_ids[bi]), ("L", clid)], []))

    # BlendShape deformers (Shape Keys in Blender / BlendShapes in Unity!)
    if include_blendshapes and "blendshapes" in mesh:
        BS_ID = 600000
        objects_children.append(("Deformer", [("L", BS_ID), ("S", "FemaleMorphs\x00\x01Deformer"), ("S", "BlendShape")], [
            ("Version", [("I", 100)], []),
        ]))
        connections.append(("C", [("S", "OO"), ("L", BS_ID), ("L", GEOM_ID)], []))
        for bsi, (bs_name, bs_dv, bs_dn) in enumerate(mesh["blendshapes"]):
            ch_id = 610000 + bsi
            sh_id = 620000 + bsi
            nz_idxs = []
            nz_verts = []
            nz_norms = []
            for vi, (dv, dn) in enumerate(zip(bs_dv, bs_dn)):
                if (dv[0] * dv[0] + dv[1] * dv[1] + dv[2] * dv[2]) > 1e-12:
                    nz_idxs.append(vi)
                    nz_verts.extend((-dv[0] * unit_scale * 100.0, dv[1] * unit_scale * 100.0, dv[2] * unit_scale * 100.0))
                    nz_norms.extend((-dn[0], dn[1], dn[2]))
            if not nz_idxs:
                continue
            objects_children.append(("Deformer", [("L", ch_id), ("S", f"{bs_name}\x00\x01SubDeformer"), ("S", "BlendShapeChannel")], [
                ("Version", [("I", 100)], []),
                ("DeformPercent", [("D", 0.0)], []),
                ("FullWeights", [("d", [100.0])], []),
            ]))
            objects_children.append(("Geometry", [("L", sh_id), ("S", f"{bs_name}\x00\x01Geometry"), ("S", "Shape")], [
                ("Version", [("I", 100)], []),
                ("Indexes", [("i", nz_idxs)], []),
                ("Vertices", [("d", nz_verts)], []),
                ("Normals", [("d", nz_norms)], []),
            ]))
            connections.append(("C", [("S", "OO"), ("L", ch_id), ("L", BS_ID)], []))
            connections.append(("C", [("S", "OO"), ("L", sh_id), ("L", ch_id)], []))

    global_settings = ("GlobalSettings", [], [
        ("Version", [("I", 1000)], []),
        ("Properties70", [], [
            ("P", [("S", "UpAxis"), ("S", "int"), ("S", "Integer"), ("S", ""), ("I", 1)], []),
            ("P", [("S", "UpAxisSign"), ("S", "int"), ("S", "Integer"), ("S", ""), ("I", 1)], []),
            ("P", [("S", "FrontAxis"), ("S", "int"), ("S", "Integer"), ("S", ""), ("I", 2)], []),
            ("P", [("S", "FrontAxisSign"), ("S", "int"), ("S", "Integer"), ("S", ""), ("I", 1)], []),
            ("P", [("S", "CoordAxis"), ("S", "int"), ("S", "Integer"), ("S", ""), ("I", 0)], []),
            ("P", [("S", "CoordAxisSign"), ("S", "int"), ("S", "Integer"), ("S", ""), ("I", 1)], []),
            ("P", [("S", "UnitScaleFactor"), ("S", "double"), ("S", "Number"), ("S", ""), ("D", 1.0)], []),
        ]),
    ])

    fbx_header = ("FBXHeaderExtension", [], [
        ("FBXHeaderVersion", [("I", 1003)], []),
        ("FBXVersion", [("I", 7400)], []),
        ("Creator", [("S", "GTagFemaleModel FBX Pipeline")], []),
    ])

    root = [
        fbx_header,
        global_settings,
        ("Objects", [], objects_children),
        ("Connections", [], connections),
    ]
    FbxBinaryWriter.save(path, root)


# =============================================================================
# 5. COMPACT EMBEDDED UNITY .GFMESH EXPORTER (Zero-Overhead Native Mesh + BlendShapes!)
# =============================================================================
def export_gfmesh(path, mesh):
    """
    Writes exact Unity-space mesh (positions, normals, tangents, colors32, uv0, uv1,
    boneWeights, bindposes, all submeshes, AND all GPU BlendShape frames) in zlib-compressed
    binary format so GTagFemaleModel.dll loads the edited FBX mesh in < 5ms at runtime!
    """
    raw = bytearray()
    verts = mesh["positions"]
    nrms = mesh["normals"]
    tans = mesh["tangents"]
    cols = mesh["colors"]
    uv0 = mesh["uv0"]
    uv1 = mesh["uv1"]
    bws = mesh["bweights"]
    bis = mesh["bindices"]
    bps = mesh["bindposes"]
    subs = mesh["sub_tris"]
    bshapes = mesh["blendshapes"]

    v_cnt = len(verts)
    raw.extend(b"GFM2")
    raw.extend(struct.pack("<IIII", v_cnt, len(subs), len(bps), len(bshapes)))

    for p in verts: raw.extend(struct.pack("<3f", *p))
    for n in nrms: raw.extend(struct.pack("<3f", *n))
    for t in tans: raw.extend(struct.pack("<4f", *t))
    for c in cols: raw.extend(struct.pack("<4B", *c))
    for u in uv0: raw.extend(struct.pack("<2f", *u))
    for u in uv1: raw.extend(struct.pack("<2f", *u))
    for bw, bi in zip(bws, bis):
        raw.extend(struct.pack("<4f4H", bw[0], bw[1], bw[2], bw[3], bi[0], bi[1], bi[2], bi[3]))
    for bp in bps:
        raw.extend(struct.pack("<16f", *bp))
    for tris in subs:
        raw.extend(struct.pack("<I", len(tris)))
        raw.extend(struct.pack(f"<{len(tris)}I", *tris))

    # Sparse-compressed BlendShape frames (only non-zero delta vertices stored!)
    for name, dv_arr, dn_arr in bshapes:
        nb = name.encode("utf-8")
        raw.extend(struct.pack("<H", len(nb)))
        raw.extend(nb)
        nz = []
        for vi, (dv, dn) in enumerate(zip(dv_arr, dn_arr)):
            if (dv[0] * dv[0] + dv[1] * dv[1] + dv[2] * dv[2] + dn[0] * dn[0] + dn[1] * dn[1] + dn[2] * dn[2]) > 1e-14:
                nz.append((vi, dv, dn))
        raw.extend(struct.pack("<I", len(nz)))
        for vi, dv, dn in nz:
            raw.extend(struct.pack("<I6f", vi, dv[0], dv[1], dv[2], dn[0], dn[1], dn[2]))

    # Raw DEFLATE (RFC 1951, wbits=-15) for direct .NET System.IO.Compression.DeflateStream loading!
    comp_obj = zlib.compressobj(level=6, method=zlib.DEFLATED, wbits=-15)
    comp = comp_obj.compress(bytes(raw)) + comp_obj.flush()
    with open(path, "wb") as f:
        f.write(b"GFMD")
        f.write(struct.pack("<I", len(raw)))
        f.write(comp)
    return len(raw), len(comp)


# =============================================================================
# 6. PURE-PYTHON Z-BUFFER SHADED PNG RENDERER (Multi-Angle Visual QA!)
# =============================================================================
def write_png(path, w, h, rgb_bytes):
    def chunk(ctype, data):
        c = ctype + data
        return struct.pack(">I", len(data)) + c + struct.pack(">I", zlib.crc32(c) & 0xFFFFFFFF)

    rows = bytearray()
    stride = w * 3
    for y in range(h):
        rows.append(0)
        rows.extend(rgb_bytes[y * stride:(y + 1) * stride])

    png = bytearray(b"\x89PNG\r\n\x1a\n")
    png.extend(chunk(b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)))
    png.extend(chunk(b"IDAT", zlib.compress(bytes(rows), 6)))
    png.extend(chunk(b"IEND", b""))
    with open(path, "wb") as f:
        f.write(png)


def render_mesh_view(positions, sub_tris, unit_scale, yaw_deg, pitch_deg, w, h, center_y, zoom):
    """Renders shaded z-buffered turntable preview of a Gorilla mesh (Fur=rose/lavender, Chest=warm cream, Face=charcoal)."""
    bg = (28, 26, 36)
    fb = bytearray(bg * (w * h))
    zb = [-1e9] * (w * h)

    cy_r = math.radians(yaw_deg)
    cp_r = math.radians(pitch_deg)
    cos_y, sin_y = math.cos(cy_r), math.sin(cy_r)
    cos_p, sin_p = math.cos(cp_r), math.sin(cp_r)

    # Transform vertices (camera looks along -Z toward origin, +Z is front of Gorilla!)
    tpos = []
    for p in positions:
        x = p[0] * unit_scale
        y = p[1] * unit_scale - center_y
        z = p[2] * unit_scale
        # Yaw around Y
        rx = x * cos_y + z * sin_y
        rz = -x * sin_y + z * cos_y
        # Pitch around X
        ry = y * cos_p - rz * sin_p
        rz2 = y * sin_p + rz * cos_p
        tpos.append((rx, ry, rz2))

    # Submesh colors: Fur (pretty rose-lilac Gorilla), Chest (darker slate), Face (charcoal)
    sub_cols = [(214, 134, 186), (76, 62, 82), (42, 38, 48)]
    light1 = (0.38, 0.55, 0.74)
    light2 = (-0.52, -0.15, 0.45)

    hw, hh = w * 0.5, h * 0.5
    sc = min(w, h) * zoom

    for si, tris in enumerate(sub_tris):
        cr, cg, cb = sub_cols[si % len(sub_cols)]
        for t in range(0, len(tris), 3):
            a, b, c = tpos[tris[t]], tpos[tris[t + 1]], tpos[tris[t + 2]]
            ux, uy, uz = b[0] - a[0], b[1] - a[1], b[2] - a[2]
            vx, vy, vz = c[0] - a[0], c[1] - a[1], c[2] - a[2]
            nx = uy * vz - uz * vy
            ny = uz * vx - ux * vz
            nz = ux * vy - uy * vx
            nl = math.sqrt(nx * nx + ny * ny + nz * nz)
            if nl < 1e-12:
                continue
            nx /= nl; ny /= nl; nz /= nl
            if nz <= 0.0:
                continue  # backface cull (camera is at +Z looking -Z!)

            diff = max(0.0, nx * light1[0] + ny * light1[1] + nz * light1[2]) * 0.72 + \
                   max(0.0, nx * light2[0] + ny * light2[1] + nz * light2[2]) * 0.22 + 0.22
            rim = math.pow(1.0 - max(0.0, nz), 2.5) * 0.16
            shade = min(1.12, diff + rim)
            pr = min(255, int(cr * shade))
            pg = min(255, int(cg * shade))
            pb = min(255, int(cb * shade))

            # Project orthographically (flip X since camera at +Z sees +X on left -> put Gorilla right on viewer left!)
            x0, y0, z0 = hw - a[0] * sc, hh - a[1] * sc, a[2]
            x1, y1, z1 = hw - b[0] * sc, hh - b[1] * sc, b[2]
            x2, y2, z2 = hw - c[0] * sc, hh - c[1] * sc, c[2]

            minx = max(0, int(math.floor(min(x0, x1, x2))))
            maxx = min(w - 1, int(math.ceil(max(x0, x1, x2))))
            miny = max(0, int(math.floor(min(y0, y1, y2))))
            maxy = min(h - 1, int(math.ceil(max(y0, y1, y2))))
            area = (x1 - x0) * (y2 - y0) - (y1 - y0) * (x2 - x0)
            if abs(area) < 1e-5:
                continue
            inv_a = 1.0 / area
            for py in range(miny, maxy + 1):
                pyf = py + 0.5
                row_off = py * w
                for px in range(minx, maxx + 1):
                    pxf = px + 0.5
                    w0 = ((x1 - pxf) * (y2 - pyf) - (y1 - pyf) * (x2 - pxf)) * inv_a
                    w1 = ((x2 - pxf) * (y0 - pyf) - (y2 - pyf) * (x0 - pxf)) * inv_a
                    w2 = 1.0 - w0 - w1
                    if (w0 >= -1e-4 and w1 >= -1e-4 and w2 >= -1e-4) or (w0 <= 1e-4 and w1 <= 1e-4 and w2 <= 1e-4):
                        z = w0 * z0 + w1 * z1 + w2 * z2
                        pi = row_off + px
                        if z > zb[pi]:
                            zb[pi] = z
                            o3 = pi * 3
                            fb[o3] = pr; fb[o3 + 1] = pg; fb[o3 + 2] = pb
    return fb


def compose_grid_png(path, panels, pw, ph, cols):
    rows = (len(panels) + cols - 1) // cols
    W, H = cols * pw, rows * ph
    out = bytearray((20, 18, 26) * (W * H))
    for idx, fb in enumerate(panels):
        gx = (idx % cols) * pw
        gy = (idx // cols) * ph
        for y in range(ph):
            src_off = y * pw * 3
            dst_off = ((gy + y) * W + gx) * 3
            out[dst_off:dst_off + pw * 3] = fb[src_off:src_off + pw * 3]
    write_png(path, W, H, out)


def main():
    os.makedirs(MODELS_DIR, exist_ok=True)
    os.makedirs(RES_DIR, exist_ok=True)
    os.makedirs(PREVIEW_DIR, exist_ok=True)

    print("[1/5] Indexing Gorilla Tag sharedassets0.assets...")
    objs, by_class = parse_assets_table(ASSETS_PATH)

    print("[2/5] Extracting real Gorilla Tag player meshes & skeletons...")
    orig_default = extract_mesh_and_skeleton(ASSETS_PATH, objs, by_class, smr_pid=39085, mesh_pid=4387)
    orig_headless = extract_mesh_and_skeleton(ASSETS_PATH, objs, by_class, smr_pid=39077, mesh_pid=4721)
    print(f"  bodyDefault  : {len(orig_default['positions'])} verts, {sum(len(t)//3 for t in orig_default['sub_tris'])} tris, {len(orig_default['bones'])} bones")
    print(f"  bodyNoHead   : {len(orig_headless['positions'])} verts, {sum(len(t)//3 for t in orig_headless['sub_tris'])} tris, {len(orig_headless['bones'])} bones")

    print("[3/5] Performing watertight red-green retopology & sculpting female Gorilla models...")
    sub_default = subdivide_torso_watertight(orig_default, unit_scale=1.0, passes=3)
    fem_default = sculpt_female_gorilla_and_blendshapes(sub_default, unit_scale=1.0, is_headless=False)

    sub_headless = subdivide_torso_watertight(orig_headless, unit_scale=100.0, passes=3)
    fem_headless = sculpt_female_gorilla_and_blendshapes(sub_headless, unit_scale=100.0, is_headless=True)

    print(f"  Edited Female Default : {len(fem_default['positions'])} verts, {sum(len(t)//3 for t in fem_default['sub_tris'])} tris, {len(fem_default['blendshapes'])} GPU BlendShapes")
    print(f"  Edited Female Headless: {len(fem_headless['positions'])} verts, {sum(len(t)//3 for t in fem_headless['sub_tris'])} tris, {len(fem_headless['blendshapes'])} GPU BlendShapes")

    print("[4/5] Exporting REAL Binary FBX 7.4 models & embedded Unity .gfmesh assets...")
    export_binary_fbx(os.path.join(MODELS_DIR, "GorillaPlayer_Original.fbx"),
                      orig_default, orig_default["positions"], orig_default["normals"],
                      "GorillaPlayer_Original", unit_scale=1.0, include_blendshapes=False)
    export_binary_fbx(os.path.join(MODELS_DIR, "GorillaPlayer_Female.fbx"),
                      fem_default, fem_default["default_fem_positions"], fem_default["default_fem_normals"],
                      "GorillaPlayer_Female", unit_scale=1.0, include_blendshapes=True)
    export_binary_fbx(os.path.join(MODELS_DIR, "GorillaPlayer_Female_Headless.fbx"),
                      fem_headless, fem_headless["default_fem_positions"], fem_headless["default_fem_normals"],
                      "GorillaPlayer_Female_Headless", unit_scale=100.0, include_blendshapes=True)

    r1, c1 = export_gfmesh(os.path.join(RES_DIR, "GorillaFemale_Default.gfmesh"), fem_default)
    r2, c2 = export_gfmesh(os.path.join(RES_DIR, "GorillaFemale_Headless.gfmesh"), fem_headless)
    print(f"  GorillaFemale_Default.gfmesh : {r1//1024} KB raw -> {c1//1024} KB compressed")
    print(f"  GorillaFemale_Headless.gfmesh: {r2//1024} KB raw -> {c2//1024} KB compressed")

    print("[5/5] Rendering Front / 3/4 / Side / Back comparison previews (Original Top vs Edited Female Bottom)...")
    angles = [(0, 6), (38, 8), (85, 6), (180, 6)]
    pw, ph = 280, 320
    panels_orig = [render_mesh_view(orig_default["positions"], orig_default["sub_tris"], 1.0, y, p, pw, ph, center_y=0.05, zoom=1.18) for y, p in angles]
    panels_fem = [render_mesh_view(fem_default["default_fem_positions"], fem_default["sub_tris"], 1.0, y, p, pw, ph, center_y=0.05, zoom=1.18) for y, p in angles]
    compose_grid_png(os.path.join(PREVIEW_DIR, "comparison_full.png"), panels_orig + panels_fem, pw, ph, cols=4)

    # Torso closeup comparison!
    close_angles = [(0, 4), (35, 6), (72, 4), (-35, 6)]
    cp_orig = [render_mesh_view(orig_default["positions"], orig_default["sub_tris"], 1.0, y, p, pw, ph, center_y=-0.06, zoom=2.15) for y, p in close_angles]
    cp_fem = [render_mesh_view(fem_default["default_fem_positions"], fem_default["sub_tris"], 1.0, y, p, pw, ph, center_y=-0.06, zoom=2.15) for y, p in close_angles]
    compose_grid_png(os.path.join(PREVIEW_DIR, "comparison_torso.png"), cp_orig + cp_fem, pw, ph, cols=4)

    print("DONE! Previews saved to:", PREVIEW_DIR)


if __name__ == "__main__":
    main()
