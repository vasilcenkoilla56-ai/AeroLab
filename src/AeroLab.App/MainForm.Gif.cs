using AeroLab.App.Ui;
using AeroLab.App.Rendering;

namespace AeroLab.App;

/// <summary>Запис анімацій потоку (2D-поле LBM і 3D-труба) у GIF.</summary>
public sealed partial class MainForm
{
    private Button _btnGif2D = null!, _btnGif3D = null!;
    private CheckBox _chkGifOrbit = null!;
    private GifRecorder? _gif2D, _gif3D;
    private readonly System.Windows.Forms.Timer _gif3DTimer = new() { Interval = 120 };

    private Button MakeGifButton() => Btn("● Запис GIF", S(130));

    private void WireGif()
    {
        _btnGif2D.Click += async (_, _) => await ToggleGif2DAsync();
        _btnGif3D.Click += async (_, _) => await ToggleGif3DAsync();
        _gif3DTimer.Tick += (_, _) => CaptureGif3D();
        FormClosing += (_, _) => { _gif3DTimer.Stop(); _gif2D?.Dispose(); _gif3D?.Dispose(); };
    }

    private async Task ToggleGif2DAsync()
    {
        if (_gif2D == null)
        {
            if (_lbm == null || _lbmCts == null || _lbmCts.IsCancellationRequested)
            {
                MessageBox.Show(this, Lang.T("Запустіть аеротрубу LBM (розділ 4) — кадри знімаються з кожного нового знімка поля."),
                                "AeroLab", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _gif2D = new GifRecorder(800, 500, 8);
            _tabs.SelectedTab = _tabField;
            if (_cmbFieldSource.SelectedIndex != 1) _cmbFieldSource.SelectedIndex = 1;
            _btnGif2D.Text = "■ Зберегти GIF";
            return;
        }
        var rec = _gif2D;
        _gif2D = null;
        _btnGif2D.Text = "● Запис GIF";
        await SaveGifAsync(rec, "aerolab_flow2d.gif");
    }

    private void CaptureGif2D()
    {
        var rec = _gif2D;
        if (rec == null) return;
        using var bmp = _fieldView.RenderToBitmap(rec.Width, rec.Height);
        rec.Add(bmp);
        _btnGif2D.Text = $"■ Зберегти GIF ({rec.Frames})";
        if (rec.Full) _ = ToggleGif2DAsync();
    }

    private async Task ToggleGif3DAsync()
    {
        if (_gif3D == null)
        {
            _gif3D = new GifRecorder(720, 450, 12);
            _tabs.SelectedTab = _tab3D;
            _btnGif3D.Text = "■ Зберегти GIF";
            _gif3DTimer.Start();
            return;
        }
        _gif3DTimer.Stop();
        var rec = _gif3D;
        _gif3D = null;
        _btnGif3D.Text = "● Запис GIF";
        await SaveGifAsync(rec, "aerolab_tunnel3d.gif");
    }

    private void CaptureGif3D()
    {
        var rec = _gif3D;
        if (rec == null) return;
        if (_chkGifOrbit.Checked) _view3D.Orbit(0.035);
        using var bmp = _view3D.RenderToBitmap(rec.Width, rec.Height);
        rec.Add(bmp);
        _btnGif3D.Text = $"■ Зберегти GIF ({rec.Frames})";
        if (rec.Full) _ = ToggleGif3DAsync();
    }

    private async Task SaveGifAsync(GifRecorder rec, string name)
    {
        try
        {
            if (rec.Frames == 0) { rec.Dispose(); _status.Text = "GIF: кадрів не записано."; return; }
            _status.Text = $"GIF: кодування {rec.Frames} кадрів…";
            string temp = await rec.FinishAsync();
            if (AskSave("GIF-анімація (*.gif)|*.gif", name) is { } path)
            {
                File.Move(temp, path, overwrite: true);
                Saved(path);
            }
            else
            {
                File.Delete(temp);
                _status.Text = "GIF не збережено.";
            }
        }
        catch (Exception ex) { ShowError(ex); }
    }
}
