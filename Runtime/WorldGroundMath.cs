// SPDX-License-Identifier: AGPL-3.0-or-later
// Adapted 2026-12-15 from Lightwarden WorldGroundMath.cs by hbyunjoe (C) 2026.
// SweetPie Motion terrain pass, adapted 2026-12-19 via Living World 0.1.2.0. See NOTICE.md for source revision and changes.
using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kinesis;

internal sealed class GroundPiece
{
    public const float Cell = 0.5f;
    public const int MaxCells = 1_000_000;
    public const int MaxListed = 8_000_000;
    public const float SoftOver = 0.02f;
    public const float MinUp = 0.64f;
    public const float Down = 0.40f;
    public const float Up = 0.15f;
    public const int BigCells = 256;
    public const int Coarse = 16;
    public const int MaxTriangles = 400_000;
    private const float Edge = 0.002f;

    public readonly float[] V;
    public readonly float[] N;
    public readonly bool[] Soft;
    private readonly float cell;
    public readonly float MinX, MinZ, MaxX, MaxZ, MinY, MaxY;
    private readonly int gx, gz;
    private readonly int[] start;
    private readonly int[] tris;
    private readonly int cgx, cgz;
    private readonly int[] cstart;
    private readonly int[] ctris;
    private readonly int[] big;
    public int Triangles => V.Length / 9;
    public int Wide => big.Length;
    public long Bytes => V.Length * 4L + N.Length * 4L + Soft.Length + (start.Length + tris.Length + cstart.Length + ctris.Length + big.Length) * 4L;

    private GroundPiece(float[] v, float[] n, bool[] soft, float cell, float minX, float minZ, float maxX, float maxZ, float minY, float maxY,
                        int gx, int gz, int[] start, int[] tris, int cgx, int cgz, int[] cstart, int[] ctris, int[] big)
    {
        this.cgx = cgx; this.cgz = cgz; this.cstart = cstart; this.ctris = ctris;
        V = v; N = n; Soft = soft; this.cell = cell; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ; MinY = minY; MaxY = maxY;
        this.gx = gx; this.gz = gz; this.start = start; this.tris = tris; this.big = big;
    }

    /// <summary>One placed part.</summary>
    public static GroundPiece? Build(IReadOnlyList<(float[] Pos, uint[] Idx, bool Soft)> meshes, Matrix4x4 world)
    {
        var v = new List<float>();
        var n = new List<float>();
        var sf = new List<bool>();
        float minX = float.MaxValue, minZ = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue, maxY = float.MinValue;
        foreach (var (pos, idx, soft) in meshes)
        {
            var nv = pos.Length / 3;
            for (var k = 0; k + 2 < idx.Length; k += 3)
            {
                uint i0 = idx[k], i1 = idx[k + 1], i2 = idx[k + 2];
                if (i0 >= nv || i1 >= nv || i2 >= nv) continue;
                var a = Vector3.Transform(new Vector3(pos[i0 * 3], pos[i0 * 3 + 1], pos[i0 * 3 + 2]), world);
                var b = Vector3.Transform(new Vector3(pos[i1 * 3], pos[i1 * 3 + 1], pos[i1 * 3 + 2]), world);
                var c = Vector3.Transform(new Vector3(pos[i2 * 3], pos[i2 * 3 + 1], pos[i2 * 3 + 2]), world);
                var nn = Vector3.Cross(b - a, c - a);
                var len = nn.Length();
                if (!(len > 1e-10f) || !float.IsFinite(len)) continue;
                if (!(MathF.Abs(nn.Y) > MinUp * len)) continue;
                nn /= nn.Y < 0f ? -len : len;
                v.Add(a.X); v.Add(a.Y); v.Add(a.Z); v.Add(b.X); v.Add(b.Y); v.Add(b.Z); v.Add(c.X); v.Add(c.Y); v.Add(c.Z);
                n.Add(nn.X); n.Add(nn.Y); n.Add(nn.Z);
                sf.Add(soft);
                minX = MathF.Min(minX, MathF.Min(a.X, MathF.Min(b.X, c.X))); maxX = MathF.Max(maxX, MathF.Max(a.X, MathF.Max(b.X, c.X)));
                minZ = MathF.Min(minZ, MathF.Min(a.Z, MathF.Min(b.Z, c.Z))); maxZ = MathF.Max(maxZ, MathF.Max(a.Z, MathF.Max(b.Z, c.Z)));
                minY = MathF.Min(minY, MathF.Min(a.Y, MathF.Min(b.Y, c.Y))); maxY = MathF.Max(maxY, MathF.Max(a.Y, MathF.Max(b.Y, c.Y)));
                if (v.Count / 9 > MaxTriangles) return null;
            }
        }
        var count = v.Count / 9;
        if (count == 0) return null;
        if (!float.IsFinite(maxX - minX) || !float.IsFinite(maxZ - minZ)) return null;
        var Cell = MathF.Max(GroundPiece.Cell, MathF.Sqrt(MathF.Max(maxX - minX, 0.01f) * MathF.Max(maxZ - minZ, 0.01f) / MaxCells) * 1.01f);
        var gx = Math.Max(1, (int)MathF.Ceiling((maxX - minX) / Cell));
        var gz = Math.Max(1, (int)MathF.Ceiling((maxZ - minZ) / Cell));
        if ((long)gx * gz > MaxCells * 2L) return null;
        var va = v.ToArray();
        var counts = new int[gx * gz + 1];
        var wides = new List<int>();
        var spans = new (int X0, int Z0, int X1, int Z1)[count];
        for (var t = 0; t < count; t++)
        {
            var o = t * 9;
            float x0 = MathF.Min(va[o], MathF.Min(va[o + 3], va[o + 6])), x1 = MathF.Max(va[o], MathF.Max(va[o + 3], va[o + 6]));
            float z0 = MathF.Min(va[o + 2], MathF.Min(va[o + 5], va[o + 8])), z1 = MathF.Max(va[o + 2], MathF.Max(va[o + 5], va[o + 8]));
            var s = (X0: Math.Clamp((int)((x0 - Edge - minX) / Cell), 0, gx - 1), Z0: Math.Clamp((int)((z0 - Edge - minZ) / Cell), 0, gz - 1),
                     X1: Math.Clamp((int)((x1 + Edge - minX) / Cell), 0, gx - 1), Z1: Math.Clamp((int)((z1 + Edge - minZ) / Cell), 0, gz - 1));
            spans[t] = s;
            if ((long)(s.X1 - s.X0 + 1) * (s.Z1 - s.Z0 + 1) > BigCells) { wides.Add(t); continue; }
            for (var z = s.Z0; z <= s.Z1; z++) for (var x = s.X0; x <= s.X1; x++) counts[z * gx + x + 1]++;
        }
        long listed = 0;
        for (var i = 1; i < counts.Length; i++) { listed += counts[i]; if (listed > MaxListed) return null; counts[i] += counts[i - 1]; }
        var fill = new int[gx * gz];
        var list = new int[counts[^1]];
        var isWide = new bool[count];
        foreach (var t in wides) isWide[t] = true;
        for (var t = 0; t < count; t++)
        {
            if (isWide[t]) continue;
            var s = spans[t];
            for (var z = s.Z0; z <= s.Z1; z++)
                for (var x = s.X0; x <= s.X1; x++) { var cell = z * gx + x; list[counts[cell] + fill[cell]++] = t; }
        }
        int cgx = (gx + Coarse - 1) / Coarse, cgz = (gz + Coarse - 1) / Coarse;
        var ccounts = new int[cgx * cgz + 1];
        var bigs = new List<int>();
        foreach (var t in wides)
        {
            var s = spans[t];
            int x0 = s.X0 / Coarse, x1 = s.X1 / Coarse, z0 = s.Z0 / Coarse, z1 = s.Z1 / Coarse;
            if ((long)(x1 - x0 + 1) * (z1 - z0 + 1) > BigCells) { bigs.Add(t); isWide[t] = false; continue; }
            for (var z = z0; z <= z1; z++) for (var x = x0; x <= x1; x++) ccounts[z * cgx + x + 1]++;
        }
        long clisted = 0;
        for (var i = 1; i < ccounts.Length; i++) { clisted += ccounts[i]; if (clisted > MaxListed) return null; ccounts[i] += ccounts[i - 1]; }
        var cfill = new int[cgx * cgz];
        var clist = new int[ccounts[^1]];
        foreach (var t in wides)
        {
            if (!isWide[t]) continue;
            var s = spans[t];
            for (var z = s.Z0 / Coarse; z <= s.Z1 / Coarse; z++)
                for (var x = s.X0 / Coarse; x <= s.X1 / Coarse; x++) { var cell = z * cgx + x; clist[ccounts[cell] + cfill[cell]++] = t; }
        }
        return new GroundPiece(va, n.ToArray(), sf.ToArray(), Cell, minX, minZ, maxX, maxZ, minY, maxY, gx, gz, counts, list, cgx, cgz, ccounts, clist,
                               bigs.ToArray());
    }

    /// <summary>The highest walkable surface of this piece straight under or over (x, z) with its height in [low, high].</summary>
    public bool Ground(float x, float z, float low, float high, float softHigh, ref float best, ref Vector3 normal)
    {
        if (x < MinX - Edge || x > MaxX + Edge || z < MinZ - Edge || z > MaxZ + Edge || high < MinY || low > MaxY) return false;
        var found = false;
        var cx = Math.Clamp((int)((x - MinX) / cell), 0, gx - 1);
        var cz = Math.Clamp((int)((z - MinZ) / cell), 0, gz - 1);
        var at = cz * gx + cx;
        for (var i = start[at]; i < start[at + 1]; i++) found |= Hit(tris[i], x, z, low, high, softHigh, ref best, ref normal);
        var cat = Math.Min(cz / Coarse, cgz - 1) * cgx + Math.Min(cx / Coarse, cgx - 1);
        for (var i = cstart[cat]; i < cstart[cat + 1]; i++) found |= Hit(ctris[i], x, z, low, high, softHigh, ref best, ref normal);
        foreach (var t in big) found |= Hit(t, x, z, low, high, softHigh, ref best, ref normal);
        return found;
    }

    private bool Hit(int t, float x, float z, float low, float high, float softHigh, ref float best, ref Vector3 normal)
    {
        var o = t * 9;
        float ax = V[o], ay = V[o + 1], az = V[o + 2], bx = V[o + 3], by = V[o + 4], bz = V[o + 5], cx = V[o + 6], cy = V[o + 7], cz = V[o + 8];
        var d = (bz - cz) * (ax - cx) + (cx - bx) * (az - cz);
        if (MathF.Abs(d) < 1e-12f) return false;
        var u = ((bz - cz) * (x - cx) + (cx - bx) * (z - cz)) / d;
        var w = ((cz - az) * (x - cx) + (ax - cx) * (z - cz)) / d;
        var q = 1f - u - w;
        var slack = Edge / MathF.Sqrt(MathF.Abs(d));
        if (u < -slack || w < -slack || q < -slack) return false;
        var y = u * ay + w * by + q * cy;
        if (!(y >= low && y <= high) || (best > float.NegativeInfinity && y <= best) || (Soft[t] && y > softHigh)) return false;
        best = y;
        normal = new Vector3(N[t * 3], N[t * 3 + 1], N[t * 3 + 2]);
        return true;
    }

}

/// <summary>What is known round the followed characters at one moment.</summary>
internal sealed class GroundSet
{
    public static readonly GroundSet Empty = new(Array.Empty<GroundPiece>(), Array.Empty<float>());
    public readonly GroundPiece[] Pieces;
    private readonly float[] boxes;
    private readonly float[] unread;

    public GroundSet(GroundPiece[] pieces, float[] unreadCircles)
    {
        Pieces = pieces; unread = unreadCircles;
        boxes = new float[pieces.Length * 6];
        for (var i = 0; i < pieces.Length; i++)
        {
            var p = pieces[i];
            boxes[i * 6] = p.MinX - 0.01f; boxes[i * 6 + 1] = p.MaxX + 0.01f; boxes[i * 6 + 2] = p.MinZ - 0.01f; boxes[i * 6 + 3] = p.MaxZ + 0.01f;
            boxes[i * 6 + 4] = p.MinY; boxes[i * 6 + 5] = p.MaxY;
        }
    }

    /// <summary>The ground under a point.</summary>
    public bool Ground(float x, float z, float collision, out float height, out Vector3 normal)
    {
        height = collision; normal = Vector3.UnitY;
        if (Pieces.Length == 0 || !float.IsFinite(x + z + collision)) return false;
        for (var i = 0; i + 2 < unread.Length; i += 3)
        {
            float dx = x - unread[i], dz = z - unread[i + 1], r = unread[i + 2];
            if (dx * dx + dz * dz <= r * r) return false;
        }
        float low = collision - GroundPiece.Down, high = collision + GroundPiece.Up, softHigh = collision + GroundPiece.SoftOver;
        var best = float.NegativeInfinity;
        var found = false;
        var n = Vector3.UnitY;
        for (int i = 0, b = 0; i < Pieces.Length; i++, b += 6)
        {
            if (x < boxes[b] || x > boxes[b + 1] || z < boxes[b + 2] || z > boxes[b + 3] || high < boxes[b + 4] || low > boxes[b + 5]) continue;
            found |= Pieces[i].Ground(x, z, low, high, softHigh, ref best, ref n);
        }
        if (!found) return false;
        height = best; normal = n;
        return true;
    }
}
