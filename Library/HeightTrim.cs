namespace Kinesis;

// Centimetres relative to the authored rest height for the chosen kit.
// Quantise once at the preference boundary. Negative values lower the pose.
internal static class HeightTrim
{
    internal const float LimitCm=10;
    internal static float Clamp(float cm)=>float.IsFinite(cm)
        ? MathF.Round(Math.Clamp(cm,-LimitCm,LimitCm)*10)/10 : 0;
}
