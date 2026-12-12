using ComputeSharp;

namespace Talkto.App.Views.Orb;

/// <summary>
/// The glass orb, drawn per pixel on the GPU. An original design: a dark glass ball with a crackling rim, a haze pool at its
/// bottom and drifting specks of light. Everything is a function of the pixel position and a few numbers (time, voice level),
/// so there is no particle state to keep. Inspired by the "Crystalized Ball" on React Bits; none of its code is used.
/// </summary>
[ThreadGroupSize(DefaultThreadGroupSizes.XY)]
[GeneratedComputeShaderDescriptor]
internal readonly partial struct OrbShader(
    float time, float level, float surge, float intro, float swirl, float3 tint, float3 hot, float2 pointer, float pointerPower) : IComputeShader<float4>
{
    private const float R = 0.74f;     // the ball's radius in a -1..1 square

    private static float Hash(float2 p)
    {
        p = Hlsl.Frac(p * new float2(123.34f, 456.21f));
        p += Hlsl.Dot(p, p + 45.32f);
        return Hlsl.Frac(p.X * p.Y);
    }

    /// <summary>Hermite smoothstep (HLSL's, which ComputeSharp does not expose). Edges may be given reversed.</summary>
    private static float Smooth(float a, float b, float x)
    {
        float t = Hlsl.Saturate((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    private static float Bell(float d, float w)
    {
        float x = d / w;
        return Hlsl.Exp(-x * x);
    }

    /// <summary>A rim strand's sideways wobble at angle theta: three harmonics at different speeds.</summary>
    private float Wobble(float theta, float k, float amp)
    {
        float w = 0.5f * Hlsl.Sin(5f * theta + 1.7f * time + k * 2.1f)
                + 0.3f * Hlsl.Sin(11f * theta - 2.9f * time + k * 1.3f)
                + 0.2f * Hlsl.Sin(23f * theta + 5.3f * time + k * 0.7f);
        float jitter = Hash(new float2(Hlsl.Floor(theta * 70f) + k * 31f, Hlsl.Floor(time * 22f))) - 0.5f;
        return amp * (0.014f * w + 0.0045f * jitter);
    }

    public float4 Execute()
    {
        float2 uv = ThreadIds.Normalized.XY;
        float2 p = new float2((uv.X - 0.5f) * 2f, (0.5f - uv.Y) * 2f);        // y up
        float r = Hlsl.Length(p);
        float theta = Hlsl.Atan2(p.Y, p.X);
        float3 col = new float3(20f / 255f, 22f / 255f, 28f / 255f);          // the ink the stage is made of
        float3 deep = tint * 0.35f;

        float amp = (0.35f + 1.25f * level + 0.6f * surge) * intro;           // how hard the rim crackles
        float inside = 1f - Smooth(R - 0.012f, R + 0.004f, r);
        float2 q = p / R;

        if (r < R * 1.02f)
        {
        // glass body: a haze pool at the bottom, a lit edge, a soft highlight at the upper left
        float2 pc = q - new float2(0f, -0.62f);
        float pool = Hlsl.Exp(-Hlsl.Dot(pc, pc) / 0.38f);
        float edge = Smooth(0.55f, 1f, r / R);
        float2 hl = q - new float2(-0.36f, 0.5f);
        float spec = Hlsl.Exp(-(hl.X * hl.X / 0.06f + hl.Y * hl.Y / 0.012f));
        col += (tint * (0.30f * pool + 0.17f * edge * edge) + new float3(1f, 1f, 1f) * 0.05f * spec) * inside * intro;

        // dust: three layers of specks, denser near the bottom, drifting, twinkling, stirred by the voice and the pointer
        float2 pd = p;
        float turn = swirl * 0.9f * Hlsl.Sin(time * 0.9f) * (1f - r / R);      // thinking: the dust winds one way, then back
        pd = new float2(pd.X * Hlsl.Cos(turn) - pd.Y * Hlsl.Sin(turn), pd.X * Hlsl.Sin(turn) + pd.Y * Hlsl.Cos(turn));
        pd += new float2(Hlsl.Sin(p.Y * 3f + time * 0.8f), Hlsl.Cos(p.X * 3f + time * 0.7f)) * (0.012f + 0.05f * level);
        float2 away = pd - pointer;
        pd += Hlsl.Normalize(away + 0.0001f) * Hlsl.Exp(-Hlsl.Dot(away, away) / 0.05f) * pointerPower * 0.05f;
        float3 dust = new float3(0f, 0f, 0f);
        for (int layer = 0; layer < 3; layer++)
        {
            float scale = 16f + layer * 9f;
            float2 g = pd * scale + new float2(0f, -time * (0.35f + 0.2f * layer));
            float2 cellId = Hlsl.Floor(g);
            float2 f = Hlsl.Frac(g);
            for (int j = -1; j <= 1; j++)
            {
                for (int i = -1; i <= 1; i++)
                {
                    float2 cell = cellId + new float2(i, j);
                    float h = Hash(cell + layer * 17.3f);
                    float h2 = Hash(cell.YX + 5.1f + layer * 3.7f);
                    float2 pos = new float2(i + 0.15f + 0.7f * h, j + 0.15f + 0.7f * h2)
                               + 0.18f * new float2(Hlsl.Sin(time * (0.5f + h) + h * 40f), Hlsl.Cos(time * (0.4f + h2) + h2 * 30f));
                    float d = Hlsl.Length(pos - f) / scale;
                    float worldY = (cell.Y + 0.5f + time * (0.35f + 0.2f * layer)) / scale;
                    float density = 0.2f + 0.8f * Smooth(0.55f, -0.85f, worldY);
                    float keep = h2 < density ? 1f : 0f;
                    float size = 0.0034f * (0.6f + h) * (1f + 0.3f * layer);
                    float twinkle = Smooth(-0.7f, -0.2f, Hlsl.Sin(time * (2f + 6f * h) + h2 * 60f));
                    dust += tint * (1f - Smooth(size * 0.4f, size, d)) * keep * twinkle * (0.55f + 0.2f * layer);
                }
            }
        }
        float order = Smooth(-0.2f, 0.4f, intro * 1.6f - (1f - p.Y) * 0.5f);   // reveals from the top down
        col += dust * inside * (1f - Smooth(0.88f, 0.97f, r / R)) * order * (0.6f + 0.6f * level);

        }   // inside the ball

        // rim: a halo, then three crackling strands (hot core, softer sheath)
        float dr = r - R;
        if (Hlsl.Abs(dr) < 0.32f)
        {
        float halo = dr > 0f ? Bell(dr, 0.11f) : Bell(dr, 0.04f);               // wide outside the ball, tight inside
        col += deep * 0.55f * halo * intro * (0.7f + 0.5f * level);
        col += tint * 0.11f * Bell(dr, 0.05f) * intro;
        for (int k = 0; k < 3; k++)
        {
            float d = Hlsl.Abs(dr - Wobble(theta, k, amp));
            float width = 0.0055f * (1f + 0.35f * k);
            col += (hot * Bell(d, width) * 0.9f + tint * Bell(d, width * 3.4f) * 0.34f) * intro * (0.9f - 0.12f * k);
        }

        // flares: slow lobes of light leaning out of the rim
        float flare = Hlsl.Max(0f, (Hlsl.Sin(7f * theta + 0.9f * time) + Hlsl.Sin(13f * theta - 1.4f * time) + Hlsl.Sin(19f * theta + 2.2f * time)) / 3f);
        flare = flare * flare * (0.25f + 1.4f * level + 0.7f * surge) * intro;
        col += tint * 0.55f * flare * Bell(Hlsl.Max(dr, 0f) - 0.02f, 0.04f + 0.05f * flare) * (dr > -0.01f ? 1f : 0f);

        // sparks: short bright arcs that appear on the rim, more often when you speak
        for (int s = 0; s < 3; s++)
        {
            float ph = time * 0.9f + s * 0.37f;
            float id = Hlsl.Floor(ph);
            float life = ph - id;
            float gate = Hash(new float2(id, s + 9.1f)) < 0.3f + 0.6f * level + 0.3f * surge ? 1f : 0f;
            float a0 = Hash(new float2(id, s + 1.7f)) * 6.2831853f - 3.1415927f;
            float halfWidth = 0.18f + 0.3f * Hash(new float2(id + 7f, s + 3.3f));
            float delta = Hlsl.Atan2(Hlsl.Sin(theta - a0), Hlsl.Cos(theta - a0));
            float u = delta / halfWidth;
            float taper = Hlsl.Sqrt(Hlsl.Max(1f - u * u, 0f));
            float dist = Hlsl.Abs(dr + 0.035f * taper);
            float fade = Hlsl.Pow(1f - life, 1.6f) * Smooth(0f, 0.08f, life);
            col += hot * (Bell(dist, 0.0045f) + 0.35f * Bell(dist, 0.014f)) * taper * fade * gate * 1.3f * intro;
        }

        }   // near the rim

        // gentle tone mapping so overlapping glows do not clip to flat white
        col = col / (1f + 0.45f * Hlsl.Max(col - 0.7f, 0f));
        return new float4(Hlsl.Saturate(col), 1f);
    }
}
