// KN5 layout follows AcTools (https://github.com/gro-ove/actools), MS-PL.
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;

namespace PegasuStudio;

public sealed class Kn5Material
{
    public string Name = "", Shader = "";
    public byte BlendMode;
    public bool AlphaTested;
    public Dictionary<string, float> Props = new();
    public Dictionary<string, string> Textures = new();
}

public sealed class Kn5Mesh
{
    public Vector3[] Positions = Array.Empty<Vector3>();
    public Vector3[] Normals = Array.Empty<Vector3>();
    public Vector2[] Uvs = Array.Empty<Vector2>();
    public ushort[] Indices = Array.Empty<ushort>();
    public int MaterialId;
    public string Name = "";
}

public sealed class Kn5Model
{
    public Dictionary<string, byte[]> Textures = new(StringComparer.OrdinalIgnoreCase);
    public List<Kn5Material> Materials = new();
    public List<Kn5Mesh> Meshes = new();

    public static Kn5Model Load(string path)
    {
        using var r = new BinaryReader(File.OpenRead(path));
        if (Encoding.ASCII.GetString(r.ReadBytes(6)) != "sc6969")
            throw new InvalidDataException("Arquivo KN5 não reconhecido (pode estar protegido).");
        var version = r.ReadInt32();
        if (version > 5) r.ReadInt32();

        var model = new Kn5Model();
        for (int i = 0, n = Count(r); i < n; i++)
        {
            r.ReadInt32(); // active
            var name = Str(r);
            var data = r.ReadBytes(Count(r));
            if (data.Length > 0) model.Textures[name] = data;
        }

        for (int i = 0, n = Count(r); i < n; i++)
        {
            var m = new Kn5Material { Name = Str(r), Shader = Str(r), BlendMode = r.ReadByte(), AlphaTested = r.ReadBoolean() };
            if (version > 4) r.ReadInt32(); // depth mode
            for (int p = 0, c = Count(r); p < c; p++)
            {
                var prop = Str(r);
                m.Props[prop] = r.ReadSingle();
                r.ReadBytes(36);
            }
            for (int t = 0, c = Count(r); t < c; t++)
            {
                var slot = Str(r);
                r.ReadInt32();
                m.Textures[slot] = Str(r);
            }
            model.Materials.Add(m);
        }

        model.ReadNode(r, Matrix4x4.Identity, true);
        return model;
    }

    /// <summary>True when the geometry is noise, typical of an encrypted model.</summary>
    public bool LooksProtected()
    {
        long total = 0, coherent = 0;
        foreach (var m in Meshes)
            for (var i = 0; i + 2 < m.Indices.Length; i += 3)
            {
                int a = m.Indices[i], b = m.Indices[i + 1], c = m.Indices[i + 2];
                if (a >= m.Positions.Length || b >= m.Positions.Length || c >= m.Positions.Length) continue;
                var face = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]);
                var normal = m.Normals[a] + m.Normals[b] + m.Normals[c];
                var length = face.Length() * normal.Length();
                if (!(length > 1e-12f)) continue;
                total++;
                if (Math.Abs(Vector3.Dot(face, normal)) / length > 0.7f) coherent++;
            }
        return total > 500 && coherent < total * 0.6;
    }

    private static int Count(BinaryReader r)
    {
        var v = r.ReadInt32();
        if (v < 0 || v > r.BaseStream.Length)
            throw new InvalidDataException("KN5 danificado ou protegido.");
        return v;
    }

    private static string Str(BinaryReader r) => Encoding.UTF8.GetString(r.ReadBytes(Count(r)));
    private static Vector3 V3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

    private void ReadNode(BinaryReader r, Matrix4x4 parent, bool visible)
    {
        var type = r.ReadInt32();
        var name = Str(r);
        var children = Count(r);
        visible &= r.ReadBoolean() && !Hidden(name);
        var world = parent;

        if (type == 1)
        {
            var f = new float[16];
            for (var i = 0; i < 16; i++) f[i] = r.ReadSingle();
            var local = new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7],
                f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
            world = local * parent;
        }
        else if (type == 2 || type == 3)
        {
            r.ReadBoolean(); // cast shadows
            var meshVisible = r.ReadBoolean();
            r.ReadBoolean(); // transparent
            if (type == 3)
                for (int i = 0, b = Count(r); i < b; i++) { Str(r); r.ReadBytes(64); }

            var count = Count(r);
            var mesh = new Kn5Mesh { Name = name, Positions = new Vector3[count], Normals = new Vector3[count], Uvs = new Vector2[count] };
            for (var i = 0; i < count; i++)
            {
                mesh.Positions[i] = Vector3.Transform(V3(r), world);
                mesh.Normals[i] = Vector3.TransformNormal(V3(r), world);
                mesh.Uvs[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                r.ReadBytes(type == 3 ? 44 : 12); // tangent (+ weights)
            }
            mesh.Indices = new ushort[Count(r)];
            for (var i = 0; i < mesh.Indices.Length; i++) mesh.Indices[i] = r.ReadUInt16();
            mesh.MaterialId = r.ReadInt32();
            r.ReadInt32(); // layer
            var lodIn = r.ReadSingle();
            r.ReadSingle(); // lod out
            var distantOnly = lodIn >= 1; // a simpler copy shown only from far away

            var renderable = true;
            if (type == 2)
            {
                r.ReadBytes(16); // bounding sphere
                renderable = r.ReadBoolean();
            }
            if (visible && meshVisible && renderable && !distantOnly) Meshes.Add(mesh);
        }
        else throw new InvalidDataException("Tipo de nó desconhecido no KN5.");

        for (var i = 0; i < children; i++) ReadNode(r, world, visible);
    }

    private static bool Hidden(string n) =>
        n is "COCKPIT_LR" or "STEER_LR" || n.StartsWith("DAMAGE_GLASS") || n.Contains("BLUR");
}
