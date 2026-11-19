using Catalog.Core;

namespace Catalog.MockApp;

// =================================================================================================
// Trang "Duyệt nhãn thuế" (Master Data): AI gợi ý theo sản phẩm — mục đích hàng MUA VÀO, nhóm ngành hàng BÁN RA;
// kế toán đồng ý / đổi nhãn. "Được khấu trừ" do luật code tính từ nhãn (docs/05_master-data.md mục 11).
// Phím: Enter đồng ý · 1–6 đổi nhãn · Ctrl / Shift + click chọn nhiều · Ctrl + F tìm.
// =================================================================================================
sealed class LabelsPage : UserControl
{
    readonly ApiClient _api;
    readonly Func<string> _mst;
    readonly Action<string, NoticeKind> _notify;
    readonly FlowLayoutPanel _kpis = new() { Dock = DockStyle.Top, Height = 80, WrapContents = false, Padding = new Padding(8, 0, 0, 10) };
    readonly Label _runInfo = new() { Dock = DockStyle.Top, Height = 26, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9.5f, FontStyle.Italic), AutoEllipsis = true, Padding = new Padding(8, 0, 0, 0), UseMnemonic = false };
    readonly DataGridView _grid = Theme.Grid();
    // ---- Ô chi tiết của nhãn đang chọn (dưới lưới): tiêu đề · chip nhãn · căn cứ · ảnh hưởng (tô màu) · nút đổi nhãn ----
    readonly Panel _detail = new() { Dock = DockStyle.Bottom, Height = 236, BackColor = Color.White, Padding = new Padding(0, 12, 0, 0) };
    // Khung nhìn + thanh cuộn đặt chỗ thủ công (Dock không áp lại được khi bật thanh cuộn giữa lúc panel cha đang xếp chỗ).
    readonly Panel _dHost = new() { BackColor = Color.White };                                   // khung nhìn (cắt phần thừa)
    readonly Panel _dInner = new() { Location = Point.Empty, BackColor = Color.White };          // nội dung, cuộn = dời Top
    readonly VScrollBar _dScroll = new() { Visible = false };
    bool _dScrollOn, _dLayingOut;
    readonly Label _dEmpty = new() { AutoSize = false, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 10f, FontStyle.Italic), UseMnemonic = false };
    readonly Label _dKind = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI Semibold", 8.75f), UseMnemonic = false };
    readonly Label _dName = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Font = new Font("Segoe UI Semibold", 12f), ForeColor = Theme.Ink, UseMnemonic = false };
    readonly Label _dAmount = new() { AutoSize = true, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 10f), UseMnemonic = false };
    readonly Label _dValueCaption = new() { AutoSize = true, ForeColor = Theme.Muted, UseMnemonic = false };
    readonly Label _dValue = Theme.Pill("", Theme.Ok);
    readonly Label _dStatus = Theme.Pill("", Theme.Warn);
    readonly Label _dLowConf = Theme.Pill("Độ tin thấp — nên xem kỹ", Theme.Danger);
    readonly Label _dMeta = new() { AutoSize = true, ForeColor = Theme.Muted, UseMnemonic = false };
    readonly Label _dReason = new() { AutoSize = false, ForeColor = Theme.Ink, UseMnemonic = false };
    readonly EffectBox _dEffect = new();
    readonly Label _dChangeCaption = new() { AutoSize = true, ForeColor = Theme.Muted, UseMnemonic = false };
    readonly Button _dAccept = Theme.PrimaryButton("✓  Đồng ý nhãn này");
    readonly Dictionary<string, Button> _dPick = new();
    readonly ToolTip _tip = new();
    static readonly Font PickFont = new("Segoe UI", 9.75f), PickFontCurrent = new("Segoe UI Semibold", 9.75f);
    MdLabel? _dCurrent;
    // Control.Visible trả false khi trang chưa hiện → xếp chỗ dựa vào cờ riêng, không đọc Visible.
    bool _dLowConfOn, _dAcceptOn;
    readonly HashSet<string> _dPickOn = new();
    readonly TextBox _search = new() { Width = 220, PlaceholderText = "Tìm sản phẩm / căn cứ (Ctrl + F)", Margin = new Padding(12, 2, 0, 4) };
    readonly Button _accept = Theme.PrimaryButton("✓  Đồng ý");
    readonly Button _change = Theme.SecondaryButton("✎  Đổi nhãn ▾");
    readonly Button _acceptAll = Theme.SecondaryButton("Đồng ý tất cả đang lọc");
    readonly Button _suggest = Theme.SecondaryButton("✨  AI gợi ý nhãn mới");
    readonly Button _fetch = Theme.SecondaryButton("⟳  Lấy đủ hóa đơn theo kỳ…");
    readonly Button _catalogFromPeriod = Theme.SecondaryButton("📦  Bổ sung danh mục từ kỳ…");
    readonly Label _hint = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(10, 9, 0, 0), UseMnemonic = false,
                                   Text = "Ctrl / Shift + click chọn nhiều · Enter: đồng ý · phím 1–6: đổi nhãn" };
    string? _status = "pending";
    string? _kind;
    List<MdLabel> _all = new();
    bool _busy;

    /// <summary>Số nhãn đang chờ (cập nhật nhãn menu).</summary>
    public event Action<int>? PendingChanged;
    /// <summary>Kế toán muốn lấy đủ hóa đơn của kỳ [from, to] (MainForm chạy job + hiện tiến độ).</summary>
    public event Func<DateOnly, DateOnly, Task>? FetchRequested;
    /// <summary>Bổ sung danh mục sản phẩm từ hóa đơn đã lưu của kỳ [from, to] (cập nhật, giữ chỉnh sửa của kế toán).</summary>
    public event Func<DateOnly, DateOnly, Task>? CatalogFromPeriodRequested;

    static readonly (string kind, string value, string text)[] Values =
        Purposes.All.Select(v => (LabelKinds.Purpose, v, Purposes.Vi[v])).Concat(Industries.All.Select(v => (LabelKinds.Industry, v, Industries.Vi[v]))).ToArray();

    public LabelsPage(ApiClient api, Func<string> mst, Action<string, NoticeKind> notify)
    {
        _api = api; _mst = mst; _notify = notify;
        Dock = DockStyle.Fill;
        BackColor = Theme.Bg;

        var filters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        Radio(filters, new (string?, string)[] { ("pending", "Đang chờ"), ("accepted", "Đã duyệt"), (null, "Tất cả") }, "pending", async v => { _status = v; await LoadAsync(); });
        Radio(filters, new (string?, string)[] { (null, "Mọi loại"), (LabelKinds.Purpose, "Mục đích hàng mua vào"), (LabelKinds.Industry, "Nhóm ngành hàng bán ra") }, null,
              v => { _kind = v; Bind(); return Task.CompletedTask; });
        filters.Controls.Add(_search);
        _search.TextChanged += (_, _) => Bind();

        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        foreach (var b in new[] { _accept, _change, _acceptAll, _suggest, _fetch, _catalogFromPeriod }) { b.Margin = new Padding(0, 0, 8, 6); tools.Controls.Add(b); }
        tools.Controls.Add(_hint);

        _grid.MultiSelect = true;
        foreach (var (name, text, w) in new[] { ("kind", "Loại", 10), ("item", "Sản phẩm / mặt hàng", 26), ("value", "Nhãn", 18), ("conf", "Độ tin", 6),
                                                ("reason", "Căn cứ", 24), ("amount", "Giá trị", 9), ("inv", "Số HĐ", 6), ("source", "Nguồn", 7), ("status", "Trạng thái", 9) })
        {
            _grid.Columns.Add(name, text);
            _grid.Columns[name].FillWeight = w;
        }
        foreach (var c in new[] { "conf", "amount", "inv" }) _grid.Columns[c].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _grid.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; await DecideAsync(Selected(), null); }
            else if (e.KeyCode is >= Keys.D1 and <= Keys.D6 || e.KeyCode is >= Keys.NumPad1 and <= Keys.NumPad6)
            {
                e.Handled = e.SuppressKeyPress = true;
                int n = e.KeyCode >= Keys.NumPad1 ? e.KeyCode - Keys.NumPad1 : e.KeyCode - Keys.D1;
                var sel = Selected(any: true);
                if (SingleKind(sel) is { } k && Values.Where(v => v.kind == k).ElementAtOrDefault(n) is { value.Length: > 0 } pick)
                    await DecideAsync(sel, pick.value);
            }
        };

        BuildDetail();
        var (card, body) = Theme.Card("Nhãn nghiệp vụ thuế — AI gợi ý theo sản phẩm, kế toán duyệt");
        body.Controls.Add(_grid);
        body.Controls.Add(_detail);
        body.Controls.Add(tools);
        body.Controls.Add(filters);
        _grid.BringToFront();
        Controls.Add(card);
        Controls.Add(_runInfo);
        Controls.Add(_kpis);
        card.BringToFront();

        _accept.Click += async (_, _) => await DecideAsync(Selected(), null);
        _change.Click += (_, _) => ShowChangeMenu();
        _acceptAll.Click += async (_, _) =>
        {
            var pend = Filtered().Where(x => x.Status == "pending").ToList();
            if (pend.Count == 0) return;
            if (MessageBox.Show(this, $"Đồng ý giữ nguyên {pend.Count} nhãn đang hiện (theo bộ lọc)?\nNên xem các nhãn khác mặc định (phúc lợi, không liên quan…) trước.",
                                "Đồng ý tất cả", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await DecideAsync(pend, null);
        };
        _suggest.Click += async (_, _) => await SuggestAsync();
        _fetch.Click += async (_, _) =>
        {
            using var dlg = new FetchPeriodDialog();
            if (dlg.ShowDialog(this) == DialogResult.OK && FetchRequested != null) await FetchRequested(dlg.From, dlg.To);
        };
        _catalogFromPeriod.Click += async (_, _) =>
        {
            using var dlg = new FetchPeriodDialog("Bổ sung danh mục từ kỳ đã lấy đủ",
                "Đưa MỌI hóa đơn đã lưu của kỳ (chưa có trong danh mục) vào danh mục sản phẩm — không gọi WinInvoice / HĐĐV.\n" +
                "Khớp mã cũ / tên / thói quen trước, AI chỉ xếp mặt hàng thật sự mới; chỉnh sửa của kế toán giữ nguyên, mục tự áp vào trang \"Chờ duyệt thay đổi\".\n" +
                "Xong tự dựng lại master data để dòng hàng khớp mã sản phẩm.", "📦  Bổ sung danh mục");
            if (dlg.ShowDialog(this) == DialogResult.OK && CatalogFromPeriodRequested != null) await CatalogFromPeriodRequested(dlg.From, dlg.To);
        };
        UpdateButtons();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F)) { _search.Focus(); _search.SelectAll(); return true; }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Bộ nút lọc dạng radio. RadioButton cùng 1 container là 1 nhóm → mỗi bộ lọc có panel riêng.</summary>
    static void Radio(FlowLayoutPanel host, (string? key, string text)[] items, string? initial, Func<string?, Task> onPick)
    {
        var group = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 14, 0) };
        foreach (var (key, text) in items)
        {
            var rb = new RadioButton { Text = text, Appearance = Appearance.Button, AutoSize = true, FlatStyle = FlatStyle.Flat, Checked = key == initial,
                                       Margin = new Padding(0, 0, 6, 4), Padding = new Padding(4, 0, 4, 0), Cursor = Cursors.Hand, UseMnemonic = false, BackColor = Color.White };
            rb.FlatAppearance.CheckedBackColor = Theme.BrandLight;
            rb.FlatAppearance.BorderColor = Theme.Border;
            rb.CheckedChanged += async (_, _) => { if (rb.Checked) await onPick(key); };
            group.Controls.Add(rb);
        }
        host.Controls.Add(group);
    }

    static string ValueText(string v) => Purposes.Vi.TryGetValue(v, out var p) ? p : Industries.Vi.TryGetValue(v, out var i) ? i : v;

    /// <summary>Tên ngắn cho cột "Nhãn" (tên đầy đủ ở ô chi tiết / menu đổi nhãn).</summary>
    static string ShortText(string v) => v switch
    {
        Purposes.SxkdChiuThue => "SXKD chịu thuế", Purposes.SxkdKhongChiuThue => "Chỉ HĐ không chịu thuế", Purposes.DungChung => "Dùng chung",
        Purposes.DuAnDauTu => "Dự án đầu tư", Purposes.PhucLoi => "Phúc lợi", Purposes.KhongLienQuan => "Không liên quan SXKD",
        // Không ghi % ở đây: dễ nhầm với thuế suất VAT (tỷ lệ % của PP trực tiếp nằm ở ô chi tiết).
        Industries.PhanPhoi => "Ngành: phân phối hàng hóa", Industries.DichVu => "Ngành: dịch vụ",
        Industries.SanXuatVanTai => "Ngành: SX / vận tải / XD có NVL", Industries.Khac => "Ngành: khác", _ => v,
    };
    static string SourceText(string s) => s switch { "ai" => "AI", "heuristic" => "Luật từ khóa", "user" => "Kế toán", _ => s };
    static bool Unusual(string v) => v is Purposes.PhucLoi or Purposes.KhongLienQuan or Purposes.SxkdKhongChiuThue or Purposes.DungChung or Purposes.DuAnDauTu;

    /// <summary>Ảnh hưởng của nhãn tới khấu trừ / kê khai, cho ô màu ở chi tiết:
    /// xanh lá = được khấu trừ · cam = một phần · tím = cần xác nhận · đỏ = không được khấu trừ · xanh dương = chỉ thông tin.</summary>
    (Color color, string title, string body) EffectOf(string v) => v switch
    {
        Purposes.SxkdChiuThue => (Theme.Ok, "✓  Thuế GTGT đầu vào ĐƯỢC KHẤU TRỪ",
            "Điều kiện: HĐ từ 5 triệu đồng phải có chứng từ thanh toán không dùng tiền mặt — HĐ ghi \"Tiền mặt\" sẽ bị tính là không được khấu trừ."),
        Purposes.SxkdKhongChiuThue => (Theme.Danger, "✖  KHÔNG được khấu trừ",
            "Hàng / dịch vụ chỉ phục vụ hoạt động không chịu thuế GTGT → thuế đầu vào tính vào chi phí, không đưa vào chỉ tiêu khấu trừ."),
        Purposes.DungChung => (Theme.Warn, "◐  Khấu trừ MỘT PHẦN",
            "Dùng chung cho hoạt động chịu thuế và không chịu thuế → được trừ theo tỷ lệ doanh thu chịu thuế / tổng doanh thu của kỳ."),
        Purposes.DuAnDauTu => (Theme.Purple, "?  CẦN XÁC NHẬN",
            "Thuế đầu vào của dự án đầu tư được kê khai riêng — kế toán xác nhận dự án trước khi đưa vào tờ khai."),
        Purposes.PhucLoi => (Theme.Purple, "?  CẦN XÁC NHẬN",
            "Chi phúc lợi được khấu trừ hay không tùy điều kiện (đúng đối tượng, có quy chế chi) — kế toán xác nhận."),
        Purposes.KhongLienQuan => (Theme.Danger, "✖  KHÔNG được khấu trừ",
            "Không phục vụ sản xuất kinh doanh → không được khấu trừ thuế GTGT đầu vào."),
        Industries.PhanPhoi => IndustryEffect(1), Industries.DichVu => IndustryEffect(5),
        Industries.SanXuatVanTai => IndustryEffect(3), Industries.Khac => IndustryEffect(2),
        _ => (Theme.Muted, "", ""),
    };

    (Color, string, string) IndustryEffect(int pct) => _deductionMethod
        ? (Theme.Brand, "ℹ  Không ảnh hưởng số thuế của doanh nghiệp này",
           $"DN kê khai khấu trừ (01/GTGT): thuế tính theo thuế suất trên hóa đơn (VD 8%, 10%). Nhãn ngành chỉ dùng khi kê khai theo phương pháp trực tiếp (04/GTGT): thuế = {pct}% × doanh thu — đó không phải thuế suất VAT.")
        : (Theme.Brand, $"ℹ  Phương pháp trực tiếp (04/GTGT): thuế GTGT phải nộp = {pct}% × doanh thu",
           "Đây KHÔNG phải thuế suất VAT trên hóa đơn — thuế suất thực tế (VD 8%, 10%) vẫn lấy từ hóa đơn và giữ nguyên trong master data.");

    /// <summary>DN có HĐ bán ra ghi thuế suất (10 / 8 / 5 / 0%) → kê khai khấu trừ: nhãn ngành không ảnh hưởng số thuế.</summary>
    bool _deductionMethod;

    IEnumerable<MdLabel> Filtered()
    {
        var q = TextNormalizer.Unaccent(_search.Text.Trim());
        return _all.Where(x => _kind is null || x.Kind == _kind)
                   .Where(x => q.Length == 0 || TextNormalizer.Unaccent(x.Name + " " + x.Reason + " " + ValueText(x.Value) + " " + ShortText(x.Value)).Contains(q));
    }

    List<MdLabel> Selected(bool any = false) =>
        _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<MdLabel>().Where(x => any || x.Status == "pending").ToList();

    static string? SingleKind(List<MdLabel> sel) => sel.Select(x => x.Kind).Distinct().Count() == 1 ? sel[0].Kind : null;

    void UpdateButtons()
    {
        bool on = !_busy && !string.IsNullOrWhiteSpace(_mst());
        int pend = Selected().Count, any = Selected(any: true).Count;
        _accept.Enabled = on && pend > 0;
        _change.Enabled = on && any > 0;
        _acceptAll.Enabled = on && Filtered().Any(x => x.Status == "pending");
        _suggest.Enabled = on;
        _fetch.Enabled = on;
        _catalogFromPeriod.Enabled = on;
        _accept.Text = pend > 1 ? $"✓  Đồng ý ({pend})" : "✓  Đồng ý";
        _dAccept.Enabled = on;
        foreach (var b in _dPick.Values) b.Enabled = on;
        _change.Text = any > 1 ? $"✎  Đổi nhãn ({any}) ▾" : "✎  Đổi nhãn ▾";
    }

    public async Task LoadAsync()
    {
        if (string.IsNullOrWhiteSpace(_mst())) return;
        try
        {
            _all = await _api.GetMdLabelsAsync(_mst(), _status, null);
            var pending = _status == "pending" ? _all : await _api.GetMdLabelsAsync(_mst(), "pending", null);
            PendingChanged?.Invoke(pending.Count);
            await BindKpisAsync(pending);
            Bind();
        }
        catch (ApiException ex)
        {
            _all = new();
            _grid.Rows.Clear();
            _runInfo.Text = ex.Message.Contains("501") ? "Master Data cần Catalog API chạy với PostgreSQL." : ex.Message;
            UpdateButtons();
        }
    }

    async Task BindKpisAsync(List<MdLabel> pending)
    {
        var rep = await _api.GetMdReportAsync(_mst());
        var months = rep is null ? new List<MdPeriod>() : await _api.GetMdPeriodsAsync(_mst());
        _deductionMethod = months.Any(p => p.Out.ByTax.Keys.Any(k => k is "10" or "8" or "5" or "0"));
        // Tháng gần nhất có mua vào và đủ dữ liệu mua vào; không có thì tháng gần nhất có mua vào.
        var m = months.LastOrDefault(p => p.In.Invoices > 0 && p.Coverage.GetValueOrDefault("In")?.Status == "du") ?? months.LastOrDefault(p => p.In.Invoices > 0);
        decimal Vat(string k) => m is not null && m.In.Deductible.TryGetValue(k, out var x) ? x.VatVnd : 0;
        _kpis.Controls.Clear();
        var est = Theme.Kpi(m is null ? "Thuế đầu vào được khấu trừ" : $"Được khấu trừ / thuế vào T{m.Period[5..]}/{m.Period[..4]}",
                            m is null ? "—" : $"{Theme.Short(m.In.VatDeductibleEstimateVnd)} / {Theme.Short(m.In.VatVnd)}", Theme.Ok);
        est.Width = 280;
        var pend = Theme.Kpi("Chờ duyệt: mua vào + ngành bán ra",
                             $"{pending.Count(x => x.Kind == LabelKinds.Purpose):N0} + {pending.Count(x => x.Kind == LabelKinds.Industry):N0}", pending.Count > 0 ? Theme.Warn : Theme.Ok);
        pend.Width = 240;
        _kpis.Controls.AddRange(new Control[]
        {
            pend,
            Theme.Kpi("Chờ duyệt — giá trị", Theme.Short(pending.Sum(x => Math.Abs(x.AmountVnd))), Theme.Warn),
            est,
            Theme.Kpi("Cần xác nhận (thuế)", m is null ? "—" : Theme.Short(Vat(Deductibles.CanXacNhan)), Theme.Purple),
            Theme.Kpi("Có điều kiện (≥ 5tr)", m is null ? "—" : Theme.Short(Vat(Deductibles.CoDieuKien)), Theme.Brand),
        });
        string Cov(MdPeriod p, string dir) => p.Coverage.GetValueOrDefault(dir)?.Status switch
        {
            "du" => "đủ", "khong_co" => "không có", null => "?", var s => s.Replace("thieu_dau_ky", "thiếu đầu kỳ").Replace("thieu_giua_ky", "thiếu giữa kỳ").Replace("chua_het_ky", "chưa hết kỳ").Replace(",", ", "),
        };
        _runInfo.Text = rep is null
            ? "Chưa dựng master data cho MST này — bấm \"Lấy đủ hóa đơn theo kỳ…\" (hoặc \"AI gợi ý nhãn mới\" để dựng từ hóa đơn đã có)."
            : (_deductionMethod ? "DN kê khai KHẤU TRỪ (HĐ bán ra có thuế suất) → ưu tiên duyệt \"Mục đích hàng mua vào\" (quyết định thuế được khấu trừ); " +
                                  "nhãn ngành bán ra không ảnh hưởng 01/GTGT.   ·   " : "") +
              $"Master data {rep.BuiltAt:dd/MM HH:mm}: {rep.Invoices:N0} HĐ, {rep.From:dd/MM/yyyy}–{rep.To:dd/MM/yyyy}   ·   độ phủ: " +
              string.Join("  |  ", months.TakeLast(4).Select(p => $"T{p.Period[5..]}: ra {Cov(p, "Out")}, vào {Cov(p, "In")}"));
    }

    void Bind()
    {
        var rows = Filtered().ToList();
        _grid.SuspendLayout();
        _grid.Rows.Clear();
        foreach (var x in rows)
        {
            int i = _grid.Rows.Add(x.Kind == LabelKinds.Purpose ? "Mua vào" : "Bán ra", x.Name, ShortText(x.Value), x.Confidence.ToString("0.00"), x.Reason,
                                   Theme.Short(x.AmountVnd), x.Invoices, SourceText(x.Source), x.Status == "pending" ? "Chờ duyệt" : "✓ Đã duyệt");
            var row = _grid.Rows[i];
            row.Tag = x;
            row.Cells["kind"].Style.ForeColor = x.Kind == LabelKinds.Purpose ? Theme.Teal : Theme.Brand;
            if (Unusual(x.Value)) row.Cells["value"].Style.ForeColor = Theme.Warn;
            if (x.Confidence < 0.7) row.Cells["conf"].Style.ForeColor = Theme.Danger;
            if (x.Source == "user") row.Cells["source"].Style.ForeColor = Theme.Purple;
            if (x.Status != "pending") row.DefaultCellStyle.ForeColor = Theme.Muted;
        }
        _grid.ResumeLayout();
        if (_grid.Rows.Count > 0) { _grid.ClearSelection(); _grid.Rows[0].Selected = true; }
        ShowDetail();
    }

    // ------------------------------------------------ ô chi tiết ------------------------------------------------

    void BuildDetail()
    {
        _detail.Paint += (_, e) => { using var pen = new Pen(Theme.Border); e.Graphics.DrawLine(pen, 0, 0, _detail.Width, 0); };
        _detail.Controls.Add(_dHost);
        _detail.Controls.Add(_dScroll);
        _dHost.Controls.Add(_dInner);
        _dValue.Font = new Font("Segoe UI Semibold", 9.75f);
        _dValue.Padding = new Padding(10, 4, 10, 4);
        foreach (var c in new Control[] { _dEmpty, _dKind, _dName, _dAmount, _dValueCaption, _dValue, _dStatus, _dLowConf, _dMeta, _dReason, _dEffect, _dChangeCaption, _dAccept })
            _dInner.Controls.Add(c);
        // Nút đổi nhãn tạo sẵn cho cả 2 loại, chỉ hiện nút của loại đang chọn (không dựng lại control mỗi lần đổi dòng → không nháy).
        foreach (var kind in new[] { LabelKinds.Purpose, LabelKinds.Industry })
        {
            int n = 1;
            foreach (var v in Values.Where(v => v.kind == kind))
            {
                var b = Theme.SecondaryButton($"{n++}   {ShortText(v.value)}");
                b.Visible = false;
                _tip.SetToolTip(b, $"{v.text}\n(phím {n - 1} trên lưới)");
                var value = v.value;
                b.Click += async (_, _) => await PickAsync(value);
                _dPick[value] = b;
                _dInner.Controls.Add(b);
            }
        }
        _dAccept.Click += async (_, _) => await DecideAsync(Selected(), null);
        // Nút đổi chữ theo số dòng chọn → phải co lại được (mặc định GrowOnly: đã dài thì không ngắn lại).
        foreach (var b in new[] { _accept, _change, _dAccept }.Concat(_dPick.Values)) b.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        // Cửa sổ hẹp → nút xuống dòng, ô chi tiết cuộn dọc bằng thanh cuộn riêng / con lăn chuột.
        _detail.Resize += (_, _) => LayoutDetail();
        _dScroll.Scroll += (_, e) => ScrollDetail(e.NewValue);
        void Wheel(object? s, MouseEventArgs e) { if (_dScrollOn) ScrollDetail(_dScroll.Value - e.Delta / 120 * 40); }
        foreach (Control c in new Control[] { _dHost, _dInner }.Concat(_dInner.Controls.Cast<Control>())) c.MouseWheel += Wheel;
    }

    /// <summary>Dòng đang xem: dòng con trỏ nếu đang được chọn, không thì dòng chọn đầu tiên.</summary>
    MdLabel? FocusedLabel() =>
        (_grid.CurrentRow is { Selected: true } cr ? cr : _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0] : null)?.Tag as MdLabel;

    void ShowDetail()
    {
        UpdateButtons();
        _dCurrent = FocusedLabel();
        bool has = _dCurrent is not null;
        _dPickOn.Clear();
        _dLowConfOn = _dAcceptOn = false;
        foreach (Control c in _dInner.Controls) c.Visible = has && c is not Button;
        _dEmpty.Visible = !has;
        if (_dCurrent is not { } x)
        {
            _dEmpty.Text = _all.Count == 0 ? "Không có nhãn nào. Bấm \"✨ AI gợi ý nhãn mới\" để AI gắn nhãn cho các sản phẩm chưa có nhãn."
                         : _grid.Rows.Count == 0 ? "Không có nhãn khớp bộ lọc / từ khóa tìm."
                         : "Chọn một dòng ở bảng trên để xem chi tiết nhãn.";
            LayoutDetail();
            return;
        }

        bool purchase = x.Kind == LabelKinds.Purpose, pending = x.Status == "pending";
        var (color, title, body) = EffectOf(x.Value);

        // 1) tiêu đề: loại · tên · giá trị
        _dKind.Text = purchase ? "MUA VÀO" : "BÁN RA";
        _dKind.ForeColor = purchase ? Theme.Teal : Theme.Brand;
        _dKind.BackColor = Theme.Tint(_dKind.ForeColor, 0.86);
        _dName.Text = x.Name;
        _tip.SetToolTip(_dName, $"{x.Name}\nKhóa nhãn: {x.Key}");
        _dAmount.Text = $"{Theme.Money(x.AmountVnd)} đ  ·  {x.Invoices:N0} hóa đơn";

        // 2) nhãn hiện tại + trạng thái
        _dValueCaption.Text = x.Source == "user" ? "Nhãn kế toán chọn:" : purchase ? "AI gợi ý mục đích:" : "AI gợi ý nhóm ngành:";
        _dValue.Text = purchase ? ValueText(x.Value) : ShortText(x.Value);
        _dValue.ForeColor = color;
        _dValue.BackColor = Theme.Tint(color, 0.86);
        _dStatus.Text = pending ? "●  Chờ duyệt" : "✓  Đã duyệt";
        _dStatus.ForeColor = pending ? Theme.Warn : Theme.Ok;
        _dStatus.BackColor = Theme.Tint(_dStatus.ForeColor, 0.88);
        _dLowConf.Visible = _dLowConfOn = x.Confidence < 0.7;
        _dMeta.Text = $"Độ tin {x.Confidence.ToString("0.00", Theme.Vi)}  ·  nguồn: {SourceText(x.Source)}" +
                      (pending ? "" : $"  ·  duyệt {x.DecidedAt?.ToLocalTime():dd/MM/yyyy HH:mm}{(x.DecidedBy is null ? "" : " bởi " + x.DecidedBy)}");

        // 3) căn cứ
        _dReason.Text = $"Căn cứ:  {(string.IsNullOrWhiteSpace(x.Reason) ? "—" : x.Reason)}";

        // 4) ảnh hưởng tới thuế
        _dEffect.Set(color, title, body);

        // 5) hành động — đồng ý / đổi thành (áp cho mọi dòng đang chọn nếu cùng loại)
        var sel = Selected(any: true);
        int pend = Selected().Count;
        bool sameKind = sel.Count <= 1 || SingleKind(sel) == x.Kind;
        _dAccept.Visible = _dAcceptOn = pend > 0;
        _dAccept.Text = pend > 1 ? $"✓  Đồng ý {pend} nhãn đang chọn  (Enter)" : "✓  Đồng ý nhãn này  (Enter)";
        _dChangeCaption.Text = !sameKind ? "Các dòng đang chọn khác loại (mua vào / bán ra) — chọn cùng loại để đổi một lần."
                             : (pend > 0 ? "hoặc đổi thành" : "Đổi thành") + (sel.Count > 1 ? $" (áp cho {sel.Count} nhãn)" : "") + ":";
        foreach (var (value, b) in _dPick)
        {
            bool show = sameKind && Values.First(v => v.value == value).kind == x.Kind;
            b.Visible = show;
            if (show) _dPickOn.Add(value);
            bool current = value == x.Value;
            b.BackColor = current ? Theme.Tint(color, 0.86) : Color.White;
            b.ForeColor = current ? color : Theme.Brand;
            b.FlatAppearance.BorderColor = current ? color : Theme.Border;
            b.FlatAppearance.BorderSize = current ? 2 : 1;
            b.Font = current ? PickFontCurrent : PickFont;
        }
        LayoutDetail();
    }

    /// <summary>Xếp chỗ thủ công (đo chữ để xuống dòng) rồi bật thanh cuộn dọc nếu nội dung cao hơn ô — không dùng AutoScroll
    /// (AutoScroll tính thanh cuộn theo vị trí cũ lúc đổi cỡ → hiện cả thanh cuộn ngang).</summary>
    void LayoutDetail()
    {
        if (_dLayingOut) return;
        _dLayingOut = true;
        try
        {
            var area = _detail.DisplayRectangle;                 // đã trừ Padding (khoảng cách 12px với lưới)
            int sbw = SystemInformation.VerticalScrollBarWidth, view = Math.Max(1, area.Height);
            int W(bool bar) => Math.Max(240, area.Width - (bar ? sbw + 6 : 0) - 4);
            int h = Arrange(W(false));
            _dScrollOn = h > view;
            if (_dScrollOn) h = Arrange(W(true));                 // chừa chỗ cho thanh cuộn rồi xếp lại
            _dHost.SetBounds(area.X, area.Y, area.Width - (_dScrollOn ? sbw : 0), view);
            _dScroll.SetBounds(area.Right - sbw, area.Y, sbw, view);
            _dScroll.Visible = _dScrollOn;
            _dInner.Size = new Size(W(_dScrollOn), h);
            _dScroll.Minimum = 0;
            _dScroll.Maximum = Math.Max(0, h - 1);
            _dScroll.LargeChange = view;
            _dScroll.SmallChange = 24;
            ScrollDetail(_dScrollOn ? _dScroll.Value : 0);
        }
        finally { _dLayingOut = false; }
    }

    void ScrollDetail(int top)
    {
        int max = Math.Max(0, _dInner.Height - _dHost.Height);
        top = Math.Clamp(top, 0, max);
        if (_dScrollOn && _dScroll.Value != top) _dScroll.Value = top;
        _dInner.Location = new Point(0, -top);
    }

    /// <summary>Đặt vị trí mọi control trong <see cref="_dInner"/> cho bề rộng <paramref name="w"/>; trả về chiều cao nội dung.</summary>
    int Arrange(int w)
    {
        int y = 0;
        if (_dCurrent is null)
        {
            _dEmpty.SetBounds(0, 6, w, 28);
            return 40;
        }

        // 1) tiêu đề
        var ks = TextRenderer.MeasureText(_dKind.Text, _dKind.Font);
        _dKind.SetBounds(0, y + 4, ks.Width + 18, 24);
        var am = _dAmount.PreferredSize;
        _dAmount.Location = new Point(w - am.Width, y + (32 - am.Height) / 2);
        _dName.SetBounds(_dKind.Right + 10, y, Math.Max(80, _dAmount.Left - _dKind.Right - 24), 32);
        y += 36;

        // 2) chip nhãn
        int x = 0;
        foreach (var c in new Control[] { _dValueCaption, _dValue, _dStatus, _dLowConf, _dMeta })
        {
            if (c == _dLowConf && !_dLowConfOn) continue;
            var s = c.PreferredSize;
            c.Location = new Point(x, y + (28 - s.Height) / 2);
            x += s.Width + (c == _dValueCaption ? 6 : 10);
        }
        y += 34;

        // 3) căn cứ
        var flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
        int rh = TextRenderer.MeasureText(_dReason.Text, _dReason.Font, new Size(w, int.MaxValue), flags).Height;
        _dReason.SetBounds(0, y, w, rh + 2);
        y += rh + 10;

        // 4) ảnh hưởng
        int eh = _dEffect.HeightFor(w);
        _dEffect.SetBounds(0, y, w, eh);
        y += eh + 10;

        // 5) hành động: xếp theo hàng, tự xuống dòng khi hẹp, mọi control canh giữa theo chiều cao hàng
        var row = new List<(Control c, Size s, int x)>();
        void Flush()
        {
            if (row.Count == 0) return;
            int rh = row.Max(r => r.s.Height);
            foreach (var (c, s, cx) in row) c.Location = new Point(cx, y + (rh - s.Height) / 2);
            y += rh + 6;
            row.Clear();
        }
        x = 0;
        foreach (var c in new Control[] { _dAccept, _dChangeCaption }.Concat(_dPick.Values))
        {
            if (c == _dAccept ? !_dAcceptOn : c is Button b && !_dPickOn.Contains(_dPick.First(kv => kv.Value == b).Key)) continue;
            var s = c.PreferredSize;
            if (x > 0 && x + s.Width > w) { Flush(); x = 0; }
            row.Add((c, s, x));
            x += s.Width + (c == _dAccept ? 16 : 6);
        }
        Flush();
        return y;
    }

    async Task PickAsync(string value)
    {
        if (_dCurrent is not { } cur) return;
        var sel = Selected(any: true);
        if (sel.Count <= 1) sel = new() { cur };
        else if (SingleKind(sel) != cur.Kind) return;
        if (sel.All(x => x.Value == value && x.Status != "pending")) return;            // đã duyệt đúng nhãn này rồi
        await DecideAsync(sel, sel.All(x => x.Value == value) ? null : value);           // cùng nhãn → chỉ đồng ý, giữ nguồn AI
    }

    void ShowChangeMenu()
    {
        var sel = Selected(any: true);
        if (SingleKind(sel) is not { } kind) { _notify("Chọn các nhãn cùng loại (cùng mua vào hoặc cùng bán ra) để đổi một lần.", NoticeKind.Info); return; }
        var menu = new ContextMenuStrip();
        int i = 1;
        foreach (var v in Values.Where(v => v.kind == kind))
        {
            var item = new ToolStripMenuItem($"{i++}.  {v.text}") { Tag = v.value };
            item.Click += async (_, _) => await DecideAsync(sel, (string)item.Tag!);
            menu.Items.Add(item);
        }
        menu.Show(_change, new Point(0, _change.Height));
    }

    async Task DecideAsync(List<MdLabel> items, string? value)
    {
        if (items.Count == 0 || _busy) return;
        _busy = true; UpdateButtons(); UseWaitCursor = true;
        try
        {
            int n = await _api.DecideMdLabelsAsync(_mst(), items.Select(x => x.Id), value);
            _notify(value is null ? $"Đã đồng ý {n} nhãn." : $"Đã đổi {n} nhãn thành \"{ValueText(value)}\" và tính lại khấu trừ.", NoticeKind.Success);
            int keep = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Index : 0;
            await LoadAsync();
            if (_grid.Rows.Count > 0) { _grid.ClearSelection(); _grid.Rows[Math.Min(keep, _grid.Rows.Count - 1)].Selected = true; }
            _grid.Focus();
        }
        catch (ApiException ex) { _notify(ex.Message, NoticeKind.Error); }
        finally { _busy = false; UseWaitCursor = false; UpdateButtons(); }
    }

    async Task SuggestAsync()
    {
        if (_busy) return;
        _busy = true; UpdateButtons(); UseWaitCursor = true;
        _notify("AI đang gắn nhãn cho các sản phẩm chưa có nhãn… (dựng lại master data từ hóa đơn đã lưu)", NoticeKind.Info);
        try
        {
            var r = await _api.SuggestMdLabelsAsync(_mst());
            _notify(r.Items == 0 ? "Mọi sản phẩm đã có nhãn — không cần gợi ý thêm."
                                 : $"{r.Engine}: gắn {r.Suggested} nhãn mới ({string.Join(", ", r.ByValue.Select(kv => $"{kv.Value} {ValueText(kv.Key)}"))})" +
                                   (r.AiCalls > 0 ? $" — {r.AiCalls} lượt AI, {r.Tokens:N0} token." : "."), NoticeKind.Success);
            await LoadAsync();
        }
        catch (ApiException ex) { _notify(ex.Message, NoticeKind.Error); }
        finally { _busy = false; UseWaitCursor = false; UpdateButtons(); }
    }
}

/// <summary>Ô "ảnh hưởng tới thuế" ở chi tiết nhãn: nền nhạt + vạch màu bên trái, tiêu đề đậm cùng màu, giải thích tự xuống dòng.</summary>
sealed class EffectBox : Control
{
    static readonly Font TitleFont = new("Segoe UI Semibold", 10.25f);
    const int PadL = 18, PadR = 12, PadV = 9, Gap = 3;
    const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.Left;
    Color _color = Theme.Ok;
    string _title = "", _body = "";

    public EffectBox()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        Font = Theme.Base;
    }

    public void Set(Color color, string title, string body) { _color = color; _title = title; _body = body; Invalidate(); }

    int TextWidth(int width) => Math.Max(60, width - PadL - PadR);
    int TitleHeight(int tw) => TextRenderer.MeasureText(_title, TitleFont, new Size(tw, int.MaxValue), Wrap).Height;

    /// <summary>Chiều cao cần cho bề rộng <paramref name="width"/> (trang chi tiết tự xếp chỗ).</summary>
    public int HeightFor(int width)
    {
        int tw = TextWidth(width);
        int bh = _body.Length == 0 ? 0 : Gap + TextRenderer.MeasureText(_body, Font, new Size(tw, int.MaxValue), Wrap).Height;
        return PadV + TitleHeight(tw) + bh + PadV;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var back = new SolidBrush(Theme.Tint(_color, 0.91))) g.FillRectangle(back, ClientRectangle);
        using (var bar = new SolidBrush(_color)) g.FillRectangle(bar, 0, 0, 5, Height);
        int tw = TextWidth(Width), th = TitleHeight(tw);
        TextRenderer.DrawText(g, _title, TitleFont, new Rectangle(PadL, PadV, tw, th), _color, Wrap);
        if (_body.Length > 0)
            TextRenderer.DrawText(g, _body, Font, new Rectangle(PadL, PadV + th + Gap, tw, Math.Max(0, Height - PadV - th - Gap)), Theme.Ink, Wrap);
    }
}

/// <summary>Chọn kỳ cần lấy đủ hóa đơn (tháng / quý).</summary>
sealed class FetchPeriodDialog : Form
{
    readonly DateTimePicker _from = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", Width = 130 };
    readonly DateTimePicker _to = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", Width = 130 };
    public DateOnly From => DateOnly.FromDateTime(_from.Value);
    public DateOnly To => DateOnly.FromDateTime(_to.Value);

    public FetchPeriodDialog(string? title = null, string? description = null, string? okText = null)
    {
        Text = title ?? "Lấy đủ hóa đơn theo kỳ";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        Font = Theme.Base;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);
        var today = DateTime.Today;
        var qStart = new DateTime(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        void Set(DateTime f, DateTime t) { _from.Value = f; _to.Value = t > today.AddDays(-1) ? today.AddDays(-1) : t; }
        Set(qStart, today);

        var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Dock = DockStyle.Fill };
        layout.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(520, 0), UseMnemonic = false, Margin = new Padding(0, 0, 0, 10),
            Text = description ??
                   "Lấy MỌI hóa đơn đầu ra (WinInvoice) và đầu vào (HĐĐV, kèm chi tiết dòng của mọi HĐ) trong kỳ, rồi dựng lại master data.\n" +
                   "HĐ đầu vào mới mất ~2 giây / HĐ (HĐ đã có chi tiết không tải lại). Cần token TCT còn hạn hoặc tài khoản thuế ở trang Kết nối.",
        });
        var presets = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 8) };
        foreach (var (text, f, t) in new (string, DateTime, DateTime)[]
                 {
                     ("Quý này", qStart, today), ("Quý trước", qStart.AddMonths(-3), qStart.AddDays(-1)),
                     ("Tháng này", new DateTime(today.Year, today.Month, 1), today),
                     ("Tháng trước", new DateTime(today.Year, today.Month, 1).AddMonths(-1), new DateTime(today.Year, today.Month, 1).AddDays(-1)),
                 })
        {
            var b = Theme.SecondaryButton(text);
            b.Margin = new Padding(0, 0, 6, 0);
            b.Click += (_, _) => Set(f, t);
            presets.Controls.Add(b);
        }
        layout.Controls.Add(presets);
        var range = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
        range.Controls.Add(new Label { Text = "Từ ngày", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
        range.Controls.Add(_from);
        range.Controls.Add(new Label { Text = "đến ngày", AutoSize = true, Margin = new Padding(12, 6, 6, 0) });
        range.Controls.Add(_to);
        layout.Controls.Add(range);
        var ok = Theme.PrimaryButton(okText ?? "⟳  Lấy hóa đơn");
        var cancel = Theme.SecondaryButton("Hủy");
        ok.Click += (_, _) =>
        {
            if (From > To) { MessageBox.Show(this, "Ngày bắt đầu phải trước ngày kết thúc.", Text); return; }
            if (To.DayNumber - From.DayNumber > 366) { MessageBox.Show(this, "Tối đa 1 năm mỗi lần.", Text); return; }
            DialogResult = DialogResult.OK;
        };
        cancel.Click += (_, _) => DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.Add(ok);
        buttons.Controls.Add(cancel);
        layout.Controls.Add(buttons);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
