# Wintech AI Catalog

Tạo **danh mục sản phẩm** (cây Nhóm › Loại › Sản phẩm) và **danh mục đối tác** (khách hàng / nhà cung cấp theo MST) từ hóa đơn:
đầu ra lấy từ WinInvoice (`get_signed_inv`), đầu vào lấy từ **HĐĐV** (`hddv.wininvoice.vn`, source Vitax),
tra cứu doanh nghiệp qua **tracuu_mst_v26** (`taxinfo-new.wintvan.vn`).

```
src/
  Catalog.Core         Model chung, tiền xử lý bằng code (lọc, chuẩn hóa tên, gom trùng, đối tác, sinh mã, kiểm tra),
                       ICatalogAi + HeuristicCatalogAi (phân loại bằng luật, không cần key)
  Catalog.Connectors   WinInvoiceClient (đầu ra, cửa sổ 15 ngày, bỏ dữ liệu cá nhân) · HddvClient (CHỈ đầu vào) ·
                       TaxInfoClient (tra cứu doanh nghiệp, nút "Làm mới")
  Catalog.Agents       Client chuẩn OpenAI, vòng lặp tool, 5 agent LLM
    Prompts/*.md       System prompt từng agent  ← sửa là có hiệu lực, không cần build lại
    Prompts/tools/*.json  Tool definition (JSON Schema, chuẩn OpenAI function calling)
  Catalog.Api          REST API + job chạy nền + lưu JSON theo MST (App_Data/catalogs)
  Catalog.MockApp      App Windows giả lập menu trên quanly.wininvoice.vn (gọi API qua HTTP)
docs/                  Đặc tả dữ liệu WinInvoice + kết quả test thật
```

## Chạy thử

```powershell
# 1. API (http://localhost:5080, Swagger ở /swagger)
dotnet run --project src\Catalog.Api

# 2. App Windows (cửa sổ khác)
dotnet run --project src\Catalog.MockApp
```

Trong app: **Kết nối & tài khoản** → *Nạp từ file tài khoản…* (file dạng `accounts_*.txt`) → **Lưu** →
**Danh mục sản phẩm** → **⚡ Tạo danh mục tự động**. Client Secret và mật khẩu thuế chỉ giữ trong bộ nhớ, không ghi xuống đĩa.

## LLM: Nexa (máy chủ AI nội bộ)

Mặc định dùng **Nexa** (`https://ai.nexerp.vn/v1` — tên cũ `ai.lotdev.online` vẫn chạy, model `Nexa-1.8` = Qwen3.8-27B-FP8 trên vLLM, context 262.144 token, có tool calling).
Chuẩn OpenAI, nên đổi sang nhà cung cấp khác chỉ cần sửa `BaseUrl` / `Model` / key.

- **Key khi dev:** `appsettings.Development.json` có `Ai:ApiKeyFile = ../../AI_agent/key.txt`, API đọc key từ file đó. Key không nằm trong appsettings; `key.txt` đã được gitignore.
- **Key khi production:** đặt biến môi trường `Ai__ApiKey` (bỏ `ApiKeyFile`).
- `GET /health` cho biết `hasKey` và `keySource` (`file` / `config/env` / `file-missing`).
- `ExtraBodyJson = {"chat_template_kwargs": {"enable_thinking": false}}`: tắt suy luận cho nhanh. Nếu bỏ đi, máy chủ tự bật suy luận (chậm hơn).
- Máy chủ chỉ nhận **1 system message ở đầu**; pipeline đã tuân thủ.
- Không có key hoặc muốn test không tốn AI: chọn *Chế độ AI = Heuristic* trong app (hoặc `aiMode: "Heuristic"` trong request). Chế độ này phân loại bằng luật, kết quả thô.

**Đo thực tế** (300 HĐ đầu ra thật, 16/11/2026): 6 lần gọi, ≈ 29,6k token vào + 12k token ra, 38 giây.
44 nhóm hàng → 34 sản phẩm, 13 nhóm, 0 cần duyệt. Agent 5 (đối tác) tốn token nhiều nhất.

Thư mục `AI_agent/` có Postman collection của Nexa: phần 1 gọi thẳng máy chủ AI (pipeline dùng phần này); phần 2 là trợ lý chat của NexERP (SSE, có công cụ ERP riêng), không dùng cho pipeline.

| Khóa | Ý nghĩa |
|---|---|
| `MaxOutputTokens` | Giới hạn output mỗi lần gọi. Output bị cắt thì Agent 2 tự chia đôi batch |
| `MaxTokensField` | `max_tokens` (đa số) hoặc `max_completion_tokens` (một số model OpenAI mới) |
| `ToolChoice` | `auto` hoặc `required` (nếu nhà cung cấp hỗ trợ) |
| `ClassifyBatchSize` | Số mặt hàng / lần gọi Agent 2 (mặc định 120) |
| `PartnerRanksForAi` | Đối tác hạng nào gửi cho Agent 5 (mặc định `A,B`; hạng C và cá nhân phân loại bằng luật) |
| `ExtraBodyJson` | Tham số riêng của nhà cung cấp, VD `{"enable_thinking": false}` |

Có thể ép chế độ cho riêng 1 job bằng `aiMode` trong request (app: *Chế độ AI*).

## Đầu vào — HĐĐV (`https://hddv.wininvoice.vn/api/partner/Invoices`)

HĐĐV chỉ dùng để lấy hóa đơn mua vào. Tài liệu: `Vitax_API_TaiLieuTichHop_HoaDonDauVao_v1.3.docx`.

| Key | Dùng cho | Lấy ở đâu | Đặt khi dev (file, gitignore) |
|---|---|---|---|
| `Hddv:InternalKey` (header `X-Internal-Key`) | `get-list-invoice` + `invoice-detail` (**không đếm lượt, không giới hạn 5 lượt/MST/ngày**); `login_tct_client` | `InternalSecret` trong `appsettings.json` của Vitax | `AI_agent/hddv_internal_key.txt` |
| `Hddv:PartnerKey` (Bearer) — *tùy chọn* | Chỉ là dự phòng cho `invoice-detail` khi server HĐĐV còn bản cũ (chưa nhận X-Internal-Key) | Bảng `CompanyCodeAPI` (Vitax) | `AI_agent/hddv_partner_key.txt` |

> `invoice-detail` nhận `X-Internal-Key` từ bản Vitax sửa ngày 16/11/2026 (`Controllers/InvoicesController.cs`, hàm `invoiceDetail`).
> Server chưa deploy bản này thì connector tự chuyển sang Partner Key nếu có; không có thì bỏ qua dòng hàng đầu vào và báo cảnh báo.

- Danh sách: lùi từng đoạn **10 ngày** (giới hạn của HĐĐV), kết thúc hôm qua, đến khi đủ 200 HĐ hoặc hết 3 tháng.
  Không có InternalKey (dùng Partner Key) thì tối đa 5 đoạn = 50 ngày, vì giới hạn 5 lượt/MST/ngày.
- Chi tiết (dòng hàng): server HĐĐV giãn ~2 giây/HĐ/MST để TCT không chặn, nên **không lấy hết**:
  - `DetailPerSupplier` = 3: mỗi nhà cung cấp lấy trước tối đa 3 HĐ mới nhất (hàng cùng NCC thường lặp lại); NCC giá trị lớn trước.
  - `DetailBudget` = 120: tổng số HĐ có dòng hàng mỗi job, **tính cả HĐ đã có trong cache**.
  - `DetailMinNewPerRun` = 20: mỗi lần chạy vẫn lấy thêm ít nhất 20 HĐ chưa có, để độ phủ tăng dần.
  - `DetailCacheDir` = `App_Data/hddv_cache`: HĐ đã phát hành không đổi, lấy một lần dùng mãi.
  - Đo trên HĐĐV giả lập (200 HĐ, 21 NCC): lần 1 gọi 120 lần (≈ 4–5 phút thật), lần 2 và 3 mỗi lần gọi 20 (≈ 45 giây). Mọi NCC đều có dòng hàng.
  - 200 HĐ vẫn dùng đủ cho danh mục nhà cung cấp (chỉ cần danh sách).
- Không có Partner Key: vẫn lấy được danh sách → vẫn dựng được **danh mục nhà cung cấp**, nhưng không có dòng hàng đầu vào.
- Status "Thiếu dữ liệu…" (TCT trả thiếu): dùng phần đã có, không bị trừ lượt.
- MST chưa đăng nhập hoặc hết token TCT: nếu job có `tct` thì tự gọi `login_tct_client` (cần InternalKey) rồi tra lại.

## Tra cứu doanh nghiệp — tracuu_mst_v26 (`https://taxinfo-new.wintvan.vn`)

Dùng cho nút **"Làm mới"** đối tác và để lấy tên doanh nghiệp khi request không gửi `companyName`.
Gọi `GET /api/Tracuu/tracuumst?mst=` với header `X-Api-Key` + `X-Api-Secret`. Kết quả gồm tên chính thức, địa chỉ, trạng thái, CQT quản lý và **mức rủi ro** (`high` tô đỏ, `warning` tô cam trong app). Mỗi lần tra **trừ 1 lượt** của key.

- Key / secret khi dev: `AI_agent/taxinfo_api_key.txt` + `AI_agent/taxinfo_api_secret.txt`. Production: `TaxInfo__ApiKey`, `TaxInfo__ApiSecret`.
- **Nên cấp key riêng cho AI Catalog** trên trang quản trị tracuu_mst_v26, không dùng chung key của khách.

Chưa có key thì job bỏ qua đầu vào (có cảnh báo) và nút "Làm mới" báo 503 kèm lý do.

## API

| Method | Route | Mô tả |
|---|---|---|
| POST | `/api/catalog/jobs` | Tạo danh mục (`mode: full`) hoặc **cập nhật hóa đơn mới** (`mode: incremental`) — chạy nền → `202 {jobId}`. Cùng MST đang chạy thì trả lại job cũ |
| POST | `/api/catalog/{mst}/map` | Tra mã sản phẩm cho dòng hóa đơn `{lines:[{name, code?, unit?}]}` — khớp mã cũ / tên đã biết / thói quen, không gọi AI, không ghi gì |
| GET | `/api/catalog/{mst}/reviews?status=` | Thay đổi hệ thống tự áp chờ duyệt (`pending` / `accepted` / `rejected` / `all`) + thống kê các lần cập nhật |
| POST | `/api/catalog/{mst}/reviews/decide` | `{ids, accept}` — đồng ý; không đồng ý = tách mặt hàng ra + luật để riêng |
| POST | `/api/catalog/{mst}/edits/approve` | Duyệt sản phẩm `{codes}`: khóa tên + nhóm như hiện tại |
| GET | `/api/catalog/jobs/{jobId}` | `state`, `progress` 0-100, `step`, `log`, `stats`, `warnings` |
| GET | `/api/catalog/{mst}` | Toàn bộ danh mục |
| GET | `/api/catalog/{mst}/products` | Cây sản phẩm |
| GET | `/api/catalog/{mst}/partners?role=&q=` | Đối tác (`role` = `KhachHang` / `NhaCungCap` / `CaHai`) |
| POST | `/api/catalog/{mst}/partners/{key}/refresh` | Nút "Làm mới": tra cứu MST qua tracuu_mst_v26 |
| POST | `/api/catalog/{mst}/edits/merge-products` | Gộp sản phẩm `{codes, newName?, targetCategory?}` (giữ mã nhỏ nhất) |
| POST | `/api/catalog/{mst}/edits/split-product` | Tách (để chi tiết) `{code, memberKeys?, newName?}` — memberKeys rỗng = tách hết |
| POST | `/api/catalog/{mst}/edits/move-products` | Chuyển nhóm `{codes, targetCategory}` (giữ mã) |
| POST | `/api/catalog/{mst}/edits/rename-product` · `rename-category` | Đổi tên `{code, name}` (khóa tên / ghi quy tắc nhóm) |
| POST | `/api/catalog/{mst}/edits/merge-categories` | Gộp nhóm `{sources, target}` (A vào B) hoặc `{sources, newName, parent?}` (nhóm mới) |
| POST | `/api/catalog/{mst}/edits/undo` | Hoàn tác thao tác / lần tạo gần nhất (lưu 30 bản) |
| GET | `/api/catalog/{mst}/edits` · `/preferences` | Nhật ký chỉnh sửa, quy tắc · thói quen AI đã học |
| GET | `/health` | Cấu hình đang chạy (không lộ key) |

Body tạo job:

```json
{
  "mst": "0100000000",
  "companyName": "Công ty A",
  "winInvoice": { "clientId": "...", "clientSecret": "...", "baseUrl": null },
  "tct": { "username": "...", "password": "..." },
  "includeInput": true,
  "outputLimit": 500, "inputLimit": 200, "inputMonths": 3,
  "aiMode": null
}
```

`Security:ApiKey` khác rỗng → mọi `/api/*` cần header `X-Api-Key`.

## Luồng xử lý

1. **Lấy dữ liệu (code):** WinInvoice gọi lùi từng 15 ngày đến khi đủ **500 HĐ**; HĐĐV lùi từng 10 ngày, lấy 3 tháng / tối đa **200 HĐ** (dòng hàng cho tối đa 120 HĐ, có cache).
2. **Lọc (code):** bỏ HĐ hủy và HĐ bị thay thế. HĐ điều chỉnh không tạo sản phẩm. Dòng chiết khấu và ghi chú bị bỏ. Hàng tặng nhận theo cờ của nguồn, nếu không có cờ thì đoán qua chữ trong tên và giá 0.
3. **Gom trùng (code):** chuẩn hóa tên (bỏ NCC, dấu hiệu KM, kỳ hóa đơn, mã nội bộ có `_`), gom theo tên + ĐVT. Ví dụ đo được: 300 HĐ → 353 dòng → 44 nhóm.
4. **Danh mục đối tác (code):** gom theo MST, chi nhánh về MST mẹ, MST 12 số = CCCD (cá nhân), hạng A/B/C.
5. **Agent 1 Profiler** → khung danh mục · **Agent 2 Classifier** (song song) → tên chuẩn, nhóm, loại VTHH ·
   **Agent 3 Deduper** → gộp cụm nghi trùng · **Agent 4 Reviewer** → gộp, đổi tên, di chuyển nhóm · **Agent 5 Partner** → nhóm và ngành đối tác.
6. **Lắp cây, sinh mã, kiểm tra (code)** → lưu. Thông tin đã "Làm mới" của lần trước được giữ lại.

Agent không gọi API ngoài: tool `get_item_samples` chỉ đọc dữ liệu đã gom trong bộ nhớ.

## Chỉnh sửa thủ công và bộ nhớ (human-in-the-loop, không fine-tune)

Kế toán sửa trên giao diện (gộp / tách / chuyển nhóm / đổi tên / gộp nhóm). Mỗi thao tác lưu vào bản danh mục của MST:

| Lưu gì | Dùng thế nào ở lần tạo sau |
|---|---|
| `AliasKeys` mỗi sản phẩm (tên gốc chuẩn hóa + ĐVT) | Nhận lại sản phẩm cũ → **giữ mã**; gộp lại các mặt hàng từng là 1 sản phẩm |
| `NameLocked` / `CategoryLocked` / `UserMerged` | Giữ tên, nhóm người dùng chọn, giữ gộp tay |
| `CategoryRules` (đổi tên / gộp nhóm theo đường dẫn) | Áp lại sau khi AI dựng cây |
| `KeepApart` (cặp đã tách) | Chặn gộp các cặp này, kể cả khi AI muốn gộp |
| `Dormant` / `RetiredCodes` | Sản phẩm vắng một kỳ quay lại vẫn nhận mã cũ; mã đã nghỉ không cấp lại |
| `Edits` (nhật ký có cấu trúc) | Nguồn gốc của bộ nhớ thói quen Zero-Mem (xem dưới) |

Hai lớp: lớp **cứng** (`CatalogMemory`, code) bảo đảm sản phẩm cũ đúng như người dùng đã sửa; lớp **mềm** (bộ nhớ Zero-Mem → prompt + hiệu chỉnh) giúp AI làm sẵn cho mặt hàng **mới** (VD size mới của áo đã gộp).

### Bộ nhớ thói quen Zero-Mem (`Memory:Mode = ZeroMem`)

Theo cấu trúc bài [Zero-Mem (arXiv 2607.29377)](https://arxiv.org/abs/2607.29377) — **không gọi LLM ở bất kỳ thao tác bộ nhớ nào**:

1. **Đơn vị bộ nhớ** dựng tất định từ chỉnh sửa (`MemoryUnitBuilder`): gộp, để chi tiết, đổi tên, chọn nhóm, quy tắc nhóm — kèm nguồn gốc (thời điểm, người sửa, Id thao tác).
2. **Hai cách nhìn:** đồ thị thực thể ↔ đơn vị (hãng, đầu tên, size, màu, thời hạn, đối tượng, hạn mức, nhóm, mã hàng; lan tỏa + Personalized PageRank α = 0,6) và phân cấp thời gian (ngày → phiên sửa → thao tác). Không dùng NER vì thực thể đã có cấu trúc.
3. **Điều phối:** có thực thể khớp đồ thị → ưu tiên đồ thị (λ = 0,6), không thì ưu tiên phân cấp. Tín hiệu: BM25 + vector `bge-m3` trên Nexa (ngưỡng `Memory:ZeroMem:DenseGate` = 0,60).
4. **Bổ sung bằng chứng:** cặp gộp ↔ tách cùng họ, thao tác cùng phiên. **Hiệu chỉnh trước khi đọc:** ngưỡng liên quan tuyệt đối, bỏ bằng chứng mâu thuẫn (VD gói cá nhân ≠ gói tổ chức).
5. **Mỗi batch Agent 2 / Agent 3 chỉ nhận bằng chứng liên quan** (tối đa 25 dòng) thay vì cả bản tóm tắt; Agent 1 / 4 nhận các quy tắc nhóm.
6. **Hiệu chỉnh sau khi đọc** (`MemoryCalibrator`): mặt hàng mới là biến thể (chỉ khác size / màu / số) của sản phẩm đã gộp tay → đặt đúng tên đã gộp → code gộp vào và giữ mã. Có luật "để chi tiết" khớp token phân biệt (VD size S đã tách riêng) thì không tự gộp.

Xem bằng chứng cho 1 tên hàng: `GET /api/catalog/{mst}/memory?q=Áo thun size 3XL`. Đo chất lượng: `dotnet run --project src/Catalog.MemoryEval -- --catalog <file.json> [--embed https://ai.nexerp.vn/v1 --key-file AI_agent/key.txt]` (kết quả: `docs/03_bo-nho-zero-mem.md`).

Sản phẩm gộp tay có **nhiều họ tên**: theo tên chuẩn AI đặt ("… HĐĐT - 1 năm") và theo tên gốc trên hóa đơn ("… hóa đơn điện tử - 1 năm", kể cả thành phần ghi tiếng Anh)
→ dòng mới ghi theo cách nào cũng nhận ra là biến thể. Thành phần gắn sau mang luôn tên sản phẩm gộp không được dùng để suy họ tên.

## Cập nhật hóa đơn mới (mỗi kỳ hạch toán) và duyệt thay đổi tự áp

Nút **"⟳ Cập nhật hóa đơn mới"** (`mode: incremental`) không tạo lại cả danh mục — chỉ xử lý HĐ chưa có trong danh mục (`ProcessedInvoices`):

| Bước | Cách khớp | Gọi AI? | Cần duyệt? |
|---|---|---|---|
| 1 | Khóa mặt hàng đã gặp (kể cả dòng thiếu ĐVT) → mã cũ | Không | Không |
| 2 | Sản phẩm tạm vắng quay lại → khôi phục mã, nhóm cũ | Không | Không |
| 3 | Tên đã biết (tên chuẩn / tên gốc của thành phần) → mã cũ | Không | Không |
| 4 | Biến thể của sản phẩm đã gộp tay (chỉ khác size / màu / số, VD gói "5 năm" khi đã gộp "1 năm" + "2 năm") → sản phẩm gộp | Không | **Có** |
| 5 | Còn lại → Agent 2 xếp vào khung nhóm sẵn có → sản phẩm có sẵn hoặc sản phẩm mới | Có | **Có** |

Mặt hàng mới thành **thành phần** của sản phẩm (cộng số liệu, giữ mã). Đối tác của HĐ mới được cộng dồn; đối tác mới phân loại bằng luật.
Mỗi lần ghi 1 phiên bản (hoàn tác được: "Cập nhật hóa đơn mới lúc …") và 1 dòng thống kê `MappingRuns` (tỉ lệ tự xử lý qua các kỳ).

**Trang "🧠 Chờ duyệt thay đổi"** (mock app): mỗi mục ghi rõ căn cứ, VD "GỘP … → 'Phí duy trì T-VAN (gộp)' — thao tác của ketoan1 ngày 17/11".
- **Đồng ý** (Enter) → giữ như vậy. **Không đúng — tách ra** (Delete) → mặt hàng thành sản phẩm riêng + luật để riêng → lần sau không gộp như vậy.
- Trang sản phẩm: nút **✓ Duyệt** (Ctrl + Enter) khóa tên + nhóm như hiện tại; bộ lọc "🧠 Tự áp chờ duyệt"; ô chi tiết hiện căn cứ + nút Đồng ý / Không đúng.
- Lần **Tạo danh mục** đầy đủ cũng tạo mục chờ duyệt cho mặt hàng mới được gộp theo thói quen. Mục chờ của bản trước được **giữ lại** nếu mặt hàng vẫn nằm đúng sản phẩm đó; mục không còn đúng (sản phẩm tạm vắng, đổi mã) thì bỏ.
- **HĐĐV lỗi** khi tạo danh mục (VD bên thuế bảo trì, lỗi 524) → dùng HĐ đầu vào đã lưu trong PostgreSQL, cảnh báo ghi rõ "dùng N HĐ đầu vào đã lưu (đến ngày …)".
  Không có bản lưu mà bản trước có HĐ đầu vào → job dừng, **không lưu**, để sản phẩm mua vào không bị chuyển sang "tạm vắng".

## Lưu trữ: PostgreSQL + pgvector (UAT)

`Storage:Provider = Postgres`, connection string đặt ở `Storage:ConnectionString` (biến môi trường `Storage__ConnectionString`) hoặc file `Storage:ConnectionStringFile` (dev: `AI_agent/pg_uat.txt`, đã gitignore).
API tự tạo schema `aicat` khi khởi động (chạy lại không sao); PostgreSQL lỗi thì tạm dùng JSON và `/health` báo lý do.

| Bảng | Nội dung |
|---|---|
| `invoice`, `invoice_line` | Hóa đơn đã chuẩn hóa (WinInvoice đầu ra, HĐĐV đầu vào) |
| `fetch_window` | Cửa sổ 15 ngày cố định đã lấy; cửa sổ cũ hơn `WinInvoice:CacheFreezeDays` (45) ngày đọc lại từ DB, không gọi API |
| `invoice_raw` | Chi tiết gốc HĐĐV (thay thư mục `App_Data/hddv_cache`; file cũ được nhập tự động 1 lần) |
| `catalog_version` | Mỗi lần tạo / sửa / hoàn tác = 1 phiên bản (giữ 30 bản); bản JSON cũ được nhập khi đọc lần đầu |
| `edit_event` | Nhật ký chỉnh sửa (chỉ thêm; thao tác bị hoàn tác có `undone_at`) |
| `embedding` | Cache vector theo nội dung (`halfvec`, cột `dim` ghi số chiều), dùng chung mọi MST |
| `mem_unit`, `mem_edge` | Bộ nhớ Zero-Mem của từng MST: đơn vị + vector (HNSW cosine) và đồ thị thực thể |

Ý nghĩa từng bảng / cột, khi nào ghi / đọc, truy vấn mẫu cho DBeaver, cách xóa dữ liệu 1 MST: [docs/04_co-so-du-lieu.md](docs/04_co-so-du-lieu.md).

## Master Data từ hóa đơn (nền cho các tờ khai)

Mỗi dòng hóa đơn bán ra / mua vào → 1 bản ghi chuẩn hóa (`md_line`) + chỉ tiêu chung theo tháng / quý (`md_period`), thuần code, truy ngược được tới hóa đơn.
Tầng luật tờ khai (01/GTGT…) đặt lên trên, chưa làm. Chi tiết field, quy tắc, kết quả chạy thật: [docs/05_master-data.md](docs/05_master-data.md).

| Phương thức | Đường dẫn | Việc |
|---|---|---|
| POST | `/api/masterdata/{mst}/build?from=&to=` | Dựng lại từ hóa đơn đã lưu (không gọi nguồn / AI) |
| GET | `/api/masterdata/{mst}` · `/periods?kind=thang\|quy` · `/lines?period=&direction=&taxCategory=&flag=…` | Báo cáo · chỉ tiêu theo kỳ · dòng chi tiết |
| POST | `/api/masterdata/{mst}/fetch` `{from, to, winInvoice, includeInput, tct}` | Job nền: lấy **đủ** hóa đơn của kỳ (chi tiết mọi HĐ đầu vào) rồi dựng lại |
| POST | `/api/catalog/jobs` `{mode, source: "stored", from, to}` | Tạo (`full`) / bổ sung (`incremental`) danh mục từ hóa đơn **đã lưu** của kỳ — không gọi nguồn; xong tự dựng lại master data |
| POST | `/api/masterdata/{mst}/labels/suggest?aiMode=Llm` · GET `/labels?status=pending` · POST `/labels/decide {ids, value?}` | Nhãn nghiệp vụ: AI gợi ý mục đích mua vào / nhóm ngành bán ra → kế toán duyệt / sửa; "được khấu trừ" do luật code tính |

Mock app: trang **"🏷 Duyệt nhãn thuế"**.
- Phím: Enter = đồng ý, phím 1–6 = đổi nhãn, Ctrl / Shift chọn nhiều.
- Có nút **AI gợi ý nhãn mới** và **Lấy đủ hóa đơn theo kỳ…** (Quý này / Quý trước / Tháng này / Tháng trước).

Job đêm (`Memory:NightlyAt`, mặc định 02:00) dựng lại bộ nhớ mọi MST — không tốn token LLM (chỉ gọi embedding nếu có). Chạy ngay: `POST /api/memory/nightly`.

## Embedding (vector) — dùng Nexa, không tự host

**Đã bật (17/11/2026):** `POST https://ai.nexerp.vn/v1/embeddings` (tên cũ `ai.lotdev.online` vẫn chạy), dùng chung key Bearer của Nexa, model `bge-m3`
→ vector 1024 chiều đã chuẩn hóa, ~180 ms / câu, ~300 ms / lô 32 câu. Chỉ mở `/v1/embeddings` (không có `/rerank`, `/score`, `/pooling`).

| Cấu hình | Giá trị |
|---|---|
| `Ai:BaseUrl` | `https://ai.nexerp.vn/v1` (embedding dùng chung địa chỉ + key khi để trống `Ai:EmbeddingBaseUrl` / `Ai:EmbeddingApiKey`) |
| `Ai:EmbeddingModel` | `bge-m3` (để trống = tắt vector, chạy bằng đồ thị + từ khóa) |
| `Ai:EmbeddingBatchSize` | `32` văn bản / lần gọi (theo khuyến nghị của Nexa) |
| `Memory:ZeroMem:DenseGate` | `0.60` — cosine tối thiểu để vector tự mở bằng chứng (mặt hàng lạ đo được ≤ 0,56) |

- Vector **giúp:** tìm đúng thói quen khi tên gọi khác chữ hẳn (cước vận chuyển ≈ phí giao hàng, laptop ≈ máy tính xách tay, tiếng Anh ↔ tiếng Việt): 43% → 100%.
- Vector **không được tự gộp:** gói khác nhau vẫn có cosine cao (IntrustCA cá nhân ↔ tổ chức 0,863; 20.000 lượt ↔ không giới hạn 0,778)
  → cặp theo vector luôn qua chặn thuộc tính định giá (`PricingAttrs`) rồi mới đưa Agent 3 quyết.
- Endpoint embedding lỗi → tạm ngắt `Memory:EmbeddingPauseMinutes` (30) phút, job vẫn chạy bằng đồ thị + từ khóa; `/health` báo `embeddingPausedUntil`, `lastError`.
- Kết quả so sánh Nexa có / không có `bge-m3`: `docs/03_bo-nho-zero-mem.md` mục 6.
- Không tự host BGE-M3 nữa; `deploy/embedding/` (docker-compose TEI) chỉ để thử nghiệm local, có thể bỏ.

## Còn thiếu / bước tiếp

- Đo chất lượng trên vài khách mẫu, nhất là khách bán hàng hóa. Kết quả AI dao động giữa các lần chạy (VD gộp hay tách "WIN-3K" với "3.000 hóa đơn") → chốt quy tắc trong prompt, cân nhắc `Temperature = 0`.
- HĐĐV: lấy chi tiết đang tuần tự (~2 giây/HĐ). Nếu cần nhanh hơn, bổ sung endpoint lấy dòng hàng theo khoảng ngày.
- WinInvoice: thêm cờ `itemPromo` / `isDscnItem` / `isNoteItem` / `adjustType`, tham số `limit` (xem `docs/`).
- Job queue có thể chuyển sang Hangfire; production đưa connection string PostgreSQL vào secret của máy chủ.
- Chạy tăng dần (HĐ mới hằng ngày) dựa trên bảng alias.
- Job đêm bước sau: đo tỉ lệ phải sửa sau mỗi lần tạo, tạo sẵn bản nháp chờ duyệt (cần lưu thông tin kết nối có mã hóa), học mẫu chung giữa các khách cùng ngành.
