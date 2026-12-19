using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AeroLab.App.Ui;

public enum UiLanguage { Uk, En }

/// <summary>
/// Мова інтерфейсу. Тексти в коді — українською; англійською вони перекладаються під час показу:
/// спершу цілим рядком за словником, далі (для рядків з числами) — фразами й одиницями виміру.
/// Власні елементи керування перекладають текст під час малювання, звичайні написи — через <see cref="Apply"/>.
/// </summary>
public static partial class Lang
{
    public static UiLanguage Current { get; private set; } = UiLanguage.Uk;
    public static bool English => Current == UiLanguage.En;
    public static event Action? Changed;

    private static readonly Dictionary<string, string> Cache = new();
    private static Dictionary<string, string>? _exact;
    private static Regex? _phrases;

    /// <summary>Мова з налаштувань (викликається після <see cref="Theme.Load"/>).</summary>
    public static void Init() => Current = Theme.Language == "en" ? UiLanguage.En : UiLanguage.Uk;

    public static void Set(UiLanguage lang)
    {
        if (lang == Current) return;
        Current = lang;
        Theme.Language = lang == UiLanguage.En ? "en" : "uk";
        Theme.Save();
        lock (Cache) Cache.Clear();
        foreach (Form f in Application.OpenForms.Cast<Form>().ToList())
        {
            Apply(f);
            InvalidateAll(f);
        }
        Changed?.Invoke();
    }

    /// <summary>Переклад рядка на поточну мову (для української — той самий рядок).</summary>
    public static string T(string? s)
    {
        if (s == null) return "";
        if (Current == UiLanguage.Uk || !HasCyrillic(s)) return s;
        lock (Cache)
        {
            if (Cache.TryGetValue(s, out var hit)) return hit;
            var r = Translate(s);
            if (Cache.Count > 4000) Cache.Clear();
            Cache[s] = r;
            return r;
        }
    }

    /// <summary>Переклад англійською незалежно від поточної мови (для перевірок).</summary>
    public static string ToEnglish(string s) => HasCyrillic(s) ? Translate(s) : s;

    public static bool HasCyrillic(string s)
    {
        foreach (char c in s)
            if (c is >= 'Ѐ' and <= 'ӿ') return true;
        return false;
    }

    private static string Translate(string s)
    {
        var exact = Exact();
        if (exact.TryGetValue(s, out var e)) return e;
        // багаторядковий текст (звіт) — порядково, щоб рядки зі словника перекладалися цілком
        if (s.Contains('\n'))
        {
            var lines = s.Split('\n');
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) sb.Append('\n');
                string line = lines[i], cr = "";
                if (line.EndsWith('\r')) { cr = "\r"; line = line[..^1]; }
                sb.Append(HasCyrillic(line) ? Line(line, exact) : line).Append(cr);
            }
            return sb.ToString();
        }
        return Line(s, exact);
    }

    private static string Line(string s, Dictionary<string, string> exact)
    {
        if (exact.TryGetValue(s, out var e)) return e;
        string trimmed = s.Trim();
        if (trimmed.Length != s.Length && exact.TryGetValue(trimmed, out e))
            return s[..s.IndexOf(trimmed[0])] + e + s[(s.IndexOf(trimmed[0]) + trimmed.Length)..];
        return Phrases().Replace(s, m => exact.TryGetValue(m.Value, out var v) ? v : m.Value);
    }

    private static Dictionary<string, string> Exact()
    {
        if (_exact != null) return _exact;
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (uk, en) in Entries())
            d[uk] = en;
        return _exact = d;
    }

    /// <summary>Усі ключі словника одним виразом: найдовші першими, лише цілими словами.</summary>
    private static Regex Phrases()
    {
        if (_phrases != null) return _phrases;
        const string letter = @"[Ѐ-ӿ'’ʼ]";
        var keys = Exact().Keys.Where(k => k.Length > 0 && HasCyrillic(k))
                               .OrderByDescending(k => k.Length).ThenBy(k => k, StringComparer.Ordinal);
        var sb = new StringBuilder();
        foreach (var k in keys)
        {
            if (sb.Length > 0) sb.Append('|');
            if (IsLetter(k[0])) sb.Append("(?<!").Append(letter).Append(')');
            sb.Append(Regex.Escape(k));
            if (IsLetter(k[^1])) sb.Append("(?!").Append(letter).Append(')');
        }
        return _phrases = new Regex(sb.ToString(), RegexOptions.CultureInvariant);
    }

    private static bool IsLetter(char c) => c is >= 'Ѐ' and <= 'ӿ' or '\'' or '’' or 'ʼ';

    // ---------------------------------------------------------------- написи звичайних елементів

    private sealed class Holder
    {
        public bool Hooked;
    }

    private static readonly ConditionalWeakTable<object, Holder> Originals = new();

    /// <summary>
    /// Перекладає написи форми та всіх вкладених елементів (Label, сторінки, звіти тільки для читання, меню, рядок стану)
    /// і стежить за новими: текст, записаний кодом українською, одразу показується поточною мовою.
    /// </summary>
    public static void Apply(Control root)
    {
        Walk(root);
    }

    /// <summary>Те саме для випадного меню (воно не входить у дерево елементів форми).</summary>
    public static void Apply(ToolStrip strip)
    {
        foreach (ToolStripItem it in strip.Items) AttachItem(it);
    }

    private static void Walk(Control c)
    {
        if (Translatable(c)) AttachControl(c);
        if (c is ToolStrip ts) Apply(ts);
        if (c is DataGridView grid)
            foreach (DataGridViewColumn col in grid.Columns) AttachColumn(col);
        if (c.ContextMenuStrip != null) Apply(c.ContextMenuStrip);
        var h = Originals.GetValue(c, _ => new Holder());
        if (!h.Hooked)
        {
            h.Hooked = true;
            c.ControlAdded += (_, e) => { if (e.Control != null) Walk(e.Control); };
        }
        foreach (Control ch in c.Controls) Walk(ch);
    }

    private static bool Translatable(Control c) => c switch
    {
        ThemedButton or ThemedCheck or ComboBox or NumericUpDown => false, // малюють переклад самі; списки — свої пункти
        TextBoxBase tb => tb.ReadOnly && tb.Multiline,
        Label or Form or GroupBox or TabPage or ButtonBase => true,
        _ => false,
    };

    private sealed class TextHolder
    {
        public string Original = "";
        public bool Busy;
    }

    private static readonly ConditionalWeakTable<object, TextHolder> Texts = new();

    private static void AttachControl(Control c)
    {
        if (!Texts.TryGetValue(c, out var h))
        {
            h = new TextHolder { Original = c.Text };
            Texts.Add(c, h);
            c.TextChanged += (_, _) =>
            {
                if (h.Busy) return;
                h.Original = c.Text;
                Show(c, h);
            };
        }
        Show(c, h);
    }

    private static void Show(Control c, TextHolder h)
    {
        string want = T(h.Original);
        if (c.Text == want) return;
        h.Busy = true;
        try { c.Text = want; }
        finally { h.Busy = false; }
    }

    private static void AttachItem(ToolStripItem it)
    {
        if (!Texts.TryGetValue(it, out var h))
        {
            h = new TextHolder { Original = it.Text ?? "" };
            Texts.Add(it, h);
            it.TextChanged += (_, _) =>
            {
                if (h.Busy) return;
                h.Original = it.Text ?? "";
                ShowItem(it, h);
            };
        }
        ShowItem(it, h);
        if (it is ToolStripDropDownItem dd)
            foreach (ToolStripItem sub in dd.DropDownItems) AttachItem(sub);
    }

    private static void ShowItem(ToolStripItem it, TextHolder h)
    {
        string want = T(h.Original);
        if (it.Text == want) return;
        h.Busy = true;
        try { it.Text = want; }
        finally { h.Busy = false; }
    }

    private static void AttachColumn(DataGridViewColumn col)
    {
        if (!Texts.TryGetValue(col, out var h))
        {
            h = new TextHolder { Original = col.HeaderText };
            Texts.Add(col, h);
        }
        col.HeaderText = T(h.Original);
    }

    private static void InvalidateAll(Control c)
    {
        c.Invalidate();
        if (c is ThemedCheck { AutoSize: true } chk)
        {
            // скинути збережений бажаний розмір (напис іншою мовою має іншу ширину)
            chk.AutoSize = false;
            chk.AutoSize = true;
        }
        foreach (Control ch in c.Controls) InvalidateAll(ch);
        if (c.Parent == null) c.PerformLayout();
    }
}
