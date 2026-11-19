using Catalog.Core;

namespace Catalog.MockApp;

/// <summary>
/// Console toàn màn hình (F11): nhật ký chạy chữ kiểu terminal, tô màu theo loại dòng, thanh glow, chuỗi bước, banner kết quả.
/// Phím: ESC / F11 thoát · R phát lại · SPACE tạm dừng cuộn · + / − cỡ chữ.
/// </summary>
sealed class ConsoleForm : Form
{
    static readonly Color Bg0 = Color.FromArgb(8, 12, 22), Bg1 = Color.FromArgb(15, 22, 38), Dim = Color.FromArgb(100, 116, 139),
        Text0 = Color.FromArgb(226, 232, 240), Cyan = Color.FromArgb(34, 211, 238), Green = Color.FromArgb(74, 222, 128),
        Red = Color.FromArgb(248, 113, 113), Amber = Color.FromArgb(251, 191, 36), Violet = Color.FromArgb(192, 132, 252),
        Blue = Color.FromArgb(96, 165, 250), Mint = Color.FromArgb(52, 211, 153);

    readonly RichTextBox _box = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Bg0, ForeColor = Text0,
        DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical, WordWrap = true, TabStop = false,
    };
    readonly Label _live = new() { Text = "● LIVE", Dock = DockStyle.Right, AutoSize = true, ForeColor = Red, Padding = new Padding(0, 6, 0, 0) };
    readonly Label _mst = new() { Dock = DockStyle.Right, AutoSize = true, ForeColor = Dim, Padding = new Padding(0, 8, 24, 0) };
    readonly Label _step = new() { Dock = DockStyle.Fill, ForeColor = Text0, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI Semibold", 16f), Text = "Đang chờ job…", UseMnemonic = false };
    readonly Label _pct = new() { Dock = DockStyle.Right, AutoSize = true, ForeColor = Cyan, Text = "0%" };
    readonly Label _clock = new() { Dock = DockStyle.Right, AutoSize = true, ForeColor = Dim, Padding = new Padding(0, 14, 20, 0), Text = "00:00" };
    readonly Label _foot = new() { Dock = DockStyle.Fill, ForeColor = Dim, TextAlign = ContentAlignment.MiddleLeft };
    readonly Label _count = new() { Dock = DockStyle.Right, AutoSize = true, ForeColor = Dim, Padding = new Padding(0, 9, 0, 0) };
    readonly GlowBar _bar = new() { Dock = DockStyle.Top, Height = 12 };
    readonly FlowLayoutPanel _steps = new() { Dock = DockStyle.Top, Height = 36, WrapContents = false, Padding = new Padding(0, 12, 0, 0) };
    readonly Label[] _stepLabels;
    readonly Queue<(DateTime at, string msg)> _queue = new();
    readonly List<(DateTime at, string msg)> _extra = new();
    readonly Func<IReadOnlyList<(DateTime at, string msg)>> _history;
    readonly System.Windows.Forms.Timer _typer = new() { Interval = 15 };
    readonly System.Windows.Forms.Timer _blink = new() { Interval = 500 };
    Font _font, _bold;
    float _size = 12f;
    string? _typing;
    int _pos, _lines;
    Color _color;
    bool _isBold, _paused, _blinkOn, _done;

    public ConsoleForm(string mst, Func<IReadOnlyList<(DateTime at, string msg)>> history)
    {
        _history = history;
        Text = "AI Catalog — Live console";
        FormBorderStyle = FormBorderStyle.None;
        WindowState = FormWindowState.Maximized;
        BackColor = Bg0;
        KeyPreview = true;
        DoubleBuffered = true;
        _font = Theme.Mono(_size);
        _bold = Theme.Mono(_size, FontStyle.Bold);
        _box.Font = _font;

        // ----- Đầu trang -----
        var header = new Panel { Dock = DockStyle.Top, Height = 172, BackColor = Bg1, Padding = new Padding(32, 18, 32, 8) };
        var top = new Panel { Dock = DockStyle.Top, Height = 36 };
        var title = new Label { Text = "◆ WININVOICE · AI CATALOG — LIVE", Dock = DockStyle.Left, AutoSize = true, ForeColor = Cyan, Font = Theme.Mono(16f, FontStyle.Bold) };
        _live.Font = Theme.Mono(12f, FontStyle.Bold);
        _mst.Font = Theme.Mono(11f);
        _mst.Text = string.IsNullOrWhiteSpace(mst) ? "" : "MST " + mst;
        top.Controls.Add(title);
        top.Controls.Add(_mst);
        top.Controls.Add(_live);
        var mid = new Panel { Dock = DockStyle.Top, Height = 54 };
        _pct.Font = Theme.Mono(28f, FontStyle.Bold);
        _clock.Font = Theme.Mono(14f);
        mid.Controls.Add(_step);
        mid.Controls.Add(_clock);
        mid.Controls.Add(_pct);
        _stepLabels = JobPanel.Steps.Select(s => new Label { AutoSize = true, Text = "○ " + s.label, ForeColor = Dim, Font = Theme.Mono(10f), Margin = new Padding(0, 0, 22, 0), UseMnemonic = false }).ToArray();
        _steps.Controls.AddRange(_stepLabels);
        header.Controls.Add(_steps);
        header.Controls.Add(_bar);
        header.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 8 });
        header.Controls.Add(mid);
        header.Controls.Add(top);

        // ----- Chân trang -----
        var footer = new Panel { Dock = DockStyle.Bottom, Height = 38, BackColor = Bg1, Padding = new Padding(32, 0, 32, 0) };
        _foot.Font = Theme.Mono(10f);
        _count.Font = Theme.Mono(10f);
        footer.Controls.Add(_foot);
        footer.Controls.Add(_count);
        UpdateFooter();

        var body = new Panel { Dock = DockStyle.Fill, BackColor = Bg0, Padding = new Padding(32, 16, 24, 12) };
        body.Controls.Add(_box);
        Controls.Add(body);
        Controls.Add(footer);
        Controls.Add(header);
        body.BringToFront();

        _typer.Tick += (_, _) => TypeTick();
        _blink.Tick += (_, _) => Blink();
        KeyDown += OnKey;
        Shown += (_, _) => { foreach (var h in _history()) _queue.Enqueue(h); _typer.Start(); _blink.Start(); ActiveControl = null; };
        FormClosed += (_, _) => { _typer.Dispose(); _blink.Dispose(); };
    }

    // ---------------- API cho MainForm ----------------

    public void Feed(DateTime at, string msg) => _queue.Enqueue((at, msg));

    public void Reset()
    {
        _queue.Clear(); _extra.Clear(); _typing = null; _lines = 0; _done = false;
        _box.Clear();
        _bar.Value = 0; _bar.Running = true;
        _live.Text = "● LIVE"; _live.ForeColor = Red;
        _step.Text = "Đang gửi yêu cầu…"; _step.ForeColor = Text0;
        UpdateFooter();
    }

    public void SetJob(JobView j, TimeSpan elapsed)
    {
        bool failed = j.State == "Failed";
        _bar.Value = j.Progress;
        _bar.Running = !j.Done;
        _pct.Text = $"{j.Progress}%";
        _pct.ForeColor = failed ? Red : j.Progress >= 100 ? Green : Cyan;
        _clock.Text = elapsed.ToString(@"mm\:ss");
        _step.Text = failed ? "✖  " + j.Step : j.Progress >= 100 ? "✓  Hoàn tất" : "▶  " + j.Step;
        _step.ForeColor = failed ? Red : j.Progress >= 100 ? Green : Text0;
        for (int i = 0; i < JobPanel.Steps.Length; i++)
        {
            int st = JobPanel.StepState(i, j.Progress, failed);
            _stepLabels[i].Text = JobPanel.StepIcon(st) + JobPanel.Steps[i].label;
            _stepLabels[i].ForeColor = st switch { 2 => Green, 1 => Cyan, 3 => Red, _ => Dim };
        }
    }

    public void Finish(bool ok, CatalogStats? s, string? error)
    {
        _done = true;
        _bar.Running = false;
        if (ok) _bar.Value = 100;
        _live.Text = ok ? "● DONE" : "● FAILED";
        _live.ForeColor = ok ? Green : Red;
        var now = DateTime.Now;
        var line = new string('═', 72);
        var banner = ok && s != null
            ? $"✓ HOÀN TẤT — {s.Products} sản phẩm · {s.Categories} nhóm · {s.Partners} đối tác · {s.AiCalls} lần gọi AI · " +
              $"{(s.PromptTokens + s.CompletionTokens) / 1000.0:0.#}k token · {s.DurationSeconds:0.#} giây"
            : "✖ LỖI — " + error;
        foreach (var m in new[] { line, banner, line }) { _extra.Add((now, m)); _queue.Enqueue((now, m)); }
    }

    // ---------------- Hiệu ứng ----------------

    void TypeTick()
    {
        if (_typing is null)
        {
            if (_queue.Count == 0) return;
            var (at, msg) = _queue.Dequeue();
            var k = LogStyle.Of(msg);
            Write($"{at:HH:mm:ss}  ", Dim, false);
            (_color, _isBold) = Style(k);
            _typing = Prefix(k) + msg.TrimStart() + "\n";
            _pos = 0;
        }
        // Tăng tốc khi đang dồn nhiều dòng để luôn bắt kịp log thật.
        int n = Math.Clamp(2 + _queue.Count * 6, 2, 600);
        var chunk = _typing.Substring(_pos, Math.Min(n, _typing.Length - _pos));
        Write(chunk, _color, _isBold);
        _pos += chunk.Length;
        if (_pos >= _typing.Length) { _typing = null; _lines++; UpdateFooter(); }
    }

    static string Prefix(LogStyle.K k) => k switch
    {
        LogStyle.K.Ai => "◆ ", LogStyle.K.Source => "› ", LogStyle.K.Info => "  ", _ => "",
    };

    static (Color, bool) Style(LogStyle.K k) => k switch
    {
        LogStyle.K.Step => (Blue, true),
        LogStyle.K.Source => (Mint, false),
        LogStyle.K.Ai => (Violet, false),
        LogStyle.K.Warn => (Amber, false),
        LogStyle.K.Error => (Red, true),
        LogStyle.K.Done => (Green, true),
        LogStyle.K.Banner => (Cyan, true),
        _ => (Text0, false),
    };

    void Write(string text, Color color, bool bold)
    {
        _box.SelectionStart = _box.TextLength;
        _box.SelectionLength = 0;
        _box.SelectionColor = color;
        _box.SelectionFont = bold ? _bold : _font;
        _box.AppendText(text);
        if (_paused) return;
        _box.SelectionStart = _box.TextLength;
        _box.ScrollToCaret();
    }

    void Blink()
    {
        _blinkOn = !_blinkOn;
        if (!_done) _live.ForeColor = _blinkOn ? Red : Color.FromArgb(110, 40, 48);
    }

    void UpdateFooter()
    {
        _foot.Text = "ESC / F11  thoát    ·    R  phát lại    ·    SPACE  " + (_paused ? "tiếp tục cuộn" : "tạm dừng cuộn") + "    ·    + / −  cỡ chữ";
        _count.Text = $"{_lines} dòng";
    }

    void Replay()
    {
        _queue.Clear();
        _typing = null;
        _lines = 0;
        _box.Clear();
        foreach (var h in _history()) _queue.Enqueue(h);
        foreach (var x in _extra) _queue.Enqueue(x);
        UpdateFooter();
    }

    void Zoom(float delta)
    {
        _size = Math.Clamp(_size + delta, 8f, 24f);
        _font = Theme.Mono(_size);
        _bold = Theme.Mono(_size, FontStyle.Bold);
        _box.SelectAll();
        _box.SelectionFont = _font;
        _box.Select(_box.TextLength, 0);
        _box.Font = _font;
    }

    void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Escape: case Keys.F11: Close(); break;
            case Keys.R: Replay(); break;
            case Keys.Space: _paused = !_paused; UpdateFooter(); break;
            case Keys.Oemplus: case Keys.Add: Zoom(1); break;
            case Keys.OemMinus: case Keys.Subtract: Zoom(-1); break;
            default: return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }
}
