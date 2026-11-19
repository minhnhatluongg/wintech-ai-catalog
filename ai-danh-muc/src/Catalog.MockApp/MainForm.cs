using Catalog.Core;

namespace Catalog.MockApp;

/// <summary>
/// Giả lập 1 menu trên quanly.wininvoice.vn: thanh trên (thương hiệu + doanh nghiệp), menu trái, nội dung bên phải.
/// Mọi thao tác đi qua HTTP tới Catalog API — đúng như web sẽ làm.
/// </summary>
public sealed class MainForm : Form
{
    readonly AppSettings _s = AppSettings.Load();
    readonly ApiClient _api;
    readonly Panel _pageHost = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(16, 12, 16, 8) };
    readonly Panel _pageFrame = new() { Dock = DockStyle.Fill, BackColor = Theme.Bg, Padding = new Padding(0, 10, 0, 0) };
    readonly NoticeBar _notice = new();
    readonly JobPanel _job = new();
    readonly LogPanel _log = new();
    readonly Label _company = new() { Dock = DockStyle.Right, AutoSize = false, Width = 560, TextAlign = ContentAlignment.MiddleRight, ForeColor = Color.White, Padding = new Padding(0, 0, 16, 0), Font = new Font("Segoe UI", 10f) };
    readonly Label _apiDot = new() { Dock = DockStyle.Right, AutoSize = false, Width = 110, TextAlign = ContentAlignment.MiddleRight, ForeColor = Color.FromArgb(190, 210, 235), Text = "● API ?" };
    readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 700 };
    readonly Dictionary<string, Button> _navButtons = new();
    readonly ProductsPage _products;
    readonly PartnersPage _partners;
    readonly ReviewsPage _reviews;
    readonly LabelsPage _labels;
    string _jobMode = "full";
    readonly SettingsPage _settings;
    string _current = "";
    Guid? _jobId;
    int _logCount;
    bool _polling;
    ConsoleForm? _console;
    JobView? _lastJob;
    CatalogSnapshot? _lastSnap;

    public MainForm()
    {
        Text = "WinInvoice · Quản lý (mock) — Danh mục tự động bằng AI";
        Size = new Size(1400, 900);
        WindowState = FormWindowState.Maximized;
        MinimumSize = new Size(1100, 680);
        StartPosition = FormStartPosition.CenterScreen;
        Font = Theme.Base;
        BackColor = Theme.Bg;
        _api = new ApiClient(_s);

        _products = new ProductsPage(_api, () => _s.Mst, Notify);
        _partners = new PartnersPage(key => _api.RefreshPartnerAsync(_s.Mst, key), SetStatus);
        _products.Edited += snap =>
        {
            _partners.Bind(snap);
            _job.SetSummary($"Bản hiện tại: {snap.GeneratedAt:dd/MM/yyyy HH:mm} · {snap.Stats.Products} sản phẩm · {snap.Partners.Count} đối tác · {snap.Edits.Count} chỉnh sửa thủ công");
        };
        _reviews = new ReviewsPage(_api, () => _s.Mst, Notify);
        _reviews.Decided += snap => { _products.Bind(snap); _partners.Bind(snap); SetPending(snap); };
        _reviews.GoToProduct += async code => { await NavigateAsync("products"); _products.ShowProduct(code); };
        _reviews.PendingChanged += SetPendingCount;
        _products.Edited += SetPending;
        _labels = new LabelsPage(_api, () => _s.Mst, Notify);
        _labels.PendingChanged += n => { if (_navButtons.TryGetValue("labels", out var lb)) lb.Text = "   🏷  Duyệt nhãn thuế" + (n > 0 ? $"  ({n})" : ""); };
        _labels.FetchRequested += (from, to) => CreateAsync("masterdata", from, to);
        _labels.CatalogFromPeriodRequested += (from, to) => CreateAsync("incremental", from, to, stored: true);
        _settings = new SettingsPage(_s, () => _api.HealthAsync(), Notify);
        _settings.Saved += UpdateHeader;
        _settings.HealthChecked += ok => SetApiDot(ok);

        // ----- Thanh trên -----
        var header = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Theme.Brand };
        var brand = new Label { Text = "  WinInvoice   |   Quản lý hóa đơn điện tử", Dock = DockStyle.Left, AutoSize = false, Width = 480,
                                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.White, Font = new Font("Segoe UI Semibold", 13f) };
        header.Controls.Add(_company);
        header.Controls.Add(_apiDot);
        header.Controls.Add(brand);

        // ----- Menu trái -----
        var nav = new Panel { Dock = DockStyle.Left, Width = 240, BackColor = Theme.Nav, Padding = new Padding(0, 8, 0, 0) };
        var navItems = new (string key, string text, bool section)[]
        {
            ("", "HỆ THỐNG", true), ("settings", "⚙  Kết nối & tài khoản", false),
            ("", "DANH MỤC TỰ ĐỘNG (AI)", true), ("products", "📦  Danh mục sản phẩm", false), ("reviews", "🧠  Chờ duyệt thay đổi", false),
            ("partners", "🏢  Danh mục đối tác", false),
            ("", "MASTER DATA THUẾ (AI)", true), ("labels", "🏷  Duyệt nhãn thuế", false),
        };
        foreach (var (key, text, section) in navItems.Reverse())   // Dock = Top xếp ngược
        {
            if (section)
            {
                nav.Controls.Add(new Label { Text = "   " + text, Dock = DockStyle.Top, Height = 36, ForeColor = Theme.Muted, TextAlign = ContentAlignment.BottomLeft, Font = new Font("Segoe UI Semibold", 8.5f) });
                continue;
            }
            var b = new Button { Text = "   " + text, Dock = DockStyle.Top, Height = 42, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand, BackColor = Theme.Nav };
            b.FlatAppearance.BorderSize = 0;
            b.Click += async (_, _) => await NavigateAsync(key);
            _navButtons[key] = b;
            nav.Controls.Add(b);
        }

        // ----- Vùng nội dung: thông báo → thẻ tạo danh mục → trang → nhật ký -----
        _pageHost.Controls.Add(_pageFrame);
        _pageHost.Controls.Add(_job);
        _pageHost.Controls.Add(_notice);
        _pageFrame.BringToFront();

        var statusBar = new StatusStrip { BackColor = Color.White };
        statusBar.Items.Add(_status);

        Controls.Add(_pageHost);
        Controls.Add(_log);
        Controls.Add(nav);
        Controls.Add(header);
        Controls.Add(statusBar);
        _pageHost.BringToFront();

        _job.Create.Click += async (_, _) => await CreateAsync("full");
        _job.UpdateInvoices.Click += async (_, _) => await CreateAsync("incremental");
        _job.Reload.Click += async (_, _) => { await LoadCatalogAsync(); Notify("Đã tải lại danh mục.", NoticeKind.Info); };
        _poll.Tick += async (_, _) => await PollAsync();

        // Console toàn màn hình: F11 hoặc nút "⛶ Toàn màn hình" ở nhật ký.
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.F11) { OpenConsole(); e.Handled = true; } };
        _log.FullscreenRequested += OpenConsole;
        _log.LineAdded += (at, m) => _console?.Feed(at, m);
        _log.Cleared += () => _console?.Reset();

        // "&" trong chữ (VD "Kết nối & tài khoản", "Thiết bị & vật tư") không phải phím tắt.
        foreach (Control c in new Control[] { this, _products, _partners, _settings, _reviews, _labels }) NoMnemonic(c);

        UpdateHeader();
        Shown += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_s.Mst))
            {
                await NavigateAsync("settings");
                Notify("Chào bạn! Nhập thông tin kết nối hoặc bấm \"Nạp từ file tài khoản…\", rồi bấm Lưu.", NoticeKind.Info);
            }
            else
            {
                await NavigateAsync("products");
                await _settings.CheckAsync(silent: true);
            }
            if (Environment.GetEnvironmentVariable("CATALOG_MOCK_DEMO") == "1") RunDemo();
        };
    }

    /// <summary>Chỉ để dev xem hiệu ứng console (biến môi trường CATALOG_MOCK_DEMO=1): phát lại một log job mẫu, không gọi API.</summary>
    void RunDemo()
    {
        var lines = new (int pct, string step, string msg)[]
        {
            (2, "Lấy 500 hóa đơn đầu ra gần nhất (WinInvoice)", "▶ Lấy 500 hóa đơn đầu ra gần nhất (WinInvoice)"),
            (8, "", "WinInvoice 02/11/2026–16/11/2026: 103 HĐ (cộng dồn 103 hợp lệ)"),
            (14, "", "WinInvoice 18/10/2026–01/11/2026: 70 HĐ (cộng dồn 173 hợp lệ)"),
            (25, "Lấy hóa đơn đầu vào 3 tháng gần nhất (HĐĐV)", "▶ Lấy hóa đơn đầu vào 3 tháng gần nhất (HĐĐV)"),
            (30, "", "HĐĐV 07/11/2026–16/11/2026: 32 HĐ (cộng dồn 32 hợp lệ)"),
            (36, "", "HĐĐV: dòng hàng của 120/200 HĐ — 98 có sẵn trong cache, 22 cần gọi (≈ 1 phút)"),
            (40, "Lọc hóa đơn, gom trùng mặt hàng, dựng danh mục đối tác (code)", "▶ Lọc hóa đơn, gom trùng mặt hàng, dựng danh mục đối tác (code)"),
            (43, "", "700 HĐ hợp lệ (bỏ 2 hủy, 1 bị thay thế; 4 HĐ điều chỉnh không tạo sản phẩm) → 1.148 dòng → 274 nhóm mặt hàng, 343 đối tác."),
            (45, "Agent 1: dựng khung danh mục — LLM (Nexa-1.8)", "▶ Agent 1: dựng khung danh mục — LLM (Nexa-1.8)"),
            (47, "", "  [agent1_profiler] lượt 1: 4.120 token vào, 910 token ra (tool_calls)"),
            (50, "Agent 2: chuẩn hóa + phân loại 274 mặt hàng (3 batch)", "▶ Agent 2: chuẩn hóa + phân loại 274 mặt hàng (3 batch)"),
            (58, "", "  [agent2_classifier] lượt 1: 9.870 token vào, 6.210 token ra (tool_calls)"),
            (66, "", "  [agent2_classifier] lượt 1: 9.420 token vào, 5.980 token ra (tool_calls)"),
            (75, "Gộp mặt hàng trùng (code + Agent 3)", "▶ Gộp mặt hàng trùng (code + Agent 3)"),
            (78, "", "Gộp theo tên chuẩn trùng khớp (code): 41 mặt hàng. 9 cụm nghi trùng → Agent 3 gộp thêm 6 mặt hàng."),
            (82, "Agent 4: rà soát cây danh mục", "▶ Agent 4: rà soát cây danh mục"),
            (85, "", "⚠ Agent 4: bỏ qua thay đổi cho nhóm không tồn tại 'C17'."),
            (90, "Agent 5: phân loại đối tác", "▶ Agent 5: phân loại đối tác"),
            (95, "Kiểm tra và lưu danh mục", "▶ Kiểm tra và lưu danh mục"),
            (100, "Hoàn tất", "Xong: 214 sản phẩm / 21 nhóm, 343 đối tác, 11 lần gọi AI (98.400 + 18.200 token), 41,6s."),
        };
        _log.Clear();
        _log.SetExpanded(true);
        _job.Start();
        OpenConsole();
        int i = 0;
        var t = new System.Windows.Forms.Timer { Interval = 650 };
        t.Tick += (_, _) =>
        {
            if (i >= lines.Length)
            {
                t.Stop(); t.Dispose();
                var j = new JobView { State = "Succeeded", Progress = 100, Step = "Hoàn tất" };
                _job.ShowJob(j); _job.Finish(true); _console?.SetJob(j, _job.Elapsed);
                _console?.Finish(true, new CatalogStats { Products = 214, Categories = 21, Partners = 343, AiCalls = 11, PromptTokens = 98400, CompletionTokens = 18200, DurationSeconds = 41.6 }, null);
                return;
            }
            var (pct, step, msg) = lines[i++];
            _log.Append(DateTime.Now, msg);
            var view = new JobView { State = "Running", Progress = pct, Step = step.Length > 0 ? step : _lastJob?.Step ?? "" };
            _lastJob = view;
            _job.ShowJob(view);
            _console?.SetJob(view, _job.Elapsed);
        };
        t.Start();
    }

    async Task NavigateAsync(string key)
    {
        if (_current == key) return;
        _current = key;
        _pageFrame.Controls.Clear();
        _pageFrame.Controls.Add(key switch { "partners" => _partners, "settings" => _settings, "reviews" => _reviews, "labels" => _labels, _ => _products });
        bool catalogPage = key != "settings";
        _job.Visible = catalogPage;
        _log.Visible = catalogPage;
        foreach (var (k, b) in _navButtons)
        {
            b.BackColor = k == key ? Theme.BrandLight : Theme.Nav;
            b.ForeColor = k == key ? Theme.Brand : Color.Black;
            b.Font = k == key ? new Font("Segoe UI Semibold", 9.75f) : Theme.Base;
        }
        if (catalogPage && _jobId is null) await LoadCatalogAsync();
        if (key == "reviews") await _reviews.LoadAsync();
        if (key == "labels") await _labels.LoadAsync();
    }

    void SetPending(CatalogSnapshot? snap) => SetPendingCount(snap?.Reviews.Count(r => r.Status == "pending") ?? 0);

    /// <summary>Nhãn menu "Chờ duyệt thay đổi (n)".</summary>
    void SetPendingCount(int n)
    {
        if (_navButtons.TryGetValue("reviews", out var b)) b.Text = "   🧠  Chờ duyệt thay đổi" + (n > 0 ? $"  ({n})" : "");
    }

    void OpenConsole()
    {
        if (_console is { IsDisposed: false }) { _console.Activate(); return; }
        _console = new ConsoleForm(_s.Mst, () => _log.History);
        _console.FormClosed += (_, _) => _console = null;
        if (_lastJob != null) _console.SetJob(_lastJob, _job.Elapsed);
        _console.Show(this);
    }

    static void NoMnemonic(Control c)
    {
        if (c is Label l) l.UseMnemonic = false;
        if (c is ButtonBase b) b.UseMnemonic = false;
        foreach (Control child in c.Controls) NoMnemonic(child);
    }

    void UpdateHeader() =>
        _company.Text = string.IsNullOrWhiteSpace(_s.Mst) ? "Chưa chọn doanh nghiệp"
            : $"MST {_s.Mst}" + (string.IsNullOrWhiteSpace(_s.CompanyName) ? "" : $"  ·  {_s.CompanyName}");

    void SetApiDot(bool ok)
    {
        _apiDot.Text = ok ? "● API" : "● API lỗi";
        _apiDot.ForeColor = ok ? Color.FromArgb(134, 239, 172) : Color.FromArgb(252, 165, 165);
    }

    void SetStatus(string text) => _status.Text = text;

    void Notify(string text, NoticeKind kind)
    {
        _notice.Show(text, kind);
        SetStatus(text);
    }

    /// <param name="mode">full · incremental · masterdata (lấy đủ hóa đơn trong [from, to] rồi dựng master data).</param>
    /// <param name="stored">full / incremental dùng hóa đơn đã lưu trong [from, to] (không gọi nguồn).</param>
    async Task CreateAsync(string mode, DateOnly? from = null, DateOnly? to = null, bool stored = false)
    {
        _settings.Collect();
        UpdateHeader();
        if (string.IsNullOrWhiteSpace(_s.Mst))
        {
            await NavigateAsync("settings");
            Notify("Chưa có MST doanh nghiệp. Nhập MST (hoặc ClientID là MST) rồi bấm Lưu.", NoticeKind.Warning);
            return;
        }
        // Danh mục từ hóa đơn đã lưu: không gọi WinInvoice / HĐĐV → không cần Client Secret / tài khoản thuế.
        bool storedRun = mode != "masterdata" && (stored || _s.CatalogSource == "stored");
        if (storedRun && !stored) (from, to) = (_s.CatalogFrom, _s.CatalogTo);
        if (storedRun && from is null)
        {
            await NavigateAsync("settings");
            Notify("Chọn kỳ (từ ngày – đến ngày) của hóa đơn đã lưu ở mục \"Nguồn hóa đơn\".", NoticeKind.Warning);
            return;
        }
        if (!storedRun && !string.IsNullOrWhiteSpace(_s.ClientId) && string.IsNullOrEmpty(_s.ClientSecret))
        {
            await NavigateAsync("settings");
            _settings.FocusSecret();
            Notify("Thiếu Client Secret WinInvoice (không lưu trên máy nên mỗi lần mở app cần nhập lại hoặc \"Nạp từ file tài khoản…\").", NoticeKind.Warning);
            return;
        }
        if (!storedRun && string.IsNullOrWhiteSpace(_s.ClientId) && !_s.IncludeInput)
        {
            await NavigateAsync("settings");
            Notify("Chưa có nguồn hóa đơn nào: nhập ClientID WinInvoice hoặc bật \"Lấy cả hóa đơn đầu vào\".", NoticeKind.Warning);
            return;
        }

        _log.Clear(); _logCount = 0;
        _log.SetExpanded(true);
        _job.Start();
        try
        {
            _jobMode = mode;
            _jobId = mode == "masterdata" ? await _api.CreateMasterDataFetchAsync(from!.Value, to!.Value)
                   : await _api.CreateJobAsync(mode, storedRun ? from : null, storedRun ? to : null);
            var srcText = storedRun ? $" từ hóa đơn đã lưu {from:dd/MM/yyyy}–{to:dd/MM/yyyy}" : "";
            _log.Append(DateTime.Now, $"Đã tạo job {_jobId} ({mode switch { "incremental" => "cập nhật hóa đơn mới", "masterdata" => $"lấy đủ hóa đơn {from:dd/MM/yyyy}–{to:dd/MM/yyyy}", _ => "tạo danh mục" }}{srcText}) cho MST {_s.Mst}");
            Notify(mode switch
            {
                "incremental" when storedRun => $"Đang bổ sung danh mục{srcText}: khớp mã cũ / tên / thói quen trước, AI chỉ xếp mặt hàng thật sự mới…",
                "incremental" => $"Đang cập nhật hóa đơn mới cho MST {_s.Mst}: áp danh mục + thói quen sẵn có, chỉ mặt hàng thật sự mới mới hỏi AI…",
                "masterdata" => $"Đang lấy đủ hóa đơn {from:dd/MM/yyyy}–{to:dd/MM/yyyy} (HĐ đầu vào mới ~2 giây / HĐ) rồi dựng lại master data… có thể chuyển trang.",
                _ => $"Đang tạo danh mục cho MST {_s.Mst}… có thể chuyển trang, tiến trình vẫn chạy.",
            }, NoticeKind.Info);
            _poll.Start();
        }
        catch (Exception ex)
        {
            _job.Finish(false);
            Notify("Không tạo được job: " + ex.Message, NoticeKind.Error);
        }
    }

    async Task PollAsync()
    {
        if (_jobId is null || _polling) return;
        _polling = true;
        try
        {
            var j = await _api.GetJobAsync(_jobId.Value);
            _job.ShowJob(j);
            _lastJob = j;
            _console?.SetJob(j, _job.Elapsed);
            foreach (var e in j.Log.Skip(_logCount)) _log.Append(e.At, e.Message);
            _logCount = j.Log.Count;
            if (!j.Done) return;

            _poll.Stop();
            _jobId = null;
            _job.Finish(j.State == "Succeeded");
            _console?.Finish(j.State == "Succeeded", j.Stats, j.Error);
            if (j.State == "Succeeded" && _jobMode == "masterdata")
            {
                foreach (var w in j.Warnings) _log.Append(DateTime.Now, "⚠ " + w);
                var done = j.Log.LastOrDefault(e => e.Message.StartsWith("Xong:"))?.Message ?? "Đã lấy đủ hóa đơn của kỳ và dựng lại master data.";
                Notify(j.Warnings.Count > 0 ? done + $" ({j.Warnings.Count} cảnh báo — xem nhật ký)" : done, j.Warnings.Count > 0 ? NoticeKind.Warning : NoticeKind.Success);
                if (_current == "labels") await _labels.LoadAsync();
            }
            else if (j.State == "Succeeded")
            {
                foreach (var w in j.Warnings) _log.Append(DateTime.Now, "⚠ " + w);
                await LoadCatalogAsync();
                if (_current == "labels") await _labels.LoadAsync();
                var st = j.Stats;
                var summary = j.Log.LastOrDefault(e => e.Message.StartsWith("Xong cập nhật") || e.Message.StartsWith("Không có hóa đơn mới"))?.Message;
                var pending = _lastSnap?.Reviews.Count(r => r.Status == "pending") ?? 0;
                var msg = _jobMode == "incremental" && summary != null
                    ? summary + (pending > 0 ? "  → xem trang \"Chờ duyệt thay đổi\"." : "")
                    : st is null ? "Đã tạo danh mục." :
                      $"Đã tạo danh mục: {st.Products} sản phẩm / {st.Categories} nhóm, {st.Partners} đối tác — {st.DurationSeconds:0.#} giây" +
                      (st.AiCalls > 0 ? $", {st.AiCalls} lần gọi AI" : "") + (pending > 0 ? $"; {pending} mặt hàng mới gộp theo thói quen chờ duyệt." : ".");
                Notify(j.Warnings.Count > 0 ? msg + $" ({j.Warnings.Count} cảnh báo — xem nhật ký)" : msg, j.Warnings.Count > 0 ? NoticeKind.Warning : NoticeKind.Success);
            }
            else Notify((_jobMode == "masterdata" ? "Lấy hóa đơn theo kỳ lỗi: " : "Tạo danh mục lỗi: ") + j.Error, NoticeKind.Error);
        }
        catch (Exception ex) { SetStatus("Mất kết nối API: " + ex.Message); }
        finally { _polling = false; }
    }

    async Task LoadCatalogAsync()
    {
        if (string.IsNullOrWhiteSpace(_s.Mst)) { _products.Bind(null); _partners.Bind(null); _job.SetSummary("Chưa chọn doanh nghiệp."); return; }
        try
        {
            var snap = await _api.GetCatalogAsync(_s.Mst);
            _products.Bind(snap);
            _partners.Bind(snap);
            SetPending(snap);
            _lastSnap = snap;
            SetApiDot(true);
            if (snap != null)
            {
                if (string.IsNullOrWhiteSpace(_s.CompanyName)) _company.Text = $"MST {snap.Mst}  ·  {snap.CompanyName}";
                _job.SetSummary($"Bản hiện tại: {snap.GeneratedAt:dd/MM/yyyy HH:mm} · {snap.Stats.Products} sản phẩm · {snap.Partners.Count} đối tác · {snap.AiEngine}");
                SetStatus($"Danh mục tạo lúc {snap.GeneratedAt:dd/MM/yyyy HH:mm}.");
            }
            else
            {
                _job.SetSummary($"MST {_s.Mst} chưa có danh mục — bấm \"Tạo danh mục tự động\".");
                SetStatus("Chưa có danh mục cho MST này.");
            }
        }
        catch (Exception ex)
        {
            SetApiDot(false);
            Notify(ex.Message, NoticeKind.Error);
        }
    }
}
