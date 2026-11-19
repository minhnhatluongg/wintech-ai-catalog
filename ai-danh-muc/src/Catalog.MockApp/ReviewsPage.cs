using Catalog.Core;

namespace Catalog.MockApp;

// =================================================================================================
// Trang "Chờ duyệt thay đổi": những gì hệ thống TỰ ÁP khi tạo / cập nhật hóa đơn mới — gộp theo thói quen,
// AI xếp vào sản phẩm có sẵn, AI tạo sản phẩm mới. Kế toán đồng ý (thành thói quen chắc chắn) hoặc không đồng ý
// (tách mặt hàng ra, lần sau không gộp như vậy). Chọn nhiều dòng bằng Ctrl / Shift như Explorer.
// =================================================================================================
sealed class ReviewsPage : UserControl
{
    readonly ApiClient _api;
    readonly Func<string> _mst;
    readonly Action<string, NoticeKind> _notify;
    readonly FlowLayoutPanel _kpis = new() { Dock = DockStyle.Top, Height = 80, WrapContents = false, Padding = new Padding(8, 0, 0, 10) };
    readonly Label _runInfo = new() { Dock = DockStyle.Top, Height = 26, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9.5f, FontStyle.Italic), AutoEllipsis = true, Padding = new Padding(8, 0, 0, 0), UseMnemonic = false };
    readonly DataGridView _grid = Theme.Grid();
    readonly TextBox _detail = new() { Dock = DockStyle.Bottom, Height = 92, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = Theme.Bg, Font = new Font("Segoe UI", 9.75f), ScrollBars = ScrollBars.Vertical };
    readonly Button _accept = Theme.PrimaryButton("✓  Đồng ý");
    readonly Button _reject = Theme.SecondaryButton("✗  Không đúng — tách ra");
    readonly Button _acceptAll = Theme.SecondaryButton("Đồng ý tất cả đang chờ");
    readonly Button _goto = Theme.SecondaryButton("↗  Xem sản phẩm");
    readonly Label _hint = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(10, 9, 0, 0), UseMnemonic = false,
                                   Text = "Ctrl / Shift + click để chọn nhiều · Enter: đồng ý · Delete: không đúng" };
    string _status = "pending";
    ReviewsView? _view;
    bool _busy;

    /// <summary>Danh mục đã đổi sau khi duyệt (trang sản phẩm / đối tác cập nhật theo).</summary>
    public event Action<CatalogSnapshot>? Decided;
    /// <summary>Mở sản phẩm ở trang danh mục.</summary>
    public event Action<string>? GoToProduct;
    /// <summary>Số mục đang chờ (cập nhật nhãn menu).</summary>
    public event Action<int>? PendingChanged;

    public ReviewsPage(ApiClient api, Func<string> mst, Action<string, NoticeKind> notify)
    {
        _api = api; _mst = mst; _notify = notify;
        Dock = DockStyle.Fill;
        BackColor = Theme.Bg;

        var filters = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        foreach (var (key, text) in new[] { ("pending", "Đang chờ"), ("accepted", "Đã đồng ý"), ("rejected", "Không đồng ý"), ("all", "Tất cả") })
        {
            var rb = new RadioButton { Text = text, Appearance = Appearance.Button, AutoSize = true, FlatStyle = FlatStyle.Flat, Checked = key == "pending",
                                       Margin = new Padding(0, 0, 6, 4), Padding = new Padding(4, 0, 4, 0), Cursor = Cursors.Hand, UseMnemonic = false, BackColor = Color.White };
            rb.FlatAppearance.CheckedBackColor = Theme.BrandLight;
            rb.FlatAppearance.BorderColor = Theme.Border;
            rb.CheckedChanged += async (_, _) => { if (rb.Checked) { _status = key; await LoadAsync(); } };
            filters.Controls.Add(rb);
        }
        var tools = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, 6) };
        foreach (var b in new[] { _accept, _reject, _acceptAll, _goto }) { b.Margin = new Padding(0, 0, 8, 6); tools.Controls.Add(b); }
        tools.Controls.Add(_hint);

        _grid.MultiSelect = true;
        _grid.Columns.Add("kind", "Loại");
        _grid.Columns.Add("item", "Mặt hàng trên hóa đơn");
        _grid.Columns.Add("product", "→ Sản phẩm");
        _grid.Columns.Add("path", "Nhóm");
        _grid.Columns.Add("evidence", "Căn cứ");
        _grid.Columns.Add("inv", "Số HĐ");
        _grid.Columns.Add("amount", "Giá trị");
        _grid.Columns.Add("status", "Trạng thái");
        foreach (var (col, w) in new[] { ("kind", 15), ("item", 22), ("product", 22), ("path", 16), ("evidence", 28), ("inv", 6), ("amount", 9), ("status", 9) })
            _grid.Columns[col].FillWeight = w;
        _grid.Columns["inv"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.Columns["amount"].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
        _grid.SelectionChanged += (_, _) => ShowDetail();
        _grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0 && _grid.Rows[e.RowIndex].Tag is ReviewItem r) GoToProduct?.Invoke(r.ProductCode); };
        _grid.KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; await DecideAsync(true, Selected()); }
            else if (e.KeyCode == Keys.Delete) { e.Handled = e.SuppressKeyPress = true; await DecideAsync(false, Selected()); }
        };

        var (card, body) = Theme.Card("Hệ thống tự áp — chờ kế toán duyệt");
        body.Controls.Add(_grid);
        body.Controls.Add(_detail);
        body.Controls.Add(tools);
        body.Controls.Add(filters);
        _grid.BringToFront();
        Controls.Add(card);
        Controls.Add(_runInfo);
        Controls.Add(_kpis);
        card.BringToFront();

        _accept.Click += async (_, _) => await DecideAsync(true, Selected());
        _reject.Click += async (_, _) => await DecideAsync(false, Selected());
        _acceptAll.Click += async (_, _) =>
        {
            var all = _view?.Items.Where(r => r.Status == "pending").ToList() ?? new();
            if (all.Count == 0) return;
            if (MessageBox.Show(this, $"Đồng ý tất cả {all.Count} thay đổi đang chờ?", "Đồng ý tất cả", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                await DecideAsync(true, all);
        };
        _goto.Click += (_, _) => { if (Selected().FirstOrDefault() is { } r) GoToProduct?.Invoke(r.ProductCode); };
        UpdateButtons();
    }

    static string KindText(string k) => k switch
    {
        "habit" => "🧠 Gộp theo thói quen", "ai-existing" => "🤖 AI xếp vào SP có sẵn", "ai-new" => "✨ AI tạo SP mới", _ => k,
    };

    static string StatusText(string s) => s switch { "pending" => "Đang chờ", "accepted" => "✓ Đồng ý", "rejected" => "✗ Không đồng ý", _ => s };

    List<ReviewItem> Selected() =>
        _grid.SelectedRows.Cast<DataGridViewRow>().Select(r => r.Tag).OfType<ReviewItem>().Where(r => r.Status == "pending").ToList();

    void UpdateButtons()
    {
        bool on = !_busy && _view != null;
        int n = Selected().Count;
        _accept.Enabled = on && n > 0;
        _reject.Enabled = on && n > 0;
        _acceptAll.Enabled = on && (_view?.Items.Any(r => r.Status == "pending") ?? false);
        _goto.Enabled = on && _grid.SelectedRows.Count > 0;
        _accept.Text = n > 1 ? $"✓  Đồng ý ({n})" : "✓  Đồng ý";
        _reject.Text = n > 1 ? $"✗  Không đúng — tách ra ({n})" : "✗  Không đúng — tách ra";
    }

    public async Task LoadAsync()
    {
        if (string.IsNullOrWhiteSpace(_mst())) return;
        try { Bind(await _api.GetReviewsAsync(_mst(), _status)); }
        catch (ApiException ex) { _view = null; _grid.Rows.Clear(); _runInfo.Text = ex.Message.Contains("404") ? "Chưa có danh mục." : ex.Message; UpdateButtons(); }
    }

    void Bind(ReviewsView v)
    {
        _view = v;
        PendingChanged?.Invoke(v.Pending);
        _kpis.Controls.Clear();
        var last = v.Runs.FirstOrDefault();
        _kpis.Controls.AddRange(new Control[]
        {
            Theme.Kpi("Đang chờ duyệt", v.Pending.ToString("N0", Theme.Vi), v.Pending > 0 ? Theme.Warn : Theme.Ok),
            Theme.Kpi("Tự xử lý (lần gần nhất)", last is null ? "—" : $"{last.AutoRate:0.#}%", Theme.Ok),
            Theme.Kpi("Theo thói quen", last is null ? "—" : last.Habit.ToString("N0", Theme.Vi), Theme.Purple),
            Theme.Kpi("Khớp mã cũ", last is null ? "—" : (last.Alias + last.Name + last.Revived).ToString("N0", Theme.Vi), Theme.Brand),
            Theme.Kpi("AI xếp mới", last is null ? "—" : $"{last.AiExisting + last.AiNew:N0}", Theme.Teal),
        });
        _runInfo.Text = last is null
            ? "Chưa có lần \"Cập nhật hóa đơn mới\" nào. Mục chờ duyệt cũng được tạo khi \"Tạo danh mục\" áp thói quen cho mặt hàng mới."
            : $"Lần cập nhật {last.At:dd/MM/yyyy HH:mm}: {last.NewInvoices} HĐ mới, {last.Items} mặt hàng — {last.Alias + last.Name + last.Revived} khớp mã cũ, " +
              $"{last.Habit} gộp theo thói quen, {last.AiExisting} AI xếp vào sản phẩm có sẵn, {last.AiNew} AI tạo mới" +
              (v.Runs.Count > 1 ? $"   ·   tỉ lệ tự xử lý các lần trước: {string.Join(" → ", v.Runs.Skip(1).Take(5).Reverse().Select(r => $"{r.AutoRate:0}%"))} → {last.AutoRate:0}%" : "");

        _grid.SuspendLayout();
        _grid.Rows.Clear();
        foreach (var r in v.Items)
        {
            var evidence = r.Evidence ?? "";
            if (r.EvidenceUser != null || r.EvidenceAt != null)
                evidence = $"{evidence}  ({(r.EvidenceUser is null ? "" : r.EvidenceUser + ", ")}{r.EvidenceAt:dd/MM/yyyy})";
            int i = _grid.Rows.Add(KindText(r.Kind), r.ItemName, $"{r.ProductCode}  {r.ProductName}", r.CategoryPath ?? "", evidence.TrimStart('-', ' '),
                                   r.InvoiceCount, Theme.Short(r.AmountVnd), StatusText(r.Status));
            var row = _grid.Rows[i];
            row.Tag = r;
            row.Cells["kind"].Style.ForeColor = r.Kind switch { "habit" => Theme.Purple, "ai-new" => Theme.Teal, _ => Theme.Brand };
            if (r.Status != "pending") row.DefaultCellStyle.ForeColor = Theme.Muted;
        }
        _grid.ResumeLayout();
        if (_grid.Rows.Count > 0) { _grid.ClearSelection(); _grid.Rows[0].Selected = true; }
        ShowDetail();
    }

    void ShowDetail()
    {
        UpdateButtons();
        if (_grid.SelectedRows.Count == 0 || _grid.SelectedRows[0].Tag is not ReviewItem r)
        {
            _detail.Text = _view is { Items.Count: 0 } ? "Không có mục nào." : "";
            return;
        }
        var why = r.Kind switch
        {
            "habit" => "Mặt hàng mới chỉ khác kích cỡ / màu / số so với sản phẩm kế toán đã gộp tay → hệ thống tự gộp vào, giữ mã.",
            "ai-existing" => "AI đặt tên trùng với sản phẩm có sẵn → gộp vào sản phẩm đó.",
            "ai-new" => "Mặt hàng chưa từng gặp, AI tạo sản phẩm mới và xếp nhóm.",
            _ => "",
        };
        _detail.Text = $"{r.ItemName}  →  {r.ProductCode} {r.ProductName}   [{r.CategoryPath}]{Environment.NewLine}{why}{Environment.NewLine}" +
                       $"Căn cứ: {r.Evidence}{(r.EvidenceUser is null ? "" : $" — thao tác của {r.EvidenceUser}")}{(r.EvidenceAt is null ? "" : $" ngày {r.EvidenceAt:dd/MM/yyyy HH:mm}")}{Environment.NewLine}" +
                       (r.Status == "pending" ? "Đồng ý = giữ như vậy. Không đúng = tách mặt hàng ra thành sản phẩm riêng, lần sau hệ thống không gộp như vậy nữa."
                                              : $"{StatusText(r.Status)} lúc {r.DecidedAt:dd/MM/yyyy HH:mm}{(r.DecidedBy is null ? "" : " bởi " + r.DecidedBy)}");
    }

    async Task DecideAsync(bool accept, List<ReviewItem> items)
    {
        if (items.Count == 0 || _busy) return;
        _busy = true; UpdateButtons(); UseWaitCursor = true;
        try
        {
            var res = await _api.DecideReviewsAsync(_mst(), items.Select(r => r.Id), accept);
            _notify($"{res.Edit?.Action}: {res.Edit?.Detail}", NoticeKind.Success);
            if (res.Catalog != null) Decided?.Invoke(res.Catalog);
            await LoadAsync();
        }
        catch (ApiException ex) { _notify(ex.Message, NoticeKind.Error); }
        finally { _busy = false; UseWaitCursor = false; UpdateButtons(); }
    }
}
