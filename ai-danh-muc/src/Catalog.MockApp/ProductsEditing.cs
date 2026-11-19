using Catalog.Core;

namespace Catalog.MockApp;

// =================================================================================================
// Chỉnh sửa thủ công trên trang "Danh mục sản phẩm" (Human-in-the-loop):
// tick chọn trên cây → Gộp / Tách / Chuyển nhóm / Đổi tên / Gộp nhóm / Hoàn tác / Xem "AI đã học".
// Mỗi thao tác gọi POST /api/catalog/{mst}/edits/... — API ghi khóa + quy tắc + nhật ký để lần tạo sau AI làm sẵn.
// =================================================================================================
sealed partial class ProductsPage
{
    readonly ApiClient _api;
    readonly Func<string> _mst;
    readonly Action<string, NoticeKind> _notify;
    readonly HashSet<string> _checkedProducts = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _checkedCats = new(StringComparer.OrdinalIgnoreCase);
    readonly ToolTip _tip = new() { InitialDelay = 300, AutoPopDelay = 12000 };
    readonly Label _selInfo = new() { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(4, 8, 0, 0), UseMnemonic = false };
    Button _bMerge = null!, _bSplit = null!, _bMove = null!, _bRename = null!, _bCatMerge = null!, _bUndo = null!, _bLearned = null!, _bClear = null!, _bApprove = null!;
    HashSet<string> _pendingCodes = new(StringComparer.OrdinalIgnoreCase);
    bool _building, _busy;
    /// <summary>Điểm neo cho Shift + click / Shift + ↑↓ (Tag của node: Product hoặc CategoryNode).</summary>
    object? _anchor;

    /// <summary>Danh mục đã đổi sau 1 thao tác chỉnh sửa / hoàn tác (để trang đối tác cập nhật theo).</summary>
    public event Action<CatalogSnapshot>? Edited;

    /// <summary>Bảng phím tắt — dùng cho hộp thoại F1 và tooltip.</summary>
    static readonly (string group, string keys, string action)[] Shortcuts =
    {
        ("Chọn nhiều", "Click", "Xem chi tiết sản phẩm / nhóm"),
        ("Chọn nhiều", "Ctrl + Click", "Tick / bỏ tick từng dòng"),
        ("Chọn nhiều", "Shift + Click", "Tick cả đoạn: từ dòng đang chọn đến dòng được click"),
        ("Chọn nhiều", "Ctrl + Shift + Click", "Tick thêm cả đoạn, giữ các dòng đã tick"),
        ("Chọn nhiều", "Shift + ↑ / ↓", "Tick cả đoạn bằng bàn phím"),
        ("Chọn nhiều", "Space", "Tick / bỏ tick dòng đang chọn"),
        ("Chọn nhiều", "Ctrl + A", "Tick mọi sản phẩm trong nhóm đang chọn"),
        ("Chọn nhiều", "Esc", "Bỏ tick tất cả (đang ở ô tìm kiếm: xóa từ khóa)"),
        ("Thao tác", "Ctrl + Enter", "Duyệt sản phẩm đã tick / đang chọn (khóa tên + nhóm, đồng ý thay đổi tự áp)"),
        ("Thao tác", "Ctrl + G", "Gộp các sản phẩm đã tick"),
        ("Thao tác", "Ctrl + T", "Tách sản phẩm đang chọn (để chi tiết)"),
        ("Thao tác", "Ctrl + M", "Chuyển sản phẩm đã tick sang nhóm khác"),
        ("Thao tác", "F2", "Đổi tên sản phẩm / nhóm đang chọn"),
        ("Thao tác", "Ctrl + Shift + G", "Gộp các nhóm đã tick (A vào B, hoặc thành nhóm mới)"),
        ("Thao tác", "Ctrl + Z", "Hoàn tác thao tác gần nhất"),
        ("Thao tác", "Ctrl + I", "Xem AI đã học từ chỉnh sửa"),
        ("Khác", "Ctrl + F", "Tìm sản phẩm theo tên / mã"),
        ("Khác", "Enter / Esc", "Trong hộp thoại: Lưu / Hủy"),
        ("Khác", "F1", "Mở bảng phím tắt này"),
        ("Khác", "F11", "Nhật ký xử lý toàn màn hình"),
    };

    /// <summary>Thanh công cụ chỉnh sửa + chọn nhiều bằng chuột (Ctrl / Shift) và bàn phím.</summary>
    Control BuildEditing()
    {
        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(0, 0, 0, 4) };
        Button B(string text, string tip, Action click)
        {
            var b = Theme.SecondaryButton(text);
            b.Margin = new Padding(0, 0, 6, 6);
            _tip.SetToolTip(b, tip);
            b.Click += (_, _) => click();
            bar.Controls.Add(b);
            return b;
        }
        _bApprove = B("✓ Duyệt", "Duyệt sản phẩm đã tick (hoặc đang chọn): giữ tên + nhóm như hiện tại, đồng ý các thay đổi tự áp — Ctrl + Enter\n" +
                                  "Lần cập nhật sau hệ thống giữ nguyên như đã duyệt.", Approve);
        _bMerge = B("⧉ Gộp sản phẩm", "Gộp các sản phẩm đã tick thành 1 (đặt tên mới, chọn nhóm) — Ctrl + G\nChọn nhanh: Shift + click (cả đoạn), Ctrl + click (từng dòng).\nLần tạo sau AI tự gộp các mặt hàng này và biến thể mới cùng loại.", MergeProducts);
        _bSplit = B("✂ Tách", "Tách sản phẩm đang chọn thành các sản phẩm chi tiết — Ctrl + T\nLần tạo sau AI không gộp lại.", SplitProduct);
        _bMove = B("↪ Chuyển nhóm", "Chuyển sản phẩm đã tick (hoặc đang chọn) sang nhóm khác, giữ nguyên mã — Ctrl + M", MoveProducts);
        _bRename = B("✎ Đổi tên", "Đổi tên sản phẩm / nhóm đang chọn — F2\nAI lần sau không ghi đè.", Rename);
        _bCatMerge = B("⊕ Gộp nhóm", "Gộp các nhóm đã tick vào nhóm khác (A vào B) hoặc thành nhóm mới — Ctrl + Shift + G", MergeCategories);
        _bUndo = B("↶ Hoàn tác", "Hoàn tác thao tác gần nhất (hoặc lần tạo danh mục gần nhất) — Ctrl + Z", Undo);
        _bLearned = B("🧠 AI đã học", "Xem thói quen AI rút ra từ các lần chỉnh sửa (áp dụng ở lần tạo sau) — Ctrl + I", ShowLearned);
        _bClear = B("Bỏ chọn", "Bỏ tick tất cả — Esc", ClearChecks);
        B("⌨ Phím tắt", "Bảng phím tắt — F1", ShowShortcuts);
        bar.Controls.Add(_selInfo);

        _tree.NodeMouseClick += OnNodeClick;
        _tree.KeyDown += OnTreeKey;
        return bar;
    }

    // ---------------- Chọn nhiều: Ctrl / Shift ----------------

    void OnNodeClick(object? sender, TreeNodeMouseClickEventArgs e)
    {
        if (e.Button != MouseButtons.Left || e.Node is null) return;
        var hit = _tree.HitTest(e.Location).Location;
        if (hit is TreeViewHitTestLocations.StateImage or TreeViewHitTestLocations.PlusMinus) return;   // ô tick / nút mở: để TreeView tự xử lý
        var mod = ModifierKeys;
        if (mod.HasFlag(Keys.Shift)) CheckRange(e.Node, add: mod.HasFlag(Keys.Control));
        else if (mod.HasFlag(Keys.Control)) e.Node.Checked = !e.Node.Checked;   // AfterCheck → OnChecked cập nhật danh sách
    }

    void OnTreeKey(object? sender, KeyEventArgs e)
    {
        if (!e.Shift || e.KeyCode is not (Keys.Up or Keys.Down) || _tree.SelectedNode is not { } cur) return;
        var next = e.KeyCode == Keys.Up ? cur.PrevVisibleNode : cur.NextVisibleNode;
        e.Handled = e.SuppressKeyPress = true;
        if (next is null) return;
        _anchor ??= cur.Tag;
        _tree.SelectedNode = next;            // đang giữ Shift → AfterSelect không dời điểm neo
        CheckRange(next, add: e.Control);
    }

    /// <summary>Ghi nhận điểm neo khi chọn dòng mà không giữ Shift (gọi từ AfterSelect).</summary>
    void TrackAnchor(TreeNode? n)
    {
        if (n != null && !ModifierKeys.HasFlag(Keys.Shift)) _anchor = n.Tag;
    }

    /// <summary>
    /// Tick cả đoạn từ điểm neo đến <paramref name="target"/> theo thứ tự đang hiển thị — chỉ các dòng cùng loại với dòng đích
    /// (sản phẩm hoặc nhóm). add = false: thay đoạn tick cũ (giống Explorer); true: tick thêm.
    /// </summary>
    void CheckRange(TreeNode target, bool add)
    {
        var visible = new List<TreeNode>();
        for (var n = _tree.Nodes.Count > 0 ? _tree.Nodes[0] : null; n != null; n = n.NextVisibleNode) visible.Add(n);
        int j = visible.IndexOf(target);
        int i = _anchor is null ? j : visible.FindIndex(n => ReferenceEquals(n.Tag, _anchor));
        if (j < 0) return;
        if (i < 0) i = j;
        bool products = target.Tag is Product;
        var set = products ? _checkedProducts : _checkedCats;
        if (!add) set.Clear();
        for (int k = Math.Min(i, j); k <= Math.Max(i, j); k++)
            switch (visible[k].Tag)
            {
                case Product p when products: set.Add(p.Code); break;
                case CategoryNode c when !products: set.Add(c.Code); break;
            }
        SyncChecks();
    }

    void CheckAllInGroup()
    {
        var group = _tree.SelectedNode?.Tag is CategoryNode ? _tree.SelectedNode : _tree.SelectedNode?.Parent;
        if (group is null) { _notify("Chọn một nhóm (hoặc một sản phẩm trong nhóm) rồi bấm Ctrl + A.", NoticeKind.Info); return; }
        void Add(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.Tag is Product p) _checkedProducts.Add(p.Code);
                Add(n.Nodes);
            }
        }
        Add(group.Nodes);
        group.Expand();
        SyncChecks();
    }

    void ClearChecks()
    {
        _checkedProducts.Clear();
        _checkedCats.Clear();
        SyncChecks();
    }

    /// <summary>Đồng bộ ô tick trên cây với danh sách đã chọn (không phát sự kiện từng dòng).</summary>
    void SyncChecks()
    {
        _building = true;
        void Walk(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                bool want = n.Tag switch { Product p => _checkedProducts.Contains(p.Code), CategoryNode c => _checkedCats.Contains(c.Code), _ => false };
                if (n.Checked != want) n.Checked = want;
                Walk(n.Nodes);
            }
        }
        _tree.BeginUpdate();
        Walk(_tree.Nodes);
        _tree.EndUpdate();
        _building = false;
        UpdateButtons();
    }

    // ---------------- Phím tắt ----------------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (HandleShortcut(keyData)) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    bool HandleShortcut(Keys k)
    {
        bool inSearch = _search.Focused;
        if (k == Keys.F1) { ShowShortcuts(); return true; }
        if (k == (Keys.Control | Keys.F)) { _search.Focus(); _search.SelectAll(); return true; }
        if (k == Keys.Escape)
        {
            if (inSearch && _search.Text.Length > 0) { _search.Clear(); return true; }
            if (_checkedProducts.Count + _checkedCats.Count > 0) { ClearChecks(); return true; }
            return false;
        }
        if (_snap is null || _busy) return false;
        if (inSearch && k is (Keys.Control | Keys.A) or (Keys.Control | Keys.Z)) return false;   // ô tìm kiếm: giữ thao tác soạn văn bản
        Action? act = k switch
        {
            Keys.Control | Keys.A => CheckAllInGroup,
            Keys.Control | Keys.Enter => Approve,
            Keys.Control | Keys.G => MergeProducts,
            Keys.Control | Keys.Shift | Keys.G => MergeCategories,
            Keys.Control | Keys.T => SplitProduct,
            Keys.Control | Keys.M => MoveProducts,
            Keys.F2 => Rename,
            Keys.Control | Keys.Z => Undo,
            Keys.Control | Keys.I => ShowLearned,
            _ => null,
        };
        if (act is null) return false;
        BeginInvoke(act);    // chạy sau khi xử lý xong phím (hộp thoại mở không nuốt phím)
        return true;
    }

    void ShowShortcuts()
    {
        using var dlg = new EditDialog("Phím tắt — Danh mục sản phẩm",
            "Chọn nhiều giống File Explorer: giữ Ctrl để chọn từng dòng, giữ Shift để chọn cả đoạn. Ô vuông đã tick = đang chọn. " +
            "Ví dụ gộp áo nhiều size: click áo đầu tiên → Shift + click áo cuối → Ctrl + G → đặt tên → Enter.",
            okText: "Đóng", cancel: false);
        foreach (var g in Shortcuts.GroupBy(s => s.group))
            dlg.KeyTable(g.Key, g.Select(s => (s.keys, s.action)));
        dlg.ShowDialog(this);
    }

    void OnChecked(TreeNode? n)
    {
        if (_building || n is null) return;
        var (set, code) = n.Tag switch { Product p => (_checkedProducts, p.Code), CategoryNode c => (_checkedCats, c.Code), _ => (null, "") };
        if (set is null) return;
        if (n.Checked) set.Add(code); else set.Remove(code);
        UpdateButtons();
    }

    void UpdateButtons()
    {
        if (_bMerge is null) return;
        bool on = _snap != null && !_busy;
        var sel = _tree.SelectedNode?.Tag;
        int np = _checkedProducts.Count, nc = _checkedCats.Count;
        _bMerge.Enabled = on && np >= 2;
        _bApprove.Enabled = on && (np >= 1 || sel is Product);
        _bSplit.Enabled = on && sel is Product;
        _bMove.Enabled = on && (np >= 1 || sel is Product);
        _bRename.Enabled = on && sel is Product or CategoryNode;
        _bCatMerge.Enabled = on && (nc >= 1 || sel is CategoryNode);
        _bUndo.Enabled = on;
        _bLearned.Enabled = on;
        _bClear.Enabled = np + nc > 0;
        _selInfo.Text = np + nc == 0 ? "Chọn nhiều: Ctrl + click từng dòng · Shift + click cả đoạn · F1 xem phím tắt"
            : $"Đã chọn: {np} sản phẩm, {nc} nhóm" + (np >= 2 ? "  ·  Ctrl + G để gộp" : "") + "  ·  Esc bỏ chọn";
    }

    // ---------------- Tra cứu ----------------

    List<(Product p, CategoryNode owner)> AllItems() =>
        _snap is null ? new() : CatalogEditor.Walk(_snap.Categories).SelectMany(x => x.node.Products.Select(p => (p, x.node))).ToList();

    List<(Product p, CategoryNode owner)> CheckedItems() => AllItems().Where(x => _checkedProducts.Contains(x.p.Code)).ToList();

    List<CategoryNode> CheckedCats() =>
        _snap is null ? new() : CatalogEditor.Walk(_snap.Categories).Select(x => x.node).Where(n => _checkedCats.Contains(n.Code)).ToList();

    IEnumerable<(string text, string? value)> CategoryChoices(Func<CategoryNode, bool>? keep = null) =>
        _snap is null ? Enumerable.Empty<(string, string?)>()
            : CatalogEditor.Walk(_snap.Categories).Select(x => x.node).Where(n => keep?.Invoke(n) ?? true)
                           .Select(n => (new string(' ', (n.Level - 1) * 6) + (n.Level == 1 ? "▸ " : "· ") + n.Name + $"   ({n.Code})", (string?)n.Code));

    CategoryNode? OwnerOf(Product p) => AllItems().FirstOrDefault(x => ReferenceEquals(x.p, p)).owner;

    string Path(CategoryNode n) => _snap is null ? n.Name : CatalogEditor.PathOf(_snap, n);

    void SelectCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return;
        TreeNode? Find(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.Tag is Product p && p.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) return n;
                if (n.Tag is CategoryNode c && c.Code.Equals(code, StringComparison.OrdinalIgnoreCase)) return n;
                if (Find(n.Nodes) is { } f) return f;
            }
            return null;
        }
        if (Find(_tree.Nodes) is { } hit) { _tree.SelectedNode = hit; hit.EnsureVisible(); }
    }

    // ---------------- Gọi API ----------------

    async Task RunEdit(string op, object body, string? selectCode = null)
    {
        _busy = true;
        UpdateButtons();
        UseWaitCursor = true;
        try
        {
            var r = await _api.EditAsync(_mst(), op, body);
            Apply(r.Catalog, selectCode ?? r.Edit?.ResultCode?.Split(',')[0]);
            _notify($"{r.Edit?.Action}: {r.Edit?.Detail} — đã ghi nhớ cho lần tạo sau.", NoticeKind.Success);
        }
        catch (ApiException ex) { _notify(ex.Message, NoticeKind.Error); }
        finally { _busy = false; UseWaitCursor = false; UpdateButtons(); }
    }

    void Apply(CatalogSnapshot? snap, string? select)
    {
        if (snap is null) return;
        _checkedProducts.Clear();
        _checkedCats.Clear();
        Bind(snap);
        Edited?.Invoke(snap);
        SelectCode(select);
    }

    // ---------------- Duyệt + thay đổi tự áp ----------------

    void RefreshPending() =>
        _pendingCodes = (_snap?.Reviews ?? new()).Where(r => r.Status == "pending").Select(r => r.ProductCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Mở 1 sản phẩm trên cây (từ trang Chờ duyệt).</summary>
    public void ShowProduct(string code)
    {
        if (_search.Text.Length > 0) _search.Clear();
        SelectCode(code);
    }

    void Approve()
    {
        var items = CheckedItems();
        if (items.Count == 0 && _tree.SelectedNode?.Tag is Product sp && OwnerOf(sp) is { } o) items.Add((sp, o));
        if (items.Count == 0) { _notify("Tick (hoặc chọn) sản phẩm cần duyệt.", NoticeKind.Warning); return; }
        _ = RunEdit("approve", new { codes = items.Select(x => x.p.Code).ToList() }, items[0].p.Code);
    }

    /// <summary>Ô chi tiết: thay đổi hệ thống tự áp cho sản phẩm này, kèm căn cứ và nút Đồng ý / Không đúng.</summary>
    void RenderPending(DetailBuilder d, Product p)
    {
        var list = (_snap?.Reviews ?? new()).Where(r => r.Status == "pending" && r.ProductCode.Equals(p.Code, StringComparison.OrdinalIgnoreCase)).ToList();
        if (list.Count == 0) return;
        var box = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, BackColor = Theme.Tint(Theme.Purple, 0.93),
            Padding = new Padding(12, 10, 12, 8), Margin = new Padding(0, 0, 0, 10),
        };
        box.Controls.Add(new Label { Text = $"🧠 Hệ thống tự áp — chờ duyệt ({list.Count})", AutoSize = true, Font = new Font("Segoe UI Semibold", 10f), ForeColor = Theme.Purple, UseMnemonic = false });
        int width = Math.Max(420, _detail.ClientSize.Width - 60);
        foreach (var r in list.Take(8))
        {
            var why = r.Kind switch { "habit" => "Gộp theo thói quen", "ai-existing" => "AI xếp vào sản phẩm có sẵn", _ => "AI tạo sản phẩm mới" };
            box.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(width, 0), Margin = new Padding(0, 6, 0, 2), UseMnemonic = false,
                Text = $"• \"{r.ItemName}\" — {why}{(r.InvoiceCount > 0 ? $" · {r.InvoiceCount} HĐ · {Theme.Short(r.AmountVnd)} đ" : "")}",
            });
            if (!string.IsNullOrWhiteSpace(r.Evidence))
                box.Controls.Add(new Label
                {
                    AutoSize = true, MaximumSize = new Size(width, 0), ForeColor = Theme.Muted, Margin = new Padding(12, 0, 0, 2), UseMnemonic = false,
                    Text = "Căn cứ: " + r.Evidence.TrimStart('-', ' ') + (r.EvidenceUser is null ? "" : $" — {r.EvidenceUser}") + (r.EvidenceAt is null ? "" : $", {r.EvidenceAt:dd/MM/yyyy}"),
                });
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(12, 2, 0, 4) };
            var ok = Theme.SecondaryButton("✓ Đồng ý");
            var no = Theme.SecondaryButton(r.Kind == "ai-new" ? "✗ Không đúng" : "✗ Không đúng — tách ra");
            ok.Margin = new Padding(0, 0, 6, 0);
            var id = r.Id;
            ok.Click += async (_, _) => await DecideAsync(new[] { id }, true, p.Code);
            no.Click += async (_, _) => await DecideAsync(new[] { id }, false, p.Code);
            row.Controls.Add(ok);
            row.Controls.Add(no);
            box.Controls.Add(row);
        }
        d.Add(box);
    }

    async Task DecideAsync(IEnumerable<string> ids, bool accept, string selectCode)
    {
        _busy = true; UpdateButtons(); UseWaitCursor = true;
        try
        {
            var r = await _api.DecideReviewsAsync(_mst(), ids, accept);
            Apply(r.Catalog, selectCode);
            _notify($"{r.Edit?.Action}: {r.Edit?.Detail}", NoticeKind.Success);
        }
        catch (ApiException ex) { _notify(ex.Message, NoticeKind.Error); }
        finally { _busy = false; UseWaitCursor = false; UpdateButtons(); }
    }

    // ---------------- Thao tác ----------------

    void MergeProducts()
    {
        var items = CheckedItems();
        if (items.Count < 2) { _notify("Tick ít nhất 2 sản phẩm để gộp.", NoticeKind.Warning); return; }
        var keep = items.OrderBy(x => x.p.Code, StringComparer.Ordinal).First();
        var main = items.OrderByDescending(x => x.p.TotalAmountVnd).First();
        using var dlg = new EditDialog("Gộp sản phẩm",
            $"Gộp {items.Count} sản phẩm thành 1, giữ mã {keep.p.Code}; số liệu cộng dồn, đối tác trỏ về mã này. " +
            "Lần tạo sau AI tự gộp các mặt hàng này — kể cả biến thể mới cùng loại (size, màu… khác).");
        dlg.List("Sản phẩm được gộp", items.Select(x => $"{x.p.Code}   {x.p.Name}   ·  {x.p.InvoiceCount} HĐ · {Theme.Short(x.p.TotalAmountVnd)} đ"));
        var name = dlg.TextField("Tên sản phẩm sau khi gộp (VD: Chi phí mua áo đồng phục)", SuggestName(items.Select(x => x.p.Name).ToList(), main.p.Name));
        var cat = dlg.Combo("Thuộc nhóm", CategoryChoices(), keep.owner.Code);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _ = RunEdit("merge-products", new { codes = items.Select(x => x.p.Code).ToList(), newName = name.Text.Trim(), targetCategory = EditDialog.Value(cat) }, keep.p.Code);
    }

    /// <summary>
    /// Gợi ý tên khi gộp: phần đầu chung (theo từ) của các tên, bỏ từ nối ở cuối ("màu", "size", "-"…).
    /// VD "Áo thun đồng phục màu Navy size XL" + "… màu Trắng size L" → "Áo thun đồng phục". Không đủ 2 từ chung → tên sản phẩm lớn nhất.
    /// </summary>
    static string SuggestName(IReadOnlyList<string> names, string fallback)
    {
        var words = names.Select(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToList();
        int len = 0;
        while (words.All(w => w.Length > len) && words.All(w => string.Equals(w[len], words[0][len], StringComparison.OrdinalIgnoreCase))) len++;
        var tail = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "màu", "size", "cỡ", "loại", "-", "–", "(", "gói", "bản", "dòng", "mẫu" };
        while (len > 0 && tail.Contains(words[0][len - 1])) len--;
        return len >= 2 ? string.Join(' ', words[0].Take(len)).TrimEnd(',', '-', ':') : fallback;
    }

    void SplitProduct()
    {
        if (_tree.SelectedNode?.Tag is not Product p) { _notify("Chọn 1 sản phẩm trên cây để tách.", NoticeKind.Warning); return; }
        if (p.Members.Count < 2)
        {
            _notify(p.Members.Count == 0
                ? "Danh mục này tạo từ phiên bản cũ (chưa lưu mặt hàng gốc) — bấm \"Tạo danh mục tự động\" lại rồi tách."
                : "Sản phẩm chỉ gồm 1 mặt hàng gốc, không có gì để tách.", NoticeKind.Warning);
            return;
        }
        using var dlg = new EditDialog("Tách sản phẩm — để chi tiết",
            $"\"{p.Name}\" đang gộp {p.Members.Count} mặt hàng gốc. Sau khi tách, lần tạo sau AI để riêng các phần này (không gộp lại).");
        var all = dlg.Radio("Tách từng mặt hàng gốc thành sản phẩm riêng", true);
        var some = dlg.Radio("Chỉ tách các mặt hàng được tick ra 1 sản phẩm mới", false);
        var checks = dlg.Checks("Mặt hàng gốc", p.Members.OrderByDescending(m => m.TotalAmountVnd).Select(m =>
            ($"{m.Name}   ·  {(m.Sold && m.Purchased ? "ra+vào" : m.Sold ? "ra" : "vào")} · {m.InvoiceCount} HĐ · {Theme.Short(m.TotalAmountVnd)} đ", m.Key, false)));
        var name = dlg.TextField("Tên sản phẩm mới (khi tách một phần; để trống = dùng tên chuẩn của mặt hàng)", "");
        checks.ItemCheck += (_, _) => some.Checked = true;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var keys = some.Checked ? checks.CheckedItems.Cast<EditDialog.Item>().Select(i => i.Value!).ToList() : new List<string>();
        if (some.Checked && keys.Count == 0) { _notify("Chưa tick mặt hàng nào để tách.", NoticeKind.Warning); return; }
        var newName = some.Checked && name.Text.Trim().Length > 0 ? name.Text.Trim() : null;
        _ = RunEdit("split-product", new { code = p.Code, memberKeys = keys, newName }, p.Code);
    }

    void MoveProducts()
    {
        var items = CheckedItems();
        if (items.Count == 0 && _tree.SelectedNode?.Tag is Product sp && OwnerOf(sp) is { } o) items.Add((sp, o));
        if (items.Count == 0) { _notify("Tick (hoặc chọn) sản phẩm cần chuyển nhóm.", NoticeKind.Warning); return; }
        using var dlg = new EditDialog("Chuyển nhóm", $"Chuyển {items.Count} sản phẩm sang nhóm khác. Mã sản phẩm giữ nguyên; lần tạo sau giữ đúng nhóm này.");
        dlg.List("Sản phẩm", items.Select(x => $"{x.p.Code}   {x.p.Name}   (đang ở: {x.owner.Name})"));
        var cat = dlg.Combo("Nhóm đích", CategoryChoices(), items[0].owner.Code);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _ = RunEdit("move-products", new { codes = items.Select(x => x.p.Code).ToList(), targetCategory = EditDialog.Value(cat) }, items[0].p.Code);
    }

    void Rename()
    {
        switch (_tree.SelectedNode?.Tag)
        {
            case Product p:
            {
                using var dlg = new EditDialog("Đổi tên sản phẩm", $"{p.Code} — tên mới được khóa: lần tạo sau AI không đổi lại, và đặt tên mặt hàng tương tự theo cách này.");
                var t = dlg.TextField("Tên mới", p.Name);
                if (dlg.ShowDialog(this) != DialogResult.OK || t.Text.Trim() == p.Name) return;
                _ = RunEdit("rename-product", new { code = p.Code, name = t.Text.Trim() }, p.Code);
                break;
            }
            case CategoryNode c:
            {
                using var dlg = new EditDialog("Đổi tên nhóm", $"{Path(c)} — lần tạo sau nhóm này vẫn mang tên mới.");
                var t = dlg.TextField("Tên nhóm mới", c.Name);
                if (dlg.ShowDialog(this) != DialogResult.OK || t.Text.Trim() == c.Name) return;
                _ = RunEdit("rename-category", new { code = c.Code, name = t.Text.Trim() }, c.Code);
                break;
            }
            default:
                _notify("Chọn sản phẩm hoặc nhóm trên cây để đổi tên.", NoticeKind.Warning);
                break;
        }
    }

    void MergeCategories()
    {
        var sources = CheckedCats();
        if (sources.Count == 0 && _tree.SelectedNode?.Tag is CategoryNode sc) sources.Add(sc);
        if (sources.Count == 0) { _notify("Tick (hoặc chọn) nhóm cần gộp.", NoticeKind.Warning); return; }
        bool Excluded(CategoryNode n) => sources.Any(s => ReferenceEquals(s, n) || CatalogEditor.IsAncestor(s, n));
        using var dlg = new EditDialog("Gộp nhóm",
            "Sản phẩm và nhóm con của các nhóm nguồn chuyển sang nhóm đích; mã sản phẩm giữ nguyên. " +
            "Quy tắc được ghi lại: lần tạo sau AI không tạo lại nhóm nguồn mà xếp thẳng vào nhóm đích.");
        dlg.List("Nhóm nguồn", sources.Select(s => $"{Path(s)}   ({s.TotalProducts} sản phẩm)"));
        var into = dlg.Radio("Gộp vào nhóm có sẵn (A vào B)", true);
        var target = dlg.Combo("Nhóm đích", CategoryChoices(n => !Excluded(n)), null);
        var asNew = dlg.Radio("Gom thành nhóm mới", false);
        var name = dlg.TextField("Tên nhóm mới (VD: Phí truyền nhận và duy trì T-VAN)", "");
        var parents = new List<(string, string?)> { ("(Nhóm cấp 1)", null) };
        parents.AddRange(CategoryChoices(n => !Excluded(n)));
        var parentCodes = sources.Select(s => _snap is null ? null : CatalogEditor.ParentOf(_snap, s)?.Code).Distinct().ToList();
        var parent = dlg.Combo("Nằm dưới nhóm", parents, parentCodes.Count == 1 ? parentCodes[0] : null);
        name.TextChanged += (_, _) => { if (name.Text.Length > 0) asNew.Checked = true; };
        target.SelectedIndexChanged += (_, _) => into.Checked = true;
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (into.Checked && EditDialog.Value(target) is null) { _notify("Chọn nhóm đích.", NoticeKind.Warning); return; }
        if (asNew.Checked && name.Text.Trim().Length == 0) { _notify("Nhập tên nhóm mới.", NoticeKind.Warning); return; }
        _ = RunEdit("merge-categories", new
        {
            sources = sources.Select(s => s.Code).ToList(),
            target = into.Checked ? EditDialog.Value(target) : null,
            newName = asNew.Checked ? name.Text.Trim() : null,
            parent = asNew.Checked ? EditDialog.Value(parent) : null,
        });
    }

    async void Undo()
    {
        if (MessageBox.Show(this, "Hoàn tác thao tác gần nhất (hoặc lần tạo danh mục gần nhất)?", "Hoàn tác",
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _busy = true; UpdateButtons(); UseWaitCursor = true;
        try
        {
            var r = await _api.UndoAsync(_mst());
            Apply(r.Catalog, null);
            _notify("Đã hoàn tác: " + r.Undone, NoticeKind.Info);
        }
        catch (ApiException ex) { _notify(ex.Message, NoticeKind.Warning); }
        finally { _busy = false; UseWaitCursor = false; UpdateButtons(); }
    }

    async void ShowLearned()
    {
        string text;
        try { text = await _api.PreferencesAsync(_mst()); }
        catch (ApiException ex) { _notify(ex.Message, NoticeKind.Error); return; }
        using var dlg = new EditDialog("AI đã học từ chỉnh sửa của bạn",
            "Các dòng dưới đây được chèn vào prompt ở lần tạo danh mục sau (khối <preferences>) để AI làm sẵn — kể cả với mặt hàng MỚI cùng loại. " +
            "Ngoài ra mã, tên, nhóm, gộp / tách của sản phẩm cũ được code áp lại chính xác (không phụ thuộc AI).", wide: true, okText: "Đóng", cancel: false);
        dlg.Memo("Thói quen (mới nhất ở trên)", text.Length > 0 ? text : "(Chưa có — hãy gộp / tách / đổi tên / chuyển nhóm; AI sẽ học từ các thao tác đó.)", 260);
        var log = _snap?.Edits.AsEnumerable().Reverse().Take(40)
                       .Select(e => $"{e.At:dd/MM HH:mm}  {(string.IsNullOrEmpty(e.User) ? "" : e.User + " · ")}{e.Action}: {e.Detail}").ToList() ?? new();
        dlg.Memo($"Nhật ký chỉnh sửa ({_snap?.Edits.Count ?? 0} thao tác)", log.Count > 0 ? string.Join(Environment.NewLine, log) : "(Chưa có)", 200);
        dlg.ShowDialog(this);
    }
}

/// <summary>Hộp thoại nhập liệu gọn: ghép các trường theo thứ tự gọi.</summary>
sealed class EditDialog : Form
{
    public sealed record Item(string Text, string? Value) { public override string ToString() => Text; }

    readonly TableLayoutPanel _body = new() { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(20, 14, 20, 4) };
    readonly FlowLayoutPanel _buttons = new() { Dock = DockStyle.Top, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(20, 8, 20, 16) };
    readonly int _w;

    public EditDialog(string title, string? intro, bool wide = false, string okText = "Lưu", bool cancel = true)
    {
        _w = wide ? 760 : 560;
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.Base;
        BackColor = Color.White;
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _w));
        if (intro != null) Note(intro);
        var ok = Theme.PrimaryButton(okText);
        ok.DialogResult = DialogResult.OK;
        ok.Margin = new Padding(8, 0, 0, 0);
        _buttons.Controls.Add(ok);
        AcceptButton = ok;
        if (cancel)
        {
            var c = Theme.SecondaryButton("Hủy");
            c.DialogResult = DialogResult.Cancel;
            _buttons.Controls.Add(c);
            CancelButton = c;
        }
        else CancelButton = ok;
        Controls.Add(_buttons);
        Controls.Add(_body);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ClientSize = new Size(_w + 40, _body.PreferredSize.Height + _buttons.PreferredSize.Height);
    }

    T Add<T>(T c) where T : Control { _body.Controls.Add(c); return c; }

    Label Caption(string text) => Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(_w, 0), Font = new Font("Segoe UI Semibold", 9.75f), ForeColor = Theme.Ink, Margin = new Padding(0, 8, 0, 3), UseMnemonic = false });

    public void Note(string text) =>
        Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(_w, 0), ForeColor = Theme.Muted, Margin = new Padding(0, 0, 0, 6), UseMnemonic = false });

    public TextBox TextField(string caption, string value)
    {
        Caption(caption);
        return Add(new TextBox { Text = value, Width = _w, Font = new Font("Segoe UI", 10.5f) });
    }

    public void Memo(string caption, string text, int height)
    {
        Caption(caption);
        Add(new TextBox { Text = text, Width = _w, Height = height, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Bg, Font = new Font("Segoe UI", 9.5f) });
    }

    public ComboBox Combo(string caption, IEnumerable<(string text, string? value)> items, string? selected)
    {
        Caption(caption);
        var c = Add(new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = _w, Font = new Font("Segoe UI", 10f), MaxDropDownItems = 20 });
        foreach (var (t, v) in items)
        {
            int i = c.Items.Add(new Item(t, v));
            if (v != null && v.Equals(selected, StringComparison.OrdinalIgnoreCase)) c.SelectedIndex = i;
        }
        if (c.SelectedIndex < 0 && selected is null && c.Items.Count > 0 && ((Item)c.Items[0]!).Value is null) c.SelectedIndex = 0;
        return c;
    }

    public static string? Value(ComboBox c) => (c.SelectedItem as Item)?.Value;

    public CheckedListBox Checks(string caption, IEnumerable<(string text, string value, bool check)> items)
    {
        Caption(caption);
        var l = Add(new CheckedListBox { Width = _w, CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle });
        foreach (var (t, v, ch) in items) l.Items.Add(new Item(t, v), ch);
        l.Height = Math.Min(Math.Max(l.Items.Count, 2), 10) * 22 + 8;
        return l;
    }

    public void List(string caption, IEnumerable<string> lines)
    {
        Caption(caption);
        var l = Add(new ListBox { Width = _w, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle, SelectionMode = SelectionMode.None, BackColor = Theme.Bg });
        foreach (var s in lines) l.Items.Add(s);
        l.Height = Math.Min(Math.Max(l.Items.Count, 1), 8) * 18 + 8;
    }

    /// <summary>Bảng 2 cột "Phím | Tác dụng".</summary>
    public void KeyTable(string caption, IEnumerable<(string keys, string action)> rows)
    {
        Caption(caption);
        var lv = Add(new ListView
        {
            View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.None, Width = _w, BorderStyle = BorderStyle.None,
            BackColor = Theme.Bg, Font = new Font("Segoe UI", 9.75f), Scrollable = false, MultiSelect = false,
        });
        lv.Columns.Add("Phím", 190);
        lv.Columns.Add("Tác dụng", _w - 194);
        var keyFont = new Font("Consolas", 10f, FontStyle.Bold);
        foreach (var (keys, action) in rows)
        {
            var it = new ListViewItem(keys) { UseItemStyleForSubItems = false };
            it.Font = keyFont;
            it.ForeColor = Theme.Brand;
            it.SubItems.Add(action);
            lv.Items.Add(it);
        }
        lv.Height = lv.Items.Count * 22 + 6;
    }

    public RadioButton Radio(string text, bool check) =>
        Add(new RadioButton { Text = text, Checked = check, AutoSize = true, Font = new Font("Segoe UI Semibold", 9.75f), ForeColor = Theme.Brand, Margin = new Padding(0, 10, 0, 0), UseMnemonic = false });
}
