// SPDX-License-Identifier: AGPL-3.0-or-later
// Adapted 2026-12-15 from Lightwarden LampBake.cs by hbyunjoe (C) 2026.
// SweetPie Motion terrain pass, adapted 2026-12-19 via Living World 0.1.2.0. See NOTICE.md for source revision and changes.
using System.Numerics;
using System.Globalization;
using Lumina.Data.Files;

namespace Kinesis;

internal static class GroundMaterials
{
    private const uint GAlphaThreshold = 0x29AC0223u;
    internal const uint AlphaTestKey = 0xA9A3EE25u, AlphaTestOn = 0x72AAA9AEu;
    private const uint GNormalUVScale = 0xBB99CF76u, GColorUVScale = 0xA5D02C52u;
    internal const uint CrystalKey = 0x59C8D2C1u, CrystalTextured = 0x9A77AA04u;
    private static readonly string[] NoCastShaders =
        { "water.shpk", "river.shpk", "lightshaft.shpk", "verticalfog.shpk", "bguvscroll.shpk", "bgdecal.shpk" };
    private static readonly string[] NeverCutShaders = { "bgcolorchange.shpk", "bgcrestchange.shpk" };
    internal enum CastKind : byte { None = 0, Solid = 1, CutOut = 2 }
    internal readonly record struct CutRule(CastKind Kind, float Threshold, Vector2 UvScale);
    internal static string TerrainFolder(string? gamePath, string? sheetBg)
    {
        static string Clean(string? t) => (t ?? "").Trim().Replace('\\', '/').TrimEnd('/');
        var g = Clean(gamePath);
        if (g.EndsWith(".tera", StringComparison.OrdinalIgnoreCase)) { var i = g.LastIndexOf('/'); g = i > 0 ? g[..i] : ""; }
        if (g.StartsWith("bg/", StringComparison.OrdinalIgnoreCase) && g.EndsWith("/bgplate", StringComparison.OrdinalIgnoreCase)) return g;
        var b = Clean(sheetBg);
        if (b.StartsWith("bg/", StringComparison.OrdinalIgnoreCase)) b = b[3..];
        var k = b.IndexOf("/level/", StringComparison.OrdinalIgnoreCase);
        return k > 0 ? "bg/" + b[..k] + "/bgplate" : "";
    }
    /// <summary>A terrain plate's model, by its path (.../bgplate/0012.mdl).</summary>
    internal static bool IsPlate(string? path) => path != null && path.Replace('\\', '/').Contains("/bgplate/", StringComparison.OrdinalIgnoreCase);
    internal static string PlatePath(string folder, int index) => folder + "/" + index.ToString("D4", CultureInfo.InvariantCulture) + ".mdl";
    /// <summary>The level distance from a point to a plate's square (0 inside it).</summary>
    internal static float PlateDistXZ(float px, float pz, float cx, float cz, float half)
    {
        var dx = MathF.Max(MathF.Abs(px - cx) - half, 0f);
        var dz = MathF.Max(MathF.Abs(pz - cz) - half, 0f);
        return MathF.Sqrt(dx * dx + dz * dz);
    }
    internal static CutRule ShadowRule(string shpk, IReadOnlyList<(uint Category, uint Value)> keys, Func<uint, float[]?> constant)
    {
        var name = shpk.ToLowerInvariant();
        var slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        foreach (var s in NoCastShaders) if (name == s) return new CutRule(CastKind.None, 0f, Vector2.One);
        uint? KeyOf(uint id) { foreach (var (k, v) in keys) if (k == id) return v; return null; }
        if (KeyOf(AlphaTestKey) != AlphaTestOn) return new CutRule(CastKind.Solid, 0f, Vector2.One);
        foreach (var s in NeverCutShaders) if (name == s) return new CutRule(CastKind.Solid, 0f, Vector2.One);
        var t = constant(GAlphaThreshold) is { Length: > 0 } a ? a[0] : 0f;
        if (!(t > 0f)) return new CutRule(CastKind.Solid, 0f, Vector2.One);
        if (t > 1f) return new CutRule(CastKind.None, t, Vector2.One);
        if (name == "crystal.shpk" && (KeyOf(CrystalKey) ?? CrystalTextured) != CrystalTextured) return new CutRule(CastKind.Solid, t, Vector2.One);
        Vector2 Scale(uint id) => constant(id) is { } v ? new Vector2(v.Length > 0 ? v[0] : 1f, v.Length > 1 ? v[1] : 1f) : Vector2.One;
        var uv = Scale(GNormalUVScale) * Scale(GColorUVScale);
        if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) uv = Vector2.One;
        return new CutRule(CastKind.CutOut, t, uv);
    }

    internal static float[]? ConstantOf(MtrlFile mf, uint id)
    {
        if (mf.Constants == null || mf.ShaderValues == null) return null;
        foreach (var k in mf.Constants)
        {
            if (k.ConstantId != id) continue;
            var at = k.ValueOffset / 4; var n = k.ValueSize / 4;
            if (at < 0 || n <= 0 || at + n > mf.ShaderValues.Length) return null;
            return mf.ShaderValues.AsSpan(at, n).ToArray();
        }
        return null;
    }
}
