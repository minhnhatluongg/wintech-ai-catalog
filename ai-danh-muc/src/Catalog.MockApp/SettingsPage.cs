using System.Text.Json;

namespace Catalog.MockApp;

/// <summary>
/// Trang "Kết nối & tài khoản": bên trái là form, bên phải là thẻ "Trạng thái kết nối" đọc từ /health
/// (hiển thị từng thành phần ✓ / ⚠ / ✖ thay vì JSON thô).
/// </summary>
sealed class SettingsPage : UserControl
{
    readonly AppSettings _s;
    readonly Func<Task<string>> _health;
    readonly Action<string, NoticeKind> _notify;
    readonly TextBox _api = new(), _apiKey = new(), _mst = new(), _company = new(), _winUrl = new(), _clientId = new(),
                     _secret = new() { UseSystemPasswordChar = true }, _tctUser = new(), _tctPass = new() { UseSystemPasswordChar = true };
    readonly NumericUpDown _limit = new() { Minimum = 10, Maximum = 1000, Increment = 50, Width = 120 };
    readonly NumericUpDown _inLimit = new() { Minimum = 10, Maximum = 1000, Increment = 50, Width = 120 };
    readonly CheckBox _input = new() { Text = "Lấy cả hóa đơn đầu vào (HĐĐV — hddv.wininvoice.vn)", AutoSize = true };
    readonly ComboBox _ai = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    readonly RadioButton _srcSample = new() { Text = "Lấy mẫu N hóa đơn gần nhất từ WinInvoice / HĐĐV", AutoSize = true, Checked = true, Margin = new Padding(0, 4, 0, 2) };
    readonly RadioButton _srcStored = new() { Text = "Dùng hóa đơn đã lấy đủ theo kỳ (không gọi nguồn), từ", AutoSize = true, Margin = new Padding(0, 6, 4, 0) };
    readonly DateTimePicker _srcFrom = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", Width = 120 };
    readonly DateTimePicker _srcTo = new() { Format = DateTimePickerFormat.Custom, CustomFormat = "dd/MM/yyyy", Width = 120 };
    readonly FlowLayoutPanel _status = new() { Dock = DockStyle.Top, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
    readonly Label _checkedAt = new() { Dock = DockStyle.Top, Height = 26, ForeColor = Theme.Muted };
    readonly Button _check = Theme.SecondaryButton("🔌  Kiểm tra kết nối");
    static readonly string[] AiModes = { "", "Heuristic", "Llm" };

    public event Action? Saved;
    /// <summary>Kết quả kiểm tra gần nhất: true = API chạy được.</summary>
    public event Action<bool>? HealthChecked;

    public SettingsPage(AppSettings s, Func<Task<string>> health, Action<string, NoticeKind> notify)
    {
        _s = s; _health = health; _notify = notify;
        Dock = DockStyle.Fill;
        BackColor = Theme.Bg;
        _ai.Items.AddRange(new object[] { "Theo cấu hình API", "Heuristic — phân loại bằng luật, không tốn token", "Llm — gọi model (Nexa)" });

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        var (formCard, formBody) = Theme.Card("Kết nối & tài khoản");
        var (statusCard, statusBody) = Theme.Card("Trạng thái kết nối");
        layout.Controls.Add(formCard, 0, 0);
        layout.Controls.Add(statusCard, 1, 0);
        Controls.Add(layout);

        BuildForm(formBody);
        BuildStatus(statusBody);
        LoadFields();
        RenderStatus(null);
    }

    void BuildForm(Panel body)
    {
        var t = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 0, 12, 0) };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        void Section(string text)
        {
            var l = new Label { Text = text, Font = Theme.Bold, ForeColor = Theme.Brand, AutoSize = true, Padding = new Padding(0, 14, 0, 2) };
            t.Controls.Add(l); t.SetColumnSpan(l, 2);
        }
        void Field(string label, Control c, string? hint = null)
        {
            t.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 7, 0, 0) });
            if (c is TextBox) c.Dock = DockStyle.Fill;      // mọi ô nhập giãn hết cột → rộng đều nhau
            t.Controls.Add(c);
            if (hint is null) return;
            // Chú thích ở hàng riêng: Label AutoSize + Anchor trái-phải sẽ tự xuống dòng theo bề rộng cột.
            t.Controls.Add(new Label { AutoSize = true });
            t.Controls.Add(new Label { Text = hint, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, ForeColor = Theme.Muted, Font = Theme.Small, Margin = new Padding(3, 0, 3, 6) });
        }

        Section("Catalog API (service AI)");
        Field("Địa chỉ API", _api);
        Field("Khóa Catalog API", _apiKey, "Chỉ điền khi API bật Security:ApiKey. KHÔNG phải key LLM (key Nexa đặt ở phía API).");
        Section("Doanh nghiệp đang đăng nhập (giả lập quanly)");
        Field("MST", _mst, "Để trống sẽ lấy theo ClientID / tài khoản thuế.");
        Field("Tên doanh nghiệp", _company, "Tùy chọn — trống thì tra cứu theo MST.");
        Section("Hóa đơn đầu ra — WinInvoice API");
        Field("Base URL", _winUrl, "Trống = mặc định của API (https://quanly.wininvoice.vn).");
        Field("ClientID / API Username", _clientId);
        Field("Client Secret", _secret, "Chỉ giữ trong bộ nhớ, không lưu xuống đĩa — mở lại app cần nhập / nạp file lại.");
        Section("Hóa đơn đầu vào — tài khoản thuế");
        Field("Tài khoản thuế", _tctUser);
        Field("Mật khẩu thuế", _tctPass, "Chỉ cần khi MST chưa đăng nhập TCT trên HĐĐV. Không lưu xuống đĩa.");
        Section("Tùy chọn tạo / cập nhật danh mục sản phẩm");
        // 2 radio cùng 1 container → 1 nhóm.
        var src = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
        src.Controls.Add(_srcSample);
        src.SetFlowBreak(_srcSample, true);
        src.Controls.AddRange(new Control[] { _srcStored, _srcFrom, new Label { Text = "đến", AutoSize = true, Margin = new Padding(6, 6, 6, 0) }, _srcTo });
        Field("Nguồn hóa đơn", src, "Lấy mẫu: nhanh, đủ để AI nhận ra sản phẩm (dùng cho lần tạo đầu). Kỳ đã lấy đủ: danh mục phủ MỌI mặt hàng của kỳ → " +
                                    "master data khớp đủ mã sản phẩm; cần \"Lấy đủ hóa đơn theo kỳ\" (trang Duyệt nhãn thuế) trước.");
        Field("Số HĐ đầu ra gần nhất", _limit, "Chỉ dùng khi lấy mẫu. Master Data thuế KHÔNG bị giới hạn này — lấy đủ theo kỳ ở trang \"Duyệt nhãn thuế\".");
        Field("", _input);
        Field("Số HĐ đầu vào tối đa", _inLimit, "Chỉ dùng khi lấy mẫu: trong 3 tháng gần nhất; dòng hàng tối đa 120 HĐ/lần (có cache cho lần sau).");
        void SyncSource()
        {
            bool stored = _srcStored.Checked;
            _srcFrom.Enabled = _srcTo.Enabled = stored;
            _limit.Enabled = _inLimit.Enabled = !stored;
        }
        _srcStored.CheckedChanged += (_, _) => SyncSource();
        _srcSample.CheckedChanged += (_, _) => SyncSource();
        Field("Chế độ AI", _ai);

        var buttons = new FlowLayoutPanel { AutoSize = true, Padding = new Padding(0, 18, 0, 0), WrapContents = false };
        var save = Theme.PrimaryButton("💾  Lưu");
        var import = Theme.SecondaryButton("📂  Nạp từ file tài khoản…");
        import.Margin = new Padding(8, 0, 0, 0);
        buttons.Controls.AddRange(new Control[] { save, import });
        t.Controls.Add(buttons); t.SetColumnSpan(buttons, 2);
        body.Controls.Add(t);

        save.Click += async (_, _) =>
        {
            Collect();
            if (string.IsNullOrWhiteSpace(_s.Mst)) { _notify("Chưa có MST: nhập MST hoặc ClientID là MST của doanh nghiệp.", NoticeKind.Warning); _mst.Focus(); return; }
            _s.Save();
            LoadFields();
            _notify($"Đã lưu cấu hình cho MST {_s.Mst}." + (_s.ClientSecret.Length == 0 && _s.ClientId.Length > 0 ? " Lưu ý: chưa nhập Client Secret." : ""), NoticeKind.Success);
            Saved?.Invoke();
            await CheckAsync(silent: true);
        };
        import.Click += async (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Text|*.txt|All|*.*", Title = "Chọn file tài khoản test" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            try
            {
                Collect();
                _s.ImportAccountsFile(dlg.FileName);
                _s.EnsureMst();
                LoadFields();
                _notify($"Đã nạp {Path.GetFileName(dlg.FileName)}: MST {_s.Mst}, ClientID {_s.ClientId}" +
                        (_s.TctPassword.Length > 0 ? ", có tài khoản thuế" : "") + ". Bấm Lưu để ghi các mục không bí mật.", NoticeKind.Success);
                await CheckAsync(silent: true);
            }
            catch (Exception ex) { _notify("Không đọc được file: " + ex.Message, NoticeKind.Error); }
        };
    }

    void BuildStatus(Panel body)
    {
        _check.Dock = DockStyle.Top;
        var hint = new Label
        {
            Dock = DockStyle.Top, Height = 54, ForeColor = Theme.Muted, Font = Theme.Small,
            Text = "Kiểm tra Catalog API và các nguồn dữ liệu (AI, WinInvoice, HĐĐV, tra cứu MST). Key / secret đặt ở phía API, không hiển thị ở đây.",
        };
        body.Controls.Add(_status);
        body.Controls.Add(_checkedAt);
        body.Controls.Add(_check);
        body.Controls.Add(hint);
        _check.Click += async (_, _) => await CheckAsync(silent: false);
        body.Resize += (_, _) => { foreach (Control c in _status.Controls) c.Width = body.ClientSize.Width - 8; };
    }

    public async Task CheckAsync(bool silent)
    {
        Collect();
        _check.Enabled = false;
        _check.Text = "⏳  Đang kiểm tra…";
        try
        {
            var json = await _health();
            RenderStatus(json);
            HealthChecked?.Invoke(true);
            if (!silent) _notify("Catalog API đang chạy. Xem chi tiết từng nguồn ở thẻ Trạng thái kết nối.", NoticeKind.Success);
        }
        catch (Exception ex)
        {
            RenderStatus(null, ex.Message);
            HealthChecked?.Invoke(false);
            if (!silent) _notify(ex.Message, NoticeKind.Error);
        }
        finally
        {
            _check.Enabled = true;
            _check.Text = "🔌  Kiểm tra kết nối";
        }
    }

    enum St { Ok, Warn, Err, Off }

    void RenderStatus(string? json, string? error = null)
    {
        _status.SuspendLayout();
        _status.Controls.Clear();
        void Row(St st, string title, string detail)
        {
            var (icon, color) = st switch
            {
                St.Ok => ("✓", Theme.Ok), St.Warn => ("⚠", Theme.Warn), St.Err => ("✖", Theme.Danger), _ => ("○", Theme.Muted),
            };
            var row = new Panel { Height = 60, Width = Math.Max(300, (_status.Parent?.ClientSize.Width ?? 308) - 8), Margin = new Padding(0, 0, 0, 6), BackColor = Theme.Bg };
            var ic = new Label { Text = icon, Dock = DockStyle.Left, Width = 40, TextAlign = ContentAlignment.MiddleCenter, ForeColor = color, Font = new Font("Segoe UI Semibold", 15f) };
            var head = new Label { Text = title, Dock = DockStyle.Top, Height = 26, Padding = new Padding(0, 7, 0, 0), Font = new Font("Segoe UI Semibold", 10f), AutoEllipsis = true };
            var det = new Label { Text = detail, Dock = DockStyle.Fill, ForeColor = Theme.Muted, Font = Theme.Small, AutoEllipsis = true };
            row.Controls.Add(det);
            row.Controls.Add(head);
            row.Controls.Add(ic);
            det.BringToFront();
            new ToolTip().SetToolTip(det, detail);
            _status.Controls.Add(row);
        }

        if (json is null)
        {
            if (error != null) Row(St.Err, "Catalog API", error);
            else Row(St.Off, "Chưa kiểm tra", "Bấm \"Kiểm tra kết nối\".");
            _checkedAt.Text = error != null ? $"Kiểm tra lúc {DateTime.Now:HH:mm:ss}" : "";
            _status.ResumeLayout();
            return;
        }

        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        static string S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) ? v.ToString() : "";
        static bool B(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
        static JsonElement O(JsonElement e, string n) => e.TryGetProperty(n, out var v) ? v : default;

        Row(St.Ok, "Catalog API", $"{_s.ApiBaseUrl} — đang chạy");

        var ai = O(r, "ai");
        if (S(ai, "mode").Equals("Llm", StringComparison.OrdinalIgnoreCase))
        {
            var src = S(ai, "keySource") switch { "file" => "đọc từ file", "config/env" => "cấu hình / biến môi trường", "file-missing" => "KHÔNG thấy file key", _ => "chưa có" };
            Row(B(ai, "hasKey") ? St.Ok : St.Err, $"AI — {S(ai, "model")}", B(ai, "hasKey") ? $"Key {src} · {S(ai, "baseUrl")}" : $"Thiếu key ({src}) → job chế độ Llm sẽ lỗi");
        }
        else Row(St.Warn, "AI — chế độ luật (Heuristic)", "Không gọi LLM; kết quả thô, mọi sản phẩm cần duyệt.");

        bool hasSecret = _s.ClientSecret.Length > 0, hasId = _s.ClientId.Length > 0;
        Row(hasId && hasSecret ? St.Ok : St.Warn, "Hóa đơn đầu ra — WinInvoice",
            !hasId ? "Chưa nhập ClientID → bỏ qua đầu ra" : hasSecret ? $"ClientID {_s.ClientId} · đã có Client Secret" : $"ClientID {_s.ClientId} · CHƯA nhập Client Secret");

        var h = O(r, "hddv");
        if (h.ValueKind != JsonValueKind.Object) Row(St.Warn, "Hóa đơn đầu vào — HĐĐV", "API bản cũ, chưa có thông tin HĐĐV (chạy lại API bản mới).");
        else if (!_s.IncludeInput) Row(St.Off, "Hóa đơn đầu vào — HĐĐV", "Đang tắt (bỏ chọn \"Lấy cả hóa đơn đầu vào\").");
        else
        {
            bool ik = B(h, "internalKey"), pk = B(h, "partnerKey");
            Row(ik ? St.Ok : pk ? St.Warn : St.Err, "Hóa đơn đầu vào — HĐĐV",
                ik ? "X-Internal-Key có · lấy danh sách + chi tiết không giới hạn lượt" + (pk ? " · Partner Key dự phòng có" : "")
                   : pk ? "Chỉ có Partner Key → tối đa 5 lượt / MST / ngày" : "Chưa có key → bỏ qua hóa đơn đầu vào");
        }

        var tx2 = O(r, "taxInfo");
        if (tx2.ValueKind != JsonValueKind.Object) Row(St.Warn, "Tra cứu MST — tracuu_mst_v26", "API bản cũ, chưa có thông tin.");
        else Row(B(tx2, "configured") ? St.Ok : St.Warn, "Tra cứu MST — tracuu_mst_v26",
                 B(tx2, "configured") ? "Đã cấu hình · nút \"Làm mới\" đối tác dùng được (mỗi lần trừ 1 lượt)" : "Chưa có key → nút \"Làm mới\" không dùng được");

        _checkedAt.Text = $"Kiểm tra lúc {DateTime.Now:HH:mm:ss}";
        _status.ResumeLayout();
    }

    void LoadFields()
    {
        _api.Text = _s.ApiBaseUrl; _apiKey.Text = _s.ApiKey; _mst.Text = _s.Mst; _company.Text = _s.CompanyName;
        _winUrl.Text = _s.WinInvoiceBaseUrl; _clientId.Text = _s.ClientId; _secret.Text = _s.ClientSecret;
        _tctUser.Text = _s.TctUser; _tctPass.Text = _s.TctPassword;
        _limit.Value = Math.Clamp(_s.OutputLimit, (int)_limit.Minimum, (int)_limit.Maximum);
        _inLimit.Value = Math.Clamp(_s.InputLimit, (int)_inLimit.Minimum, (int)_inLimit.Maximum);
        _input.Checked = _s.IncludeInput;
        _ai.SelectedIndex = Math.Max(0, Array.IndexOf(AiModes, _s.AiMode));
        var today = DateTime.Today;
        _srcFrom.Value = _s.CatalogFrom?.ToDateTime(TimeOnly.MinValue) ?? new DateTime(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        _srcTo.Value = _s.CatalogTo?.ToDateTime(TimeOnly.MinValue) ?? today.AddDays(-1);
        _srcStored.Checked = _s.CatalogSource == "stored";
        _srcSample.Checked = !_srcStored.Checked;
    }

    public void Collect()
    {
        _s.ApiBaseUrl = _api.Text.Trim(); _s.ApiKey = _apiKey.Text.Trim(); _s.Mst = _mst.Text.Trim(); _s.CompanyName = _company.Text.Trim();
        _s.WinInvoiceBaseUrl = _winUrl.Text.Trim(); _s.ClientId = _clientId.Text.Trim(); _s.ClientSecret = _secret.Text;
        _s.TctUser = _tctUser.Text.Trim(); _s.TctPassword = _tctPass.Text;
        _s.OutputLimit = (int)_limit.Value; _s.InputLimit = (int)_inLimit.Value; _s.IncludeInput = _input.Checked;
        _s.AiMode = AiModes[Math.Max(0, _ai.SelectedIndex)];
        _s.CatalogSource = _srcStored.Checked ? "stored" : "sample";
        _s.CatalogFrom = DateOnly.FromDateTime(_srcFrom.Value);
        _s.CatalogTo = DateOnly.FromDateTime(_srcTo.Value);
        if (_s.EnsureMst()) _mst.Text = _s.Mst;
    }

    public void FocusSecret() => _secret.Focus();
}
