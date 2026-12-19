using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AeroLab.Core.Geometry;

/// <summary>
/// Система осей файлу 3D-моделі. Внутрішні осі AeroLab: X — потік (ніс моделі на min X), Y — вгору, Z — розмах.
/// Усі перетворення — повороти (без дзеркалення), тож орієнтація трикутників зберігається.
/// </summary>
public enum MeshAxes
{
    /// <summary>Як у файлі: X — потік, Y — вгору, Z — розмах.</summary>
    AsIs,
    /// <summary>Z — вгору, перед моделі дивиться в −Y (Blender, .blend, STL/PLY з Blender, більшість CAD): (x, y, z) → (y, z, x).</summary>
    ZUp,
    /// <summary>Y — вгору, перед дивиться в +Z (glTF за специфікацією, OBJ з Blender з типовими осями): (x, y, z) → (−z, y, x).</summary>
    YUp,
}

/// <summary>Результат імпорту: сітка в координатах файлу (одна частина на об'єкт) і рекомендовані осі.</summary>
public sealed class MeshImport
{
    public required Mesh3D Mesh { get; init; }
    public required string Format { get; init; }
    /// <summary>Рекомендована система осей (за форматом і програмою, що створила файл).</summary>
    public MeshAxes Axes { get; init; }
    /// <summary>Програма, що створила файл (з заголовка), або null.</summary>
    public string? Generator { get; init; }
    /// <summary>Імена частин (об'єктів) у порядку <see cref="Mesh3D.Parts"/>.</summary>
    public IReadOnlyList<string> PartNames { get; init; } = Array.Empty<string>();
    public bool FromBlender => Generator?.Contains("Blender", StringComparison.OrdinalIgnoreCase) == true;
}

/// <summary>
/// Імпорт сіток: STL (двійковий і ASCII), Wavefront OBJ, PLY (ASCII і двійковий), glTF 2.0 (.gltf/.glb)
/// і .blend (через Blender у фоновому режимі, див. <see cref="BlenderBridge"/>).
/// Кожен об'єкт файлу стає окремою частиною сітки — вокселізатор об'єднує частини, тож вони можуть перетинатися.
/// </summary>
public static class MeshImporter
{
    public const string DialogFilter =
        "3D-моделі (*.blend;*.glb;*.gltf;*.obj;*.stl;*.ply)|*.blend;*.glb;*.gltf;*.obj;*.stl;*.ply|" +
        "Blender (*.blend)|*.blend|glTF 2.0 (*.glb;*.gltf)|*.glb;*.gltf|Wavefront OBJ (*.obj)|*.obj|" +
        "STL (*.stl)|*.stl|PLY (*.ply)|*.ply|Усі файли|*.*";

    /// <summary>Сітка в координатах файлу (без перетворення осей).</summary>
    public static Mesh3D Load(string path) => Import(path).Mesh;

    /// <param name="blenderExe">Шлях до Blender для .blend (null — пошук автоматично).</param>
    public static MeshImport Import(string path, string? blenderExe = null, CancellationToken ct = default)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        string name = Path.GetFileNameWithoutExtension(path);
        var result = ext switch
        {
            ".stl" => LoadStl(path, name),
            ".obj" => LoadObj(path, name),
            ".ply" => LoadPly(path, name),
            ".glb" or ".gltf" => LoadGltf(path, name),
            ".blend" => BlenderBridge.ImportBlend(path, blenderExe, ct),
            _ => throw new NotSupportedException(
                $"Формат {ext} не підтримується. Підходять .blend, .glb/.gltf, .obj, .stl, .ply " +
                "(з Blender: File → Export → glTF 2.0, Wavefront OBJ, STL або PLY)."),
        };
        if (result.Mesh.TriangleCount == 0) throw new InvalidDataException("Модель не містить трикутників.");
        var (min, max) = result.Mesh.Bounds();
        if (!double.IsFinite(min.X + min.Y + min.Z + max.X + max.Y + max.Z))
            throw new InvalidDataException("Модель містить некоректні координати (NaN або нескінченність).");
        return result;
    }

    /// <summary>Перетворення з осей файлу в осі AeroLab (X — потік, Y — вгору, Z — розмах).</summary>
    public static Mesh3D ApplyAxes(Mesh3D mesh, MeshAxes axes) => axes switch
    {
        MeshAxes.ZUp => mesh.WithVertices(mesh.Vertices.Select(v => new Vec3(v.Y, v.Z, v.X))),
        MeshAxes.YUp => mesh.WithVertices(mesh.Vertices.Select(v => new Vec3(-v.Z, v.Y, v.X))),
        _ => mesh,
    };

    public static string Describe(MeshAxes axes) => axes switch
    {
        MeshAxes.ZUp => "Z — вгору, перед −Y (Blender)",
        MeshAxes.YUp => "Y — вгору, перед +Z (glTF / OBJ з Blender)",
        _ => "X — потік, Y — вгору (як у файлі)",
    };

    // ---------------------------------------------------------------- збирання частин

    /// <summary>Накопичує трикутники однієї частини з власними (спільними) вершинами.</summary>
    private sealed class PartBuilder
    {
        private readonly Mesh3D _target;
        private readonly List<string> _names;
        private Mesh3D _part;
        private readonly Dictionary<int, int> _map = new();
        private string _name;

        public PartBuilder(Mesh3D target, List<string> names, string firstName)
        {
            _target = target;
            _names = names;
            _name = firstName;
            _part = new Mesh3D { Name = firstName };
        }

        /// <summary>Завершує поточну частину (порожні пропускаються) і починає нову.</summary>
        public void Begin(string name)
        {
            Flush();
            _name = name;
        }

        public void Flush()
        {
            if (_part.TriangleCount > 0)
            {
                _target.Append(_part);
                _names.Add(_name);
            }
            _part = new Mesh3D { Name = _name };
            _map.Clear();
        }

        /// <summary>Вершина з глобальним індексом <paramref name="key"/> (спільні вершини не дублюються).</summary>
        public int Vertex(int key, Vec3 p)
        {
            if (_map.TryGetValue(key, out int i)) return i;
            i = _part.Vertices.Count;
            _part.Vertices.Add(p);
            _map[key] = i;
            return i;
        }

        public void Triangle(int a, int b, int c)
        {
            if (a == b || b == c || a == c) return; // вироджений
            _part.Indices.Add(a); _part.Indices.Add(b); _part.Indices.Add(c);
        }

        public void AddTriangle(Vec3 a, Vec3 b, Vec3 c) => _part.AddTriangle(a, b, c);
    }

    // ---------------------------------------------------------------- STL

    private static MeshImport LoadStl(string path, string name)
    {
        var bytes = File.ReadAllBytes(path);
        var mesh = new Mesh3D { Name = name };
        var names = new List<string>();
        if (bytes.Length >= 84)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(80));
            if (84L + 50L * count == bytes.Length)
            {
                var part = new PartBuilder(mesh, names, name);
                for (int t = 0; t < count; t++)
                {
                    int o = 84 + t * 50 + 12; // пропускаємо нормаль
                    part.AddTriangle(ReadF3(bytes, o), ReadF3(bytes, o + 12), ReadF3(bytes, o + 24));
                }
                part.Flush();
                // старі версії Blender пишуть «Exported from Blender-…»; Blender 4.x–5.x — порожній заголовок (нулі),
                // тож такий STL не відрізнити від інших програм — осі тоді обирає користувач
                string header = Encoding.ASCII.GetString(bytes, 0, 80);
                string? gen = header.Contains("Blender", StringComparison.OrdinalIgnoreCase) ? header.Trim('\0', ' ') : null;
                return new MeshImport
                {
                    Mesh = mesh, Format = "STL", Generator = gen, PartNames = names,
                    Axes = gen != null ? MeshAxes.ZUp : MeshAxes.AsIs,
                };
            }
        }
        // ASCII STL: кожен блок «solid … endsolid» — окрема частина
        var builder = new PartBuilder(mesh, names, name);
        var verts = new List<Vec3>(3);
        string? generator = null;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.StartsWith("solid", StringComparison.OrdinalIgnoreCase))
            {
                string solidName = line.Length > 5 ? line[5..].Trim() : "";
                if (solidName.Contains("Blender", StringComparison.OrdinalIgnoreCase)) generator ??= solidName;
                builder.Begin(solidName.Length > 0 ? solidName : name);
                verts.Clear();
                continue;
            }
            if (!line.StartsWith("vertex", StringComparison.OrdinalIgnoreCase)) continue;
            var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 4) continue;
            verts.Add(new Vec3(D(p[1]), D(p[2]), D(p[3])));
            if (verts.Count == 3) { builder.AddTriangle(verts[0], verts[1], verts[2]); verts.Clear(); }
        }
        builder.Flush();
        return new MeshImport
        {
            Mesh = mesh, Format = "STL (ASCII)", Generator = generator, PartNames = names,
            Axes = generator != null ? MeshAxes.ZUp : MeshAxes.AsIs,
        };
    }

    private static Vec3 ReadF3(byte[] b, int o) => new(
        BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o)),
        BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o + 4)),
        BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o + 8)));

    // ---------------------------------------------------------------- OBJ

    private static MeshImport LoadObj(string path, string name)
    {
        var mesh = new Mesh3D { Name = name };
        var names = new List<string>();
        var part = new PartBuilder(mesh, names, name);
        var positions = new List<Vec3>();
        var idx = new List<int>();
        string? generator = null;
        bool header = true;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line[0] == '#')
            {
                // Blender: «# Blender 5.3.0» (новий експортер) або «# Blender v2.93.0 OBJ File» (старий)
                if (header && generator == null && line.Contains("Blender", StringComparison.OrdinalIgnoreCase))
                    generator = line.TrimStart('#').Trim();
                continue;
            }
            header = false;
            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (p.Length >= 4) positions.Add(new Vec3(D(p[1]), D(p[2]), D(p[3])));
            }
            else if (line.StartsWith("o ", StringComparison.Ordinal))
            {
                part.Begin(line[2..].Trim());
            }
            else if (line.StartsWith("f ", StringComparison.Ordinal))
            {
                var p = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                idx.Clear();
                for (int i = 1; i < p.Length; i++)
                {
                    var token = p[i].Split('/')[0];
                    if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out int k)) continue;
                    int g = k > 0 ? k - 1 : positions.Count + k; // підтримка від'ємних індексів
                    if (g < 0 || g >= positions.Count) { idx.Clear(); break; }
                    idx.Add(part.Vertex(g, positions[g]));
                }
                for (int i = 1; i + 1 < idx.Count; i++) part.Triangle(idx[0], idx[i], idx[i + 1]); // віялова тріангуляція
            }
        }
        part.Flush();
        return new MeshImport
        {
            Mesh = mesh, Format = "OBJ", Generator = generator, PartNames = names,
            // типовий експорт OBJ з Blender: Forward −Z, Up Y
            Axes = generator != null ? MeshAxes.YUp : MeshAxes.AsIs,
        };
    }

    // ---------------------------------------------------------------- PLY

    private sealed record PlyProperty(string Name, string Type, string? CountType);
    private sealed record PlyElement(string Name, long Count, List<PlyProperty> Properties);

    private static MeshImport LoadPly(string path, string name)
    {
        var bytes = File.ReadAllBytes(path);
        int pos = 0;
        string NextHeaderLine()
        {
            int start = pos;
            while (pos < bytes.Length && bytes[pos] != '\n') pos++;
            if (pos >= bytes.Length) throw new InvalidDataException("PLY: не знайдено end_header.");
            var s = Encoding.ASCII.GetString(bytes, start, pos - start).TrimEnd('\r').Trim();
            pos++;
            return s;
        }
        if (NextHeaderLine() != "ply") throw new InvalidDataException("Файл не є PLY.");
        string format = "";
        string? generator = null;
        var elements = new List<PlyElement>();
        while (true)
        {
            var line = NextHeaderLine();
            if (line == "end_header") break;
            var t = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) continue;
            switch (t[0])
            {
                case "format": format = t.Length > 1 ? t[1] : ""; break;
                case "comment":
                    if (generator == null && line.Contains("Blender", StringComparison.OrdinalIgnoreCase)) generator = line[7..].Trim();
                    break;
                case "element":
                    elements.Add(new PlyElement(t[1], long.Parse(t[2], CultureInfo.InvariantCulture), new List<PlyProperty>()));
                    break;
                case "property" when elements.Count > 0:
                    elements[^1].Properties.Add(t[1] == "list"
                        ? new PlyProperty(t[4], t[3], t[2])
                        : new PlyProperty(t[2], t[1], null));
                    break;
            }
        }
        bool ascii = format == "ascii";
        bool big = format == "binary_big_endian";
        if (!ascii && !big && format != "binary_little_endian") throw new InvalidDataException($"PLY: невідомий формат «{format}».");

        // читач значень: ASCII — токени, двійковий — байти з потрібним порядком
        string[]? tokens = ascii
            ? Encoding.ASCII.GetString(bytes, pos, bytes.Length - pos).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            : null;
        int tk = 0;
        double Read(string type)
        {
            if (tokens != null)
            {
                if (tk >= tokens.Length) throw new InvalidDataException("PLY: файл обірвано.");
                return D(tokens[tk++]);
            }
            int size = type switch
            {
                "char" or "int8" or "uchar" or "uint8" => 1,
                "short" or "int16" or "ushort" or "uint16" => 2,
                "int" or "int32" or "uint" or "uint32" or "float" or "float32" => 4,
                "double" or "float64" => 8,
                _ => throw new InvalidDataException($"PLY: невідомий тип «{type}»."),
            };
            if (pos + size > bytes.Length) throw new InvalidDataException("PLY: файл обірвано.");
            var s = bytes.AsSpan(pos, size);
            pos += size;
            return type switch
            {
                "char" or "int8" => (sbyte)s[0],
                "uchar" or "uint8" => s[0],
                "short" or "int16" => big ? BinaryPrimitives.ReadInt16BigEndian(s) : BinaryPrimitives.ReadInt16LittleEndian(s),
                "ushort" or "uint16" => big ? BinaryPrimitives.ReadUInt16BigEndian(s) : BinaryPrimitives.ReadUInt16LittleEndian(s),
                "int" or "int32" => big ? BinaryPrimitives.ReadInt32BigEndian(s) : BinaryPrimitives.ReadInt32LittleEndian(s),
                "uint" or "uint32" => big ? BinaryPrimitives.ReadUInt32BigEndian(s) : BinaryPrimitives.ReadUInt32LittleEndian(s),
                "float" or "float32" => big ? BinaryPrimitives.ReadSingleBigEndian(s) : BinaryPrimitives.ReadSingleLittleEndian(s),
                _ => big ? BinaryPrimitives.ReadDoubleBigEndian(s) : BinaryPrimitives.ReadDoubleLittleEndian(s),
            };
        }

        var mesh = new Mesh3D { Name = name };
        var names = new List<string>();
        var part = new PartBuilder(mesh, names, name);
        var positions = new List<Vec3>();
        var face = new List<int>();
        foreach (var el in elements)
        {
            int ix = el.Properties.FindIndex(p => p.Name == "x"), iy = el.Properties.FindIndex(p => p.Name == "y"),
                iz = el.Properties.FindIndex(p => p.Name == "z");
            int iList = el.Properties.FindIndex(p => p.CountType != null && p.Name is "vertex_indices" or "vertex_index");
            bool isVertex = el.Name == "vertex" && ix >= 0 && iy >= 0 && iz >= 0;
            bool isFace = el.Name == "face" && iList >= 0;
            var values = new double[el.Properties.Count];
            for (long n = 0; n < el.Count; n++)
            {
                for (int k = 0; k < el.Properties.Count; k++)
                {
                    var p = el.Properties[k];
                    if (p.CountType == null) { values[k] = Read(p.Type); continue; }
                    int cnt = (int)Read(p.CountType);
                    if (k == iList && isFace)
                    {
                        face.Clear();
                        for (int c = 0; c < cnt; c++) face.Add((int)Read(p.Type));
                    }
                    else for (int c = 0; c < cnt; c++) Read(p.Type);
                }
                if (isVertex) positions.Add(new Vec3(values[ix], values[iy], values[iz]));
                else if (isFace)
                {
                    bool ok = face.All(i => i >= 0 && i < positions.Count);
                    if (!ok) continue;
                    for (int c = 1; c + 1 < face.Count; c++)
                        part.Triangle(part.Vertex(face[0], positions[face[0]]), part.Vertex(face[c], positions[face[c]]),
                                      part.Vertex(face[c + 1], positions[face[c + 1]]));
                }
            }
        }
        part.Flush();
        return new MeshImport
        {
            Mesh = mesh, Format = ascii ? "PLY (ASCII)" : "PLY", Generator = generator, PartNames = names,
            Axes = generator != null ? MeshAxes.ZUp : MeshAxes.AsIs,
        };
    }

    // ---------------------------------------------------------------- glTF 2.0

    private static MeshImport LoadGltf(string path, string name)
    {
        var bytes = File.ReadAllBytes(path);
        byte[]? glbBin = null;
        JsonDocument doc;
        if (bytes.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0x46546C67) // «glTF»
        {
            uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
            if (version != 2) throw new InvalidDataException($"GLB версії {version} не підтримується (потрібен glTF 2.0).");
            int p = 12;
            string? json = null;
            while (p + 8 <= bytes.Length)
            {
                int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p));
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(p + 4));
                if (p + 8L + len > bytes.Length) throw new InvalidDataException("GLB: файл обірвано.");
                if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(bytes, p + 8, len);           // JSON
                else if (type == 0x004E4942) glbBin = bytes.AsSpan(p + 8, len).ToArray();            // BIN
                p += 8 + len;
            }
            doc = JsonDocument.Parse(json ?? throw new InvalidDataException("GLB без JSON-блоку."));
        }
        else
        {
            int bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            doc = JsonDocument.Parse(bytes.AsMemory(bom));
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.TryGetProperty("extensionsRequired", out var req))
                foreach (var e in req.EnumerateArray())
                {
                    string ext = e.GetString() ?? "";
                    if (ext is "KHR_draco_mesh_compression" or "EXT_meshopt_compression")
                        throw new NotSupportedException($"glTF стиснуто ({ext}). У Blender при експорті вимкніть «Compression» " +
                                                        "(File → Export → glTF 2.0 → Data → Compression).");
                }
            string? generator = root.TryGetProperty("asset", out var asset) && asset.TryGetProperty("generator", out var g) ? g.GetString() : null;

            var buffers = new List<byte[]>();
            if (root.TryGetProperty("buffers", out var bufs))
                foreach (var b in bufs.EnumerateArray())
                {
                    if (!b.TryGetProperty("uri", out var uriEl)) { buffers.Add(glbBin ?? Array.Empty<byte>()); continue; }
                    string uri = uriEl.GetString() ?? "";
                    if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        int comma = uri.IndexOf(',');
                        buffers.Add(Convert.FromBase64String(uri[(comma + 1)..]));
                    }
                    else
                    {
                        string file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "", Uri.UnescapeDataString(uri));
                        if (!File.Exists(file)) throw new FileNotFoundException($"glTF посилається на файл даних «{uri}», якого немає поруч.", file);
                        buffers.Add(File.ReadAllBytes(file));
                    }
                }

            var mesh = new Mesh3D { Name = name };
            var names = new List<string>();
            var part = new PartBuilder(mesh, names, name);
            var nodes = root.TryGetProperty("nodes", out var nn) ? nn : default;
            int nodeCount = nodes.ValueKind == JsonValueKind.Array ? nodes.GetArrayLength() : 0;

            void AddMesh(int meshIndex, double[] m, string partName)
            {
                var me = root.GetProperty("meshes")[meshIndex];
                part.Begin(partName);
                int baseKey = 0;
                foreach (var prim in me.GetProperty("primitives").EnumerateArray())
                {
                    int mode = prim.TryGetProperty("mode", out var md) ? md.GetInt32() : 4;
                    if (mode is not (4 or 5 or 6)) continue; // точки й лінії пропускаємо
                    if (!prim.GetProperty("attributes").TryGetProperty("POSITION", out var posAcc)) continue;
                    var pos = ReadAccessor(root, buffers, posAcc.GetInt32(), out int comps);
                    if (comps != 3) continue;
                    int count = pos.Length / 3;
                    int[] ind = prim.TryGetProperty("indices", out var ia)
                        ? ReadAccessor(root, buffers, ia.GetInt32(), out _).Select(v => (int)v).ToArray()
                        : Enumerable.Range(0, count).ToArray();
                    int V(int i)
                    {
                        int k = ind[i];
                        if (k < 0 || k >= count) throw new InvalidDataException("glTF: індекс вершини поза межами.");
                        double x = pos[3 * k], y = pos[3 * k + 1], z = pos[3 * k + 2];
                        return part.Vertex(baseKey + k, new Vec3(
                            m[0] * x + m[1] * y + m[2] * z + m[3],
                            m[4] * x + m[5] * y + m[6] * z + m[7],
                            m[8] * x + m[9] * y + m[10] * z + m[11]));
                    }
                    if (mode == 4)
                        for (int i = 0; i + 2 < ind.Length; i += 3) part.Triangle(V(i), V(i + 1), V(i + 2));
                    else if (mode == 5)
                        for (int i = 0; i + 2 < ind.Length; i++)
                            if (i % 2 == 0) part.Triangle(V(i), V(i + 1), V(i + 2)); else part.Triangle(V(i + 1), V(i), V(i + 2));
                    else
                        for (int i = 1; i + 1 < ind.Length; i++) part.Triangle(V(0), V(i), V(i + 1));
                    baseKey += count;
                }
            }

            void Visit(int index, double[] parent, int depth)
            {
                if (index < 0 || index >= nodeCount || depth > 64) return;
                var node = nodes[index];
                var world = Mul(parent, LocalMatrix(node));
                if (node.TryGetProperty("mesh", out var mi))
                {
                    string nodeName = node.TryGetProperty("name", out var nm) ? nm.GetString() ?? "" : "";
                    AddMesh(mi.GetInt32(), world, nodeName.Length > 0 ? nodeName : $"mesh {mi.GetInt32()}");
                }
                if (node.TryGetProperty("children", out var ch))
                    foreach (var c in ch.EnumerateArray()) Visit(c.GetInt32(), world, depth + 1);
            }

            var identity = new double[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };
            List<int> roots;
            int sceneIndex = root.TryGetProperty("scene", out var sc) ? sc.GetInt32() : 0;
            if (root.TryGetProperty("scenes", out var scenes) && sceneIndex < scenes.GetArrayLength())
                roots = scenes[sceneIndex].TryGetProperty("nodes", out var sn) ? sn.EnumerateArray().Select(e => e.GetInt32()).ToList() : new();
            else
            {
                var children = new HashSet<int>();
                for (int i = 0; i < nodeCount; i++)
                    if (nodes[i].TryGetProperty("children", out var ch)) foreach (var c in ch.EnumerateArray()) children.Add(c.GetInt32());
                roots = Enumerable.Range(0, nodeCount).Where(i => !children.Contains(i)).ToList();
            }
            foreach (int r in roots) Visit(r, identity, 0);
            if (nodeCount == 0 && root.TryGetProperty("meshes", out var meshes)) // файл без вузлів — сітки як є
                for (int i = 0; i < meshes.GetArrayLength(); i++) AddMesh(i, identity, $"mesh {i}");
            part.Flush();
            return new MeshImport { Mesh = mesh, Format = "glTF 2.0", Generator = generator, PartNames = names, Axes = MeshAxes.YUp };
        }
    }

    /// <summary>Значення аксесора glTF як double (з урахуванням stride і нормалізації).</summary>
    private static double[] ReadAccessor(JsonElement root, List<byte[]> buffers, int index, out int components)
    {
        var acc = root.GetProperty("accessors")[index];
        int count = acc.GetProperty("count").GetInt32();
        components = acc.GetProperty("type").GetString() switch
        {
            "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16,
            var t => throw new InvalidDataException($"glTF: невідомий тип аксесора «{t}»."),
        };
        int ct = acc.GetProperty("componentType").GetInt32();
        int csize = ct switch
        {
            5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4,
            _ => throw new InvalidDataException($"glTF: невідомий тип компонента {ct}."),
        };
        bool normalized = acc.TryGetProperty("normalized", out var nz) && nz.GetBoolean();
        var result = new double[count * components];
        if (!acc.TryGetProperty("bufferView", out var bvEl)) return result; // лише sparse — нулі
        var bv = root.GetProperty("bufferViews")[bvEl.GetInt32()];
        var buf = buffers[bv.GetProperty("buffer").GetInt32()];
        int offset = Int(bv, "byteOffset") + Int(acc, "byteOffset");
        int stride = Int(bv, "byteStride");
        if (stride == 0) stride = csize * components;
        for (int i = 0; i < count; i++)
            for (int c = 0; c < components; c++)
            {
                int o = offset + i * stride + c * csize;
                if (o < 0 || o + csize > buf.Length) throw new InvalidDataException("glTF: дані виходять за межі буфера.");
                var s = buf.AsSpan(o, csize);
                result[i * components + c] = ct switch
                {
                    5126 => BinaryPrimitives.ReadSingleLittleEndian(s),
                    5125 => BinaryPrimitives.ReadUInt32LittleEndian(s),
                    5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(s) / 65535.0 : BinaryPrimitives.ReadUInt16LittleEndian(s),
                    5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(s) / 32767.0, -1) : BinaryPrimitives.ReadInt16LittleEndian(s),
                    5121 => normalized ? s[0] / 255.0 : s[0],
                    _ => normalized ? Math.Max((sbyte)s[0] / 127.0, -1) : (sbyte)s[0],
                };
            }
        return result;
    }

    private static int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? v.GetInt32() : 0;

    /// <summary>Локальна матриця вузла glTF (рядкова 4×4): matrix (стовпцева у файлі) або T·R·S.</summary>
    private static double[] LocalMatrix(JsonElement node)
    {
        double[] Arr(string name, double[] def) =>
            node.TryGetProperty(name, out var a) ? a.EnumerateArray().Select(x => x.GetDouble()).ToArray() : def;
        if (node.TryGetProperty("matrix", out _))
        {
            var c = Arr("matrix", Array.Empty<double>());
            if (c.Length == 16)
            {
                var m = new double[16];
                for (int r = 0; r < 4; r++) for (int k = 0; k < 4; k++) m[r * 4 + k] = c[k * 4 + r];
                return m;
            }
        }
        var t = Arr("translation", new double[] { 0, 0, 0 });
        var q = Arr("rotation", new double[] { 0, 0, 0, 1 });
        var s = Arr("scale", new double[] { 1, 1, 1 });
        double x = q[0], y = q[1], z = q[2], w = q[3];
        double n = Math.Sqrt(x * x + y * y + z * z + w * w);
        if (n > 0) { x /= n; y /= n; z /= n; w /= n; }
        double[] r3 =
        {
            1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w),
            2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w),
            2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y),
        };
        return new[]
        {
            r3[0] * s[0], r3[1] * s[1], r3[2] * s[2], t[0],
            r3[3] * s[0], r3[4] * s[1], r3[5] * s[2], t[1],
            r3[6] * s[0], r3[7] * s[1], r3[8] * s[2], t[2],
            0, 0, 0, 1,
        };
    }

    private static double[] Mul(double[] a, double[] b)
    {
        var m = new double[16];
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
            {
                double sum = 0;
                for (int k = 0; k < 4; k++) sum += a[r * 4 + k] * b[k * 4 + c];
                m[r * 4 + c] = sum;
            }
        return m;
    }

    // ---------------------------------------------------------------- запис

    /// <summary>Запис двійкового STL (використовується в тестах).</summary>
    public static void SaveBinaryStl(Mesh3D mesh, string path)
    {
        using var w = new BinaryWriter(File.Create(path));
        w.Write(new byte[80]);
        w.Write((uint)mesh.TriangleCount);
        for (int t = 0; t < mesh.Indices.Count; t += 3)
        {
            w.Write(0f); w.Write(0f); w.Write(0f);
            for (int k = 0; k < 3; k++)
            {
                var v = mesh.Vertices[mesh.Indices[t + k]];
                w.Write((float)v.X); w.Write((float)v.Y); w.Write((float)v.Z);
            }
            w.Write((ushort)0);
        }
    }

    private static double D(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
}
