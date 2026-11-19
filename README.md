# Wintech AI Catalog

AI tạo **danh mục sản phẩm / đối tác** và **Master Data thuế** từ hóa đơn (đầu ra WinInvoice, đầu vào HĐĐV).
.NET 8 · LLM Nexa (`ai.nexerp.vn`) + embedding bge-m3 · PostgreSQL (schema `aicat`).

- Mã nguồn, cách chạy, API: [ai-danh-muc/README.md](ai-danh-muc/README.md)
- Tài liệu: [ai-danh-muc/docs/](ai-danh-muc/docs/) — đặc tả dữ liệu, bộ nhớ thói quen (Zero-Mem), cơ sở dữ liệu, Master Data
- Báo cáo tiến độ: `ai-danh-muc/docs/Bao_cao_Master_Data_*.docx` (tạo bằng `docs/report/make_report.js`)

## Không có trong repo (tự tạo trên máy, đã chặn bằng `.gitignore`)

| File | Dùng cho |
|---|---|
| `ai-danh-muc/AI_agent/key.txt` | API key Nexa |
| `ai-danh-muc/AI_agent/pg_uat.txt` | Chuỗi kết nối PostgreSQL UAT |
| `ai-danh-muc/AI_agent/hddv_internal_key.txt`, `hddv_partner_key.txt` | Khóa HĐĐV |
| `ai-danh-muc/AI_agent/taxinfo_api_key.txt`, `taxinfo_api_secret.txt` | Tra cứu MST |
| `accounts_*.txt` | Tài khoản test WinInvoice / thuế |
| `ai-danh-muc/deploy/embedding/models/` | Model bge-m3 (~2,2 GB) — tải bằng `deploy/embedding/download-model.ps1` |
| `**/App_Data/` | Dữ liệu chạy thật (hóa đơn, cache HĐĐV) |

`appsettings.Development.json` trỏ tới các file trên; `appsettings.json` để trống mọi key.
