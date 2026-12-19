using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AeroLab.Core.Geometry;

/// <summary>
/// Відкриття .blend через встановлений Blender у фоновому режимі (без вікна): скрипт бере сітки всіх видимих
/// об'єктів після модифікаторів (як у вікні перегляду), у світових координатах і в метрах (з урахуванням
/// Unit Scale сцени), і передає їх двійковим файлом. Кожен об'єкт (і кожен екземпляр колекції) — окрема частина.
/// Камери, світло, порожні об'єкти й приховані об'єкти пропускаються. Python-скрипти з самого .blend не виконуються.
/// </summary>
public static class BlenderBridge
{
    /// <summary>Шлях, указаний користувачем (зберігається у <see cref="SettingsFile"/>).</summary>
    public static string SettingsFile =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AeroLab", "blender-path.txt");

    public static TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);

    public static bool IsBlend(string path) => Path.GetExtension(path).Equals(".blend", StringComparison.OrdinalIgnoreCase);

    /// <summary>Запам'ятати шлях до blender.exe, вибраний користувачем.</summary>
    public static void RememberPath(string exe)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        File.WriteAllText(SettingsFile, exe);
    }

    /// <summary>Пошук Blender: змінна AEROLAB_BLENDER, збережений шлях, PATH, Program Files, Steam, асоціація .blend, Microsoft Store.</summary>
    public static string? FindBlender() => Candidates().FirstOrDefault(IsUsable);

    private static bool IsUsable(string? p)
    {
        if (string.IsNullOrWhiteSpace(p)) return false;
        try
        {
            // псевдонім Microsoft Store — точка повторного розбору нульового розміру, File.Exists її бачить
            return File.Exists(p) && Path.GetFileName(p).StartsWith("blender", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static IEnumerable<string> Candidates()
    {
        yield return Environment.GetEnvironmentVariable("AEROLAB_BLENDER") ?? "";
        string? saved = null;
        try { if (File.Exists(SettingsFile)) saved = File.ReadAllText(SettingsFile).Trim(); }
        catch (IOException) { }
        if (saved != null) yield return saved;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string d = dir.Trim().Trim('"');
            if (d.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue; // псевдоніми — окремо нижче
            yield return SafeCombine(d, OperatingSystem.IsWindows() ? "blender.exe" : "blender");
        }

        foreach (var pf in new[] { Environment.GetEnvironmentVariable("ProgramW6432"), Environment.GetEnvironmentVariable("ProgramFiles"),
                                   Environment.GetEnvironmentVariable("ProgramFiles(x86)") }.Where(s => !string.IsNullOrEmpty(s)).Distinct())
        {
            string foundation = Path.Combine(pf!, "Blender Foundation");
            foreach (var exe in VersionedInstalls(foundation)) yield return exe;
            yield return Path.Combine(pf!, "Steam", "steamapps", "common", "Blender", "blender.exe");
        }

        if (OperatingSystem.IsWindows())
        {
            string? assoc = null;
            try
            {
                using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"blendfile\shell\open\command");
                assoc = key?.GetValue(null) as string;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { }
            if (!string.IsNullOrEmpty(assoc))
            {
                string exe = assoc.StartsWith('"') ? assoc[1..Math.Max(1, assoc.IndexOf('"', 1))] : assoc.Split(' ')[0];
                // у звичайній інсталяції launcher не чекає завершення — беремо blender.exe поруч
                yield return SafeCombine(Path.GetDirectoryName(exe) ?? "", "blender.exe");
                yield return exe;
            }
            string apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");
            yield return Path.Combine(apps, "blender.exe");
            yield return Path.Combine(apps, "blender-launcher.exe"); // Blender з Microsoft Store: чекає завершення Blender
        }
        else
        {
            yield return "/Applications/Blender.app/Contents/MacOS/Blender";
            yield return "/usr/bin/blender";
            yield return "/snap/bin/blender";
        }
    }

    private static string SafeCombine(string dir, string file)
    {
        try { return Path.Combine(dir, file); }
        catch (ArgumentException) { return ""; }
    }

    private static IEnumerable<string> VersionedInstalls(string foundation)
    {
        string[] dirs;
        try { dirs = Directory.Exists(foundation) ? Directory.GetDirectories(foundation) : Array.Empty<string>(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        static Version V(string d)
        {
            var digits = new string(Path.GetFileName(d).SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
            return Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var v) ? v : new Version(0, 0);
        }
        foreach (var d in dirs.OrderByDescending(V)) yield return Path.Combine(d, "blender.exe");
    }

    /// <summary>Відкриває .blend у Blender (фоновий режим) і повертає сітку в осях Blender (Z — вгору), у метрах.</summary>
    public static MeshImport ImportBlend(string blendPath, string? blenderExe = null, CancellationToken ct = default)
    {
        blenderExe ??= FindBlender() ?? throw new FileNotFoundException(
            "Blender не знайдено. Встановіть Blender (blender.org або Microsoft Store) або вкажіть шлях до blender.exe; " +
            "інший варіант — у Blender: File → Export → glTF 2.0 (.glb) і відкрити .glb.");
        string full = Path.GetFullPath(blendPath);
        if (!File.Exists(full)) throw new FileNotFoundException("Файл не знайдено.", full);

        string work = Path.Combine(Path.GetTempPath(), "aerolab_blend_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string outFile = Path.Combine(work, "mesh.bin"), errFile = Path.Combine(work, "error.txt"), script = Path.Combine(work, "export.py");
            // шляхи передаються як JSON-рядок усередині скрипту: так кирилиця й пробіли не залежать від кодування командного рядка
            string args = JsonSerializer.Serialize(JsonSerializer.Serialize(new { blend = full, @out = outFile, err = errFile }));
            File.WriteAllText(script, ExportScript.Replace("%ARGS%", args), new UTF8Encoding(false));

            var psi = new ProcessStartInfo
            {
                FileName = blenderExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = work,
            };
            foreach (var a in new[] { "--background", "--factory-startup", "--disable-autoexec", "--python", script }) psi.ArgumentList.Add(a);
            var log = new Queue<string>();
            void Log(string? s)
            {
                if (s == null) return;
                lock (log) { log.Enqueue(s); while (log.Count > 30) log.Dequeue(); }
            }
            using var p = new Process { StartInfo = psi };
            p.OutputDataReceived += (_, e) => Log(e.Data);
            p.ErrorDataReceived += (_, e) => Log(e.Data);
            try { p.Start(); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                throw new InvalidOperationException($"Не вдалося запустити Blender ({blenderExe}): {ex.Message}", ex);
            }
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            var sw = Stopwatch.StartNew();
            while (!p.WaitForExit(200))
            {
                if (ct.IsCancellationRequested || sw.Elapsed > Timeout)
                {
                    try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException($"Blender не завершив експорт за {Timeout.TotalMinutes:0} хв.");
                }
            }
            p.WaitForExit(); // дочитати вивід

            if (File.Exists(errFile))
            {
                var lines = File.ReadAllLines(errFile).Where(l => l.Trim().Length > 0).ToList();
                throw new InvalidDataException("Blender не зміг передати модель: " + (lines.Count > 0 ? lines[^1].Trim() : "невідома помилка"));
            }
            if (!File.Exists(outFile))
            {
                string tail;
                lock (log) tail = string.Join(Environment.NewLine, log.TakeLast(6));
                throw new InvalidDataException($"Blender завершився (код {p.ExitCode}) без результату." +
                                               (tail.Length > 0 ? Environment.NewLine + tail : ""));
            }
            return ReadExport(outFile, Path.GetFileNameWithoutExtension(full));
        }
        finally
        {
            try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Двійковий формат скрипту: «ALBM», версія, метадані JSON, частини (ім'я, вершини float32, трикутники int32).</summary>
    private static MeshImport ReadExport(string file, string name)
    {
        using var r = new BinaryReader(File.OpenRead(file), Encoding.UTF8);
        if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "ALBM" || r.ReadUInt32() != 1)
            throw new InvalidDataException("Blender повернув файл невідомого формату.");
        string Str() => Encoding.UTF8.GetString(r.ReadBytes((int)r.ReadUInt32()));
        using var meta = JsonDocument.Parse(Str());
        string version = meta.RootElement.TryGetProperty("blender", out var v) ? v.GetString() ?? "" : "";
        int count = (int)r.ReadUInt32();
        var mesh = new Mesh3D { Name = name };
        var names = new List<string>();
        for (int i = 0; i < count; i++)
        {
            string partName = Str();
            int nv = (int)r.ReadUInt32(), nt = (int)r.ReadUInt32();
            var part = new Mesh3D { Name = partName };
            for (int k = 0; k < nv; k++) part.Vertices.Add(new Vec3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
            for (int k = 0; k < nt; k++)
            {
                int a = r.ReadInt32(), b = r.ReadInt32(), c = r.ReadInt32();
                if ((uint)a >= nv || (uint)b >= nv || (uint)c >= nv) throw new InvalidDataException("Blender: індекс вершини поза межами.");
                if (a == b || b == c || a == c) continue;
                part.Indices.Add(a); part.Indices.Add(b); part.Indices.Add(c);
            }
            if (part.TriangleCount == 0) continue;
            mesh.Append(part);
            names.Add(partName);
        }
        return new MeshImport
        {
            Mesh = mesh, Format = "Blender (.blend)", Generator = "Blender " + version, PartNames = names, Axes = MeshAxes.ZUp,
        };
    }

    private const string ExportScript = """
        import bpy, os, struct, json, traceback

        ARGS = json.loads(%ARGS%)

        def run():
            import numpy as np
            # use_scripts=False: Python-скрипти й драйвери з файлу не виконуються
            bpy.ops.wm.open_mainfile(filepath=ARGS["blend"], load_ui=False, use_scripts=False)
            scene = bpy.context.scene
            unit = scene.unit_settings.scale_length or 1.0
            dg = bpy.context.evaluated_depsgraph_get()
            kinds = {'MESH', 'CURVE', 'SURFACE', 'META', 'FONT'}
            parts = []
            for inst in dg.object_instances:
                ob = inst.object
                if ob.type not in kinds:
                    continue
                if not inst.is_instance:
                    if not getattr(inst, "show_self", True):
                        continue
                    try:
                        if not ob.original.visible_get():
                            continue
                    except Exception:
                        pass
                try:
                    me = ob.to_mesh()
                except Exception:
                    continue
                if me is None:
                    continue
                try:
                    me.calc_loop_triangles()
                    nv, nt = len(me.vertices), len(me.loop_triangles)
                    if nv == 0 or nt == 0:
                        continue
                    co = np.empty(nv * 3, dtype=np.float32)
                    me.vertices.foreach_get("co", co)
                    tri = np.empty(nt * 3, dtype=np.int32)
                    me.loop_triangles.foreach_get("vertices", tri)
                    m = np.array(inst.matrix_world, dtype=np.float64)
                    p = co.reshape(-1, 3).astype(np.float64) @ m[:3, :3].T + m[:3, 3]
                    p *= unit
                    name = ob.name
                    if inst.is_instance and inst.parent is not None:
                        name = inst.parent.name + "/" + ob.name
                    parts.append((name, p.astype("<f4").tobytes(), tri.astype("<i4").tobytes(), nv, nt))
                finally:
                    ob.to_mesh_clear()
            meta = json.dumps({"blender": bpy.app.version_string, "unit": unit, "scene": scene.name})
            tmp = ARGS["out"] + ".tmp"
            with open(tmp, "wb") as f:
                def s(text):
                    b = text.encode("utf-8")
                    f.write(struct.pack("<I", len(b)))
                    f.write(b)
                f.write(b"ALBM")
                f.write(struct.pack("<I", 1))
                s(meta)
                f.write(struct.pack("<I", len(parts)))
                for name, pb, tb, nv, nt in parts:
                    s(name)
                    f.write(struct.pack("<II", nv, nt))
                    f.write(pb)
                    f.write(tb)
            os.replace(tmp, ARGS["out"])

        try:
            run()
        except BaseException:
            with open(ARGS["err"], "w", encoding="utf-8") as f:
                f.write(traceback.format_exc())
        """;
}
