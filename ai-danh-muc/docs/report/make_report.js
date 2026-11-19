// Báo cáo tiến độ Master Data (Word .docx) — viết cho lead / team. node make_report.js <đường dẫn .docx>
const fs = require("fs");
const path = require("path");
const {
  Document, Packer, Paragraph, TextRun, HeadingLevel, Table, TableRow, TableCell, WidthType, ShadingType,
  AlignmentType, BorderStyle, Footer, Header, PageNumber, LevelFormat, TabStopType, ImageRun,
} = require("docx");

const FONT = "Arial";
const BRAND = "0B4F9C", MUTED = "606C7A", WARN = "C46200", OK = "16803D";
const PAGE_W = 11906, MARGIN = 1134, CONTENT_W = PAGE_W - 2 * MARGIN; // A4, lề 2 cm

// ---------- helpers ----------
const R = (part) => typeof part === "string" ? new TextRun({ text: part, font: FONT })
  : new TextRun({ font: FONT, ...part });
const runs = (parts) => (Array.isArray(parts) ? parts : [parts]).map(R);
const P = (parts, o = {}) => new Paragraph({ children: runs(parts), spacing: { after: 120, line: 276 }, ...o });
const H1 = (t) => new Paragraph({ heading: HeadingLevel.HEADING_1, children: [new TextRun({ text: t, font: FONT })] });
const H2 = (t) => new Paragraph({ heading: HeadingLevel.HEADING_2, children: [new TextRun({ text: t, font: FONT })] });
const B = (parts, level = 0) => new Paragraph({ children: runs(parts), numbering: { reference: "bullets", level }, spacing: { after: 60, line: 264 } });
// Danh sách đánh số viết sẵn (không dùng numbering tự động: Word có lúc đánh lại số khi danh sách rơi vào đầu trang mới).
let nCounter = 0;
const N = (parts) => new Paragraph({
  children: [new TextRun({ text: `${++nCounter}.\t`, font: FONT }), ...runs(parts)],
  tabStops: [{ type: TabStopType.LEFT, position: 360 }], indent: { left: 360, hanging: 360 }, spacing: { after: 60, line: 264 },
});
const b = (text) => ({ text, bold: true });
const i = (text) => ({ text, italics: true, color: MUTED });
const code = (text) => ({ text, font: "Consolas", size: 19, color: "374151" });

function callout(parts, color = BRAND, fill = "EAF1FB") {
  return new Paragraph({
    children: runs(parts),
    shading: { type: ShadingType.CLEAR, color: "auto", fill },
    border: { left: { style: BorderStyle.SINGLE, size: 24, color, space: 8 } },
    spacing: { before: 120, after: 160, line: 276 }, indent: { left: 120, right: 120 },
  });
}

const cellBorder = { style: BorderStyle.SINGLE, size: 4, color: "D6DCE4" };
const borders = { top: cellBorder, bottom: cellBorder, left: cellBorder, right: cellBorder };
/** cols: [{h, w}] (w = tỉ lệ), rows: mảng các mảng (string | parts[]) */
function table(cols, rows, opts = {}) {
  const total = cols.reduce((s, c) => s + c.w, 0);
  const widths = cols.map((c) => Math.floor((c.w / total) * CONTENT_W));
  widths[widths.length - 1] += CONTENT_W - widths.reduce((s, w) => s + w, 0);
  const cell = (content, w, header, align) => new TableCell({
    width: { size: w, type: WidthType.DXA }, borders,
    shading: header ? { type: ShadingType.CLEAR, color: "auto", fill: "DCE8F7" } : undefined,
    margins: { top: 60, bottom: 60, left: 100, right: 100 },
    children: [new Paragraph({
      alignment: align || AlignmentType.LEFT, spacing: { after: 0, line: 252 },
      children: (Array.isArray(content) ? content : [content]).map((x) =>
        typeof x === "string" ? new TextRun({ text: x, font: FONT, size: 18, bold: header })
          : new TextRun({ font: FONT, size: 18, ...x })),
    })],
  });
  return new Table({
    width: { size: CONTENT_W, type: WidthType.DXA }, columnWidths: widths,
    rows: [
      new TableRow({ tableHeader: true, children: cols.map((c, k) => cell(c.h, widths[k], true)) }),
      ...rows.map((r) => new TableRow({ children: r.map((v, k) => cell(v, widths[k], false, cols[k].align)) })),
    ],
  });
}
const gap = () => new Paragraph({ children: [], spacing: { after: 80 } });
/** Ảnh PNG (thư mục img cạnh script) co theo bề rộng trang; giữ ảnh gốc độ phân giải cao để phóng to trong Word. */
function png(file, widthPx = 640) {
  const data = fs.readFileSync(path.join(__dirname, "img", file));
  const w = data.readUInt32BE(16), h = data.readUInt32BE(20);   // IHDR
  return new Paragraph({
    children: [new ImageRun({ type: "png", data, transformation: { width: widthPx, height: Math.round(h * widthPx / w) } })],
    spacing: { before: 80, after: 40 },
    border: { top: cellBorder, bottom: cellBorder, left: cellBorder, right: cellBorder },
  });
}
const RIGHT = AlignmentType.RIGHT;

// ---------- nội dung ----------
const children = [
  new Paragraph({ children: [new TextRun({ text: "MASTER DATA TỪ HÓA ĐƠN", font: FONT, size: 40, bold: true, color: BRAND })], spacing: { after: 60 } }),
  new Paragraph({ children: [new TextRun({ text: "Báo cáo tiến độ — nền dữ liệu cho các tờ khai thuế (Win kê khai)", font: FONT, size: 26, color: "1F2937" })], spacing: { after: 60 } }),
  new Paragraph({
    children: [new TextRun({ text: "Cập nhật 19/11/2026 · MST thử nghiệm 0312303803 (Công ty TNHH Win Tech Solution) · Môi trường UAT", font: FONT, size: 18, color: MUTED })],
    border: { bottom: { style: BorderStyle.SINGLE, size: 8, color: BRAND, space: 6 } }, spacing: { after: 240 },
  }),

  H1("1. Tóm tắt"),
  B([b("Đã dựng xong Master Data v2: "), "mỗi dòng hóa đơn bán ra / mua vào được chuẩn hóa thành 1 bản ghi có đủ thuộc tính để tính chỉ tiêu tờ khai (kỳ, trạng thái, thuế suất, tiền / thuế, đối tác, sản phẩm, thanh toán, nhãn nghiệp vụ, cờ chất lượng)."]),
  B([b("Lấy đủ hóa đơn theo kỳ: "), "MST thử nghiệm đã có đủ dữ liệu 01/10–18/11/2026 — 1.652 HĐ bán ra (trước chỉ có 841, từ 26/10), tháng 10 đạt độ phủ \"đủ\" cả bán ra lẫn mua vào. Job chạy 20 giây."]),
  B([b("Nhãn nghiệp vụ do AI gợi ý, kế toán duyệt: "), "255 nhãn (161 mục đích mua vào, 94 nhóm ngành bán ra) — 5 lượt gọi Nexa, ~40 nghìn token. \"Được khấu trừ\" do luật code tính, không do AI quyết."]),
  B([b("Danh mục phủ đủ kỳ: "), "bổ sung danh mục từ hóa đơn đã lưu (không gọi nguồn) → master data khớp mã sản phẩm 99,7% (trước 88%); danh mục 181 → 231 sản phẩm, 67 mục chờ kế toán duyệt."]),
  B([b("Số liệu tháng 10 (đủ kỳ): "), "bán ra 1.000 HĐ · 954,9 tr · thuế 76,4 tr (toàn bộ 8%) · giảm thuế NĐ 19,1 tr; mua vào 81 HĐ · thuế 35,85 tr → ước tính được khấu trừ 32,59 tr."]),
  B([b("Có trang duyệt nhãn trên mock app "), "(\"Duyệt nhãn thuế\"): Enter đồng ý, phím 1–6 đổi nhãn, nút AI gợi ý và nút lấy đủ hóa đơn theo kỳ. Ô chi tiết đã làm lại cho dễ đọc: tô màu theo hệ quả thuế (được trừ / một phần / cần xác nhận / không được trừ), có nút đổi nhãn ngay tại chỗ (mục 10)."]),
  B([b("Chưa làm: "), "tầng luật tờ khai 01/GTGT và đối chiếu với tờ khai đã nộp — cần chuyên gia thuế duyệt bảng luật (mục 11)."]),
  callout([b("Nguyên tắc xuyên suốt: "), "code tính số — AI chỉ gắn nhãn và giải thích — kế toán duyệt. Mọi con số truy ngược được tới từng hóa đơn; luật kê khai do chuyên gia thuế duyệt, không viết cứng trong code."]),
  P(i("Tài liệu kỹ thuật chi tiết (cho team dev): docs/05_master-data.md — field, quy tắc, API; docs/04_co-so-du-lieu.md — bảng dữ liệu.")),

  H1("2. Master Data là gì"),
  P("Mọi chỉ tiêu tờ khai lấy từ hóa đơn đều là tổng của các dòng hóa đơn theo một điều kiện lọc (chiều, kỳ, thuế suất, loại hàng, mục đích…). Vì vậy master data giữ dữ liệu ở 3 tầng:"),
  table([{ h: "Tầng", w: 18 }, { h: "Bảng", w: 18 }, { h: "Nội dung", w: 64 }], [
    ["1. Dòng hóa đơn chuẩn hóa", [code("md_line")], "1 dòng hóa đơn = 1 bản ghi, kèm field tính toán, nhãn và cờ chất lượng. HĐ chỉ có số tổng → 1 dòng tổng."],
    ["2. Chỉ tiêu chung theo kỳ", [code("md_period")], "Theo tháng / quý, bán ra và mua vào: theo thuế suất, loại hàng, ngành, khấu trừ, điều chỉnh, hủy / thay thế, rủi ro thanh toán, độ phủ dữ liệu."],
    ["3. Nhãn đã duyệt", [code("md_label")], "Nhãn theo sản phẩm (mục đích mua vào / nhóm ngành bán ra) — giữ qua mọi lần dựng lại."],
    ["4. Luật tờ khai", "(chưa làm)", "Ánh xạ chỉ tiêu chung → chỉ tiêu 01/GTGT, 04/GTGT… do chuyên gia thuế duyệt."],
  ]),
  gap(),

  H1("3. Trạng thái các hạng mục"),
  table([{ h: "Hạng mục", w: 62 }, { h: "Trạng thái", w: 14 }, { h: "Ghi chú", w: 24 }], [
    ["Giữ đủ field thuế / thanh toán của hóa đơn (trước bị bỏ khi chuẩn hóa)", [{ text: "Xong", color: OK, bold: true }], "Mục 4"],
    ["Bảng md_line + field tính toán + cờ chất lượng", [{ text: "Xong", color: OK, bold: true }], "Mục 4–5"],
    ["Chỉ tiêu chung theo tháng / quý + độ phủ dữ liệu", [{ text: "Xong", color: OK, bold: true }], "Mục 6"],
    ["Nhãn nghiệp vụ: AI gợi ý, kế toán duyệt; luật \"được khấu trừ\"", [{ text: "Xong", color: OK, bold: true }], "Mục 7"],
    ["Lấy đủ hóa đơn theo kỳ (không giới hạn số HĐ, chi tiết mọi HĐ đầu vào)", [{ text: "Xong", color: OK, bold: true }], "Mục 8"],
    ["Trang \"Duyệt nhãn thuế\" trên mock app (ô chi tiết làm lại 19/11: màu theo hệ quả thuế, nút đổi nhãn tại chỗ)", [{ text: "Xong", color: OK, bold: true }], "Mục 10"],
    ["Tạo / bổ sung danh mục từ kỳ đã lấy đủ (khớp mã sản phẩm 99,7%)", [{ text: "Xong", color: OK, bold: true }], "Mục 8"],
    ["Kế toán duyệt 254 nhãn + 67 mục \"Chờ duyệt thay đổi\" của MST thử nghiệm", [{ text: "Chờ kế toán", color: WARN, bold: true }], "AI không tự duyệt"],
    ["Nhãn con do kế toán tự đặt (gắn với 1 trong 6 mục đích gốc)", [{ text: "Chờ lead chốt", color: WARN, bold: true }], "Mục 13"],
    ["Trạng thái MST của nhà cung cấp tại ngày HĐ (rủi ro)", [{ text: "Bước tiếp", color: MUTED, bold: true }], "Mục 13"],
    ["Tầng luật 01/GTGT + đối chiếu XML tờ khai đã nộp", [{ text: "Bước tiếp", color: MUTED, bold: true }], "Mục 11, 13"],
  ]),
  gap(),

  H1("4. Danh sách field của md_line"),
  table([{ h: "Nhóm", w: 14 }, { h: "Field", w: 40 }, { h: "Ý nghĩa / cách có", w: 46 }], [
    ["Định danh", "mst, direction (Out / In), inv_key, line_no, source", "Nguồn: wininvoice (bán ra) / hddv (mua vào)"],
    ["Kỳ", "inv_date, period_month (2026-10), period_quarter (2026-Q4)", "Theo ngày lập HĐ; HĐ điều chỉnh / thay thế thuộc kỳ của chính nó"],
    ["Hóa đơn", "form, serial, number, invoice_type, tax_authority_code, issue_kind, signed_date", "Loại HĐ theo mẫu số: GTGT (1), bán hàng (2)…; HĐ có mã / không mã / máy tính tiền"],
    ["Trạng thái", "inv_status, related_key, related_period", "gốc · thay thế · điều chỉnh tăng / giảm / thông tin · hủy · bị thay thế"],
    ["Đối tác", "partner_mst, partner_name, partner_type", "tổ chức · cá nhân · không MST"],
    ["Hàng hóa", "item_code, item_name, unit, quantity, unit_price_vnd", "Nguyên văn trên hóa đơn"],
    ["Loại dòng", "line_kind, kind_from_source", "hàng hóa · khuyến mại · chiết khấu · ghi chú · dòng tổng"],
    ["Thuế", "tax_category, amount_vnd, vat_vnd, vat_source, reduced_vat_vnd, discount_vnd", "Nhóm thuế suất 10 / 8 / 5 / 0 / KCT / KKKNT; tiền có dấu; thuế lấy từ HĐ hoặc tính; thuế được giảm theo NĐ"],
    ["Thanh toán", "payment_method, payment_kind, invoice_total_vnd", "tiền mặt · chuyển khoản · hỗn hợp (TM/CK) · cấn trừ"],
    ["Danh mục", "product_code, product_name, category_path, item_type", "Khớp với danh mục sản phẩm AI (NVL, CCDC, TSCĐ, chi phí, dịch vụ…)"],
    ["Nhãn", "purpose, industry_group (+ trạng thái), deductible, deductible_reason", "Mục đích mua vào / nhóm ngành bán ra (AI, kế toán duyệt); được khấu trừ (luật code)"],
    ["Chất lượng", "has_detail, flags[]", "VD thiếu chi tiết, thuế tính, lệch tổng HĐ, tiền mặt vượt ngưỡng, thay thế khác kỳ, chưa khớp sản phẩm"],
  ]),
  gap(),

  H1("5. Quy tắc tính chính"),
  B([b("Thuế suất: "), "đọc chữ trên hóa đơn để phân biệt KCT / KKKNT / 0% (trước đây KCT bị đọc thành 0%)."]),
  B([b("Dấu tiền: "), "chiết khấu thương mại và điều chỉnh giảm luôn âm; sau đó đối chiếu tổng các dòng với tổng ghi trên hóa đơn."]),
  B([b("Tiền thuế: "), "lấy từ hóa đơn; nguồn không ghi thì tính = tiền × thuế suất (gắn cờ \"thuế tính\"). Dòng 8% tính thêm thuế được giảm theo NĐ (2% × tiền)."]),
  B([b("Hủy / thay thế: "), "HĐ hủy không cộng; thay thế cùng kỳ → bỏ HĐ gốc; thay thế cho kỳ trước → để riêng, tầng luật quyết định cách kê."]),
  B([b("Hóa đơn bán hàng (mẫu 2): "), "không ghi thuế GTGT — có nhóm riêng, không bị coi là thiếu thuế suất."]),
  B([b("Độ phủ kỳ: "), "theo các đoạn ngày đã thật sự lấy hóa đơn: đủ · thiếu đầu kỳ · thiếu giữa kỳ · chưa hết kỳ · không có."]),

  H1("6. Chỉ tiêu chung theo kỳ (md_period)"),
  table([{ h: "Chỉ tiêu", w: 30 }, { h: "Nội dung", w: 70 }], [
    ["Số HĐ, đối tác, tiền, thuế", "Tổng bán ra / mua vào của kỳ (đã trừ hủy, thay thế theo quy tắc)"],
    ["Theo thuế suất", "10 · 8 · 5 · 0 · KCT · KKKNT · HĐ bán hàng · chưa rõ — tiền, thuế, số HĐ"],
    ["Giảm thuế theo NĐ", "Ước tính từ các dòng 8% — dùng cho phụ lục giảm thuế"],
    ["Khuyến mại, chiết khấu, điều chỉnh tăng / giảm, thay thế khác kỳ, HĐ hủy", "Tách riêng để tầng luật xử lý"],
    ["Theo loại hàng / theo ngành", "Mua vào theo NVL, CCDC, TSCĐ, chi phí…; bán ra theo nhóm ngành 1% / 2% / 3% / 5%"],
    ["Khấu trừ (mua vào)", "Theo kết luận (có · có điều kiện · một phần · không · cần xác nhận) + lý do; thuế ước tính được khấu trừ; tỷ lệ phân bổ"],
    ["Rủi ro thanh toán", "Mua vào ≥ 5 triệu ghi tiền mặt / chưa rõ hình thức"],
    ["Nhãn chờ duyệt, cờ, độ phủ", "Phần giá trị còn chờ kế toán; đếm cờ chất lượng; dữ liệu kỳ đã đủ chưa"],
  ]),
  gap(),

  H1("7. Nhãn nghiệp vụ và luật khấu trừ"),
  P("AI (Nexa) gắn nhãn theo SẢN PHẨM — ít lượt gọi, nhất quán; kế toán đồng ý hoặc sửa; nhãn đã duyệt giữ qua mọi lần dựng lại và AI không ghi đè."),
  table([{ h: "Nhãn", w: 22 }, { h: "Áp cho", w: 16 }, { h: "Giá trị", w: 62 }], [
    ["Mục đích sử dụng", "Hàng mua vào", "Phục vụ SXKD chịu thuế · chỉ hoạt động không chịu thuế · dùng chung · dự án đầu tư · phúc lợi · không liên quan SXKD"],
    ["Nhóm ngành", "Hàng bán ra", "Phân phối hàng hóa (1%) · dịch vụ, xây dựng không bao thầu NVL (5%) · sản xuất, vận tải, xây dựng có bao thầu NVL (3%) · khác (2%)"],
  ]),
  callout([b("Lưu ý: "), "% của nhóm ngành là tỷ lệ GTGT trên doanh thu khi kê khai theo ", b("phương pháp trực tiếp (04/GTGT)"),
           " — KHÔNG phải thuế suất VAT trên hóa đơn (thuế suất thực tế, VD 8%, lấy từ hóa đơn). DN kê khai khấu trừ như MST thử nghiệm không dùng nhãn ngành để tính thuế; nhãn cần ưu tiên duyệt là mục đích hàng mua vào."],
          WARN, "FDF3E7"),
  gap(),
  P([b("Luật \"được khấu trừ\" "), i("(bản nháp — chuyên gia thuế duyệt trước khi dùng cho chỉ tiêu [25])")]),
  table([{ h: "Điều kiện (xét theo thứ tự)", w: 62 }, { h: "Kết luận", w: 38 }], [
    ["Không có thuế đầu vào (KCT, 0%, KKKNT, HĐ bán hàng)", "Không áp dụng"],
    ["HĐ ≥ 5 triệu ghi \"Tiền mặt\"", [{ text: "Không", color: WARN, bold: true }, " — thanh toán tiền mặt vượt ngưỡng"]],
    ["Mục đích: không liên quan SXKD / chỉ phục vụ hoạt động không chịu thuế", [{ text: "Không", color: WARN, bold: true }]],
    ["Mục đích: dùng chung", "Một phần — × tỷ lệ doanh thu chịu thuế / tổng doanh thu của kỳ"],
    ["Mục đích: phúc lợi / dự án đầu tư", "Cần xác nhận"],
    ["Phục vụ SXKD chịu thuế, HĐ ≥ 5 triệu chưa rõ chuyển khoản (\"TM/CK\")", "Có điều kiện — cần chứng từ thanh toán không dùng tiền mặt"],
    ["Phục vụ SXKD chịu thuế (còn lại)", [{ text: "Có", color: OK, bold: true }]],
  ]),
  gap(),

  H1("8. Lấy đủ hóa đơn theo kỳ"),
  table([{ h: "Nguồn", w: 16 }, { h: "Cách cũ (phục vụ danh mục)", w: 42 }, { h: "Cách mới (master data theo kỳ)", w: 42 }], [
    ["WinInvoice (bán ra)", "Lùi từ hôm nay tới khi đủ 300 HĐ → MST nhiều HĐ chỉ được 10–20 ngày", "Mọi cửa sổ 15 ngày trong kỳ, không giới hạn số HĐ; cửa sổ cũ đọc lại từ cache"],
    ["HĐĐV (mua vào)", "≤ 200 HĐ / 3 tháng; chi tiết dòng ~120 HĐ / lần, tối đa 3 HĐ / NCC", "Mọi HĐ trong kỳ + chi tiết dòng của mọi HĐ (HĐ đã có không tải lại; HĐ mới ~2 giây / HĐ)"],
  ]),
  gap(),
  P(["Chạy bằng nút ", b("\"Lấy đủ hóa đơn theo kỳ…\""), " trên trang Duyệt nhãn thuế (chọn nhanh Quý này / Quý trước / Tháng này / Tháng trước) hoặc API ", { text: "POST /api/masterdata/{mst}/fetch", font: "Consolas", size: 19 }, ". Xong job tự dựng lại master data; độ phủ kỳ tính theo các đoạn ngày đã lấy."]),
  H2("Danh mục sản phẩm theo kỳ đã lấy đủ"),
  P("Danh mục sản phẩm mặc định chỉ tạo từ mẫu N hóa đơn gần nhất (đủ để AI nhận ra sản phẩm, chạy nhanh lần đầu). Sau khi lấy đủ hóa đơn của kỳ, có thể tạo / bổ sung danh mục từ chính các hóa đơn đã lưu:"),
  B([b("Không gọi WinInvoice / HĐĐV, "), "không cần tài khoản — dùng hóa đơn đã nằm trong database."]),
  B([b("Bổ sung (khuyên dùng): "), "chỉ xử lý hóa đơn chưa có trong danh mục; khớp mã cũ / tên / thói quen trước, AI chỉ xếp mặt hàng thật sự mới; chỉnh sửa của kế toán giữ nguyên, mục tự áp vào trang \"Chờ duyệt thay đổi\"."]),
  B([b("Tự dựng lại master data "), "sau mỗi lần tạo / cập nhật danh mục; mặt hàng từng gắn nhãn theo tên nay có mã sản phẩm vẫn giữ nhãn cũ."]),
  B(["Mock app: mục ", b("\"Nguồn hóa đơn\""), " ở trang Kết nối (lấy mẫu / dùng hóa đơn đã lấy đủ theo kỳ) và nút ", b("\"Bổ sung danh mục từ kỳ…\""), " ở trang Duyệt nhãn thuế."]),

  H1("9. Kết quả chạy thật — MST 0312303803"),
  P([b("Lấy hóa đơn kỳ 01/10–18/11/2026 "), "(20 giây): 1.652 HĐ bán ra (4 lần gọi WinInvoice, 2 HĐ hủy); 120 HĐ mua vào — chi tiết đã có sẵn, không gọi TCT lấy chi tiết. Master data: 1.983 HĐ → 2.378 dòng."]),
  P([b("Bổ sung danh mục từ hóa đơn đã lưu 01/08–18/11 "), "(23 giây): 1.455 HĐ chưa có trong danh mục, 97 mặt hàng mới — 32 khớp mã cũ / tên / sản phẩm quay lại, 65 hỏi Nexa (2 lượt) → 60 sản phẩm mới. Danh mục 181 → 231 sản phẩm; 67 mục chờ duyệt. Master data khớp mã sản phẩm ", b("88% → 99,7%"), " (2.323 / 2.329 dòng hàng)."]),
  table([{ h: "Tháng", w: 12 }, { h: "Độ phủ (ra / vào)", w: 16 }, { h: "Bán ra", w: 38 }, { h: "Mua vào", w: 34 }], [
    ["08/2026", "không có / thiếu đầu kỳ", "—", "12 HĐ · thuế 8,35 tr → khấu trừ ước tính 7,91 tr"],
    ["09/2026", "thiếu đầu kỳ / đủ", "102 HĐ (chỉ 26–30/09) · 80,0 tr · thuế 6,4 tr", "71 HĐ · thuế 30,41 tr → 28,97 tr"],
    [[b("10/2026")], [{ text: "đủ / đủ", color: OK, bold: true }], "1.000 HĐ · 954,9 tr · thuế 76,4 tr (8%) · giảm thuế NĐ 19,1 tr · 9 HĐ điều chỉnh giảm", "81 HĐ · thuế 35,85 tr → 32,59 tr"],
    ["11/2026", "chưa hết kỳ (đến 18/11)", "672 HĐ · 1.047,6 tr · thuế 83,8 tr · giảm thuế 21,0 tr · 2 HĐ hủy", "39 HĐ · thuế 23,74 tr → 23,74 tr"],
  ]),
  gap(),
  P([b("Nhãn: "), "255 nhãn (254 đang chờ kế toán duyệt, 1 đã duyệt) — mua vào 125 \"phục vụ SXKD chịu thuế\", 36 \"phúc lợi\" (khám sức khỏe, bia tiếp khách, áo đồng phục — mục cần kế toán xem kỹ); bán ra 94 \"dịch vụ\" (toàn bộ). Chi phí AI: 5 lượt gọi Nexa, ~40 nghìn token, tổng ~47 giây."]),
  table([{ h: "Tháng 10 — thuế mua vào theo kết luận", w: 60 }, { h: "Thuế", w: 40, align: RIGHT }], [
    ["Có", "17,32 tr"], ["Có điều kiện (HĐ ≥ 5 triệu, cần chứng từ chuyển khoản)", "15,27 tr"],
    ["Cần xác nhận (phúc lợi)", "3,27 tr"], [[b("Ước tính được khấu trừ")], [b("32,59 tr / 35,85 tr")]],
  ]),
  gap(),

  H1("10. Cách dùng"),
  H2("Trang \"Duyệt nhãn thuế\" (mock app)"),
  B("Ô số liệu: nhãn chờ duyệt và giá trị; được khấu trừ / thuế vào của tháng gần nhất đủ dữ liệu; phần cần xác nhận, có điều kiện; dòng độ phủ dữ liệu từng tháng."),
  B("Lọc: đang chờ / đã duyệt / tất cả; mục đích mua vào / nhóm ngành bán ra; tìm (Ctrl + F). Giá trị lớn xếp trước, độ tin thấp tô đỏ, nhãn khác mặc định tô cam."),
  B([b("Enter"), " = đồng ý · ", b("phím 1–6"), " hoặc nút Đổi nhãn = đổi nhãn · Ctrl / Shift chọn nhiều · Đồng ý tất cả đang lọc (có hỏi lại)."]),
  B([b("Ô chi tiết "), "(dưới bảng, làm lại 19/11/2026): tên sản phẩm, giá trị, số HĐ → nhãn AI gợi ý + trạng thái + độ tin → căn cứ → ô ", b("ảnh hưởng tới thuế"), " tô màu → nút đồng ý / đổi nhãn (đánh số trùng phím tắt; chọn nhiều dòng cùng loại thì áp cho cả nhóm)."]),
  png("chi_tiet_nhan.png"),
  P(i("Ví dụ: \"Áo thun đồng phục\" được AI gợi ý \"Phúc lợi\" → ô tím \"Cần xác nhận\"; kế toán bấm Đồng ý hoặc đổi sang nhãn khác."), { alignment: AlignmentType.CENTER }),
  table([{ h: "Màu ô ảnh hưởng", w: 22 }, { h: "Nhãn", w: 36 }, { h: "Ý nghĩa", w: 42 }], [
    [[{ text: "Xanh lá", color: OK, bold: true }], "Phục vụ SXKD chịu thuế", "Được khấu trừ (HĐ ≥ 5 triệu phải chuyển khoản)"],
    [[{ text: "Cam", color: WARN, bold: true }], "Dùng chung", "Khấu trừ một phần theo tỷ lệ doanh thu"],
    [[{ text: "Tím", color: "6D28D9", bold: true }], "Phúc lợi · dự án đầu tư", "Cần kế toán xác nhận"],
    [[{ text: "Đỏ", color: "B91C1C", bold: true }], "Chỉ HĐ không chịu thuế · không liên quan SXKD", "Không được khấu trừ"],
    [[{ text: "Xanh dương", color: BRAND, bold: true }], "Nhóm ngành bán ra", "Chỉ thông tin — DN khấu trừ không dùng để tính thuế"],
  ]),
  gap(),
  H2("API"),
  table([{ h: "Đường dẫn", w: 52 }, { h: "Việc", w: 48 }], [
    [[code("POST /api/masterdata/{mst}/fetch")], "Job nền: lấy đủ hóa đơn trong kỳ rồi dựng lại master data"],
    [[code("POST /api/catalog/jobs {source: stored, from, to}")], "Tạo / bổ sung danh mục từ hóa đơn đã lưu của kỳ (không gọi nguồn)"],
    [[code("POST /api/masterdata/{mst}/build")], "Dựng lại từ hóa đơn đã lưu (không gọi nguồn / AI)"],
    [[code("GET /api/masterdata/{mst}/periods?kind=thang|quy")], "Chỉ tiêu chung theo kỳ"],
    [[code("GET /api/masterdata/{mst}/lines?period=&direction=…")], "Dòng chi tiết, truy ngược tới hóa đơn"],
    [[code("POST /api/masterdata/{mst}/labels/suggest")], "AI gợi ý nhãn cho sản phẩm chưa có nhãn"],
    [[code("POST /api/masterdata/{mst}/labels/decide")], "Duyệt (đồng ý / sửa) nhãn"],
  ]),
  gap(),

  H1("11. Nháp ánh xạ sang tờ khai 01/GTGT (chưa áp dụng)"),
  table([{ h: "Chỉ tiêu", w: 26 }, { h: "Lấy từ master data", w: 50 }, { h: "Tình trạng", w: 24 }], [
    ["[26] Bán ra không chịu thuế", "Bán ra nhóm KCT", "Có sẵn"],
    ["[29] / [30]–[31] Bán ra 0% / 5%", "Bán ra nhóm 0 / 5", "Có sẵn"],
    ["[32]–[33] Bán ra 10% (+ 8%)", "Bán ra nhóm 10, 8; phụ lục giảm thuế ← thuế được giảm", "Cách kê dòng 8% cần luật"],
    ["[32a] Không kê khai, tính nộp", "Bán ra nhóm KKKNT", "Có sẵn"],
    ["[23] / [24] Mua vào", "Mua vào theo thuế suất (chọn nhóm nào cần luật duyệt)", "Cần luật"],
    ["[25] Được khấu trừ", "Thuế ước tính được khấu trừ (mục 7) — còn thiếu NCC rủi ro", "Bản nháp"],
    ["[37] / [38] Điều chỉnh kỳ trước", "Điều chỉnh tăng / giảm, thay thế khác kỳ (kèm kỳ HĐ gốc)", "Cần luật"],
    ["[22], [23a]/[24a], [39a], [40b], [42]", "Ngoài hóa đơn (kỳ trước, hải quan, quyết định DN)", "Nhập / nguồn khác"],
  ]),
  gap(),

  H1("12. Lỗi phát hiện và đã sửa trong quá trình làm"),
  N("HĐ đầu vào: dòng không chịu thuế (KCT) bị đọc thành thuế suất 0% → sai nhóm chỉ tiêu."),
  N("HĐ điều chỉnh đầu vào luôn bị coi là điều chỉnh giảm → nay xét dấu tiền (tăng / giảm / thông tin)."),
  N("Mất dòng khi lưu: HĐ máy tính tiền ghi cùng số thứ tự dòng → 6 HĐ mất 39 dòng; nay đánh lại số thứ tự (ảnh hưởng cả danh mục sản phẩm)."),
  N("Field thuế, thanh toán, mã CQT, HĐ gốc bị bỏ khi chuẩn hóa → nay giữ đủ; HĐ cũ đọc lại từ dữ liệu gốc đã lưu, không gọi lại TCT."),
  N("HĐ bán hàng (mẫu 2) bị coi là thiếu thuế suất → nay có nhóm riêng."),

  H1("13. Việc tiếp theo và cần lead quyết"),
  table([{ h: "Việc", w: 56 }, { h: "Ai", w: 18 }, { h: "Ghi chú", w: 26 }], [
    ["Duyệt bảng luật khấu trừ + ánh xạ 01/GTGT (ngưỡng 5 triệu, cách kê 8%, thay thế khác kỳ, phúc lợi)", "Chuyên gia thuế", [{ text: "Cần trước khi tính tờ khai", color: WARN, bold: true }]],
    ["Duyệt nhãn của MST thử nghiệm trên trang Duyệt nhãn thuế — ưu tiên 161 nhãn mục đích mua vào (DN khấu trừ: 93 nhãn ngành bán ra không ảnh hưởng số thuế)", "Kế toán", "Ưu tiên 36 nhãn phúc lợi"],
    ["Duyệt 67 mục \"Chờ duyệt thay đổi\" (60 sản phẩm mới do AI xếp khi bổ sung danh mục)", "Kế toán", "Trang Chờ duyệt thay đổi"],
    ["Tầng luật 01/GTGT + đối chiếu với XML tờ khai đã nộp (đo tỉ lệ khớp từng chỉ tiêu)", "Team AI", "Cần tờ khai đã nộp của MST nào?"],
    ["Trạng thái MST nhà cung cấp tại ngày HĐ (ngừng hoạt động / bỏ địa chỉ) đưa vào luật khấu trừ", "Team AI", "Dùng tracuu_mst (trường risk)"],
    ["Nhãn địa bàn công trình (kê khai vãng lai)", "Lead quyết", "Cần dữ liệu hợp đồng / công trình"],
    ["Cho kế toán tạo nhãn con (VD \"Đồng phục\", \"Tiếp khách\", \"Thiết bị IT\"), mỗi nhãn con bắt buộc gắn 1 trong 6 mục đích gốc — thuế tính theo nhãn gốc", "Lead quyết", "Nhóm ngành bán ra cố định theo luật (4 tỷ lệ)"],
  ]),
  gap(),
  callout([b("Vì sao không cho thêm nhóm tùy ý? "), "Mỗi nhóm mục đích gắn với đúng một cách xử lý thuế (được trừ / một phần / cần xác nhận / không được trừ). Nhóm mới không có luật đi kèm thì hệ thống không biết đưa thuế đầu vào vào chỉ tiêu nào. Nhãn con giữ được cách phân loại quen thuộc của kế toán mà thuế vẫn tính đúng. Phân loại theo tài khoản hạch toán (641, 642…) là việc của agent hạch toán sau này."]),
];

const doc = new Document({
  creator: "AI Catalog", title: "Master Data từ hóa đơn — báo cáo tiến độ",
  styles: {
    default: { document: { run: { font: FONT, size: 20 } } },
    paragraphStyles: [
      { id: "Heading1", name: "Heading 1", basedOn: "Normal", next: "Normal", quickFormat: true,
        run: { font: FONT, size: 28, bold: true, color: BRAND }, paragraph: { spacing: { before: 320, after: 120 }, keepNext: true, outlineLevel: 0 } },
      { id: "Heading2", name: "Heading 2", basedOn: "Normal", next: "Normal", quickFormat: true,
        run: { font: FONT, size: 23, bold: true, color: "1F2937" }, paragraph: { spacing: { before: 200, after: 80 }, keepNext: true, outlineLevel: 1 } },
    ],
  },
  numbering: {
    config: [
      { reference: "bullets", levels: [{ level: 0, format: LevelFormat.BULLET, text: "•", alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 360, hanging: 260 } } } },
                                        { level: 1, format: LevelFormat.BULLET, text: "–", alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 720, hanging: 260 } } } }] },
      { reference: "numbers", levels: [{ level: 0, format: LevelFormat.DECIMAL, text: "%1.", alignment: AlignmentType.LEFT, style: { paragraph: { indent: { left: 360, hanging: 300 } } } }] },
    ],
  },
  sections: [{
    properties: { page: { size: { width: PAGE_W, height: 16838 }, margin: { top: 1134, bottom: 1134, left: MARGIN, right: MARGIN } } },
    headers: { default: new Header({ children: [new Paragraph({ alignment: AlignmentType.RIGHT, children: [new TextRun({ text: "Master Data từ hóa đơn · báo cáo tiến độ 19/11/2026", font: FONT, size: 16, color: MUTED })] })] }) },
    footers: { default: new Footer({ children: [new Paragraph({ alignment: AlignmentType.CENTER, children: [
      new TextRun({ text: "Trang ", font: FONT, size: 16, color: MUTED }), new TextRun({ children: [PageNumber.CURRENT], font: FONT, size: 16, color: MUTED }),
      new TextRun({ text: " / ", font: FONT, size: 16, color: MUTED }), new TextRun({ children: [PageNumber.TOTAL_PAGES], font: FONT, size: 16, color: MUTED })] })] }) },
    children,
  }],
});

Packer.toBuffer(doc).then((buf) => { fs.writeFileSync(process.argv[2], buf); console.log("Đã ghi", process.argv[2], buf.length, "byte"); });
