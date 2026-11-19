# Bộ nhớ thói quen (Zero-Mem) + lưu trữ PostgreSQL — thiết kế và kết quả đo

Cập nhật 17/11/2026. Mã nguồn: `src/Catalog.Core/ZeroMem.cs`, `src/Catalog.Storage/`, `src/Catalog.Api/MemoryService.cs`, bộ đo `src/Catalog.MemoryEval/`.

## 1. Mục tiêu

Kế toán sửa danh mục (gộp / tách / đổi tên / chuyển nhóm / gộp nhóm) → lần tạo sau AI **làm sẵn** giống vậy, kể cả với mặt hàng **mới** cùng loại.
Không fine-tune Qwen / BGE-M3, và **không tốn token LLM cho thao tác bộ nhớ**.

## 2. Hai lớp nhớ

| Lớp | Làm gì | Bảo đảm |
|---|---|---|
| Cứng — `CatalogMemory` (code) | Nhận lại sản phẩm cũ theo alias key → giữ mã, tên, nhóm, gộp / tách, quy tắc nhóm; mã đã nghỉ không cấp lại | Chính xác 100% cho mặt hàng đã gặp |
| Mềm — Zero-Mem | Tìm bằng chứng thói quen liên quan cho từng mặt hàng mới → đưa vào prompt Agent 2/3 → hiệu chỉnh kết quả AI | Suy cho mặt hàng mới (size mới, gói mới…) |

## 3. Zero-Mem áp vào danh mục (theo arXiv 2607.29377)

| Bài báo | Bên mình |
|---|---|
| Giữ nguyên dữ liệu gốc, không để LLM tóm tắt | Đơn vị bộ nhớ dựng tất định từ chỉnh sửa (gộp, để chi tiết, đổi tên, chọn nhóm, quy tắc nhóm), có nguồn gốc: thời điểm, người sửa, Id thao tác |
| Đồ thị thực thể ↔ ngữ cảnh (NER) | Thực thể có cấu trúc: đầu tên, hãng, size, màu, thời hạn, đối tượng, hạn mức, quy cách, nhóm, mã hàng — không cần NER |
| Personalized PageRank (α = 0,6) | Giữ nguyên |
| Phân cấp thời gian | Ngày → phiên sửa (cùng người, cách nhau < 30 phút) → thao tác |
| Điều phối theo truy vấn (λ = 0,6) | Có thực thể khớp đồ thị → ưu tiên đồ thị, không thì ưu tiên phân cấp |
| Bổ sung bằng chứng | Cặp gộp ↔ tách cùng họ, thao tác cùng phiên |
| Hiệu chỉnh trước khi đọc | Ngưỡng liên quan tuyệt đối; bỏ bằng chứng mâu thuẫn (gói cá nhân ≠ tổ chức, 1 năm ≠ 2 năm…) |
| Hiệu chỉnh sau khi đọc | Mặt hàng mới là biến thể (chỉ khác size / màu / số) của sản phẩm đã gộp tay → đặt đúng tên đã gộp → giữ mã. Có luật "để chi tiết" khớp token phân biệt (VD size S đã tách) thì không tự gộp |
| LLM chỉ ở bước đọc cuối | Agent 2/3 vốn đã chạy; mỗi batch chỉ nhận ≤ 25 dòng bằng chứng liên quan (thay vì cả bản tóm tắt cho mọi batch) |

## 4. Lưu trữ PostgreSQL UAT (`Bos_mem`, schema `aicat`)

PostgreSQL 16.14 + pgvector 0.8.6. API tự tạo / nâng cấp schema khi khởi động.

- Hóa đơn: `invoice`, `invoice_line`, `fetch_window` (cửa sổ 15 ngày cố định; cửa sổ cũ hơn 45 ngày đọc lại từ DB), `invoice_raw` (chi tiết gốc HĐĐV, thay cache file JSON).
- Danh mục: `catalog_version` (mỗi lần tạo / sửa / hoàn tác = 1 phiên bản, giữ 30), `edit_event` (nhật ký, chỉ thêm).
- Vector + bộ nhớ: `embedding` (cache vector theo nội dung, `halfvec` không cố định số chiều), `mem_unit`, `mem_edge`.
- Chi tiết từng bảng + truy vấn mẫu: [04_co-so-du-lieu.md](04_co-so-du-lieu.md).

Đã kiểm thử trên UAT: migrate chạy lại không lỗi; ghi / đọc / hoàn tác danh mục; thao tác lỗi không ghi; nhật ký đánh dấu thao tác bị hoàn tác;
job thật lần 2 chỉ gọi WinInvoice **1 lần, 5 cửa sổ đọc từ PostgreSQL**; tạo lại danh mục giữ mã + tên 42/42 sản phẩm. Dữ liệu test đã xóa.

## 5. Kết quả đo (không gọi LLM)

Dữ liệu: 12 kịch bản tổng hợp có đáp án (áo nhiều size/màu, cặp đã tách, IntrustCA cá nhân/tổ chức, quy tắc nhóm T-VAN, mặt hàng lạ) và danh mục thật
`0312303803` (213 sản phẩm): họ "Áo thun đồng phục" ×8 biến thể → giả như kế toán đã gộp, giấu từng biến thể làm "mặt hàng mới"; 80 sản phẩm khác làm mẫu âm tính.

**Kịch bản tổng hợp** (có `bge-m3`):

| Cách | Đúng ở vị trí 1 | Có trong top 5 | Dòng bằng chứng / mặt hàng | Dòng cho mẫu âm tính | Loại đúng bằng chứng sai |
|---|---|---|---|---|---|
| Zero-Mem | 71% | 100% | 2,6 | 1,0 | 1/1 |
| Chỉ BM25 | 86% | 100% | 3,4 | 1,8 | 0/1 |
| Chỉ vector | 71% | 100% | 5,0 | 5,0 | 0/1 |
| Tóm tắt 60 dòng (cách cũ) | 14% | 86% | 8,0 | 8,0 | 0/1 |

Tự hiệu chỉnh sau AI: **đúng 3/3** biến thể mới, **0/9** lần tự sửa nhầm ở ca khó (size S đã tách, áo khoác, gói cá nhân, mặt hàng lạ).
Ở "vị trí 1", Zero-Mem đôi khi xếp bằng chứng liên quan khác lên trước (VD luật tách size S đứng trước luật gộp áo) — vẫn là bằng chứng đúng cần có.

**Danh mục thật 0312303803:** 4 họ biến thể (áo thun ×8, phí dịch vụ HĐĐT WIN ×4, phí duy trì T-VAN ×3, đường truyền T-VAN ×3) → 14 truy vấn có đáp án.
Zero-Mem tìm đúng **14/14** (vị trí 1), **1 dòng** bằng chứng mỗi mặt hàng, **0 dòng** cho mẫu âm tính; tự hiệu chỉnh **đúng 14/14**, **0/80** tự sửa nhầm.
Danh mục này cho thấy đúng vấn đề cần giải: Nexa đã gộp size XL/2XL thành "Áo thun đồng phục" nhưng để 3XL → 6XL thành 8 sản phẩm riêng.

Giới hạn: bộ đo còn nhỏ (28 truy vấn có đáp án: 7 tổng hợp + 7 gọi tên khác chữ + 14 danh mục thật). Cần đo lại khi có nhật ký sửa thật của kế toán (bảng `edit_event`) — công cụ đo đã sẵn.

## 6. So sánh Nexa-1.8 có / không có embedding `bge-m3` trên Nexa (17/11/2026)

Endpoint: `POST https://ai.nexerp.vn/v1/embeddings`, key chung, model `bge-m3`, 1024 chiều đã chuẩn hóa; 181 ms / câu, 288–376 ms / lô 32 câu (tên cũ `ai.lotdev.online` cũng chạy, 244 ms).

### 6.1 Cosine giữa các cặp tên hàng

| Cặp | Cosine | Nên gộp? |
|---|---|---|
| Nước suối ↔ nước khoáng Aquafina 500ml | 0,903 | Có |
| Áo phông ↔ áo thun đồng phục size L | 0,871 | Có |
| "HĐĐT đầu ra WinInvoice 500 hóa đơn" ↔ "Hóa đơn điện tử WinInvoice gói 500 số" | 0,856 | Có |
| "System maintenance & T-VAN fee - 1 year" ↔ "Phí duy trì hệ thống và TVAN - 1 năm" | 0,795 | Có |
| Gia hạn CKS IntrustCA tổ chức 2 năm ↔ Chứng thư số IntrustCA 2 năm | 0,749 | Có (bán ra ↔ mua vào) |
| **IntrustCA cá nhân 2 năm ↔ tổ chức 2 năm** | **0,863** | **Không** — khác gói |
| **Chữ ký số 20.000 lượt ↔ không giới hạn lượt** | **0,778** | **Không** — khác hạn mức |
| Áo thun ↔ bia Heineken | 0,411 | Không |

→ Cosine **không tách được** "cùng nghĩa" với "khác gói": vector chỉ dùng để **tìm** ứng viên / bằng chứng, không bao giờ tự gộp.
Cặp theo vector luôn qua chặn thuộc tính định giá (`PricingAttrs`: thời hạn, đối tượng, hạn mức, hãng) rồi Agent 3 mới quyết.

**Ngưỡng `DenseGate`** (cosine tối thiểu để vector tự mở bằng chứng): câu cùng loại nhưng khác chữ đạt 0,609–0,840; mặt hàng lạ cao nhất 0,555
("Dịch vụ tư vấn thuế" ↔ "Phí giao hàng nội thành") → chọn **0,60**.

### 6.2 Bộ đo bộ nhớ (không gọi LLM)

| Nhóm | Không vector | Có `bge-m3` (Nexa) |
|---|---|---|
| **Gọi tên khác chữ** (cước vận chuyển ≈ phí giao hàng, tiền điện ≈ EVN, nước khoáng ≈ nước suối, sim ≈ cước viễn thông, laptop ≈ máy tính xách tay, Anh ↔ Việt, HĐĐT ↔ hóa đơn điện tử; 3 mẫu lạ) | top 1 / top 5: **43% / 43%**, 0,7 dòng, 0 dòng nhiễu | top 1 / top 5: **100% / 100%**, 1,9 dòng, 0 dòng nhiễu |
| Kịch bản tổng hợp (12) | 71% / 100%, 2,3 dòng, nhiễu 0,6; hiệu chỉnh 3/3, sửa nhầm 0/9 | 71% / 100%, 2,6 dòng, nhiễu 1,0; hiệu chỉnh 3/3, sửa nhầm 0/9 |
| Danh mục thật 0312303803 (14 + 80 âm tính) | 100% / 100%; hiệu chỉnh 14/14, sửa nhầm 0/80 | như cột trái |

→ Vector chỉ tạo khác biệt khi tên gọi khác chữ hẳn; khi tên chung chữ (đa số hàng cùng loại tiếng Việt), đồ thị + từ khóa đã đủ.

### 6.3 Chạy thật với Nexa-1.8 (300 HĐ đầu ra, cùng dữ liệu, 2 MST test)

Kịch bản: tạo danh mục → kế toán gộp gói "1 năm" + "2 năm" thành "Phí duy trì T-VAN (gộp)" → có 1 HĐ mới (gói 5 năm, dòng tiếng Anh, bia) → "Cập nhật hóa đơn mới" → tra mã.

| Chỉ số | Chỉ Nexa-1.8 | Nexa-1.8 + `bge-m3` |
|---|---|---|
| Tạo danh mục | 33,4 s | 36,5–40,5 s (2 lần chạy) |
| Lượt gọi AI | 6 | 7 |
| Token (vào + ra) | 29.386 + 11.190 | 37.101 + 12.070 |
| Embedding | — | 27 mặt hàng, 3 cặp bán ra ↔ mua vào theo vector |
| Kết quả | 26 sản phẩm / 17 nhóm; gộp theo tên 15; 6 cụm → Agent 3 gộp thêm 1 | 26 sản phẩm / 17 nhóm; gộp theo tên 15; 5 cụm → Agent 3 gộp thêm 1 |
| Cập nhật hóa đơn mới (4 mặt hàng) | 3,0 s · **75% tự xử lý** (2 mã cũ + 1 thói quen) · 1 lượt AI | như cột trái |
| Tra mã "… hóa đơn điện tử - 7 năm" | `habit` → Phí duy trì T-VAN (gộp) | như cột trái |

Chênh lệch token chủ yếu do Nexa dựng khung 18 nhóm thay vì 17 (dao động của LLM → thêm 1 lượt gọi) và 3 cặp vector đưa vào cụm cho Agent 3; danh mục cuối như nhau.
Chi phí vector rất nhỏ (27 câu ≈ 1 lô, < 0,5 s); phần lớn thời gian vẫn là LLM.

**Kết luận:** bật `bge-m3` (đã là mặc định) — rẻ, nhanh, giúp nhận ra thói quen khi khách ghi tên khác chữ; tắt được bằng `Ai:EmbeddingModel = ""` mà không ảnh hưởng luồng chính.

### 6.4 Lỗi phát hiện khi so sánh và đã sửa

Lần chạy đầu, gói "… hóa đơn điện tử - 5 năm" phải nhờ AI (tự xử lý chỉ 50%), tra mã "- 7 năm" ra `unknown`. Nguyên nhân (không liên quan vector):
1. Tên chuẩn Nexa đặt "… HĐĐT - 1 năm", còn dòng hóa đơn ghi "… hóa đơn điện tử - 7 năm" → không cùng họ tên.
   **Sửa:** sản phẩm gộp tay có thêm họ tên theo tên gốc trên hóa đơn (`MemoryUnit.AltFamilies`: chung của các tên gốc + riêng từng tên gốc, kể cả thành phần ghi tiếng Anh).
2. Từ "hóa đơn" trong tên bị coi là chữ đệm của số (vốn dành cho "500 hóa đơn") → họ tên bị cắt ở "… truyền nhận hóa".
   **Sửa:** chữ đơn vị chỉ là đệm khi đứng sau số (`VariantClass(t, prev, prev2)`); thêm "year(s) / month(s) / day(s)"; "1k" = số (gói "WIN-1K").
3. Thành phần do AI gắn sau mang luôn tên sản phẩm gộp ("Phí duy trì T-VAN (gộp)") → làm họ tên ngắn lại và sinh trục "khác tự do".
   **Sửa:** bỏ các tên này khi suy họ tên / trục khác biệt (khi còn ≥ 2 tên riêng).

Sau sửa: cập nhật 75% tự xử lý (gói 5 năm theo thói quen, vào mục chờ duyệt có căn cứ), tra mã "- 7 năm" / "- 10 năm" → `habit`.
Bộ đo danh mục thật nhận thêm 2 họ biến thể (WIN, phí duy trì) → 14/14, vẫn 0/80 tự sửa nhầm.

Thay đổi khác: mặc định `Ai:BaseUrl` = `https://ai.nexerp.vn/v1`, `Ai:EmbeddingModel` = `bge-m3`, `Ai:EmbeddingBatchSize` = 32; `DenseGate` = 0,60;
đơn vị "chọn nhóm" thêm tên nhóm vào câu nguồn; `GET /memory` trả `altFamilies`; bộ đo thêm nhóm "gọi tên khác chữ", tham số `--key-file`, liệt kê ca bỏ sót.

## 7. Việc tiếp theo

1. Thu nhật ký sửa thật trên UAT 1–2 tuần → chạy lại bộ đo bằng dữ liệu thật; theo dõi tỉ lệ tự xử lý (`MappingRuns.AutoRate`) và tỉ lệ "Không đúng — tách ra" ở trang chờ duyệt.
2. Cân nhắc `Temperature = 0` cho Nexa để giảm dao động khung nhóm giữa các lần tạo.
