// The D3D11 to WPF surface sharing follows Vortice.Wpf (https://github.com/amerkoleci/Vortice.Windows), MIT.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using D9 = Vortice.Direct3D9;
using Format = Vortice.DXGI.Format;

namespace PegasuStudio;

/// <summary>The one shader that draws the car and the brush preview.</summary>
public sealed partial class Renderer
{
    private const string Shader = @"
cbuffer C : register(b0)
{
    row_major float4x4 ViewProj;
    float4 Eye;
    float4 Flags;   // useDetail, tiling, shade, clip mode
    float4 Extra;   // alpha, highlight, bare, preview
    float4 Center;  // w: depth
    float4 Normal;  // w: shape
    float4 Right;   // w: half width
    float4 Up;      // w: half height
    float4 Color;
    float4 Tint;    // rgb and mode
    float4 View;    // x: show colours without the lighting
};
Texture2D Diffuse : register(t0);
Texture2D Detail : register(t1);
Texture2D Cut : register(t2);
Texture2D Sticker : register(t3);
SamplerState Smooth : register(s0);
SamplerState Edge : register(s1);

struct VIn { float3 p : POSITION; float3 n : NORMAL; float2 t : TEXCOORD; };
struct V { float4 s : SV_Position; float3 w : WPOS; float3 n : NORMAL; float2 t : TEXCOORD; };

V VS(VIn i)
{
    V o;
    o.s = mul(float4(i.p, 1), ViewProj);
    o.w = i.p; o.n = i.n; o.t = i.t;
    return o;
}

float Shape(float x, float y, float hw, float hh, int kind)
{
    if (kind == 1 || kind == 3) return max(abs(x) - hw, abs(y) - hh);
    if (kind == 2) return max((2 * hh * abs(x) + hw * y - hw * hh) / sqrt(4 * hh * hh + hw * hw), -y - hh);
    return (sqrt(x * x / (hw * hw) + y * y / (hh * hh)) - 1) * min(hw, hh);
}

float4 PS(V i) : SV_Target
{
    float4 c = float4(0.63, 0.65, 0.68, 1);
    if (Extra.z < 0.5)
    {
        c = Diffuse.Sample(Smooth, i.t);
        if (Flags.w > 1.5) c.a = Cut.Sample(Smooth, i.t).a;
        if (Flags.w > 0.5) { clip(c.a - 0.5); c.a = 1; }
        if (Flags.x > 0.5) { c.rgb *= lerp(Detail.Sample(Smooth, i.t * Flags.y).rgb, 1, c.a); c.a = 1; }
        c.rgb *= Flags.z;
    }
    float3 n = normalize(i.n);
    if (dot(n, Eye.xyz - i.w) < 0) n = -n;
    float light = 0.44 + 0.63 * saturate(dot(n, normalize(float3(1, 2, 1)))) + 0.31 * saturate(dot(n, normalize(float3(-1, 0.5, -1))));
    light = lerp(light, 1, View.x);
    c.rgb *= light;
    c.rgb += float3(0.05, 0.22, 0.45) * Extra.y;
    float3 d = i.w - Center.xyz;
    float u = dot(d, Right.xyz) / max(Right.w, 1e-5) * 0.5 + 0.5;
    if (Color.r > 0.5 && Normal.w > 2.5) u = 1 - u;
    float4 sticker = Sticker.Sample(Edge, float2(u, 0.5 - dot(d, Up.xyz) / max(Up.w, 1e-5) * 0.5));
    if (Tint.w > 1.5) sticker.rgb = Tint.rgb;
    else if (Tint.w > 0.5) sticker.rgb *= Tint.rgb;
    // The preview gets the same material darkening as the painted result.
    if (Extra.z < 0.5) sticker.rgb *= Flags.z;
    // Computed for every pixel: derivatives taken inside a branch are garbage at its borders.
    float s = Shape(dot(d, Right.xyz), dot(d, Up.xyz), Right.w, Up.w, (int)Normal.w);
    if (Eye.w > 0 && Normal.w < 2.5) s = max(s, -(s + Eye.w));
    float px = clamp(fwidth(s), 1e-6, max(0.08 * min(Right.w, Up.w), 2e-6));
    if (Extra.w > 0.5)
    {
        if (abs(dot(d, Normal.xyz)) < Center.w && dot(normalize(i.n), Normal.xyz) > 0.15)
        {
            if (s < 0 && Extra.w < 1.5)
            {
                if (Normal.w > 2.5) c.rgb = lerp(c.rgb, sticker.rgb * light, sticker.a * Color.a);
                else c.rgb = lerp(c.rgb, Color.rgb, 0.45);
            }
            if (Extra.w < 1.1 || Extra.w > 1.5)
            {
                c.rgb = lerp(c.rgb, float3(1, 1, 1), saturate(1.0 - abs(s) / px) * 0.85);
                c.rgb = lerp(c.rgb, float3(0, 0, 0), saturate(1.0 - abs(s - 1.5 * px) / px) * 0.5);
                if (abs(s) < 3 * px) c.a = 1;
            }
        }
    }
    return float4(c.rgb, c.a * Extra.x);
}";
}
