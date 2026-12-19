using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using AeroLab.Core.Results;
using AeroLab.Core.Solvers;

namespace AeroLab.Core.Export;

/// <summary>Експорт результатів у CSV (роздільник «,», десяткова крапка) та JSON.</summary>
public static class ResultExporter
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void CpToCsv(AnalysisResult r, string path)
    {
        var sb = new StringBuilder("x_c,y_c,cp,surface,separated\n");
        foreach (var p in r.Cp)
            sb.AppendLine(string.Join(",", F(p.X), F(p.Y), F(p.Cp), p.Upper ? "upper" : "lower", p.Separated ? 1 : 0));
        Write(path, sb);
    }

    public static void PolarToCsv(IEnumerable<PolarPoint> polar, string path)
    {
        var sb = new StringBuilder("alpha_deg,CL,CD,CM,L_D,xsep_upper,xsep_lower\n");
        foreach (var p in polar)
            sb.AppendLine(string.Join(",", F(p.AlphaDeg), F(p.CL), F(p.CD), F(p.CM), F(p.LiftToDrag),
                                      F(p.XSepUpper), F(p.XSepLower)));
        Write(path, sb);
    }

    public static void SpeedToCsv(IEnumerable<SpeedPoint> pts, string path)
    {
        var sb = new StringBuilder("V_m_s,Re,Mach,CL,CD,Lift_N,Drag_N,CD_frontal\n");
        foreach (var p in pts)
            sb.AppendLine(string.Join(",", F(p.Velocity), F(p.Reynolds), F(p.Mach), F(p.CL), F(p.CD),
                                      F(p.Lift), F(p.Drag), F(p.DragFrontalCoefficient)));
        Write(path, sb);
    }

    public static void FieldToCsv(FlowFieldGrid g, string path)
    {
        var sb = new StringBuilder("x_c,y_c,u,v,speed,cp,solid\n");
        for (int j = 0; j < g.Ny; j++)
        for (int i = 0; i < g.Nx; i++)
        {
            int id = j * g.Nx + i;
            sb.AppendLine(string.Join(",", F(g.X0 + i * g.Dx), F(g.Y0 + j * g.Dy), F(g.U[id]), F(g.V[id]),
                                      F(g.Speed(id)), F(g.Cp[id]), g.Solid[id] ? 1 : 0));
        }
        Write(path, sb);
    }

    public static void LbmHistoryToCsv(IEnumerable<LbmSample> history, string path)
    {
        var sb = new StringBuilder("iteration,Cd,Cl\n");
        foreach (var h in history) sb.AppendLine(string.Join(",", h.Iteration.ToString(Inv), F(h.Cd), F(h.Cl)));
        Write(path, sb);
    }

    public static void Lbm3DHistoryToCsv(IEnumerable<Lbm3DSample> history, string path)
    {
        var sb = new StringBuilder("iteration,Cd,Cl,Cs\n");
        foreach (var h in history) sb.AppendLine(string.Join(",", h.Iteration.ToString(Inv), F(h.Cd), F(h.Cl), F(h.Cs)));
        Write(path, sb);
    }

    /// <summary>Повний звіт у JSON: результат розрахунку, поляра, серія швидкостей, підсумок LBM.</summary>
    public static void ToJson(string path, AnalysisResult? result, IEnumerable<PolarPoint>? polar,
                              IEnumerable<SpeedPoint>? speed, object? lbmSummary = null)
    {
        var doc = new
        {
            generator = "AeroLab",
            created = DateTime.Now.ToString("s", Inv),
            analysis = result,
            polar,
            speedSweep = speed,
            lbm = lbmSummary,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(doc, JsonOptions), new UTF8Encoding(false));
    }

    private static string F(double v) => double.IsFinite(v) ? v.ToString("G8", Inv) : "";
    private static string F(float v) => float.IsFinite(v) ? v.ToString("G7", Inv) : "";
    private static void Write(string path, StringBuilder sb) => File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
}
