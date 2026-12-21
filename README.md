# WinTech AI Catalog

**Tạo danh mục sản phẩm và đối tác từ hóa đơn mua vào, bán ra.** Hệ thống kết hợp quy tắc nghiệp vụ, mô hình ngôn ngữ và lịch sử chỉnh sửa của kế toán để đối chiếu các dòng hóa đơn với mã sản phẩm của từng doanh nghiệp.

[Chạy thử](#chạy-thử) · [API](#api) · [Cấu hình](#cấu-hình) · [Tài liệu kỹ thuật](#tài-liệu-kỹ-thuật)

## Từ dòng hóa đơn đến mã sản phẩm

Ví dụ, nhà cung cấp ghi **“Giấy in A4 80gsm”** trên hóa đơn mua vào, còn cửa hàng ghi **“Giấy photocopy A4 80 g/m²”** khi bán ra. Hệ thống có thể đưa hai tên này vào cùng nhóm để kiểm tra. Với **“Giấy A4 70gsm”**, định lượng khác nhau là lý do để cân nhắc giữ mã riêng.

1. **Thu thập và chuẩn hóa.** Hệ thống lấy hóa đơn bán ra từ WinInvoice và hóa đơn mua vào từ HĐĐV, chuẩn hóa tên hàng, đơn vị tính và mã số thuế (MST) của đối tác.
2. **Phân loại và tìm hàng trùng.** Hệ thống gom các tên trùng khớp theo quy tắc. Khi bật AI, mô hình ngôn ngữ Nexa phân loại mặt hàng và đánh giá các nhóm nghi trùng. BGE-M3 giúp tìm những tên gần nghĩa dù cách viết khác nhau.
3. **Duyệt và cập nhật.** Kế toán có thể gộp, tách, đổi tên hoặc chuyển nhóm sản phẩm. ZeroMem tra cứu các lần chỉnh sửa trước của cùng doanh nghiệp để gợi ý cách xử lý những dòng hàng mới.

Kết quả gồm cây **Nhóm → Loại → Sản phẩm** và danh mục **khách hàng, nhà cung cấp**. Khi dùng PostgreSQL, phân hệ **Master Data** còn chuẩn hóa từng dòng hóa đơn, tổng hợp số liệu theo tháng hoặc quý và hỗ trợ duyệt nhãn nghiệp vụ.

## Chạy thử

Cần **.NET 8 SDK**. Chạy các lệnh dưới đây từ thư mục gốc của repo.

### Thử ZeroMem với dữ liệu mẫu

Lệnh này đánh giá khả năng tìm lại các quyết định chỉnh sửa trên dữ liệu giả lập. Bạn có thể chạy ngay mà không cần tài khoản hóa đơn, khóa AI hay PostgreSQL.

```powershell
dotnet run --project ai-danh-muc/src/Catalog.MemoryEval
```

Kết quả trên terminal so sánh các phương pháp truy xuất, gồm số lần tìm đúng ở vị trí đầu tiên và trong 5 kết quả đầu.

### Khởi động API trên máy cá nhân

```powershell
dotnet run --project ai-danh-muc/src/Catalog.Api --no-launch-profile -- --urls=http://localhost:5080 --Storage:Provider=Json --Ai:Mode=Heuristic --Ai:EmbeddingModel=
```

Mở [Swagger UI](http://localhost:5080/swagger) để xem các thao tác hoặc kiểm tra cấu hình trong cửa sổ PowerShell thứ hai.

```powershell
$health = Invoke-RestMethod http://localhost:5080/health
$health.status            # ok
$health.storage.provider  # json
$health.ai.mode           # Heuristic
```

Lệnh trên dùng quy tắc để phân loại, tắt embedding và lưu danh mục trong `ai-danh-muc/src/Catalog.Api/App_Data/catalogs/`. Để tạo danh mục từ hóa đơn thực, bạn cần quyền truy cập nguồn hóa đơn hoặc dữ liệu đã lưu trong PostgreSQL.

Trên Windows, có thể chạy thêm ứng dụng WinForms để thao tác với API đang mở.

```powershell
dotnet run --project ai-danh-muc/src/Catalog.MockApp
```

## API

Với doanh nghiệp mới, gửi yêu cầu tạo danh mục rồi dùng `jobId` trong phản hồi `202 Accepted` để theo dõi tiến độ. Khi tác vụ hoàn tất, dùng MST của doanh nghiệp để đọc danh mục hoặc tra mã hàng.

| Phương thức | Đường dẫn | Chức năng |
| --- | --- | --- |
| `POST` | `/api/catalog/jobs` | Tạo danh mục (`full`) hoặc cập nhật từ hóa đơn mới (`incremental`) |
| `GET` | `/api/catalog/jobs/{id}` | Xem trạng thái, tiến độ và nhật ký của tác vụ |
| `GET` | `/api/catalog/{mst}/products` | Đọc danh mục sản phẩm |
| `GET` | `/api/catalog/{mst}/partners` | Tra cứu khách hàng và nhà cung cấp |
| `POST` | `/api/catalog/{mst}/map` | Tra mã hàng và đánh dấu dòng cần duyệt mà không sửa danh mục |
| `POST` | `/api/masterdata/{mst}/build` | Tổng hợp dữ liệu từ hóa đơn đã lưu trong PostgreSQL |

**Ví dụ tra mã hàng** cho doanh nghiệp đã có danh mục. Thay `{mst}` trong `POST /api/catalog/{mst}/map` bằng MST thực tế và gửi nội dung sau qua Swagger.

```json
{
  "lines": [
    { "name": "Giấy photocopy A4 80 g/m²", "unit": "Ram" },
    { "name": "Giấy A4 70gsm", "unit": "Ram" }
  ]
}
```

Mỗi dòng trả về loại kết quả (`match`), mã sản phẩm nếu tìm thấy (`productCode`) và cờ `needsReview`. Cờ này bật khi hệ thống dựa vào lịch sử chỉnh sửa (`habit`) hoặc chưa xác định được sản phẩm (`unknown`).

## Cấu hình

API đọc [cấu hình chung](ai-danh-muc/src/Catalog.Api/appsettings.json) và [cấu hình Development](ai-danh-muc/src/Catalog.Api/appsettings.Development.json). Để dùng cấu hình Development, dừng API chạy thử rồi chạy `dotnet run --project ai-danh-muc/src/Catalog.Api` từ thư mục gốc. Các đường dẫn trong bảng đều tính từ `ai-danh-muc/`.

| Tính năng | Cấu hình cần dùng |
| --- | --- |
| Phân loại bằng Nexa | `Ai__Mode=Llm` và `Ai__ApiKey`, hoặc đặt khóa trong `AI_agent/key.txt` khi chạy Development |
| Tìm tên hàng gần nghĩa | `Ai__EmbeddingModel=bge-m3` và `Ai__EmbeddingBaseUrl` trỏ đến dịch vụ embedding. Xem [cấu hình Docker](ai-danh-muc/deploy/embedding/docker-compose.yml) và [script tải mô hình](ai-danh-muc/deploy/embedding/download-model.ps1) |
| PostgreSQL và Master Data | `Storage__Provider=Postgres` và `Storage__ConnectionString`, hoặc `AI_agent/pg_uat.txt` khi chạy Development |
| Hóa đơn mua vào | `AI_agent/hddv_internal_key.txt` và khóa dự phòng `AI_agent/hddv_partner_key.txt` nếu cần |
| Tra cứu doanh nghiệp theo MST | `AI_agent/taxinfo_api_key.txt` và `AI_agent/taxinfo_api_secret.txt` |

> **Lưu ý khi dùng PostgreSQL**
>
> Cấu hình Development chọn PostgreSQL. API chạy migration cho schema `aicat` khi khởi động và có thể chuyển sang JSON nếu thiếu chuỗi kết nối hoặc gặp lỗi. Kiểm tra `storage.provider` và `storage.status` tại `/health` trước khi nhập dữ liệu.

Giữ khóa truy cập, tệp tài khoản `accounts_*.txt`, dữ liệu hóa đơn trong `App_Data/` và mô hình tải về ngoài Git. Khi đặt `Security__ApiKey`, gửi khóa qua header `X-Api-Key` cho các yêu cầu tới `/api/*`.

## Tài liệu kỹ thuật

- [Hướng dẫn tích hợp](ai-danh-muc/README.md) và [đặc tả hóa đơn bán ra](ai-danh-muc/docs/01_dac-ta-du-lieu-dau-ra-winInvoice.md) mô tả kết nối WinInvoice, HĐĐV và dữ liệu đầu vào.
- [Luồng tạo danh mục](ai-danh-muc/src/Catalog.Api/CatalogPipeline.cs) và [bộ prompt](ai-danh-muc/src/Catalog.Agents/Prompts/) cho thấy cách kết hợp quy tắc với mô hình ngôn ngữ.
- [ZeroMem](ai-danh-muc/docs/03_bo-nho-zero-mem.md) mô tả cách truy xuất lịch sử chỉnh sửa và đánh giá kết quả.
- [Cơ sở dữ liệu](ai-danh-muc/docs/04_co-so-du-lieu.md) và [Master Data](ai-danh-muc/docs/05_master-data.md) mô tả cách lưu trữ, tổng hợp và duyệt dữ liệu theo kỳ.
- [Báo cáo Master Data](ai-danh-muc/docs/Bao_cao_Master_Data_19-11-2026.docx) ghi nhận tiến độ ngày 19/11/2026. [Mã tạo báo cáo](ai-danh-muc/docs/report/make_report.js) nằm trong thư mục tài liệu.
