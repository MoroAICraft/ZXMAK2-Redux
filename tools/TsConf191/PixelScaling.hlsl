sampler2D image : register(s0);
float4 dimensions : register(c0);   // texture edge, inverse edge, source pixels per output pixel
float4 bounds : register(c1);       // centres of the first and last active texels
float4 scale : register(c2);        // subpixel footprint, inverse clamped footprint

float4 origin : register(c3);     // output origin in screen space, source origin in texture space

// A footprint of width <= 1 overlaps two source texels per axis at most.
// The distance to the nearest pixel boundary gives the exact overlap.
// Hardware bilinear interpolation performs the resulting four-way blend.
float4 main(float2 pixel : VPOS) : COLOR0
{
    float2 pos = (pixel - origin.xy) * dimensions.zw + origin.zw;
    float4 colour = 0;
    [unroll] for (int y = 0; y < GRID; y++)
    [unroll] for (int x = 0; x < GRID; x++)
    {
        float2 p = pos + (float2(x, y) + 0.5) * scale.xy;
        float2 edge = floor(p + 0.5);
        float2 q = edge + clamp((p - edge) * scale.zw, -0.5, 0.5);
        colour += tex2D(image, clamp(q, bounds.xy, bounds.zw) * dimensions.y);
    }
    return colour * (1.0 / (GRID * GRID));
}
