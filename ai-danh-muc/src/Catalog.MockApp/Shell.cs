using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace Catalog.MockApp;

// =================================================================================================
// Thanh thông báo ở đầu vùng nội dung (xanh = thành công, cam = cảnh báo, đỏ = lỗi, xanh dương = thông tin).
// =================================================================================================
sealed class NoticeBar : Panel
{
    readonly Label _icon = new() { Dock = DockStyle.Left, Width = 34, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI Semibold", 12f) };
    readonly Label _text = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = new Font("Segoe UI", 10f), UseMnemonic = false };
    readonly Button _close = new() { Text = "✕", Dock = DockStyle.Right, Width = 40, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, TabStop = false };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 7000 };

    public NoticeBar()
    {
        Dock = DockStyle.Top;
        Height = 42;
        Visible = false;
        Padding = new Padding(8, 0, 4, 0);
        _close.FlatAppearance.BorderSize = 0;
        Controls.Add(_text);
        Controls.Add(_close);
        Controls.Add(_icon);
        _close.Click += (_, _) => Visible = false;
        _timer.Tick += (_, _) => { _timer.Stop(); Visible = false; };
    }

    public void Show(string text, NoticeKind kind)
    {
        var (back, fore, icon) = Theme.Notice(kind);
        BackColor = back; _text.ForeColor = fore; _icon.ForeColor = fore; _close.ForeColor = fore;
        _icon.Text = icon;
        _text.Text = text;
        // Không BringToFront: thanh dock Top phải nằm sau vùng trang (Dock Fill) trong thứ tự z, nếu không sẽ đè lên đầu trang (che số liệu KPI).
        Visible = true;
        _timer.Stop();
        if (kind is NoticeKind.Success or NoticeKind.Info) _timer.Start();   // lỗi / cảnh báo giữ đến khi tắt
    }
}

// =================================================================================================
// Thanh tiến trình gradient có vệt sáng chạy khi đang xử lý.
// =================================================================================================
sealed class GlowBar : Control
{
    readonly System.Windows.Forms.Timer _t = new() { Interval = 30 };
    int _value, _shine;
    bool _running;
    public Color From { get; set; } = Color.FromArgb(34, 211, 238);
    public Color To { get; set; } = Color.FromArgb(74, 222, 128);
    public Color Track { get; set; } = Color.FromArgb(31, 41, 55);

    public GlowBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        _t.Tick += (_, _) => { _shine = (_shine + 14) % (Width + 240); Invalidate(); };
    }

    public int Value { get => _value; set { _value = Math.Clamp(value, 0, 100); Invalidate(); } }
    public bool Running { get => _running; set { _running = value; _t.Enabled = value; Invalidate(); } }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var tb = new SolidBrush(Track)) g.FillRectangle(tb, ClientRectangle);
        int w = Width * _value / 100;
        if (w <= 0 || Height <= 0) return;
        var r = new Rectangle(0, 0, w, Height);
        using (var lb = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(2, Width), Height), From, To, LinearGradientMode.Horizontal))
            g.FillRectangle(lb, r);
        if (!_running) return;
        g.SetClip(r);
        int x = _shine - 120;
        using (var sb = new LinearGradientBrush(new Rectangle(x, 0, 120, Height), Color.FromArgb(0, Color.White), Color.FromArgb(160, Color.White), LinearGradientMode.Horizontal))
        {
            sb.SetBlendTriangularShape(0.5f);
            g.FillRectangle(sb, x, 0, 120, Height);
        }
        g.ResetClip();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _t.Dispose();
        base.Dispose(disposing);
    }
}

// =================================================================================================
// Thẻ "Tạo danh mục": nút thao tác + tiến trình (thanh %, bước hiện tại, thời gian, chuỗi bước ✓ ▶ ○).
// =================================================================================================
sealed class JobPanel : Panel
{
    /// <summary>Mốc progress mà pipeline báo khi bắt đầu mỗi bước (CatalogPipeline.Report).</summary>
    public static readonly (int at, string label)[] Steps =
    {
        (2, "HĐ đầu ra"), (25, "HĐ đầu vào"), (40, "Lọc & gom"), (45, "Khung danh mục"), (50, "Phân loại"),
        (75, "Gộp trùng"), (82, "Rà soát cây"), (87, "Lắp cây"), (90, "Đối tác"), (95, "Lưu"),
    };

    /// <summary>Trạng thái bước i: 0 chờ · 1 đang chạy · 2 xong · 3 lỗi.</summary>
    public static int StepState(int i, int progress, bool failed)
    {
        int next = i + 1 < Steps.Length ? Steps[i + 1].at : 100;
        if (progress >= next || (progress >= 100 && !failed)) return 2;
        if (progress >= Steps[i].at) return failed ? 3 : 1;
        return 0;
    }

    public static string StepIcon(int state) => state switch { 2 => "✓ ", 1 => "▶ ", 3 => "✖ ", _ => "○ " };

    public readonly Button Create = Theme.PrimaryButton("⚡  Tạo danh mục tự động");
    public readonly Button Reload = Theme.SecondaryButton("↻  Tải lại");
    /// <summary>Mỗi kỳ hạch toán: chỉ xử lý HĐ mới, áp danh mục + thói quen sẵn có.</summary>
    public readonly Button UpdateInvoices = Theme.SecondaryButton("⟳  Cập nhật hóa đơn mới");
    readonly Label _summary = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(14, 9, 0, 0), UseMnemonic = false };
    readonly Panel _progress = new() { Dock = DockStyle.Top, Height = 94, Visible = false, Padding = new Padding(0, 10, 0, 0) };
    readonly Label _step = new() { Dock = DockStyle.Left, AutoSize = true, Font = Theme.Bold, UseMnemonic = false };
    readonly Label _pct = new() { Dock = DockStyle.Right, AutoSize = true, ForeColor = Theme.Muted, Font = new Font("Segoe UI Semibold", 10f) };
    readonly GlowBar _bar = new()
    {
        Dock = DockStyle.Top, Height = 10,
        From = Color.FromArgb(11, 79, 156), To = Color.FromArgb(20, 184, 166), Track = Color.FromArgb(229, 231, 235),
    };
    readonly FlowLayoutPanel _steps = new() { Dock = DockStyle.Top, Height = 30, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
    readonly Label[] _stepLabels;
    readonly Stopwatch _clock = new();

    public TimeSpan Elapsed => _clock.Elapsed;

    public JobPanel()
    {
        Dock = DockStyle.Top;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = Color.White;
        Padding = new Padding(18, 12, 18, 12);
        Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Theme.Border, ButtonBorderStyle.Solid);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = false };
        actions.Controls.AddRange(new Control[] { Create, UpdateInvoices, Reload, _summary });
        UpdateInvoices.Margin = new Padding(8, 0, 0, 0);
        Reload.Margin = new Padding(8, 0, 0, 0);

        var line = new Panel { Dock = DockStyle.Top, Height = 26 };
        line.Controls.Add(_pct);
        line.Controls.Add(_step);
        _stepLabels = Steps.Select(s => new Label { AutoSize = true, Text = "○ " + s.label, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(0, 0, 14, 0), UseMnemonic = false }).ToArray();
        _steps.Controls.AddRange(_stepLabels);
        _progress.Controls.Add(_steps);
        _progress.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 2 });
        _progress.Controls.Add(_bar);
        _progress.Controls.Add(line);

        Controls.Add(_progress);
        Controls.Add(actions);
    }

    public void SetSummary(string text) => _summary.Text = text;

    public void Start()
    {
        _clock.Restart();
        _progress.Visible = true;
        Create.Enabled = false;
        Create.Text = "⏳  Đang tạo danh mục…";
        _bar.Running = true;
        Render(0, "Đang gửi yêu cầu…", failed: false);
    }

    public void ShowJob(JobView j) => Render(j.Progress, j.Step, failed: j.State == "Failed");

    public void Finish(bool ok)
    {
        _clock.Stop();
        _bar.Running = false;
        Create.Enabled = true;
        Create.Text = "⚡  Tạo danh mục tự động";
        if (!ok) _step.ForeColor = Theme.Danger;
    }

    void Render(int progress, string step, bool failed)
    {
        _bar.Value = progress;
        _step.ForeColor = failed ? Theme.Danger : progress >= 100 ? Theme.Ok : Theme.Brand;
        _step.Text = failed ? "✖  " + step : progress >= 100 ? "✓  Hoàn tất" : "▶  " + step;
        _pct.Text = $"{progress}%  ·  {_clock.Elapsed:mm\\:ss}";
        for (int i = 0; i < Steps.Length; i++)
        {
            int st = StepState(i, progress, failed);
            var l = _stepLabels[i];
            l.Text = StepIcon(st) + Steps[i].label;
            l.ForeColor = st switch { 2 => Theme.Ok, 1 => Theme.Brand, 3 => Theme.Danger, _ => Theme.Muted };
            l.Font = st is 1 or 3 ? new Font("Segoe UI Semibold", 8.75f) : Theme.Small;
        }
    }
}

// =================================================================================================
// Phân loại dòng nhật ký để tô màu (dùng chung cho nhật ký và console toàn màn hình).
// =================================================================================================
static class LogStyle
{
    public enum K { Info, Step, Source, Ai, Warn, Error, Done, Banner }

    public static K Of(string m)
    {
        var t = m.TrimStart();
        if (t.StartsWith('═')) return K.Banner;
        if (t.StartsWith('✖')) return K.Error;
        if (t.StartsWith('⚠') || t.Contains(" ⚠")) return K.Warn;
        if (t.StartsWith('▶')) return K.Step;
        if (t.StartsWith("[agent")) return K.Ai;
        if (t.StartsWith('✓') || t.StartsWith("Xong") || t.StartsWith("Hoàn tất") || t.StartsWith("Đã tạo job")) return K.Done;
        if (t.StartsWith("WinInvoice") || t.StartsWith("HĐĐV") || t.Contains("HĐ hợp lệ") || t.StartsWith("Khung:") ||
            t.StartsWith("Gộp") || t.StartsWith("Agent") || t.StartsWith("Áp dụng")) return K.Source;
        return K.Info;
    }

    public static (Color color, bool bold) Light(K k) => k switch
    {
        K.Step => (Theme.Brand, true),
        K.Source => (Theme.Teal, false),
        K.Ai => (Theme.Purple, false),
        K.Warn => (Theme.Warn, false),
        K.Error => (Theme.Danger, true),
        K.Done or K.Banner => (Theme.Ok, true),
        _ => (Color.FromArgb(55, 65, 81), false),
    };
}

// =================================================================================================
// Nhật ký xử lý (tô màu theo loại dòng, thu gọn được, mở toàn màn hình).
// =================================================================================================
sealed class LogPanel : Panel
{
    readonly RichTextBox _box = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Color.White,
        Font = Theme.Mono(9.5f), DetectUrls = false, ScrollBars = RichTextBoxScrollBars.Vertical, WordWrap = false, TabStop = false,
    };
    readonly Font _boldFont = Theme.Mono(9.5f, FontStyle.Bold);
    readonly Label _title = new() { Text = "Nhật ký xử lý", Dock = DockStyle.Left, AutoSize = true, ForeColor = Theme.Muted, Padding = new Padding(0, 6, 0, 0) };
    readonly Button _full = Theme.SecondaryButton("⛶  Toàn màn hình (F11)");
    readonly Button _toggle = Theme.SecondaryButton("Thu gọn");
    readonly Button _copy = Theme.SecondaryButton("Sao chép");
    readonly List<(DateTime at, string msg)> _history = new();
    const int Expanded = 190, Collapsed = 34;

    public IReadOnlyList<(DateTime at, string msg)> History => _history;
    public event Action<DateTime, string>? LineAdded;
    public event Action? Cleared;
    public event Action? FullscreenRequested;

    public LogPanel()
    {
        Dock = DockStyle.Bottom;
        Height = Expanded;
        BackColor = Theme.Bg;
        Padding = new Padding(16, 4, 16, 8);
        var head = new Panel { Dock = DockStyle.Top, Height = 30 };
        foreach (var b in new[] { _toggle, _copy, _full }) { b.Dock = DockStyle.Right; b.Padding = new Padding(6, 0, 6, 0); }
        head.Controls.Add(_title);
        head.Controls.Add(_toggle);
        head.Controls.Add(_copy);
        head.Controls.Add(_full);
        var frame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 8, 6, 6), BackColor = Color.White };
        frame.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, frame.ClientRectangle, Theme.Border, ButtonBorderStyle.Solid);
        frame.Controls.Add(_box);
        Controls.Add(frame);
        Controls.Add(head);
        frame.BringToFront();
        _toggle.Click += (_, _) => SetExpanded(Height <= Collapsed);
        SetExpanded(false);   // rảnh thì thu gọn cho vùng nội dung rộng; chạy job thì MainForm mở ra
        _copy.Click += (_, _) => { if (_box.TextLength > 0) Clipboard.SetText(_box.Text); };
        _full.Click += (_, _) => FullscreenRequested?.Invoke();
    }

    public void SetExpanded(bool expanded)
    {
        Height = expanded ? Expanded : Collapsed;
        _toggle.Text = expanded ? "Thu gọn" : "Mở rộng";
    }

    public void Clear()
    {
        _history.Clear();
        _box.Clear();
        _title.Text = "Nhật ký xử lý";
        Cleared?.Invoke();
    }

    public void Append(DateTime at, string message)
    {
        _history.Add((at, message));
        Write($"{at:HH:mm:ss}  ", Theme.Muted, false);
        var (color, bold) = LogStyle.Light(LogStyle.Of(message));
        Write(message + Environment.NewLine, color, bold);
        _box.SelectionStart = _box.TextLength;
        _box.ScrollToCaret();
        _title.Text = $"Nhật ký xử lý ({_history.Count})";
        LineAdded?.Invoke(at, message);
    }

    void Write(string text, Color color, bool bold)
    {
        _box.SelectionStart = _box.TextLength;
        _box.SelectionLength = 0;
        _box.SelectionColor = color;
        _box.SelectionFont = bold ? _boldFont : _box.Font;
        _box.AppendText(text);
    }
}
