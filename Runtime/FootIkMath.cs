// SPDX-License-Identifier: AGPL-3.0-or-later
// Adapted 2026-12-15 from Lightwarden FootIkMath.cs by hbyunjoe (C) 2026.
// SweetPie Motion terrain pass, adapted 2026-12-19 via Living World 0.1.2.0. See NOTICE.md for source revision and changes.
using System.Numerics;

namespace Kinesis;

/// <summary>The two-bone leg (thigh, knee, ankle) and small quaternion helpers.</summary>
internal static class LegIk
{
    /// <summary>The shortest rotation taking direction a to direction b (identity for zero-length input).</summary>
    public static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        var la = a.Length();
        var lb = b.Length();
        if (!(la > 1e-9f) || !(lb > 1e-9f)) return Quaternion.Identity;
        a /= la;
        b /= lb;
        var d = Vector3.Dot(a, b);
        if (d > 0.9999995f) return Quaternion.Identity;
        if (d < -0.9999995f)
        {
            var axis = Vector3.Cross(MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY, a);
            axis = Vector3.Normalize(axis);
            return new Quaternion(axis, 0f);
        }
        var c = Vector3.Cross(a, b);
        var s = MathF.Sqrt((1f + d) * 2f);
        return Quaternion.Normalize(new Quaternion(c / s, s * 0.5f));
    }

    /// <summary>Two-bone IK in model space.</summary>
    public const float SoftFrom = 0.975f;
    public static bool Solve(Vector3 H, Vector3 K, Vector3 A, Vector3 T, Vector3 fwd,
                             out Quaternion qThigh, out Quaternion qKnee, out Vector3 reached, out bool clamped, bool soft = false)
    {
        qThigh = Quaternion.Identity;
        qKnee = Quaternion.Identity;
        reached = A;
        clamped = false;
        var l1 = Vector3.Distance(H, K);
        var l2 = Vector3.Distance(K, A);
        if (!(l1 > 1e-4f) || !(l2 > 1e-4f) || !float.IsFinite(l1 + l2)) return false;
        var ah = A - H;
        var ahl = ah.Length();
        if (!(ahl > 1e-5f)) return false;
        var ahn = ah / ahl;
        var d = T - H;
        var dl = d.Length();
        var maxR = (l1 + l2) * 0.9995f;
        var minR = MathF.Abs(l1 - l2) + 0.002f * (l1 + l2);
        if (!(dl > 1e-6f)) { d = ahn; dl = 1f; T = H + ahn * minR; dl = minR; clamped = true; }
        else if (soft && dl > MathF.Max(SoftFrom * (l1 + l2), ahl) && MathF.Max(SoftFrom * (l1 + l2), ahl) < maxR - 1e-5f)
        {
            var s = MathF.Max(SoftFrom * (l1 + l2), ahl);
            var room = maxR - s;
            var eased = s + room * (1f - MathF.Exp(-(dl - s) / room));
            clamped = dl > maxR;
            T = H + d * (eased / dl); dl = eased;
        }
        else if (dl > maxR) { T = H + d * (maxR / dl); dl = maxR; clamped = true; }
        else if (dl < minR) { T = H + d * (minR / dl); dl = minR; clamped = true; }
        var a = (T - H) / dl;
        var kp = (K - H) - ahn * Vector3.Dot(K - H, ahn);
        var fp = fwd - ahn * Vector3.Dot(fwd, ahn);
        var fpl = fp.Length();
        if (fpl > 1e-4f)
        {
            var fpn = fp / fpl;
            var back = Vector3.Dot(kp, fpn);
            if (back < 0f) kp -= fpn * back;
            var need = 0.15f * l1 - kp.Length();
            if (need > 0f) kp += fpn * need;
        }
        if (kp.Length() < 1e-4f) kp = Vector3.Cross(ahn, MathF.Abs(ahn.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
        var b = Vector3.Transform(kp, FromTo(ahn, a));
        b -= a * Vector3.Dot(b, a);
        var bl = b.Length();
        if (!(bl > 1e-6f)) return false;
        b /= bl;
        var u = (l1 * l1 - l2 * l2 + dl * dl) / (2f * dl);
        var h = MathF.Sqrt(MathF.Max(l1 * l1 - u * u, 0f));
        var K2 = H + a * u + b * h;
        qThigh = FromTo(K - H, K2 - H);
        var A1 = H + Vector3.Transform(A - H, qThigh);
        qKnee = FromTo(A1 - K2, T - K2);
        reached = K2 + Vector3.Transform(A1 - K2, qKnee);
        if (!float.IsFinite(reached.X + reached.Y + reached.Z)) { qThigh = qKnee = Quaternion.Identity; reached = A; return false; }
        return true;
    }

    /// <summary>The rotation that pitches a foot pointing along fwd (horizontal, model space) by pitch radians (up positive).</summary>
    public static Quaternion Pitch(Vector3 fwd, float pitch)
    {
        fwd.Y = 0f;
        var l = fwd.Length();
        if (!(l > 1e-5f) || !float.IsFinite(pitch) || MathF.Abs(pitch) < 1e-5f) return Quaternion.Identity;
        fwd /= l;
        return FromTo(fwd, fwd + Vector3.UnitY * MathF.Tan(pitch));
    }

    /// <summary>A foot's tilt on its ground.</summary>
    public static Quaternion Tilt(Vector3 fwd, float pitch, float side)
    {
        var p = Pitch(fwd, pitch);
        fwd.Y = 0f;
        var l = fwd.Length();
        if (!(l > 1e-5f) || !float.IsFinite(side) || MathF.Abs(side) < 1e-4f) return p;
        var right = Right(fwd / l);
        return FromTo(Vector3.UnitY, Vector3.Normalize(Vector3.UnitY - right * side)) * p;
    }
    /// <summary>A level direction's right-hand side (level, length 1).</summary>
    public static Vector3 Right(Vector3 fwdLevel) => Vector3.Normalize(Vector3.Cross(Vector3.UnitY, fwdLevel));
    /// <summary>The ground's rise per metre toward right, from its normal (both in one space; right level).</summary>
    public static float SideRise(Vector3 normal, Vector3 right)
    {
        if (!float.IsFinite(normal.X + normal.Y + normal.Z) || !(normal.Y > 0.5f)) return 0f;
        return -Vector3.Dot(normal, right) / normal.Y;
    }

    /// <summary>One step of a critically damped spring toward target (x, v; omega = 4.74 / the time to within 5 %).</summary>
    public static void Spring(ref float x, ref float v, float target, float omega, float dt)
    {
        var y = x - target;
        var c = v + omega * y;
        var e = MathF.Exp(-omega * dt);
        x = (y + c * dt) * e + target;
        v = (v - omega * c * dt) * e;
        if (!float.IsFinite(x) || !float.IsFinite(v)) { x = target; v = 0f; }
    }

    public static float SmoothStep(float e0, float e1, float x)
    {
        var t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    public static float Approach(float x, float target, float step) => x < target ? MathF.Min(x + step, target) : MathF.Max(x - step, target);

}

/// <summary>One character's plan, once a frame.</summary>
internal sealed class FootPlan
{
    public const float MaxPitch = 0.4363f;
    public const float MaxRoll = 0.2618f;
    public const float WeightTime = 0.2f;
    public const float PlantTime = 0.15f;
    public const float LevelSettle = 0.2f;
    public const float LevelJump = 0.02f;
    public const float PitchSettle = 0.15f;
    public const float DropSettle = 0.2f;
    public const float PlantTimeMoving = 0.05f;
    public const float LevelSettleMoving = 0.07f;
    public const float PitchSettleMoving = 0.08f;
    public const float StanceSlow = 0.5f, StanceFast = 1.5f;
    public const float SideMax = 0.5774f;
    public const float SeenUnderMax = 0.25f;
    public const float WalkDropShare = 0.4f;

    public float W;
    public readonly float[] Planted = new float[2];
    public readonly float[] Follow = new float[2];
    public readonly float[] Level = new float[2];
    public readonly float[] LevelRaw = new float[2], Off = new float[2], OffV = new float[2];
    public readonly float[] PitchS = new float[2], PitchV = new float[2];
    public readonly float[] SideS = new float[2], SideV = new float[2];
    public readonly bool[] Started = new bool[2];
    public float Drop, DropV;
    public float RootRaw = float.NaN;

    public struct Foot
    {
        public bool Valid;
        public float GHeel, GToe;
        public float Span;
        public float Up;
        public float Speed;
        public float HipDy, HipDh, LegLen;
        public float Side;
    }

    public struct Input
    {
        public bool Eligible;
        public float SpeedWeight;
        public float Moving;
        public float GRoot;
        public float Roll;
        public float GRootSeen;
        public float X;
        public float Applied;
        public float MaxLift, MaxDrop;
        public float Dt;
        public Foot L, R;
    }

    public struct Output
    {
        public float ShiftL, ShiftR;
        public float PitchL, PitchR;
        public float SideL, SideR;
        public float WeightL, WeightR;
        public float DropTarget;
    }

    public void Reset()
    {
        W = 0f; Drop = 0f; DropV = 0f; RootRaw = float.NaN;
        for (var f = 0; f < 2; f++) { Planted[f] = 0f; Follow[f] = 0f; Level[f] = 0f; LevelRaw[f] = 0f; Off[f] = 0f; OffV[f] = 0f; PitchS[f] = 0f; PitchV[f] = 0f; SideS[f] = 0f; SideV[f] = 0f; Started[f] = false; }
    }

    public static void Ground(in Foot f, float gRoot, out float raise, out float pitch)
    {
        raise = f.GHeel - gRoot;
        pitch = 0f;
        if (!(f.Span > 0.04f) || !float.IsFinite(f.GToe)) return;
        var rise = f.GToe - f.GHeel;
        var slopeMax = f.Span * MathF.Tan(MaxPitch) + 0.02f;
        if (MathF.Abs(rise) <= slopeMax) pitch = Math.Clamp(MathF.Atan2(rise, f.Span), -MaxPitch, MaxPitch);
        else if (rise > 0f) raise = f.GToe - gRoot;
    }

    public void Update(in Input inp, out Output o)
    {
        o = default;
        var dt = Math.Clamp(float.IsFinite(inp.Dt) ? inp.Dt : 1f / 60f, 1e-4f, 0.25f);
        var mv = inp.Eligible && float.IsFinite(inp.Moving) ? Math.Clamp(inp.Moving, 0f, 1f) : 0f;
        var wTarget = inp.Eligible ? Math.Clamp(MathF.Max(inp.SpeedWeight, mv), 0f, 1f) : 0f;
        W = LegIk.Approach(W, wTarget, dt / WeightTime);
        var omegaL0 = 4.74f / (LevelSettle + (LevelSettleMoving - LevelSettle) * mv);
        var omegaP = 4.74f / (PitchSettle + (PitchSettleMoving - PitchSettle) * mv);
        var plantTime = PlantTime + (PlantTimeMoving - PlantTime) * mv;
        var dRoot = float.IsFinite(RootRaw) && float.IsFinite(inp.GRoot) ? inp.GRoot - RootRaw : 0f;
        if (float.IsFinite(inp.GRoot)) RootRaw = inp.GRoot;
        Span<float> raise = stackalloc float[2];
        Span<float> pitch = stackalloc float[2];
        Span<bool> ok = stackalloc bool[2];
        for (var f = 0; f < 2; f++)
        {
            var ft = f == 0 ? inp.L : inp.R;
            ok[f] = ft.Valid && inp.Eligible && float.IsFinite(ft.GHeel) && float.IsFinite(inp.GRoot);
            raise[f] = 0f; pitch[f] = 0f;
            if (ok[f]) Ground(ft, inp.GRoot, out raise[f], out pitch[f]);
            var plantedTarget = 0f;
            var followTarget = 0f;
            if (ok[f])
            {
                var stand = (1f - LegIk.SmoothStep(0.10f, 0.18f, ft.Up)) * (1f - LegIk.SmoothStep(0.10f, 0.18f, -ft.Up));
                var walk = (float.IsFinite(ft.Speed) ? 1f - LegIk.SmoothStep(StanceSlow, StanceFast, ft.Speed) : stand)
                           * (1f - LegIk.SmoothStep(0.25f, 0.4f, MathF.Abs(ft.Up)));
                plantedTarget = stand + (walk - stand) * mv;
                followTarget = stand + (1f - stand) * mv;
                var rel = (Started[f] ? Level[f] - inp.GRoot : raise[f]) - inp.X;
                if (rel > inp.MaxLift || rel < -1.5f * inp.MaxDrop) { plantedTarget = 0f; followTarget = 0f; }
            }
            Planted[f] = LegIk.Approach(Planted[f], plantedTarget, dt / plantTime);
            Follow[f] = LegIk.Approach(Follow[f], followTarget, dt / plantTime);
            if (ok[f])
            {
                var level = inp.GRoot + raise[f];
                var side = float.IsFinite(ft.Side) && inp.Roll > 0f ? Math.Clamp(ft.Side, -SideMax, SideMax) : 0f;
                if (!Started[f]) { LevelRaw[f] = level; Off[f] = 0f; OffV[f] = 0f; PitchS[f] = pitch[f]; PitchV[f] = 0f; SideS[f] = side; SideV[f] = 0f; Started[f] = true; }
                else
                {
                    var d = level - LevelRaw[f];
                    if (MathF.Abs(d) > LevelJump && MathF.Abs(d - dRoot) > LevelJump) Off[f] -= d;
                    var omegaL = omegaL0;
                    if (mv > 0f)
                    {
                        var fast = float.IsFinite(ft.Speed) ? LegIk.SmoothStep(0.5f, 3.0f, ft.Speed) : 1f;
                        var settle = LevelSettle + (LevelSettleMoving * (0.35f + 0.65f * fast) - LevelSettle) * mv;
                        omegaL = 4.74f / settle;
                    }
                    LegIk.Spring(ref Off[f], ref OffV[f], 0f, omegaL, dt);
                    LegIk.Spring(ref PitchS[f], ref PitchV[f], pitch[f], omegaP, dt);
                    LegIk.Spring(ref SideS[f], ref SideV[f], side, omegaP, dt);
                    LevelRaw[f] = level;
                }
                Level[f] = LevelRaw[f] + Off[f];
            }
            else if (Planted[f] <= 0f && Follow[f] <= 0f) Started[f] = false;
        }
        var dropTarget = 0f;
        float minRel = float.PositiveInfinity, maxRel = float.NegativeInfinity;
        var any = false;
        for (var f = 0; f < 2; f++)
        {
            if (!ok[f] || !Started[f]) continue;
            var rel = Level[f] - inp.GRoot - inp.X;
            maxRel = MathF.Max(maxRel, rel);
            if (Planted[f] < 0.5f) continue;
            minRel = MathF.Min(minRel, rel);
            any = true;
        }
        var walkTarget = 0f;
        if (mv > 0f)
        {
            var anyLeg = false;
            for (var f = 0; f < 2; f++)
            {
                if (!ok[f] || !Started[f] || Planted[f] < 0.5f) continue;
                var ft = f == 0 ? inp.L : inp.R;
                var rel = Level[f] - inp.GRoot - inp.X;
                float t;
                if (ft.LegLen > 0f && float.IsFinite(ft.HipDy + ft.HipDh + ft.LegLen) && ft.HipDh < ft.LegLen)
                    t = rel - ft.HipDy + MathF.Sqrt(ft.LegLen * ft.LegLen - ft.HipDh * ft.HipDh);
                else t = rel;
                walkTarget = anyLeg ? MathF.Min(walkTarget, t) : t;
                anyLeg = true;
            }
            walkTarget = Math.Clamp(MathF.Min(0f, walkTarget), -inp.MaxDrop * WalkDropShare, 0f);
        }
        if (any || mv > 0f)
        {
            var reach = any ? Math.Clamp(MathF.Min(0f, minRel), -inp.MaxDrop, 0f) : 0f;
            var seenUnder = float.IsFinite(inp.GRootSeen) && float.IsFinite(inp.GRoot) ? Math.Clamp(inp.GRootSeen - inp.GRoot, -SeenUnderMax, 0f) : 0f;
            dropTarget = ((any && maxRel - seenUnder > -0.05f ? reach : 0f) * (1f - mv) + walkTarget * mv) * W;
        }
        LegIk.Spring(ref Drop, ref DropV, dropTarget, 4.74f / DropSettle, dt);
        Drop = Math.Clamp(Drop, -inp.MaxDrop, 0f);
        if (Drop > -1e-4f && MathF.Abs(DropV) < 1e-3f && dropTarget == 0f) { Drop = 0f; DropV = 0f; }
        o.DropTarget = dropTarget;
        for (var f = 0; f < 2; f++)
        {
            var w = W * Follow[f];
            var shift = 0f;
            var p = 0f;
            var r = 0f;
            if (w > 0f && Started[f])
            {
                shift = Math.Clamp(Level[f] - inp.GRoot - inp.Applied - Drop, -inp.MaxDrop * 1.5f, inp.MaxLift) * w;
                p = PitchS[f] * w;
                r = Math.Clamp(SideS[f] * Math.Clamp(inp.Roll, 0f, 1f) * w, -MathF.Tan(MaxRoll), MathF.Tan(MaxRoll));
            }
            if (f == 0) { o.ShiftL = shift; o.PitchL = p; o.SideL = r; o.WeightL = w; }
            else { o.ShiftR = shift; o.PitchR = p; o.SideR = r; o.WeightR = w; }
        }
    }
}
