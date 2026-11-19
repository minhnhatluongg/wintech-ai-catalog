# Cơ sở dữ liệu PostgreSQL — ý nghĩa từng bảng

Cập nhật 17/11/2026. Database UAT `Bos_mem`, schema **`aicat`** (PostgreSQL 16 + pgvector 0.8).
Schema: `src/Catalog.Storage/Schema/001_init.sql`. API tự tạo / nâng cấp khi khởi động, chạy lại nhiều lần không sao.

## Tổng quan: 15 bảng, 5 nhóm

| Nhóm | Bảng | Một câu |
|---|---|---|
| Hóa đơn (cache) | `invoice`, `invoice_line`, `fetch_window`, `invoice_raw` | Hóa đơn đã lấy về, để lần sau khỏi gọi lại WinInvoice / HĐĐV |
| Danh mục | `catalog_version`, `edit_event` | Danh mục hiện tại + lịch sử (hoàn tác) + nhật ký kế toán sửa gì |
| Bộ nhớ thói quen | `embedding`, `mem_unit`, `mem_edge` | Vector của tên hàng + thói quen đã học dưới dạng tra cứu được |
| **Master Data** | `md_line`, `md_period`, `md_build`, `md_label` | Mỗi dòng hóa đơn chuẩn hóa + chỉ tiêu chung theo tháng / quý + nhãn nghiệp vụ đã duyệt (chi tiết: [05_master-data.md](05_master-data.md)) |
| Hệ thống | `schema_version` | Đã nâng cấp schema tới bản nào |

> Quy ước chung: cột `mst` / `owner_mst` = MST của **khách đang dùng** (chủ danh mục), không phải MST đối tác.
> Thời gian lưu `timestamptz` (UTC); DBeaver hiển thị theo múi giờ máy.

---

## 1. Hóa đơn (cache)

### `invoice` — hóa đơn đã chuẩn hóa
- **Một dòng = 1 hóa đơn** của khách, từ mọi nguồn: `source` = `wininvoice` (đầu ra) hoặc `hddv` (đầu vào).
- **Khóa:** `owner_mst + source + inv_key`; `inv_key` = MST bán | mẫu số | ký hiệu | số.
- `direction`: `Out` bán ra · `In` mua vào. `option`: 0 thường · 1 điều chỉnh thông tin · 2 điều chỉnh tăng · 3 điều chỉnh giảm · 4 thay thế.
  `cancelled` = đã hủy; `replaces_key` = khóa hóa đơn bị thay thế / điều chỉnh.
- `partner_*` = người mua (HĐ đầu ra) hoặc người bán (HĐ đầu vào); `partner_individual` = cá nhân không MST.
- **Ghi:** mỗi lần lấy hóa đơn (ghi đè nếu đã có).
- **Đọc:**
  - khi cửa sổ ngày đã "đóng băng" (xem `fetch_window`);
  - khi **HĐĐV lỗi** lúc tạo danh mục: dùng HĐ đầu vào đã lưu (`source = hddv`, 3 tháng gần nhất) thay cho HĐĐV, để sản phẩm mua vào không bị chuyển sang tạm vắng.

### `invoice_line` — dòng hàng của hóa đơn
- **Một dòng = 1 dòng hàng**, nối với `invoice` qua `owner_mst + source + inv_key` (xóa hóa đơn thì xóa luôn dòng).
- `item_name`, `unit`, `quantity`, `unit_price_vnd`, `amount_vnd`, `vat_rate` — số liệu gốc để AI phân loại và tính thống kê sản phẩm.
- `kind`: `Goods` hàng hóa / dịch vụ · `Promo` khuyến mại · `Discount` chiết khấu · `Note` dòng ghi chú · `Adjust` điều chỉnh.
  `kind_from_source = true` nếu nguồn ghi rõ loại; `false` nếu hệ thống tự đoán.

### `fetch_window` — các đoạn ngày đã lấy
- **Một dòng = 1 đoạn ngày đã gọi nguồn.** `invoice_count` = số hóa đơn của đoạn (để kiểm tra nhanh).
- **WinInvoice** (`source = wininvoice`): đoạn 15 ngày cố định theo mốc 01/01/2020, để lần sau hỏi đúng đoạn cũ. Dùng làm cache:
  - `frozen = true`: đoạn đã cũ hơn 45 ngày (`WinInvoice:CacheFreezeDays`). Hóa đơn đoạn này coi như không đổi nữa nên lần sau **đọc từ `invoice`, không gọi WinInvoice**.
  - `fmt`: định dạng dữ liệu; đoạn lưu trước bản 3 (`fmt = 1`) được lấy lại 1 lần.
  - Muốn lấy lại một đoạn từ nguồn thì xóa dòng của đoạn đó.
- **HĐĐV** (`source = hddv`, từ bản 4): các đoạn 10 ngày đã tra đủ danh sách. **Chỉ để tính độ phủ kỳ** của master data, không dùng làm cache (`frozen = false`).

### `invoice_raw` — dữ liệu gốc của nguồn (JSON)
- Hiện dùng cho **chi tiết HĐĐV** (`source = hddv_detail`). API chi tiết của HĐĐV chậm (~2 giây / HĐ), nên lấy rồi thì giữ lại, lần sau không gọi nữa.
- `raw` (jsonb) = nguyên văn response; thay cho thư mục cũ `App_Data/hddv_cache` (file cũ được nhập tự động 1 lần).

---

## 2. Danh mục

### `catalog_version` — danh mục + lịch sử phiên bản
- **Một dòng = 1 phiên bản danh mục của 1 MST.** Phiên bản số lớn nhất = **danh mục hiện tại**.
- `data` (jsonb) = toàn bộ danh mục:
  - cây nhóm, sản phẩm (kèm thành phần, mã, thống kê), đối tác;
  - luật đã học (gộp / để riêng / quy tắc nhóm, sản phẩm tạm vắng, mã đã nghỉ);
  - HĐ đã xử lý (`ProcessedInvoices`), mục chờ duyệt (`Reviews`), thống kê mỗi lần cập nhật (`MappingRuns`).
- `reason`: `generate` tạo danh mục · `incremental` cập nhật hóa đơn mới · `edit` kế toán sửa · `import` nhập từ file JSON cũ.
- `products`, `categories`, `partners` = số đếm, để xem nhanh không cần mở `data`.
- **Giữ 30 bản gần nhất** (`Storage:MaxHistory`), bản cũ hơn tự xóa.
- **Hoàn tác:** xóa bản hiện tại, quay về bản ngay trước.
- **Tra cứu MST đối tác** ghi đè vào bản hiện tại, không tạo bản mới.
- Mọi thao tác trên cùng 1 MST được khóa tuần tự (`pg_advisory_xact_lock`), nên 2 người sửa cùng lúc không ghi đè nhau.

### `edit_event` — nhật ký chỉnh sửa (chỉ thêm, không sửa)
- **Một dòng = 1 thao tác của người dùng:** gộp, tách, chuyển nhóm, đổi tên, gộp nhóm, duyệt, đồng ý / từ chối mục chờ duyệt, hoàn tác.
- `op` = loại thao tác (máy đọc); `action`, `detail` = mô tả cho người đọc; `username` = người sửa (header `X-User`).
- `payload` (jsonb) = chi tiết đầy đủ: mã / tên các sản phẩm bị tác động, thuộc tính, kết quả.
- `undone_at` có giá trị = thao tác này **đã bị hoàn tác** (không xóa dòng, để còn truy vết).
- Đây là **nguồn gốc của bộ nhớ thói quen**: hệ thống đọc nhật ký này (bản trong `catalog_version.data`) để dựng thói quen.
  Bảng còn dùng để đo chất lượng: kế toán phải sửa bao nhiêu sau mỗi lần tạo.
- Không bị cắt theo 30 phiên bản như `catalog_version`.

---

## 3. Bộ nhớ thói quen

### `embedding` — cache vector của câu chữ (dùng chung mọi MST)
- **Một dòng = vector của 1 câu** (tên hàng, câu bằng chứng…) theo 1 model. Hiện model là `bge-m3` trên Nexa, 1024 chiều.
- **Khóa:** `model + text_hash` (SHA-256 của câu). Cùng câu thì chỉ gọi Nexa 1 lần, kể cả khác khách.
- `embedding` kiểu `halfvec` không cố định số chiều; cột `dim` ghi số chiều thực tế. Đổi model khác thì vẫn ghi được, không phải sửa bảng.
- Có chỉ mục HNSW (cosine) cho vector 1024 chiều.
- Xóa bảng này không mất gì: lần sau tự gọi Nexa tính lại.

### `mem_unit` — thói quen đã học (bản lưu để xem / truy vấn)
- **Một dòng = 1 thói quen của 1 MST**, dựng tất định từ nhật ký (không do AI viết). `kind`:
  - `merge` gộp;
  - `split` để chi tiết;
  - `name` đổi tên;
  - `category` chọn nhóm;
  - `rule` quy tắc nhóm.
- `text` = dòng bằng chứng đưa vào prompt cho Nexa, VD `- GỘP: "… 1 năm", "… 2 năm" → 1 sản phẩm "Phí duy trì T-VAN (gộp)" …`.
- `result_name` / `result_code` / `result_path` = sản phẩm / mã / nhóm kết quả của thói quen.
- `family_key` = phần đầu tên chung, VD `phi duy tri he thong tvan truyen nhan hddt`.
- `axes` = các trục mà mặt hàng cùng loại được phép khác nhau: `size`, `color`, `number`, `duration`…
- `sentences` = các câu nguồn để tìm kiếm (tên thành phần + tên sản phẩm).
- `episode_id` = ngày; `window_id` = phiên sửa (cùng người, các thao tác cách nhau dưới 30 phút); `username`, `edit_id` = ai sửa, thao tác nào trong `edit_event`.
- `embedding` = vector của tên kết quả.
- **Ghi lại toàn bộ thói quen của MST** sau mỗi lần sửa / tạo / cập nhật và mỗi đêm lúc 2h (`Memory:NightlyAt`).
- **Lưu ý:** khi chạy, API dựng bộ nhớ trực tiếp từ `catalog_version` (vector lấy qua `embedding`). Bảng này **chưa được API đọc lại**:
  - dùng để xem bằng DBeaver / SQL;
  - để các dịch vụ khác đọc thẳng thói quen sau này (theo hướng lead đề xuất).

### `mem_edge` — đồ thị thực thể ↔ thói quen
- **Một dòng = 1 thói quen nhắc tới 1 thực thể.** `entity` dạng `loại:giá trị`:
  - `head2:ao thun` đầu tên;
  - `size:xl`;
  - `color:trang`;
  - `dur:24` thời hạn 24 tháng;
  - `aud:ca_nhan` đối tượng;
  - `quota:20000` hạn mức;
  - `brand:intrustca` hãng;
  - `fam:…` họ tên.
- `weight` = 1 / số thực thể của thói quen đó.
- Dùng để trả lời câu hỏi "mặt hàng mới này liên quan thói quen nào" bằng đồ thị (Personalized PageRank) — không cần AI.
- Ghi cùng lúc với `mem_unit`.

---

## 4. Master Data (từ bản 3)

Chi tiết từng field, quy tắc tính và kết quả chạy thật: [05_master-data.md](05_master-data.md).

### `md_line` — mỗi dòng hóa đơn đã chuẩn hóa
- **Một dòng = 1 dòng hóa đơn** (bán ra / mua vào); HĐ chưa có chi tiết → 1 dòng `line_no = 0` chứa số tổng.
- **Khóa:** `mst + direction + inv_key + line_no`.
- Cột chính: kỳ (`period_month`, `period_quarter`), trạng thái HĐ, loại HĐ theo mẫu số, nhóm thuế suất, tiền / thuế có dấu, nguồn tiền thuế, thuế được giảm, đối tác, sản phẩm danh mục, hình thức thanh toán, `flags[]`.
- **Ghi:** dựng lại toàn bộ của MST mỗi lần gọi `POST /api/masterdata/{mst}/build`.

### `md_period` — chỉ tiêu chung theo kỳ
- **Một dòng = 1 tháng hoặc 1 quý của 1 MST** (`kind` = `thang` / `quy`).
- `data` (jsonb): bán ra / mua vào theo thuế suất, loại hàng, điều chỉnh, HĐ hủy / thay thế, rủi ro thanh toán, **độ phủ dữ liệu** của kỳ.

### `md_build` — lần dựng gần nhất
- Một dòng / MST: khoảng ngày, số HĐ, số dòng, `report` (độ phủ từng nguồn, số cờ, ghi chú).

### `md_label` — nhãn nghiệp vụ theo sản phẩm (từ bản 4)
- **Một dòng = 1 nhãn của 1 sản phẩm / mặt hàng của 1 MST.** Khóa: `mst + kind + key`.
  - `kind`: `purpose` (mục đích mua vào) | `industry` (nhóm ngành bán ra).
  - `key`: `sp:{mã SP}` | `mh:{tên|ĐVT}` | `ncc:{MST}`.
- `value`, `reason`, `confidence`: nhãn AI gợi ý và căn cứ. `source`: `ai` | `heuristic` | `user` (kế toán sửa).
- `status`: `pending` (chờ duyệt) | `accepted` (đã duyệt, kèm `decided_by`, `decided_at`).
- **Không bị xóa khi dựng lại master data**; AI không ghi đè nhãn đã có. Mỗi lần dựng, nhãn được áp vào cột `purpose` / `industry_group` của `md_line`, rồi luật code tính cột `deductible`.
- Ghi: `POST /api/masterdata/{mst}/labels/suggest` (thêm nhãn mới) và `/labels/decide` (duyệt / sửa).

### Cột thêm vào `md_line` (bản 4)
`purpose`, `purpose_status`, `industry_group`, `industry_status`, `deductible`, `deductible_reason`.

### Cột thêm vào bảng hóa đơn (bản 3)
- `invoice`: `vat_vnd`, `discount_vnd`, `payment_method`, `currency`, `exchange_rate`, `tax_authority_code`, `signed_date`, `issue_kind`, `related_key`, `related_date`.
- `invoice_line`: `tax_category`, `vat_vnd`, `discount_vnd`.
- `fetch_window.fmt`: định dạng dữ liệu của cửa sổ. Cửa sổ lưu trước bản 3 (`fmt = 1`) được lấy lại 1 lần để có đủ field thuế.

---

## 5. Hệ thống

### `schema_version`
- Mỗi dòng = 1 lần nâng cấp schema đã chạy:
  - bản 1: tạo bảng;
  - bản 2: bỏ cố định 1024 chiều cho vector, thêm cột `dim`;
  - bản 3: Master Data (cột thuế của hóa đơn, `md_line`, `md_period`, `md_build`);
  - bản 4: nhãn nghiệp vụ (`md_label`, cột nhãn trong `md_line`).
- API đọc bảng này để biết còn bước nâng cấp nào chưa chạy.

---

## Truy vấn hay dùng (DBeaver)

```sql
-- Danh mục hiện tại của 1 MST và lịch sử phiên bản
SELECT version, reason, created_at, products, categories, partners
FROM aicat.catalog_version WHERE mst = '0312303803' ORDER BY version DESC;

-- Kế toán đã sửa gì (mới nhất trước), thao tác nào đã bị hoàn tác
SELECT at, username, action, detail, undone_at
FROM aicat.edit_event WHERE mst = '0312303803' ORDER BY at DESC;

-- Thói quen đã học của 1 MST
SELECT kind, text, result_code, family_key, axes, username, at
FROM aicat.mem_unit WHERE mst = '0312303803' ORDER BY at DESC;

-- Mục đang chờ kế toán duyệt (nằm trong JSON của bản hiện tại)
SELECT r->>'kind' AS loai, r->>'itemName' AS mat_hang, r->>'productName' AS vao_san_pham, r->>'evidence' AS can_cu
FROM aicat.catalog_version v, jsonb_array_elements(v.data->'reviews') r
WHERE v.mst = '0312303803' AND r->>'status' = 'pending'
  AND v.version = (SELECT max(version) FROM aicat.catalog_version WHERE mst = v.mst);

-- Tỉ lệ tự xử lý qua các lần "Cập nhật hóa đơn mới"
SELECT m->>'at' AS luc, m->>'newInvoices' AS hd_moi, m->>'items' AS mat_hang, m->>'autoRate' AS ti_le_tu_dong
FROM aicat.catalog_version v, jsonb_array_elements(v.data->'mappingRuns') m
WHERE v.mst = '0312303803'
  AND v.version = (SELECT max(version) FROM aicat.catalog_version WHERE mst = v.mst);

-- Đoạn ngày WinInvoice đã lấy / đã đóng băng
SELECT date_from, date_to, invoice_count, frozen, fetched_at
FROM aicat.fetch_window WHERE owner_mst = '0312303803' ORDER BY date_from DESC;

-- Dung lượng từng bảng
SELECT relname AS bang, pg_size_pretty(pg_total_relation_size(c.oid)) AS dung_luong
FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE n.nspname = 'aicat' AND c.relkind = 'r' ORDER BY pg_total_relation_size(c.oid) DESC;
```

## Xóa dữ liệu của 1 MST (VD dữ liệu test)

Xóa theo thứ tự dưới đây. `embedding` dùng chung mọi MST nên **không xóa**.

```sql
DELETE FROM aicat.md_line         WHERE mst = :mst;
DELETE FROM aicat.md_period       WHERE mst = :mst;
DELETE FROM aicat.md_build        WHERE mst = :mst;
DELETE FROM aicat.md_label        WHERE mst = :mst;   -- nhãn kế toán đã duyệt cũng mất: chỉ xóa với dữ liệu test
DELETE FROM aicat.mem_edge        WHERE mst = :mst;
DELETE FROM aicat.mem_unit        WHERE mst = :mst;
DELETE FROM aicat.edit_event      WHERE mst = :mst;
DELETE FROM aicat.catalog_version WHERE mst = :mst;
DELETE FROM aicat.invoice_raw     WHERE owner_mst = :mst;
DELETE FROM aicat.fetch_window    WHERE owner_mst = :mst;
DELETE FROM aicat.invoice         WHERE owner_mst = :mst;   -- invoice_line tự xóa theo
```
