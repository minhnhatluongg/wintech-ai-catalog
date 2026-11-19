using System.Globalization;
using Catalog.Core;

namespace Catalog.MockApp;

enum NoticeKind { Info, Success, Warning, Error }

static class Theme
{
    public static readonly Color Brand = Color.FromArgb(11, 79, 156);
    public static readonly Color BrandLight = Color.FromArgb(220, 232, 247);
    public static readonly Color Nav = Color.FromArgb(243, 246, 250);
    public static readonly Color Bg = Color.FromArgb(244, 246, 250);
    public static readonly Color Border = Color.FromArgb(222, 228, 236);
    public static readonly Color Warn = Color.FromArgb(196, 98, 0);
    public static readonly Color Ok = Color.FromArgb(22, 128, 61);
    public static readonly Color Danger = Color.FromArgb(185, 28, 28);
    public static readonly Color Muted = Color.FromArgb(96, 108, 122);
    public static readonly Color Ink = Color.FromArgb(17, 24, 39);
    public static readonly Color Purple = Color.FromArgb(109, 40, 217);
    public static readonly Color Teal = Color.FromArgb(15, 118, 110);
    public static readonly Font Base = new("Segoe UI", 9.75f);
    public static readonly Font Small = new("Segoe UI", 8.75f);
    public static readonly Font Bold = new("Segoe UI Semibold", 10.5f);
    public static readonly Font Title = new("Segoe UI Semibold", 13f);
    public static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");
    static readonly string MonoFamily = FontFamily.Families.Any(f => f.Name == "Cascadia Mono") ? "Cascadia Mono" : "Consolas";

    public static Font Mono(float size, FontStyle style = FontStyle.Regular) => new(MonoFamily, size, style);
    public static string Money(decimal v) => v.ToString("#,0", Vi);
    public static string Short(decimal v) =>
        v >= 1_000_000_000 ? (v / 1_000_000_000).ToString("0.##", Vi) + " tỷ" :
        v >= 1_000_000 ? (v / 1_000_000).ToString("0.#", Vi) + " tr" : Money(v);

    /// <summary>Pha màu với trắng (amount 0..1) — nền nhạt cho nhãn.</summary>
    public static Color Tint(Color c, double amount = 0.88) =>
        Color.FromArgb((int)(c.R + (255 - c.R) * amount), (int)(c.G + (255 - c.G) * amount), (int)(c.B + (255 - c.B) * amount));

    public static (Color back, Color fore, string icon) Notice(NoticeKind k) => k switch
    {
        NoticeKind.Success => (Color.FromArgb(231, 246, 236), Ok, "✓"),
        NoticeKind.Warning => (Color.FromArgb(255, 244, 229), Color.FromArgb(154, 52, 18), "⚠"),
        NoticeKind.Error => (Color.FromArgb(253, 236, 236), Danger, "✖"),
        _ => (Color.FromArgb(232, 241, 251), Brand, "ℹ"),
    };

    /// <summary>Thẻ trắng có viền + tiêu đề; trả về (thẻ, vùng nội dung).</summary>
    public static (Panel card, Panel body) Card(string title)
    {
        var card = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(18, 12, 18, 14), Margin = new Padding(8) };
        card.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, card.ClientRectangle, Border, ButtonBorderStyle.Solid);
        var body = new Panel { Dock = DockStyle.Fill };
        var head = new Label { Text = title, Dock = DockStyle.Top, Height = 32, Font = Title, ForeColor = Brand, UseMnemonic = false };
        card.Controls.Add(body);
        card.Controls.Add(head);
        body.BringToFront();
        return (card, body);
    }

    public static Button PrimaryButton(string text) => new()
    {
        Text = text, AutoSize = true, Padding = new Padding(10, 4, 10, 4), FlatStyle = FlatStyle.Flat,
        BackColor = Brand, ForeColor = Color.White, Font = Bold, Cursor = Cursors.Hand, UseMnemonic = false,
        FlatAppearance = { BorderSize = 0 },
    };

    public static Button SecondaryButton(string text) => new()
    {
        Text = text, AutoSize = true, Padding = new Padding(8, 3, 8, 3), FlatStyle = FlatStyle.Flat,
        BackColor = Color.White, ForeColor = Brand, Cursor = Cursors.Hand, UseMnemonic = false,
        FlatAppearance = { BorderColor = Brand },
    };

    public static DataGridView Grid()
    {
        var g = new DataGridView
        {
            Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EnableHeadersVisualStyles = false,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, GridColor = Border,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing, ColumnHeadersHeight = 36,
        };
        g.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9.5f);
        g.ColumnHeadersDefaultCellStyle.BackColor = Nav;
        g.ColumnHeadersDefaultCellStyle.ForeColor = Muted;
        g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Nav;
        g.DefaultCellStyle.SelectionBackColor = BrandLight;
        g.DefaultCellStyle.SelectionForeColor = Ink;
        g.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(249, 250, 252);
        g.RowTemplate.Height = 32;
        return g;
    }

    public static Label Pill(string text, Color fore) => new()
    {
        Text = text, AutoSize = true, ForeColor = fore, BackColor = Tint(fore), Padding = new Padding(8, 3, 8, 3),
        Margin = new Padding(0, 0, 6, 6), Font = new Font("Segoe UI Semibold", 8.75f), UseMnemonic = false,
    };

    /// <summary>Ô số liệu: giá trị to, chú thích nhỏ.</summary>
    public static Panel Tile(string caption, string value, Color? valueColor, int width)
    {
        var p = new Panel { Width = width, Height = 64, BackColor = Bg, Margin = new Padding(0, 0, 8, 8), Padding = new Padding(12, 8, 8, 6) };
        var c = new Label { Text = caption, Dock = DockStyle.Top, Height = 18, ForeColor = Muted, Font = Small, UseMnemonic = false };
        var v = new Label { Text = value, Dock = DockStyle.Top, Height = 28, Font = new Font("Segoe UI Semibold", 12.5f), ForeColor = valueColor ?? Ink, AutoEllipsis = true, UseMnemonic = false };
        p.Controls.Add(c);
        p.Controls.Add(v);
        new ToolTip().SetToolTip(v, value);
        return p;
    }

    /// <summary>Thẻ KPI có vạch màu bên trái.</summary>
    public static Panel Kpi(string caption, string value, Color accent)
    {
        var p = new Panel { Width = 172, Height = 70, BackColor = Color.White, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(16, 8, 8, 6) };
        p.Paint += (_, e) =>
        {
            ControlPaint.DrawBorder(e.Graphics, p.ClientRectangle, Border, ButtonBorderStyle.Solid);
            using var b = new SolidBrush(accent);
            e.Graphics.FillRectangle(b, 0, 0, 4, p.Height);
        };
        var c = new Label { Text = caption, Dock = DockStyle.Top, Height = 20, ForeColor = Muted, Font = Small, UseMnemonic = false };
        var v = new Label { Text = value, Dock = DockStyle.Top, Height = 32, Font = new Font("Segoe UI Semibold", 16f), ForeColor = accent, AutoEllipsis = true, UseMnemonic = false };
        p.Controls.Add(c);
        p.Controls.Add(v);
        return p;
    }

    public static string RoleLabel(string role) => role switch
    {
        PartnerRoles.Customer => "Khách hàng",
        PartnerRoles.Supplier => "Nhà cung cấp",
        PartnerRoles.Both => "KH + NCC",
        _ => role,
    };

    public static Color RankColor(string rank) => rank switch { "A" => Ok, "B" => Brand, _ => Muted };
    public static Color RiskColor(string? risk) => risk switch { "high" => Danger, "warning" => Warn, _ => Ok };
}

/// <summary>Dựng phần "chi tiết" dạng thẻ trong 1 FlowLayoutPanel dọc (tiêu đề, nhãn màu, ô số liệu, bảng…).</summary>
sealed class DetailBuilder
{
    readonly FlowLayoutPanel _host;
    public int W { get; }

    public DetailBuilder(FlowLayoutPanel host)
    {
        _host = host;
        W = Math.Max(340, host.ClientSize.Width - 30);
    }

    public T Add<T>(T c) where T : Control { _host.Controls.Add(c); return c; }

    public void Title(string text) => Add(new Label
    {
        Text = text, AutoSize = true, MaximumSize = new Size(W, 0), Font = new Font("Segoe UI Semibold", 15f),
        ForeColor = Theme.Ink, Margin = new Padding(0, 0, 0, 8), UseMnemonic = false,
    });

    public void Section(string text) => Add(new Label
    {
        Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), ForeColor = Theme.Brand,
        Margin = new Padding(0, 14, 0, 6), UseMnemonic = false,
    });

    public void Text(string text, Color? color = null) => Add(new Label
    {
        Text = text, AutoSize = true, MaximumSize = new Size(W, 0), ForeColor = color ?? Theme.Ink, Margin = new Padding(0, 0, 0, 6), UseMnemonic = false,
    });

    public void Pills(params Label[] pills)
    {
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(W, 0), Margin = new Padding(0, 0, 0, 6) };
        f.Controls.AddRange(pills);
        Add(f);
    }

    public void Tiles(params (string caption, string value, Color? color)[] tiles)
    {
        int perRow = Math.Clamp(W / 150, 2, 4);
        int width = (W - 8 * perRow) / perRow;
        var f = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(W + 8, 0), Margin = new Padding(0, 4, 0, 4) };
        foreach (var t in tiles) f.Controls.Add(Theme.Tile(t.caption, t.value, t.color, width));
        Add(f);
    }

    public void Bar(string caption, double value)
    {
        var color = value >= 0.9 ? Theme.Ok : value >= 0.7 ? Theme.Teal : value >= 0.5 ? Theme.Warn : Theme.Danger;
        var p = new Panel { Width = W, Height = 40, Margin = new Padding(0, 6, 0, 4) };
        p.Paint += (_, e) =>
        {
            var g = e.Graphics;
            using var f1 = new Font("Segoe UI", 9f);
            using var f2 = new Font("Segoe UI Semibold", 9f);
            TextRenderer.DrawText(g, caption, f1, new Point(0, 0), Theme.Muted);
            TextRenderer.DrawText(g, value.ToString("0.00", Theme.Vi), f2, new Point(p.Width - 40, 0), color);
            using var track = new SolidBrush(Color.FromArgb(229, 231, 235));
            using var fill = new SolidBrush(color);
            g.FillRectangle(track, 0, 24, p.Width, 8);
            g.FillRectangle(fill, 0, 24, (int)(p.Width * Math.Clamp(value, 0, 1)), 8);
        };
        Add(p);
    }

    public void KeyValues(params (string key, string? value, Color? color)[] rows)
    {
        var t = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 6) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, W - 156));
        foreach (var (k, v, c) in rows.Where(r => !string.IsNullOrWhiteSpace(r.value)))
        {
            t.Controls.Add(new Label { Text = k, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 3, 6, 3), UseMnemonic = false });
            t.Controls.Add(new Label { Text = v, AutoSize = true, MaximumSize = new Size(W - 162, 0), ForeColor = c ?? Theme.Ink, Margin = new Padding(0, 3, 0, 3), UseMnemonic = false });
        }
        Add(t);
    }

    /// <summary>Bảng nhỏ. Cột có width 0 = lấp phần còn lại.</summary>
    public ListView Table(IEnumerable<(string[] cells, object? tag)> rows, params (string header, int width)[] cols)
    {
        var lv = new ListView
        {
            View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.FixedSingle,
            Font = Theme.Base, MultiSelect = false, Width = W, Margin = new Padding(0, 0, 0, 8),
        };
        int fixedW = cols.Where(c => c.width > 0).Sum(c => c.width);
        foreach (var (h, w) in cols) lv.Columns.Add(h, w > 0 ? w : Math.Max(120, W - fixedW - 24));
        int n = 0;
        foreach (var (cells, tag) in rows)
        {
            var it = new ListViewItem(cells) { Tag = tag };
            if (n++ % 2 == 1) it.BackColor = Color.FromArgb(249, 250, 252);
            lv.Items.Add(it);
        }
        lv.Height = Math.Min(Math.Max(n, 1), 12) * 24 + 32;
        return Add(lv);
    }
}

// =================================================================================================
// Trang "Danh mục sản phẩm": KPI + cây (lọc nhanh) + chi tiết dạng thẻ.
// =================================================================================================
sealed partial class ProductsPage : UserControl
{
    readonly FlowLayoutPanel _kpis = new() { Dock = DockStyle.Top, Height = 80, WrapContents = false, Padding = new Padding(8, 0, 0, 10) };
    readonly Label _summary = new() { Dock = DockStyle.Top, Height = 26, ForeColor = Theme.Muted, Font = new Font("Segoe UI", 9.5f, FontStyle.Italic), AutoEllipsis = true, Padding = new Padding(8, 0, 0, 0), UseMnemonic = false };
    readonly TextBox _search = new() { Dock = DockStyle.Top, PlaceholderText = "Tìm sản phẩm theo tên, mã…", Font = new Font("Segoe UI", 10f) };
    readonly FlowLayoutPanel _filters = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(0, 7, 0, 4) };
    readonly TreeView _tree = new() { Dock = DockStyle.Fill, HideSelection = false, Font = new Font("Segoe UI", 10f), BorderStyle = BorderStyle.None, ItemHeight = 26, FullRowSelect = true, ShowLines = false, HotTracking = true, Indent = 20, CheckBoxes = true };
    readonly FlowLayoutPanel _detail = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    static readonly (string key, string text)[] Filters = { ("all", "Tất cả"), ("habit", "🧠 Tự áp chờ duyệt"), ("review", "⚠ Cần duyệt"), ("sold", "Bán ra"), ("bought", "Mua vào"), ("promo", "Có hàng tặng") };
    CatalogSnapshot? _snap;
    object? _shown;
    string _filter = "all";
    int _lastWidth;

    public ProductsPage(ApiClient api, Func<string> mst, Action<string, NoticeKind> notify)
    {
        _api = api;
        _mst = mst;
        _notify = notify;
        Dock = DockStyle.Fill;
        BackColor = Theme.Bg;
        foreach (var (key, text) in Filters)
        {
            var rb = new RadioButton
            {
                Text = text, Appearance = Appearance.Button, AutoSize = true, FlatStyle = FlatStyle.Flat, Checked = key == "all",
                Margin = new Padding(0, 0, 6, 4), Padding = new Padding(4, 0, 4, 0), Cursor = Cursors.Hand, UseMnemonic = false, BackColor = Color.White,
            };
            rb.FlatAppearance.CheckedBackColor = Theme.BrandLight;
            rb.FlatAppearance.BorderColor = Theme.Border;
            rb.CheckedChanged += (_, _) => { if (rb.Checked) { _filter = key; BuildTree(); } };
            _filters.Controls.Add(rb);
        }

        var (leftCard, leftBody) = Theme.Card("Cây danh mục");
        leftBody.Controls.Add(_tree);
        leftBody.Controls.Add(_filters);
        leftBody.Controls.Add(_search);
        leftBody.Controls.Add(BuildEditing());
        _tree.BringToFront();
        var (rightCard, rightBody) = Theme.Card("Chi tiết");
        rightBody.Controls.Add(_detail);

        var split = new SplitContainer { Size = new Size(1300, 700), SplitterDistance = 500, Dock = DockStyle.Fill, SplitterWidth = 4, BackColor = Theme.Bg };
        split.Panel1.Controls.Add(leftCard);
        split.Panel2.Controls.Add(rightCard);
        bool splitInit = false;
        split.SizeChanged += (_, _) => { if (!splitInit && split.Width > 700) { splitInit = true; split.SplitterDistance = (int)(split.Width * 0.44); } };
        Controls.Add(split);
        Controls.Add(_summary);
        Controls.Add(_kpis);
        split.BringToFront();

        _tree.AfterSelect += (_, e) => { TrackAnchor(e.Node); ShowDetail(e.Node?.Tag); UpdateButtons(); };
        _tree.AfterCheck += (_, e) => OnChecked(e.Node);
        _search.TextChanged += (_, _) => BuildTree();
        _detail.SizeChanged += (_, _) => { if (Math.Abs(_detail.Width - _lastWidth) > 30) { _lastWidth = _detail.Width; ShowDetail(_shown); } };
        Bind(null);
    }

    public void Bind(CatalogSnapshot? snap)
    {
        _snap = snap;
        RefreshPending();
        _kpis.Controls.Clear();
        if (snap is null)
        {
            _summary.Text = "Chưa có danh mục — bấm \"⚡ Tạo danh mục tự động\" ở phía trên.";
            _tree.Nodes.Clear();
            ShowDetail(null);
            UpdateButtons();
            return;
        }
        var s = snap.Stats;
        _kpis.Controls.AddRange(new Control[]
        {
            Theme.Kpi("Sản phẩm", s.Products.ToString("N0", Theme.Vi), Theme.Brand),
            Theme.Kpi("Nhóm danh mục", s.Categories.ToString("N0", Theme.Vi), Theme.Teal),
            Theme.Kpi("Cần duyệt", s.NeedsReview.ToString("N0", Theme.Vi), s.NeedsReview > 0 ? Theme.Warn : Theme.Ok),
            Theme.Kpi("HĐ đầu ra / vào", $"{s.OutputInvoices:N0} / {s.InputInvoices:N0}", Theme.Purple),
            Theme.Kpi("Dòng hàng → nhóm", $"{s.Lines:N0} → {s.ItemGroups:N0}", Theme.Muted),
            Theme.Kpi("Gọi AI", s.AiCalls == 0 ? "—" : $"{s.AiCalls} · {(s.PromptTokens + s.CompletionTokens) / 1000.0:0.#}k", Theme.Purple),
        });
        _summary.Text = $"{snap.BusinessSummary}   —   {snap.AiEngine} · {s.DurationSeconds:0.#} giây · tạo lúc {snap.GeneratedAt:dd/MM/yyyy HH:mm} · dữ liệu {s.From:dd/MM/yyyy} – {s.To:dd/MM/yyyy}";
        BuildTree();
        if (_tree.Nodes.Count > 0) _tree.SelectedNode = _tree.Nodes[0];
        UpdateButtons();
    }

    bool Pass(Product p, string q) =>
        (q.Length == 0 || TextNormalizer.Unaccent(p.Name).Contains(q) || p.Code.ToLowerInvariant().Contains(q) || p.ItemCodes.Any(c => c.ToLowerInvariant().Contains(q)))
        && _filter switch { "habit" => _pendingCodes.Contains(p.Code), "review" => p.NeedsReview, "sold" => p.Sold, "bought" => p.Purchased, "promo" => p.PromoCount > 0, _ => true };

    bool AnyPass(CategoryNode c, string q) => c.Products.Any(p => Pass(p, q)) || c.Children.Any(x => AnyPass(x, q));

    void BuildTree()
    {
        _building = true;
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        if (_snap != null)
        {
            var q = TextNormalizer.Unaccent(_search.Text);
            foreach (var c in _snap.Categories) AddCategory(_tree.Nodes, c, q);
            if (q.Length > 0 || _filter != "all") _tree.ExpandAll();
            else foreach (TreeNode n in _tree.Nodes) n.Expand();
        }
        _tree.EndUpdate();
        _building = false;
    }

    void AddCategory(TreeNodeCollection parent, CategoryNode c, string q)
    {
        if (!AnyPass(c, q)) return;
        var node = parent.Add($"{c.Name}   ({c.TotalProducts})");
        node.Tag = c;
        node.NodeFont = new Font("Segoe UI Semibold", 10f);
        node.ForeColor = c.Level == 1 ? Theme.Brand : Theme.Teal;
        node.Checked = _checkedCats.Contains(c.Code);
        foreach (var child in c.Children) AddCategory(node.Nodes, child, q);
        foreach (var p in c.Products.Where(p => Pass(p, q)))
        {
            var mark = p.UserMerged ? "   ⧉" : p.NameLocked || p.CategoryLocked ? "   ✎" : "";
            bool pending = _pendingCodes.Contains(p.Code);
            var pn = node.Nodes.Add((p.NeedsReview ? "⚠ " : "") + $"{p.Code}   {p.Name}{mark}{(pending ? "   🧠 chờ duyệt" : "")}");
            pn.Tag = p;
            if (pending) pn.ForeColor = Theme.Purple;
            pn.Checked = _checkedProducts.Contains(p.Code);
            if (!pending) pn.ForeColor = p.NeedsReview ? Theme.Warn : Theme.Ink;
        }
    }

    TreeNode? FindNode(TreeNodeCollection nodes, object tag)
    {
        foreach (TreeNode n in nodes)
        {
            if (ReferenceEquals(n.Tag, tag)) return n;
            if (FindNode(n.Nodes, tag) is { } f) return f;
        }
        return null;
    }

    static IEnumerable<Product> AllProducts(CategoryNode c) => c.Products.Concat(c.Children.SelectMany(AllProducts));

    static string AttrLabel(string k) => k switch
    {
        "brand" => "Thương hiệu", "spec" => "Quy cách", "size" => "Kích thước", "duration" => "Thời hạn", "package" => "Đóng gói",
        "audience" => "Đối tượng", "quota" => "Hạn mức", _ => k,
    };

    void ShowDetail(object? tag)
    {
        _shown = tag;
        _detail.SuspendLayout();
        _detail.Controls.Clear();
        var d = new DetailBuilder(_detail);
        switch (tag)
        {
            case Product p: RenderPending(d, p); RenderProduct(d, p); break;
            case CategoryNode c: RenderCategory(d, c); break;
            default: d.Text(_snap is null ? "Chưa có dữ liệu." : "Chọn một nhóm hoặc sản phẩm ở cây bên trái để xem chi tiết.", Theme.Muted); break;
        }
        _detail.ResumeLayout();
    }

    static void RenderProduct(DetailBuilder d, Product p)
    {
        d.Title(p.Name);
        var pills = new List<Label>
        {
            Theme.Pill(p.Code, Theme.Brand),
            Theme.Pill(p.ItemTypeLabel, Theme.Teal),
            Theme.Pill(p.Sold && p.Purchased ? "Bán ra + mua vào" : p.Sold ? "Bán ra" : "Mua vào", Theme.Purple),
            p.NeedsReview ? Theme.Pill("⚠ Cần duyệt", Theme.Warn) : Theme.Pill("✓ AI tin cậy", Theme.Ok),
        };
        if (p.Unit.Length > 0) pills.Add(Theme.Pill("ĐVT: " + p.Unit, Theme.Muted));
        if (p.UserMerged) pills.Add(Theme.Pill("⧉ Gộp thủ công", Theme.Purple));
        if (p.NameLocked) pills.Add(Theme.Pill("🔒 Tên do người dùng đặt", Theme.Brand));
        if (p.CategoryLocked) pills.Add(Theme.Pill("📌 Nhóm do người dùng chọn", Theme.Teal));
        d.Pills(pills.ToArray());
        d.Tiles(
            ("Số hóa đơn", p.InvoiceCount.ToString("N0", Theme.Vi), null),
            ("Doanh số", Theme.Short(p.TotalAmountVnd) + " đ", Theme.Brand),
            ("Đơn giá TB", p.AvgPrice > 0 ? Theme.Money(p.AvgPrice) + " đ" : "—", null),
            ("Khoảng giá", p.MaxPrice > 0 ? $"{Theme.Short(p.MinPrice)} – {Theme.Short(p.MaxPrice)}" : "—", null),
            ("Tổng số lượng", p.TotalQty.ToString("#,0.##", Theme.Vi), null),
            ("Dòng hàng tặng", p.PromoCount.ToString(), p.PromoCount > 0 ? Theme.Warn : null),
            ("Thuế suất", p.VatRates.Count > 0 ? string.Join(", ", p.VatRates.Select(TaxCategories.Label)) : "—", null),
            ("Giao dịch", $"{p.FirstDate:dd/MM/yy} → {p.LastDate:dd/MM/yy}", null));
        d.Bar("Độ tin cậy của AI", p.Confidence);
        if (p.Attributes.Count > 0)
        {
            d.Section("Thuộc tính");
            d.Pills(p.Attributes.Select(a => Theme.Pill($"{AttrLabel(a.Key)}: {a.Value}", Theme.Teal)).ToArray());
        }
        if (p.Members.Count > 1)
        {
            d.Section($"Mặt hàng gốc gộp vào sản phẩm này ({p.Members.Count}) — muốn để chi tiết thì bấm ✂ Tách");
            d.Table(p.Members.OrderByDescending(m => m.TotalAmountVnd).Select(m => (new[]
                    { m.Name, m.Sold && m.Purchased ? "ra+vào" : m.Sold ? "ra" : "vào", m.InvoiceCount.ToString(), Theme.Money(m.TotalAmountVnd) }, (object?)null)),
                ("Tên chuẩn", 0), ("Chiều", 64), ("Số HĐ", 60), ("Doanh số", 110));
        }
        if (p.ItemCodes.Count > 0)
        {
            d.Section("Mã hàng trên hóa đơn");
            d.Pills(p.ItemCodes.Select(c => Theme.Pill(c, Theme.Muted)).ToArray());
        }
        if (!string.IsNullOrWhiteSpace(p.Note))
        {
            d.Section("Ghi chú của AI");
            d.Text(p.Note!, Theme.Muted);
        }
        d.Section($"Tên gốc trên hóa đơn ({p.RawNames.Count} biến thể)");
        d.Table(p.RawNames.Select(r => (new[] { r.Count.ToString(), r.Name }, (object?)null)), ("Lần", 56), ("Tên gốc", 0));
    }

    void RenderCategory(DetailBuilder d, CategoryNode c)
    {
        var all = AllProducts(c).ToList();
        d.Title(c.Name);
        d.Pills(Theme.Pill(c.Code, Theme.Brand), Theme.Pill($"Nhóm cấp {c.Level}", Theme.Teal));
        d.Tiles(
            ("Sản phẩm", c.TotalProducts.ToString("N0", Theme.Vi), Theme.Brand),
            ("Nhóm con", c.Children.Count.ToString(), null),
            ("Doanh số", Theme.Short(all.Sum(p => p.TotalAmountVnd)) + " đ", Theme.Brand),
            ("Cần duyệt", all.Count(p => p.NeedsReview).ToString(), all.Any(p => p.NeedsReview) ? Theme.Warn : Theme.Ok));
        if (!string.IsNullOrWhiteSpace(c.Description)) d.Text(c.Description!, Theme.Muted);
        if (c.Children.Count > 0)
        {
            d.Section("Nhóm con");
            d.Pills(c.Children.Select(x => Theme.Pill($"{x.Name} ({x.TotalProducts})", Theme.Teal)).ToArray());
        }
        d.Section("Sản phẩm trong nhóm — nhấp đúp để mở");
        var lv = d.Table(all.OrderByDescending(p => p.TotalAmountVnd).Take(200)
                            .Select(p => (new[] { p.Code, p.Name, p.InvoiceCount.ToString(), Theme.Money(p.TotalAmountVnd) }, (object?)p)),
                         ("Mã", 130), ("Tên", 0), ("Số HĐ", 64), ("Doanh số", 110));
        lv.DoubleClick += (_, _) =>
        {
            if (lv.SelectedItems.Count == 0 || lv.SelectedItems[0].Tag is not Product p) return;
            if (FindNode(_tree.Nodes, p) is { } n) { _tree.SelectedNode = n; n.EnsureVisible(); }
        };
    }
}

// =================================================================================================
// Trang "Danh mục đối tác": KPI + lưới (hạng / rủi ro có màu) + chi tiết dạng thẻ có nút "Làm mới".
// =================================================================================================
sealed class PartnersPage : UserControl
{
    readonly FlowLayoutPanel _kpis = new() { Dock = DockStyle.Top, Height = 80, WrapContents = false, Padding = new Padding(8, 0, 0, 10) };
    readonly TextBox _search = new() { Width = 260, PlaceholderText = "Tìm MST / tên đối tác…", Font = new Font("Segoe UI", 10f) };
    readonly ComboBox _role = new() { Width = 140, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly ComboBox _rank = new() { Width = 110, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Label _count = new() { AutoSize = true, ForeColor = Theme.Muted, Padding = new Padding(8, 7, 0, 0) };
    readonly DataGridView _grid = Theme.Grid();
    readonly FlowLayoutPanel _detail = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    readonly Func<string, Task<Partner>> _refresh;
    readonly Action<string> _status;
    static readonly (string role, string label)[] Roles = { ("", "Tất cả vai trò"), (PartnerRoles.Customer, "Khách hàng"), (PartnerRoles.Supplier, "Nhà cung cấp"), (PartnerRoles.Both, "KH + NCC") };
    CatalogSnapshot? _snap;
    Partner? _shown;
    int _lastWidth;
    bool _busy;

    public PartnersPage(Func<string, Task<Partner>> refresh, Action<string> status)
    {
        _refresh = refresh; _status = status;
        Dock = DockStyle.Fill;
        BackColor = Theme.Bg;

        _role.Items.AddRange(Roles.Select(r => (object)r.label).ToArray()); _role.SelectedIndex = 0;
        _rank.Items.AddRange(new object[] { "Tất cả hạng", "Hạng A", "Hạng B", "Hạng C" }); _rank.SelectedIndex = 0;
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false, Padding = new Padding(0, 2, 0, 0) };
        bar.Controls.AddRange(new Control[] { _search, _role, _rank, _count });

        // Lưới chỉ giữ cột chính; nhóm / ngành / địa chỉ xem ở thẻ chi tiết bên phải.
        (string head, float weight, int min)[] cols =
        {
            ("Hạng", 5, 54), ("MST", 11, 100), ("Tên đối tác", 40, 160), ("Vai trò", 7, 62),
            ("Số HĐ", 6, 58), ("Giá trị", 9, 78), ("GD cuối", 8, 78), ("Trạng thái MST", 12, 96),
        };
        for (int i = 0; i < cols.Length; i++)
        {
            var c = new DataGridViewTextBoxColumn { HeaderText = cols[i].head, FillWeight = cols[i].weight, MinimumWidth = cols[i].min, SortMode = DataGridViewColumnSortMode.Automatic };
            if (i is 0) { c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter; c.DefaultCellStyle.Font = new Font("Segoe UI Semibold", 9.5f); }
            if (i is 4 or 5) c.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            if (i == 6) c.DefaultCellStyle.Format = "dd/MM/yy";
            _grid.Columns.Add(c);
        }
        _grid.Columns.Add(new DataGridViewButtonColumn
        {
            HeaderText = "", Text = "↻", UseColumnTextForButtonValue = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 40,
            FlatStyle = FlatStyle.Flat, ToolTipText = "Làm mới thông tin MST (tra cứu)",
        });
        // Giá trị lưu dạng số (để sắp xếp đúng) nhưng hiển thị gọn: 206,1 tr / 1,25 tỷ.
        _grid.CellFormatting += (_, e) =>
        {
            if (e.ColumnIndex == 5 && e.Value is decimal v) { e.Value = Theme.Short(v); e.FormattingApplied = true; }
        };
        _grid.CellContentClick += async (_, e) =>
        {
            if (e.RowIndex < 0 || _grid.Columns[e.ColumnIndex] is not DataGridViewButtonColumn) return;
            if (_grid.Rows[e.RowIndex].Tag is Partner p) await RefreshAsync(p);
        };
        _grid.SelectionChanged += (_, _) => ShowDetail(_grid.CurrentRow?.Tag as Partner);

        var (leftCard, leftBody) = Theme.Card("Danh sách đối tác");
        leftBody.Controls.Add(_grid);
        leftBody.Controls.Add(bar);
        _grid.BringToFront();
        var (rightCard, rightBody) = Theme.Card("Chi tiết đối tác");
        rightBody.Controls.Add(_detail);
        var split = new SplitContainer { Size = new Size(1300, 700), SplitterDistance = 760, Dock = DockStyle.Fill, SplitterWidth = 4, BackColor = Theme.Bg };
        split.Panel1.Controls.Add(leftCard);
        split.Panel2.Controls.Add(rightCard);
        bool splitInit = false;
        split.SizeChanged += (_, _) => { if (!splitInit && split.Width > 900) { splitInit = true; split.SplitterDistance = split.Width - Math.Max(420, (int)(split.Width * 0.36)); } };
        Controls.Add(split);
        Controls.Add(_kpis);
        split.BringToFront();

        _search.TextChanged += (_, _) => Fill();
        _role.SelectedIndexChanged += (_, _) => Fill();
        _rank.SelectedIndexChanged += (_, _) => Fill();
        _detail.SizeChanged += (_, _) => { if (Math.Abs(_detail.Width - _lastWidth) > 30) { _lastWidth = _detail.Width; ShowDetail(_shown); } };
        Bind(null);
    }

    public void Bind(CatalogSnapshot? snap)
    {
        _snap = snap;
        _kpis.Controls.Clear();
        if (snap != null)
        {
            var ps = snap.Partners;
            int high = ps.Count(p => p.MstRisk == "high");
            _kpis.Controls.AddRange(new Control[]
            {
                Theme.Kpi("Tổng đối tác", ps.Count.ToString("N0", Theme.Vi), Theme.Brand),
                Theme.Kpi("Khách hàng", ps.Count(p => p.Role != PartnerRoles.Supplier).ToString("N0", Theme.Vi), Theme.Purple),
                Theme.Kpi("Nhà cung cấp", ps.Count(p => p.Role != PartnerRoles.Customer).ToString("N0", Theme.Vi), Theme.Teal),
                Theme.Kpi("Hạng A", ps.Count(p => p.Rank == "A").ToString("N0", Theme.Vi), Theme.Ok),
                Theme.Kpi("Đã tra cứu MST", ps.Count(p => p.RefreshedAt != null).ToString("N0", Theme.Vi), Theme.Muted),
                Theme.Kpi("Rủi ro cao", high.ToString(), high > 0 ? Theme.Danger : Theme.Ok),
            });
        }
        Fill();
    }

    void Fill()
    {
        _grid.Rows.Clear();
        if (_snap is null) { _count.Text = "Chưa có danh mục."; ShowDetail(null); return; }
        var q = TextNormalizer.Unaccent(_search.Text);
        var role = Roles[Math.Max(0, _role.SelectedIndex)].role;
        var rank = _rank.SelectedIndex <= 0 ? "" : ((string)_rank.SelectedItem!)[^1..];
        var list = _snap.Partners.Where(p =>
            (role.Length == 0 || p.Role == role) && (rank.Length == 0 || p.Rank == rank) &&
            (q.Length == 0 || p.Mst.Contains(q) || TextNormalizer.Unaccent(p.Name).Contains(q) || TextNormalizer.Unaccent(p.OfficialName).Contains(q))).ToList();
        foreach (var p in list) SetRow(_grid.Rows[_grid.Rows.Add()], p);
        _count.Text = $"{list.Count:N0} / {_snap.Partners.Count:N0} đối tác";
        ShowDetail(_grid.CurrentRow?.Tag as Partner);   // SelectionChanged chạy lúc Rows.Add (chưa có Tag) → hiện lại sau khi nạp xong
    }

    static void SetRow(DataGridViewRow row, Partner p)
    {
        row.Tag = p;
        var role = p.Role == PartnerRoles.Both ? "KH+NCC" : p.Role == PartnerRoles.Customer ? "KH" : "NCC";
        row.SetValues(p.Rank, p.Mst, p.OfficialName ?? p.Name, role, p.InvoiceCountOut + p.InvoiceCountIn,
            p.AmountOutVnd + p.AmountInVnd, p.LastDate.ToDateTime(TimeOnly.MinValue),
            p.MstStatus ?? (p.RefreshError != null ? "⚠ lỗi tra cứu" : "—"));
        var rc = Theme.RankColor(p.Rank);
        row.Cells[0].Style.ForeColor = rc;
        row.Cells[0].Style.BackColor = Theme.Tint(rc, 0.85);
        row.Cells[3].Style.ForeColor = p.Role == PartnerRoles.Supplier ? Theme.Teal : Theme.Purple;
        row.Cells[7].Style.ForeColor = p.MstStatus is null ? (p.RefreshError != null ? Theme.Warn : Theme.Muted) : Theme.RiskColor(p.MstRisk);
    }

    async Task RefreshAsync(Partner p)
    {
        if (_busy) return;
        if (p.IsIndividualGroup) { _status("Nhóm khách lẻ không có MST để tra cứu."); return; }
        _busy = true;
        _status($"Đang tra cứu MST {p.Mst}… (có thể mất tới ~1 phút)");
        UseWaitCursor = true;
        try
        {
            var updated = await _refresh(p.Key);
            var i = _snap!.Partners.FindIndex(x => x.Key == updated.Key);
            if (i >= 0) _snap.Partners[i] = updated;
            foreach (DataGridViewRow row in _grid.Rows)
                if (row.Tag is Partner rp && rp.Key == updated.Key) SetRow(row, updated);
            ShowDetail(updated);
            _status(updated.RefreshError is null ? $"Đã cập nhật {updated.Mst}: {updated.OfficialName} — {updated.MstStatus}" : $"Tra cứu {updated.Mst} lỗi: {updated.RefreshError}");
        }
        catch (Exception ex)
        {
            _status("Làm mới lỗi: " + ex.Message);
            MessageBox.Show(this, ex.Message, "Làm mới đối tác", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _busy = false; UseWaitCursor = false; }
    }

    void ShowDetail(Partner? p)
    {
        _shown = p;
        _detail.SuspendLayout();
        _detail.Controls.Clear();
        var d = new DetailBuilder(_detail);
        if (p is null)
        {
            d.Text(_snap is null ? "Chưa có dữ liệu." : "Chọn một đối tác ở danh sách bên trái.", Theme.Muted);
            _detail.ResumeLayout();
            return;
        }
        d.Title(p.OfficialName ?? p.Name);
        var pills = new List<Label>
        {
            Theme.Pill(p.Mst.Length > 0 ? "MST " + p.Mst : "Không có MST", Theme.Brand),
            Theme.Pill(Theme.RoleLabel(p.Role), Theme.Purple),
            Theme.Pill("Hạng " + p.Rank, Theme.RankColor(p.Rank)),
        };
        if (!string.IsNullOrEmpty(p.Segment)) pills.Add(Theme.Pill(PartnerSegments.Label(p.Segment), Theme.Teal));
        if (!string.IsNullOrEmpty(p.Industry)) pills.Add(Theme.Pill(p.Industry!, Theme.Teal));
        if (p.MstRisk == "high") pills.Add(Theme.Pill("⛔ Rủi ro cao", Theme.Danger));
        else if (p.MstRisk == "warning") pills.Add(Theme.Pill("⚠ Cần lưu ý", Theme.Warn));
        d.Pills(pills.ToArray());
        d.Tiles(
            ("HĐ bán cho họ", p.InvoiceCountOut.ToString("N0", Theme.Vi), null),
            ("Giá trị bán", Theme.Short(p.AmountOutVnd) + " đ", Theme.Brand),
            ("HĐ mua của họ", p.InvoiceCountIn.ToString("N0", Theme.Vi), null),
            ("Giá trị mua", Theme.Short(p.AmountInVnd) + " đ", Theme.Teal),
            ("Giao dịch đầu", p.FirstDate.ToString("dd/MM/yyyy"), null),
            ("Giao dịch cuối", p.LastDate.ToString("dd/MM/yyyy"), null));

        d.Section("Thông tin MST");
        if (p.RefreshedAt is { } at)
            d.KeyValues(("Tên chính thức", p.OfficialName, null), ("Trạng thái", p.MstStatus, Theme.RiskColor(p.MstRisk)),
                        ("Địa chỉ đăng ký", p.OfficialAddress, null), ("CQT quản lý", p.TaxOffice, null),
                        ("Tên trên hóa đơn", p.Name, Theme.Muted), ("Tra cứu lúc", at.ToString("dd/MM/yyyy HH:mm"), Theme.Muted));
        else
        {
            d.Text("Chưa tra cứu — đang dùng tên / địa chỉ in trên hóa đơn.", Theme.Muted);
            d.KeyValues(("Tên trên hóa đơn", p.Name, null), ("Địa chỉ trên HĐ", p.Address, null));
        }
        if (p.RefreshError != null) d.Text("⚠ " + p.RefreshError, Theme.Warn);
        if (!p.IsIndividualGroup)
        {
            var btn = Theme.PrimaryButton(_busy ? "⏳  Đang tra cứu…" : "↻  Làm mới thông tin MST");
            btn.Enabled = !_busy;
            btn.Margin = new Padding(0, 4, 0, 6);
            btn.Click += async (_, _) => await RefreshAsync(p);
            d.Add(btn);
        }

        if (p.TopProducts.Count > 0)
        {
            d.Section("Sản phẩm giao dịch chính");
            d.Table(p.TopProducts.Select(t => (new[] { t.ProductCode, t.ProductName, Theme.Money(t.AmountVnd), t.Direction == Direction.Out ? "Bán" : "Mua" }, (object?)null)),
                    ("Mã", 130), ("Tên", 0), ("Giá trị (đ)", 110), ("Chiều", 56));
        }
        if (p.BranchMsts.Count > 0)
        {
            d.Section("Chi nhánh");
            d.Pills(p.BranchMsts.Select(b => Theme.Pill(b, Theme.Muted)).ToArray());
        }
        _detail.ResumeLayout();
    }
}
