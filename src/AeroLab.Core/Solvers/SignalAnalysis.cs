namespace AeroLab.Core.Solvers;

/// <summary>Спектральний аналіз рівномірних вибірок (частота зриву вихорів, число Струхаля).</summary>
public static class SignalAnalysis
{
    /// <summary>
    /// Домінантна частота сигналу: віднімання середнього, вікно Ганна, ДПФ на густій сітці частот,
    /// параболічне уточнення піку. Повертає частоту (у циклах на одиницю dt) і амплітуду коливань.
    /// </summary>
    public static (double Frequency, double Amplitude) DominantFrequency(IReadOnlyList<double> y, double dt)
    {
        if (y.Count > 1024)
        {
            // усереднення блоками до ≤ 1024 відліків — ДПФ лишається швидким
            int k = (int)Math.Ceiling(y.Count / 1024.0);
            var d = new double[y.Count / k];
            for (int i = 0; i < d.Length; i++) { double s = 0; for (int j = 0; j < k; j++) s += y[i * k + j]; d[i] = s / k; }
            y = d;
            dt *= k;
        }
        int n = y.Count;
        if (n < 16 || dt <= 0) return (double.NaN, 0);
        double mean = y.Average();
        var w = new double[n];
        double amp = 0;
        for (int i = 0; i < n; i++)
        {
            double v = y[i] - mean;
            amp = Math.Max(amp, Math.Abs(v));
            w[i] = v * 0.5 * (1 - Math.Cos(2 * Math.PI * i / (n - 1)));
        }
        if (amp < 1e-12) return (double.NaN, 0);
        // частоти від 2 періодів на вікно до Найквіста, з передискретизацією ×4
        int m = 4 * n;
        double fMin = 2.0 / (n * dt), fMax = 0.5 / dt;
        double best = -1, bestF = double.NaN;
        var power = new double[m + 1];
        for (int k = 0; k <= m; k++)
        {
            double f = fMin + (fMax - fMin) * k / m;
            double re = 0, im = 0, om = 2 * Math.PI * f * dt;
            for (int i = 0; i < n; i++) { re += w[i] * Math.Cos(om * i); im -= w[i] * Math.Sin(om * i); }
            power[k] = re * re + im * im;
            if (power[k] > best) { best = power[k]; bestF = f; }
        }
        int kb = (int)Math.Round((bestF - fMin) / (fMax - fMin) * m);
        if (kb > 0 && kb < m)
        {
            double a = power[kb - 1], b = power[kb], c = power[kb + 1], den = a - 2 * b + c;
            if (Math.Abs(den) > 1e-30) bestF += 0.5 * (a - c) / den * (fMax - fMin) / m;
        }
        return (bestF, amp);
    }
}
