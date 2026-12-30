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

public readonly record struct Chunk(Vector3 Min, Vector3 Max, int Start, int End);

public sealed class GpuMesh
{
    public Chunk[] Chunks = Array.Empty<Chunk>(); // runs of triangles, to skip far ones quickly
    public required Kn5Mesh Mesh;
    public Kn5Material? Material;
    public required ID3D11Buffer Vertices, Indices;
    public Vector3 Min, Max;
    public int Kind;           // 0 solid, 1 cutout, 2 glass
    public bool Tiled;         // texture repeats over the part
    public string? Diffuse;
}

/// <summary>What the screen should show on top of the plain model.</summary>
public struct BrushPreview
{
    public bool Active;
    public Stamp Stamp;
    public Vector3 Color;
    public Picture? Picture;
    public float Opacity;
    public bool Flip;
    public int Tint;
    public bool Outline; // only the border, to mark the selected object
    public bool NoEdge;  // the screen draws a flat frame instead of a border that follows the surface
}

/// <summary>Direct3D 11 renderer that draws into a WPF image, only when asked to.</summary>
public sealed class Renderer : IDisposable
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

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public Matrix4x4 ViewProj;
        public Vector4 Eye, Flags, Extra, Center, Normal, Right, Up, Color, Tint, View;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Vertex
    {
        public Vector3 Position, Normal;
        public Vector2 Uv;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly D9.IDirect3D9Ex _d3d9;
    private readonly D9.IDirect3DDevice9Ex _device9;
    private readonly ID3D11VertexShader _vertexShader;
    private readonly ID3D11PixelShader _pixelShader;
    private readonly ID3D11InputLayout _layout;
    private readonly ID3D11Buffer _constants;
    private readonly ID3D11SamplerState _sampler, _edge;
    private readonly Dictionary<Picture, ID3D11ShaderResourceView> _pictures = new();
    private readonly ID3D11RasterizerState _raster;
    private readonly ID3D11BlendState _solid, _blend;
    private readonly ID3D11DepthStencilState _depthWrite, _depthRead;

    private ID3D11Texture2D? _colorMs, _depth, _shared;
    private ID3D11RenderTargetView? _colorView;
    private ID3D11DepthStencilView? _depthView;
    private D9.IDirect3DTexture9? _texture9;
    private int _width, _height;

    public readonly D3DImage Image = new();
    public bool TrueColours;
    public readonly List<GpuMesh> Meshes = new();
    private readonly Dictionary<string, ID3D11ShaderResourceView?> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ID3D11Texture2D Texture, ID3D11ShaderResourceView View)> _painted = new(StringComparer.OrdinalIgnoreCase);
    private Kn5Model? _model;
    private string? _skinFolder;

    public Renderer()
    {
        var levels = new[] { FeatureLevel.Level_11_0 };
        if (D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels,
                out ID3D11Device? device, out ID3D11DeviceContext? context).Failure)
            // No usable video card: draw with the processor.
            D3D11.D3D11CreateDevice(null, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out device, out context).CheckError();
        _device = device!;
        _context = context!;

        _d3d9 = D9.D3D9.Direct3DCreate9Ex();
        var present = new D9.PresentParameters
        {
            Windowed = true,
            SwapEffect = D9.SwapEffect.Discard,
            DeviceWindowHandle = GetDesktopWindow(),
            PresentationInterval = D9.PresentInterval.Default
        };
        _device9 = _d3d9.CreateDeviceEx(0, D9.DeviceType.Hardware, IntPtr.Zero,
            D9.CreateFlags.HardwareVertexProcessing | D9.CreateFlags.Multithreaded | D9.CreateFlags.FpuPreserve, present);

        var vs = Compiler.Compile(Shader, "VS", "car.hlsl", "vs_5_0").ToArray();
        var ps = Compiler.Compile(Shader, "PS", "car.hlsl", "ps_5_0").ToArray();
        _vertexShader = _device.CreateVertexShader(vs);
        _pixelShader = _device.CreatePixelShader(ps);
        _layout = _device.CreateInputLayout(new[]
        {
            new InputElementDescription("POSITION", 0, Format.R32G32B32_Float, 0, 0),
            new InputElementDescription("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
            new InputElementDescription("TEXCOORD", 0, Format.R32G32_Float, 24, 0)
        }, vs);
        _constants = _device.CreateBuffer(new BufferDescription((uint)Marshal.SizeOf<Constants>(), BindFlags.ConstantBuffer));
        _sampler = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.Anisotropic,
            AddressU = TextureAddressMode.Wrap,
            AddressV = TextureAddressMode.Wrap,
            AddressW = TextureAddressMode.Wrap,
            MaxAnisotropy = 16,
            MipLODBias = -0.25f, // a touch sharper at a distance
            ComparisonFunc = ComparisonFunction.Never,
            MaxLOD = float.MaxValue
        });
        _edge = _device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            ComparisonFunc = ComparisonFunction.Never,
            MaxLOD = float.MaxValue
        });
        _raster = _device.CreateRasterizerState(RasterizerDescription.CullNone);
        _solid = _device.CreateBlendState(BlendDescription.Opaque);
        _blend = _device.CreateBlendState(BlendDescription.NonPremultiplied);
        _depthWrite = _device.CreateDepthStencilState(DepthStencilDescription.Default);
        _depthRead = _device.CreateDepthStencilState(DepthStencilDescription.DepthRead);
    }

    // ---------- scene ----------

    public void SetModel(Kn5Model model)
    {
        _model = model;
        foreach (var mesh in model.Meshes)
        {
            if (mesh.Indices.Length < 3 || mesh.Positions.Length == 0) continue;
            var material = mesh.MaterialId >= 0 && mesh.MaterialId < model.Materials.Count ? model.Materials[mesh.MaterialId] : null;
            var vertices = new Vertex[mesh.Positions.Length];
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            Vector2 low = new(float.MaxValue), high = new(float.MinValue);
            for (var i = 0; i < vertices.Length; i++)
            {
                vertices[i] = new Vertex { Position = mesh.Positions[i], Normal = mesh.Normals[i], Uv = mesh.Uvs[i] };
                min = Vector3.Min(min, mesh.Positions[i]);
                max = Vector3.Max(max, mesh.Positions[i]);
                low = Vector2.Min(low, mesh.Uvs[i]);
                high = Vector2.Max(high, mesh.Uvs[i]);
            }
            var normalAlpha = material != null && (material.Shader.StartsWith("ksPerPixelMultiMap_AT") || material.Shader == "ksPerPixelAT_NM");
            Meshes.Add(new GpuMesh
            {
                Mesh = mesh,
                Chunks = Split(mesh),
                Material = material,
                Vertices = _device.CreateBuffer<Vertex>(vertices, BindFlags.VertexBuffer),
                Indices = _device.CreateBuffer<ushort>(mesh.Indices, BindFlags.IndexBuffer),
                Min = min,
                Max = max,
                Kind = material == null ? 0 : normalAlpha || material.AlphaTested || material.BlendMode == 2 ? 1 : material.BlendMode == 1 ? 2 : 0,
                Tiled = high.X - low.X > 1.6f || high.Y - low.Y > 1.6f,
                Diffuse = material?.Textures.GetValueOrDefault("txDiffuse")
            });
        }
    }

    private static Chunk[] Split(Kn5Mesh mesh)
    {
        const int run = 32 * 3;
        var total = mesh.Indices.Length / 3 * 3;
        var chunks = new List<Chunk>();
        for (var start = 0; start < total; start += run)
        {
            var end = Math.Min(start + run, total);
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            for (var i = start; i < end; i++)
            {
                min = Vector3.Min(min, mesh.Positions[mesh.Indices[i]]);
                max = Vector3.Max(max, mesh.Positions[mesh.Indices[i]]);
            }
            chunks.Add(new Chunk(min, max, start, end));
        }
        return chunks.ToArray();
    }

    public void SetSkin(string? folder)
    {
        _skinFolder = folder;
        foreach (var view in _textures.Values) view?.Dispose();
        _textures.Clear();
        foreach (var (texture, view) in _painted.Values) { view.Dispose(); texture.Dispose(); }
        _painted.Clear();
    }

    /// <summary>Uploads the pixels of a painted texture that changed since the last frame.</summary>
    public void Update(PaintDocument document)
    {
        if (!_painted.TryGetValue(document.TextureName, out var entry))
        {
            var texture = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)document.Width,
                Height = (uint)document.Height,
                MipLevels = 0,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                MiscFlags = ResourceOptionFlags.GenerateMips
            });
            entry = (texture, _device.CreateShaderResourceView(texture));
            _painted[document.TextureName] = entry;
            document.Invalidate();
        }
        var areas = document.TakePending();
        if (areas.Count == 0) return;
        var pin = GCHandle.Alloc(document.Composed, GCHandleType.Pinned);
        try
        {
            foreach (var area in areas)
                _context.UpdateSubresource(entry.Texture, 0,
                    new Vortice.Mathematics.Box(area.X, area.Y, 0, area.X + area.Width, area.Y + area.Height, 1),
                    pin.AddrOfPinnedObject() + (area.Y * document.Width + area.X) * 4, (uint)(document.Width * 4), 0u);
        }
        finally { pin.Free(); }
        _context.GenerateMips(entry.View);
    }

    private ID3D11ShaderResourceView? Texture(string? name)
    {
        if (name == null) return null;
        if (_painted.TryGetValue(name, out var painted)) return painted.View;
        if (_textures.TryGetValue(name, out var cached)) return cached;
        var file = _skinFolder == null ? null : Path.Combine(_skinFolder, Path.GetFileName(name));
        var data = file != null && File.Exists(file) ? File.ReadAllBytes(file) : _model!.Textures.GetValueOrDefault(name);
        ID3D11ShaderResourceView? view = null;
        if (data != null) view = Compressed(data) ?? (Pixels.Decode(data) is { } image ? Plain(image) : null);
        return _textures[name] = view;
    }

    private ID3D11ShaderResourceView Plain(Pixels image)
    {
        var texture = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)image.Width,
            Height = (uint)image.Height,
            MipLevels = 0,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            MiscFlags = ResourceOptionFlags.GenerateMips
        });
        var view = _device.CreateShaderResourceView(texture);
        var pin = GCHandle.Alloc(image.Data, GCHandleType.Pinned);
        try { _context.UpdateSubresource(texture, 0, null, pin.AddrOfPinnedObject(), (uint)(image.Width * 4), 0u); }
        finally { pin.Free(); }
        _context.GenerateMips(view);
        texture.Dispose(); // the view keeps it alive
        return view;
    }

    // Block-compressed DDS goes to the video card as it is: far less memory, and BC7 works.
    private ID3D11ShaderResourceView? Compressed(byte[] f)
    {
        if (f.Length <= 148 || f[0] != 'D' || f[1] != 'D' || f[2] != 'S') return null;
        int height = BitConverter.ToInt32(f, 12), width = BitConverter.ToInt32(f, 16), mips = Math.Max(1, BitConverter.ToInt32(f, 28));
        if (width < 4 || height < 4 || width % 4 != 0 || height % 4 != 0 || width > 16384 || height > 16384) return null;
        var offset = 128;
        var format = System.Text.Encoding.ASCII.GetString(f, 84, 4) switch
        {
            "DXT1" => Format.BC1_UNorm,
            "DXT3" => Format.BC2_UNorm,
            "DXT5" => Format.BC3_UNorm,
            "ATI2" => Format.BC5_UNorm,
            _ => Format.Unknown
        };
        if (System.Text.Encoding.ASCII.GetString(f, 84, 4) == "DX10")
        {
            offset = 148;
            format = BitConverter.ToInt32(f, 128) switch
            {
                71 or 72 => Format.BC1_UNorm,
                74 or 75 => Format.BC2_UNorm,
                77 or 78 => Format.BC3_UNorm,
                83 => Format.BC5_UNorm,
                98 or 99 => Format.BC7_UNorm,
                _ => Format.Unknown
            };
        }
        if (format == Format.Unknown) return null;
        var block = format == Format.BC1_UNorm ? 8 : 16;

        var pin = GCHandle.Alloc(f, GCHandleType.Pinned);
        try
        {
            var levels = new List<SubresourceData>();
            int w = width, h = height;
            for (var i = 0; i < mips; i++)
            {
                int row = Math.Max(1, (w + 3) / 4) * block, size = row * Math.Max(1, (h + 3) / 4);
                if (offset + size > f.Length) break;
                levels.Add(new SubresourceData(pin.AddrOfPinnedObject() + offset, (uint)row, (uint)size));
                offset += size;
                w = Math.Max(1, w / 2);
                h = Math.Max(1, h / 2);
            }
            if (levels.Count == 0) return null;
            using var texture = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = (uint)levels.Count,
                ArraySize = 1,
                Format = format,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Immutable,
                BindFlags = BindFlags.ShaderResource
            }, levels.ToArray());
            return _device.CreateShaderResourceView(texture);
        }
        finally { pin.Free(); }
    }

    // ---------- target ----------

    public void Resize(int width, int height)
    {
        width = Math.Clamp(width, 16, 8192);
        height = Math.Clamp(height, 16, 8192);
        if (width == _width && height == _height) return;
        (_width, _height) = (width, height);
        ReleaseTargets();

        var description = new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(4, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget
        };
        _colorMs = _device.CreateTexture2D(description);
        _colorView = _device.CreateRenderTargetView(_colorMs);
        description.Format = Format.D24_UNorm_S8_UInt;
        description.BindFlags = BindFlags.DepthStencil;
        _depth = _device.CreateTexture2D(description);
        _depthView = _device.CreateDepthStencilView(_depth);
        description.Format = Format.B8G8R8A8_UNorm;
        description.SampleDescription = new SampleDescription(1, 0);
        description.BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource;
        description.MiscFlags = ResourceOptionFlags.Shared;
        _shared = _device.CreateTexture2D(description);

        using var resource = _shared.QueryInterface<IDXGIResource>();
        var handle = resource.SharedHandle;
        _texture9 = _device9.CreateTexture((uint)width, (uint)height, 1, D9.Usage.RenderTarget, D9.Format.A8R8G8B8, D9.Pool.Default, ref handle);
        Attach();
    }

    /// <summary>Connects the shared surface to the WPF image (again, after a display reset).</summary>
    public void Attach()
    {
        if (_texture9 == null || !Image.IsFrontBufferAvailable) return;
        using var surface = _texture9.GetSurfaceLevel(0);
        Image.Lock();
        Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface.NativePointer);
        Image.Unlock();
    }

    /// <param name="ghost">Fades every part that was not chosen.</param>
    /// <param name="highlight">Lights up the chosen parts, only while choosing.</param>
    public void Render(Matrix4x4 viewProjection, Vector3 eye, bool bare, IReadOnlySet<GpuMesh> chosen, bool ghost,
        bool highlight, in BrushPreview preview, Func<GpuMesh, bool> isTarget)
    {
        if (_colorView == null || _depthView == null || !Image.IsFrontBufferAvailable) return;
        Image.Lock();
        try
        {
            _context.OMSetRenderTargets(_colorView, _depthView);
            _context.RSSetViewport(0, 0, _width, _height);
            _context.ClearRenderTargetView(_colorView, new Vortice.Mathematics.Color4(0.102f, 0.129f, 0.173f, 1f));
            _context.ClearDepthStencilView(_depthView, DepthStencilClearFlags.Depth, 1f, 0);
            _context.IASetInputLayout(_layout);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.VSSetShader(_vertexShader);
            _context.PSSetShader(_pixelShader);
            _context.VSSetConstantBuffer(0, _constants);
            _context.PSSetConstantBuffer(0, _constants);
            _context.PSSetSampler(0, _sampler);
            _context.PSSetSampler(1, _edge);
            _context.RSSetState(_raster);

            _context.OMSetBlendState(_solid);
            _context.OMSetDepthStencilState(_depthWrite);
            foreach (var mesh in Meshes)
                if (mesh.Kind < 2 && (!ghost || chosen.Contains(mesh)))
                    Draw(mesh, viewProjection, eye, bare, highlight && chosen.Contains(mesh), preview, isTarget, 1);

            _context.OMSetBlendState(_blend);
            if (ghost)
                foreach (var mesh in Meshes)
                    if (mesh.Kind == 2 && chosen.Contains(mesh))
                        Draw(mesh, viewProjection, eye, bare, false, preview, isTarget, 1);
            _context.OMSetDepthStencilState(_depthRead);
            var see = Meshes.Where(m => ghost ? !chosen.Contains(m) : m.Kind == 2)
                .OrderByDescending(m => Vector3.DistanceSquared((m.Min + m.Max) / 2, eye));
            foreach (var mesh in see)
                Draw(mesh, viewProjection, eye, bare, highlight && chosen.Contains(mesh), preview, isTarget, ghost ? 0.06f : 1);

            _context.ResolveSubresource(_shared!, 0, _colorMs!, 0, Format.B8G8R8A8_UNorm);
            _context.Flush();
            Image.AddDirtyRect(new Int32Rect(0, 0, Image.PixelWidth, Image.PixelHeight));
        }
        finally { Image.Unlock(); }
    }

    /// <summary>Frees the texture of a picture that will not be shown again.</summary>
    public void Forget(Picture picture)
    {
        if (_pictures.Remove(picture, out var view)) view.Dispose();
    }

    private void Draw(GpuMesh mesh, Matrix4x4 viewProjection, Vector3 eye, bool bare, bool lit,
        in BrushPreview preview, Func<GpuMesh, bool> isTarget, float alpha)
    {
        var m = mesh.Material;
        var diffuse = bare ? null : Texture(mesh.Diffuse);
        var useDetail = m != null && mesh.Kind != 2 && m.Props.GetValueOrDefault("useDetail") > 0.5f;
        var detail = useDetail && !bare ? Texture(m!.Textures.GetValueOrDefault("txDetail")) : null;
        var clipMode = 0;
        ID3D11ShaderResourceView? cut = null;
        if (mesh.Kind == 1)
        {
            clipMode = 1;
            if (m!.Shader.StartsWith("ksPerPixelMultiMap_AT") || m.Shader == "ksPerPixelAT_NM")
            {
                cut = Texture(m.Textures.GetValueOrDefault("txNormal"));
                if (cut != null) clipMode = 2;
            }
        }
        var shade = 1f;
        if (m != null && m.Props.TryGetValue("ksAmbient", out var ambient) && m.Props.TryGetValue("ksDiffuse", out var light))
            shade = Math.Clamp((ambient + light) / 0.4f, 0.04f, 1f);

        var s = preview.Stamp;
        var show = preview.Active && isTarget(mesh);
        var constants = new Constants
        {
            ViewProj = viewProjection,
            Eye = new Vector4(eye, s.Line),
            Flags = new Vector4(detail != null ? 1 : 0, m?.Props.GetValueOrDefault("detailUVMultiplier", 1) ?? 1, shade, clipMode),
            Extra = new Vector4(alpha, lit ? 0.55f : 0, diffuse == null ? 1 : 0, !show ? 0 : preview.Outline ? 2 : preview.NoEdge ? 1.25f : 1),
            Center = new Vector4(s.Center, s.Depth),
            Normal = new Vector4(s.Normal, s.Shape is Tool.Rectangle or Tool.Square ? 1 : s.Shape == Tool.Triangle ? 2 : s.Shape == Tool.Image ? 3 : 0),
            Right = new Vector4(s.Right, s.HalfWidth),
            Up = new Vector4(s.Up, s.HalfHeight),
            Color = s.Shape == Tool.Image ? new Vector4(preview.Flip ? 1 : 0, 0, 0, preview.Opacity) : new Vector4(preview.Color, 1),
            Tint = new Vector4(preview.Color, preview.Tint),
            View = new Vector4(TrueColours ? 1 : 0, 0, 0, 0)
        };
        ID3D11ShaderResourceView? sticker = null;
        if (show && preview.Picture is { } picture && !_pictures.TryGetValue(picture, out sticker))
            _pictures[picture] = sticker = Plain(picture.Levels[0]);
        _context.UpdateSubresource(in constants, _constants);
        _context.PSSetShaderResource(0, diffuse!);
        _context.PSSetShaderResource(1, detail!);
        _context.PSSetShaderResource(2, cut!);
        _context.PSSetShaderResource(3, sticker!);
        _context.IASetVertexBuffer(0, mesh.Vertices, (uint)Marshal.SizeOf<Vertex>());
        _context.IASetIndexBuffer(mesh.Indices, Format.R16_UInt, 0);
        _context.DrawIndexed((uint)mesh.Mesh.Indices.Length, 0, 0);
    }

    private void ReleaseTargets()
    {
        if (_texture9 != null && Image.IsFrontBufferAvailable)
        {
            Image.Lock();
            Image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
            Image.Unlock();
        }
        _texture9?.Dispose();
        _colorView?.Dispose();
        _depthView?.Dispose();
        _colorMs?.Dispose();
        _depth?.Dispose();
        _shared?.Dispose();
        _texture9 = null;
        _colorView = null;
        _depthView = null;
    }

    public void Dispose()
    {
        ReleaseTargets();
        SetSkin(null);
        foreach (var view in _pictures.Values) view.Dispose();
        _pictures.Clear();
        foreach (var mesh in Meshes) { mesh.Vertices.Dispose(); mesh.Indices.Dispose(); }
        Meshes.Clear();
        _context.ClearState();
        _context.Flush();
        _context.Dispose();
        _device.Dispose();
        _device9.Dispose();
        _d3d9.Dispose();
    }
}
