# Master Data từ hóa đơn — v2

Cập nhật 19/11/2026 (v2: nhãn nghiệp vụ AI có duyệt — mục 11; lấy đủ hóa đơn theo kỳ — mục 12). Mã nguồn:
- `src/Catalog.Core/MasterData.cs`: bộ dựng, thuần code;
- `src/Catalog.Core/MasterDataLabels.cs`: nhãn + luật khấu trừ; `src/Catalog.Agents/LlmTaxLabeler.cs` + `Prompts/agent6_tax_labeler.md`: AI gắn nhãn;
- `src/Catalog.Storage/PgMasterData.cs` và `Schema/002_master_data.sql`;
- `src/Catalog.Api/MasterDataService.cs`; test ở `mdtest`.

## 1. Master data là gì, làm tới đâu

Mỗi **dòng hóa đơn** (bán ra và mua vào) được chuẩn hóa thành 1 bản ghi có đủ thuộc tính để lọc và cộng. Mọi chỉ tiêu tờ khai lấy từ hóa đơn đều là tổng của các bản ghi này theo một điều kiện lọc.

```
Hóa đơn gốc (WinInvoice đầu ra, HĐĐV đầu vào)
   └─► md_line   : 1 dòng HĐ = 1 bản ghi chuẩn hóa (kỳ, trạng thái, thuế suất, tiền, thuế, đối tác, sản phẩm, thanh toán, cờ)
         └─► md_period : chỉ tiêu chung theo tháng / quý (chưa gắn tờ khai nào)
               └─► [tầng luật tờ khai: 01/GTGT, 04/GTGT… — CHƯA LÀM, cần chuyên gia thuế duyệt]
```

| Phần | Trạng thái v1 |
|---|---|
| Giữ đủ field thuế / thanh toán của hóa đơn (trước đây bị bỏ khi chuẩn hóa) | ✅ Xong |
| Bảng `md_line`: chuẩn hóa từng dòng + field tính toán + cờ chất lượng | ✅ Xong |
| Bảng `md_period`: chỉ tiêu chung theo tháng / quý + độ phủ dữ liệu | ✅ Xong |
| API dựng / xem / lọc, truy ngược tới hóa đơn | ✅ Xong |
| Chạy thật MST 0312303803 (1.044 HĐ → 1.344 dòng) | ✅ Xong (mục 8) |
| **v2** — Nhãn nghiệp vụ: AI gợi ý mục đích mua vào / nhóm ngành bán ra, kế toán duyệt; "được khấu trừ" do luật code tính | ✅ Xong (mục 11) |
| **v2** — Lấy **đủ** hóa đơn theo kỳ (không giới hạn số HĐ, chi tiết mọi HĐ đầu vào) + độ phủ theo đoạn ngày đã lấy | ✅ Xong (mục 12) |
| Nhãn địa bàn (vãng lai), trạng thái MST của NCC tại ngày HĐ | ⏳ Bước tiếp |
| Tầng luật tờ khai 01/GTGT, đối chiếu với tờ khai đã nộp (XML) | ⏳ Bước tiếp |

Nguyên tắc: **code tính số, AI chỉ gắn nhãn.** Master data không dùng AI. Mọi số đều có nguồn (`vat_source`) và truy ngược được tới hóa đơn (`inv_key`, `line_no`).

## 2. Field gốc lấy từ hóa đơn

| Field (model / DB) | WinInvoice (đầu ra) | HĐĐV (đầu vào, chi tiết TCT) | Ghi chú |
|---|---|---|---|
| Thuế suất dòng → `tax_category` | `itemVatRate` (0/5/8/10, -1 KCT, -2 KKKNT) | `ltsuat` (chữ: "8%", "KCT", "KKKNT"), dự phòng `tsuat` | **Sửa lỗi:** HĐĐV trước dùng `tsuat` → KCT bị đọc thành 0% |
| Tiền thuế dòng → `vat_vnd` | `itemVatAmnt` | `tthue` | Không có thì tính = tiền × thuế suất (cờ `thue_tinh`) |
| Chiết khấu dòng / HĐ | `itemDscnAmnt` / `invDscnAmnt` | `stckhau` / `ttcktmai` | |
| Tổng thuế HĐ | `invVatAmount` | `tgtthue` | Dùng để đối chiếu với tổng các dòng |
| Hình thức thanh toán | `invPayment` | `thtttoan` (chữ tự do: "TM/CK", "Chuyển khoản"…) | Chuẩn hóa thành `payment_kind` |
| Tiền tệ, tỷ giá | `invCurrency`, `invExchangeRate` | `dvtte`, `tgia` | Mọi số tiền đã quy đổi VND |
| Mã của CQT | `govCode` | `mhdon` | |
| Ngày ký | — | `nky` | |
| Loại HĐ có mã / không mã / máy tính tiền | có `govCode` → có mã | `ttxly`: 5 có mã, 6 không mã, 8 MTT | |
| HĐ gốc bị điều chỉnh / thay thế | `invCodeOld`, `invSignOld`, `invNameOld`, `invDateOld` | `khmshdgoc`, `khhdgoc`, `shdgoc`, `tdlhdgoc` | **Sửa lỗi:** trước chỉ giữ cho HĐ thay thế |
| Điều chỉnh tăng / giảm | `option` 2 / 3 | `tchat = 3` + **dấu tiền** (âm = giảm) | **Sửa lỗi:** HĐĐV trước luôn coi là giảm |

Lưu trong `aicat.invoice` (cột mới: `vat_vnd`, `discount_vnd`, `payment_method`, `currency`, `exchange_rate`, `tax_authority_code`, `signed_date`, `issue_kind`, `related_key`, `related_date`) và `aicat.invoice_line` (`tax_category`, `vat_vnd`, `discount_vnd`).

**Dữ liệu cũ:**
- HĐ đầu vào được đọc lại từ chi tiết gốc đã lưu (`invoice_raw`), không cần gọi TCT.
- Các cửa sổ ngày WinInvoice lưu trước bản này bị coi là "chưa đủ field" (`fetch_window.fmt = 1`), nên lần lấy hóa đơn kế tiếp sẽ lấy lại 1 lần.

## 3. Danh sách field của `md_line`

| Nhóm | Cột | Ý nghĩa / cách có |
|---|---|---|
| Định danh | `mst`, `direction` (Out / In), `inv_key`, `line_no`, `source` | `line_no = 0` là dòng tổng của HĐ chưa có chi tiết |
| Kỳ | `inv_date`, `period_month` (2026-11), `period_quarter` (2026-Q4) | Theo ngày lập HĐ. HĐ điều chỉnh / thay thế thuộc kỳ của chính nó |
| Hóa đơn | `form`, `serial`, `number`, `invoice_type`, `tax_authority_code`, `issue_kind`, `signed_date` | `invoice_type` theo mẫu số: `gtgt` (1), `ban_hang` (2), `ban_tai_san_cong` (3), `ban_hang_dtqg` (4), `tem_ve_the` (5), `phieu_xuat_kho` (6) |
| Trạng thái | `inv_status`, `related_key`, `related_period` | `goc` · `thay_the` · `dieu_chinh_tang` · `dieu_chinh_giam` · `dieu_chinh_thong_tin` · `huy` · `bi_thay_the` |
| Đối tác | `partner_mst`, `partner_name`, `partner_type` | `to_chuc` · `ca_nhan` (cờ cá nhân hoặc MST 12 số) · `khong_mst` |
| Hàng hóa | `item_code`, `item_name`, `unit`, `quantity`, `unit_price_vnd` | Nguyên văn trên HĐ |
| Loại dòng | `line_kind`, `kind_from_source` | `hang_hoa` · `khuyen_mai` · `chiet_khau` · `ghi_chu` · `dieu_chinh` · `tong_hd` |
| Thuế | `tax_category`, `amount_vnd`, `vat_vnd`, `vat_source`, `reduced_vat_vnd`, `discount_vnd` | Xem mục 4 |
| Thanh toán | `payment_method`, `payment_kind`, `invoice_total_vnd` | `tien_mat` · `chuyen_khoan` · `hon_hop` (VD "TM/CK") · `can_tru` · `khac` · "" |
| Danh mục | `product_code`, `product_name`, `category_path`, `item_type` | Khớp với danh mục sản phẩm AI (kể cả sản phẩm tạm vắng). `item_type`: hang_hoa / dich_vu / nguyen_vat_lieu / cong_cu_dung_cu / tai_san_co_dinh / chi_phi… |
| Chất lượng | `has_detail`, `flags[]` | Xem mục 5 |
| **Nhãn (v2)** | `purpose` + `purpose_status`, `industry_group` + `industry_status`, `deductible` + `deductible_reason` | Mục đích mua vào / nhóm ngành bán ra lấy từ nhãn của sản phẩm (`pending` chờ duyệt / `accepted` đã duyệt); được khấu trừ do luật code tính (mục 11) |

## 4. Quy tắc tính

- **Nhóm thuế suất** (`tax_category`): `10`, `8`, `5`, `0`, `KCT` (không chịu thuế), `KKKNT` (không kê khai, tính nộp), `KHAC` (mức khác), `""` (không ghi).
  Ở chỉ tiêu theo kỳ còn có 2 nhóm: `HD_BAN_HANG` (dòng của HĐ bán hàng, không ghi thuế GTGT) và `CHUA_RO`.
- **Dấu tiền:** chiết khấu thương mại luôn **âm** (WinInvoice ghi số dương nên được đổi dấu); HĐ điều chỉnh giảm âm.
  Sau khi đổi dấu, tổng các dòng phải khớp tổng HĐ; không khớp thì gắn cờ.
- **Tiền thuế** (`vat_source`):
  - `nguon` = lấy từ HĐ;
  - `tinh` = tiền × thuế suất, làm tròn đồng;
  - `tong_hd` = lấy tổng thuế của HĐ chưa có chi tiết;
  - `khong` = nhóm không tính thuế.
- **Thuế được giảm theo NĐ** (`reduced_vat_vnd`): dòng 8% → 2% × tiền. Đây là số ước tính để làm phụ lục giảm thuế.
- **HĐ chỉ có số tổng:** suy thuế suất từ tỉ lệ thuế / tiền (khớp 10% · 8% · 5% ±0,2%). Không khớp → `KHAC` + cờ `nhieu_thue_suat_chua_tach`.
- **Hủy / thay thế:**
  - HĐ hủy không cộng, chỉ đếm.
  - Thay thế **cùng kỳ**: bỏ HĐ gốc, tính HĐ thay thế.
  - HĐ gốc bị thay thế **ở kỳ sau**: vẫn tính ở kỳ của nó.
  - HĐ thay thế cho **kỳ trước**: để riêng (`ReplaceEarlierPeriod`), không cộng vào tổng. Tầng luật tờ khai quyết định kê thế nào.
- **Điều chỉnh tăng / giảm:** cộng (có dấu) vào kỳ lập HĐ điều chỉnh, đồng thời đưa vào nhóm riêng `AdjustUp` / `AdjustDown`, kèm kỳ của HĐ gốc.
- **Thanh toán:**
  - mua vào từ **5 triệu** trở lên mà ghi "Tiền mặt" → cờ `tien_mat_vuot_nguong`;
  - ghi "TM/CK" hoặc không ghi → nhóm "chưa rõ", cần chứng từ thanh toán mới kết luận được.
  - Ngưỡng theo Luật GTGT 2024; chỉ dùng để gắn cờ, cần chuyên gia thuế xác nhận.
- **Độ phủ kỳ** (`coverage` trong `md_period`). Tính theo các **đoạn ngày đã tra đủ HĐ** (`fetch_window`: WinInvoice và, từ v2, HĐĐV), cộng khoảng giữa HĐ sớm nhất và muộn nhất:
  - `du`: phủ mọi ngày của kỳ;
  - `thieu_dau_ky`: chưa có dữ liệu ngày đầu kỳ;
  - `thieu_giua_ky`: có khoảng trống trong kỳ;
  - `chua_het_ky`: kỳ chưa kết thúc, hoặc chưa lấy tới cuối kỳ;
  - `khong_co`: không có dữ liệu chiều đó.

## 5. Cờ chất lượng (`flags`)

| Cờ | Nghĩa | Việc cần làm |
|---|---|---|
| `khong_co_chi_tiet` | HĐ đầu vào chưa lấy chi tiết dòng | Lấy chi tiết (v2: lấy đủ cho mọi HĐ của kỳ) |
| `thue_tinh` | Nguồn không ghi tiền thuế dòng → đã tính | Bình thường với HĐ máy tính tiền. Với HĐ đầu ra cũ thì hết sau lần lấy lại |
| `thieu_thue_suat` | Dòng hàng có tiền nhưng không ghi thuế suất (trừ HĐ bán hàng) | Kiểm tra HĐ |
| `nhieu_thue_suat_chua_tach` | HĐ chỉ có số tổng, có nhiều mức thuế suất | Lấy chi tiết dòng |
| `lech_thue_hd` / `lech_tien_hd` | Tổng các dòng ≠ tổng ghi trên HĐ (lệch > 1.000đ và > 0,5%) | VD vé máy bay có phí / thuế riêng: xem HĐ gốc |
| `ngoai_te` | HĐ ngoại tệ (đã quy đổi theo tỷ giá trên HĐ) | |
| `tien_mat_vuot_nguong` | Mua vào ≥ 5 triệu ghi tiền mặt | Rủi ro không được khấu trừ |
| `thay_the_ky_truoc` / `bi_thay_the_ky_sau` | Thay thế khác kỳ | Tầng luật quyết định |
| `khong_ma_san_pham` | Dòng hàng chưa khớp danh mục | Tạo lại danh mục / tra mã |

## 6. Chỉ tiêu chung theo kỳ (`md_period`, cột `data` JSON)

Mỗi kỳ (tháng / quý) có `out` (bán ra) và `in` (mua vào), cùng cấu trúc:

| Chỉ tiêu | Nội dung |
|---|---|
| `invoices`, `partners`, `amountVnd`, `vatVnd` | Số HĐ, số đối tác, tổng tiền chưa thuế và tổng thuế (đã trừ hủy / thay thế theo mục 4) |
| `byTax` | Theo nhóm thuế suất: tiền, thuế, số HĐ |
| `reducedVatVnd` | Thuế được giảm theo NĐ (ước tính) |
| `promo`, `discount` | Hàng khuyến mại, chiết khấu thương mại |
| `adjustUp`, `adjustDown` | HĐ điều chỉnh tăng / giảm |
| `replaceEarlierPeriod` | HĐ thay thế cho kỳ trước (không nằm trong tổng) |
| `cancelled` | Số HĐ hủy |
| `byItemType` | Theo loại hàng của danh mục (NVL, CCDC, TSCĐ, chi phí, dịch vụ…; `chiet_khau`, `chua_xep`) |
| `cashOverThreshold`, `paymentUnclearOverThreshold` | Mua vào ≥ 5 triệu: ghi tiền mặt / chưa rõ hình thức |
| `headerOnly` | HĐ chỉ có số tổng |
| `flags`, `coverage` | Đếm cờ chất lượng; độ phủ dữ liệu từng chiều |
| **v2** `deductible`, `nonDeductibleReasons` | Mua vào theo kết luận khấu trừ; phần không được khấu trừ theo lý do |
| **v2** `vatDeductibleEstimateVnd`, `allocationRatio` | Thuế đầu vào **ước tính** được khấu trừ = có + có điều kiện + dùng chung × tỷ lệ phân bổ (bản nháp, chưa phải [25]) |
| **v2** `byIndustry` | Bán ra theo nhóm ngành (1% / 2% / 3% / 5%) |
| **v2** `labelPending` | Phần giá trị có nhãn đang chờ duyệt hoặc chưa gắn nhãn |

## 7. Nháp ánh xạ sang 01/GTGT (CHƯA áp dụng, cần chuyên gia thuế duyệt)

| Chỉ tiêu 01/GTGT | Lấy từ master data | Tình trạng |
|---|---|---|
| [21] Không phát sinh | `out.invoices = 0` và `in.invoices = 0` | Có sẵn |
| [23] / [24] Mua vào | `in.byTax` (chọn các nhóm thuế suất nào cần luật duyệt; `HD_BAN_HANG`, `KCT` có tính không?) | Cần luật |
| [25] Được khấu trừ | `in.vatDeductibleEstimateVnd` (v2): đã trừ tiền mặt ≥ ngưỡng, không phục vụ SXKD, phục vụ hoạt động KCT; dùng chung × tỷ lệ phân bổ. Còn thiếu: NCC rủi ro; mục "cần xác nhận" (phúc lợi, dự án) | Bản nháp — cần luật duyệt |
| [26] Bán ra không chịu thuế | `out.byTax.KCT` | Có sẵn |
| [29] Bán ra 0% | `out.byTax["0"]` | Có sẵn |
| [30] / [31] Bán ra 5% | `out.byTax["5"]` | Có sẵn |
| [32] / [33] Bán ra 10% (+ 8% theo hướng dẫn giảm thuế) | `out.byTax["10"]`, `out.byTax["8"]`; phụ lục giảm thuế ← `out.reducedVatVnd` | Cách kê dòng 8% cần luật |
| [32a] Không kê khai, tính nộp | `out.byTax.KKKNT` | Có sẵn |
| [27], [28], [34], [35], [36] | Công thức từ các dòng trên | Có sẵn |
| [37] / [38] Điều chỉnh kỳ trước | `adjustUp` / `adjustDown`, `replaceEarlierPeriod` (kèm kỳ HĐ gốc) | Cần luật |
| [22], [23a] / [24a], [39a], [40b], [42] | Ngoài hóa đơn (tờ khai kỳ trước, tờ khai hải quan, quyết định của DN) | Nhập / nguồn khác |

Master data cũng phục vụ được:
- **04/GTGT** (trực tiếp): cần thêm nhãn nhóm ngành (v2);
- **TNDN**: doanh thu = `out.amountVnd`; chi phí có hóa đơn = `in.byItemType`;
- **phụ lục giảm thuế**: `reducedVatVnd`.

## 8. Kết quả chạy thật — MST 0312303803 (19/11/2026)

Dữ liệu: 841 HĐ đầu ra (26/10 → 18/11) và 203 HĐ đầu vào (26/08 → 17/11), đều có chi tiết dòng. Kết quả 1.344 dòng; **1.222 / 1.295 dòng hàng (94%) khớp sản phẩm danh mục.**

| Tháng | Bán ra (độ phủ) | Mua vào (độ phủ) |
|---|---|---|
| 08/2026 | — (không có) | 12 HĐ / 6 NCC · 90,5 tr · thuế 8,35 tr (thiếu đầu kỳ) |
| 09/2026 | — (không có) | 71 HĐ / 30 NCC · 407,5 tr · thuế 30,4 tr · KCT 43,5 tr (**đủ kỳ**) |
| 10/2026 | 216 HĐ · 203,0 tr · thuế 16,2 tr · giảm thuế 4,06 tr (**thiếu đầu kỳ**: chỉ từ 26/10) | 81 HĐ / 29 NCC · 414,2 tr · thuế 35,9 tr · HĐ bán hàng 0,94 tr (**đủ kỳ**) |
| 11/2026 | 623 HĐ · 986,0 tr · thuế 78,9 tr · giảm thuế 19,7 tr · 2 HĐ hủy (chưa hết kỳ) | 39 HĐ / 19 NCC · 304,4 tr · thuế 23,7 tr (chưa hết kỳ) |

- Toàn bộ bán ra đều ở mức 8% (đang được giảm thuế). Có 5 HĐ điều chỉnh giảm bán ra, 1 điều chỉnh tăng và 1 điều chỉnh giảm mua vào.
- **Cờ:**
  - `thue_tinh` 1.215: phần lớn là HĐ đầu ra lưu từ trước, sẽ hết sau lần lấy lại;
  - `khong_ma_san_pham` 73: dòng không có tên hàng, hoặc mặt hàng ngoài 300 HĐ đã dùng để tạo danh mục;
  - `lech_thue_hd` 7: vé máy bay;
  - `lech_tien_hd` 2.
- **Thử lấy hóa đơn mới** (server WinInvoice giả lập, MST test): 404/404 dòng dùng tiền thuế gốc, có mã CQT, không lệch tổng; dữ liệu test đã xóa.

## 9. Lỗi phát hiện và đã sửa khi làm master data

1. HĐĐV: dòng **KCT bị đọc thành 0%**, vì code dùng `tsuat` (= 0.0); nay dùng `ltsuat`. Thuế suất KCT / KKKNT thống nhất là -1 / -2 cho cả 2 nguồn, màn hình và prompt hiện chữ "KCT" / "KKKNT".
2. HĐĐV: HĐ điều chỉnh **luôn bị coi là điều chỉnh giảm**; nay xét dấu tiền (âm = giảm, dương = tăng, 0 = điều chỉnh thông tin).
3. **Mất dòng khi lưu:** HĐ ghi cùng số thứ tự cho mọi dòng (VD HĐ máy tính tiền ghi `stt = 1`) bị lưu thiếu, vì khóa trùng nên `ON CONFLICT` bỏ qua. Có 6 HĐ mất 39 dòng (432 → 393), làm danh mục cũng thiếu mặt hàng. Nay số thứ tự trùng được đánh lại 1..n ở cả hai bộ đọc và khi lưu.
4. Các field thuế, thanh toán, mã CQT, ngày ký, HĐ gốc của điều chỉnh **bị bỏ** khi chuẩn hóa; nay đã giữ lại (mục 2).

## 10. Cách dùng

API (cần `Storage:Provider = Postgres`; dựng từ hóa đơn đã lưu, không gọi nguồn / AI):

| Phương thức | Đường dẫn | Việc |
|---|---|---|
| POST | `/api/masterdata/{mst}/build?from=&to=` | Dựng lại master data (trống = mọi HĐ đã lưu) → báo cáo + chỉ tiêu theo tháng, quý |
| GET | `/api/masterdata/{mst}` | Báo cáo lần dựng gần nhất: độ phủ nguồn, số cờ, ghi chú |
| GET | `/api/masterdata/{mst}/periods?kind=thang\|quy` | Chỉ tiêu chung theo kỳ |
| GET | `/api/masterdata/{mst}/lines?period=2026-10&direction=In&taxCategory=KCT&flag=&status=&productCode=&q=&skip=&take=` | Dòng master data, truy ngược tới hóa đơn |
| POST | `/api/masterdata/{mst}/fetch` (v2) | Job nền: lấy **đủ** HĐ trong `from`–`to` rồi dựng lại (mục 12). Tiến độ: `GET /api/catalog/jobs/{id}` |
| POST | `/api/masterdata/{mst}/labels/suggest?aiMode=Llm\|Heuristic&redo=` (v2) | AI gợi ý nhãn cho sản phẩm chưa có nhãn → chờ duyệt (mục 11) |
| GET | `/api/masterdata/{mst}/labels?status=pending\|accepted&kind=purpose\|industry` (v2) | Danh sách nhãn, giá trị lớn trước |
| POST | `/api/masterdata/{mst}/labels/decide` `{ids, value?}` (v2) | Duyệt: không có `value` = đồng ý; có `value` = sửa nhãn (header `X-User` = người duyệt) |

SQL nhanh (DBeaver):

```sql
-- Bán ra theo thuế suất trong 1 tháng
SELECT tax_category, count(DISTINCT inv_key) hd, sum(amount_vnd) tien, sum(vat_vnd) thue
FROM aicat.md_line WHERE mst = '0312303803' AND direction = 'Out' AND period_month = '2026-11'
  AND inv_status <> 'huy' AND line_kind <> 'ghi_chu' AND NOT ('thay_the_ky_truoc' = ANY(flags))
  AND NOT (inv_status = 'bi_thay_the' AND NOT ('bi_thay_the_ky_sau' = ANY(flags)))   -- cùng quy tắc với md_period (mục 4)
GROUP BY tax_category;

-- Mua vào ≥ 5 triệu ghi tiền mặt / chưa rõ hình thức thanh toán
SELECT inv_date, partner_name, number, invoice_total_vnd, payment_method
FROM aicat.md_line WHERE mst = '0312303803' AND direction = 'In' AND invoice_total_vnd >= 5000000
  AND payment_kind IN ('tien_mat', 'hon_hop', '') AND line_no <= 1 ORDER BY inv_date;
```

## 11. v2 — Nhãn nghiệp vụ: AI gợi ý, kế toán duyệt

**Nguyên tắc:**
- AI gắn nhãn **theo sản phẩm** (không theo từng dòng), nên ít lượt gọi và nhất quán.
- Kế toán duyệt hoặc sửa. Nhãn lưu ở `aicat.md_label`, **giữ qua mọi lần dựng lại**; AI không ghi đè nhãn đã có.
- **"Được khấu trừ" không do AI quyết** mà do luật code tính từ nhãn + thuế suất + cờ thanh toán.

| Nhãn | Áp cho | Giá trị |
|---|---|---|
| `purpose` — mục đích sử dụng | Sản phẩm **mua vào** | `sxkd_chiu_thue` (phục vụ SXKD chịu thuế) · `sxkd_khong_chiu_thue` · `dung_chung` (chịu thuế + không chịu thuế) · `du_an_dau_tu` · `phuc_loi` · `khong_lien_quan` |
| `industry` — nhóm ngành | Sản phẩm **bán ra** | `phan_phoi_hang_hoa` (1%) · `dich_vu` (5%, gồm xây dựng không bao thầu NVL) · `san_xuat_van_tai` (3%: sản xuất, vận tải, dịch vụ gắn hàng hóa, xây dựng có bao thầu NVL) · `khac` (2%) |

> **Lưu ý (19/11/2026):** % của nhóm ngành là **tỷ lệ GTGT trên doanh thu khi kê khai theo phương pháp trực tiếp (04/GTGT)**, KHÔNG phải thuế suất VAT trên hóa đơn.
> Thuế suất thực tế (VD 8%) lấy từ hóa đơn và nằm ở `tax_category`.
> DN kê khai **khấu trừ** (HĐ bán ra có thuế suất, như MST 0312303803) không dùng nhãn ngành để tính thuế; nhãn quan trọng là **mục đích hàng mua vào**, vì nó quyết định [25].
> Trang duyệt đã:
> - bỏ "%" khỏi cột nhãn ("Ngành: dịch vụ");
> - ghi rõ ý này trong ô chi tiết;
> - tự nhận ra DN khấu trừ và nhắc ưu tiên duyệt nhãn mua vào.

Khóa nhãn:
- `sp:{mã SP}` khi dòng khớp danh mục;
- `mh:{tên|ĐVT}` khi chưa khớp;
- `ncc:{MST}` khi dòng không ghi tên hàng (VD vé máy bay) hoặc HĐ chỉ có số tổng.

Dòng chiết khấu theo nhãn của mặt hàng giá trị lớn nhất trên cùng HĐ.

**Luật "được khấu trừ"** (`deductible`; bản nháp, chuyên gia thuế duyệt trước khi dùng cho [25]):

| Điều kiện (xét theo thứ tự) | Kết luận | Lý do |
|---|---|---|
| Thuế suất không phải 10 / 8 / 5 hoặc thuế = 0 (KCT, 0%, KKKNT, HĐ bán hàng) | `khong_ap_dung` | `khong_co_thue_dau_vao` |
| HĐ ≥ 5 triệu ghi "Tiền mặt" | `khong` | `thanh_toan_tien_mat_vuot_nguong` |
| Mục đích `khong_lien_quan` | `khong` | `khong_phuc_vu_sxkd` |
| Mục đích `sxkd_khong_chiu_thue` | `khong` | `phuc_vu_hd_khong_chiu_thue` |
| Mục đích `dung_chung` | `mot_phan` (× tỷ lệ phân bổ theo doanh thu của kỳ) | `phan_bo_theo_doanh_thu` |
| Mục đích `phuc_loi` / `du_an_dau_tu` | `can_xac_nhan` | Điều kiện riêng / kê khai riêng dự án |
| Mục đích `sxkd_chiu_thue`, HĐ ≥ 5 triệu chưa rõ chuyển khoản ("TM/CK", trống) | `co_dieu_kien` | Cần chứng từ thanh toán không dùng tiền mặt |
| Mục đích `sxkd_chiu_thue` (còn lại) | `co` | |
| Chưa gắn nhãn | `chua_ro` | |

**Tỷ lệ phân bổ** = doanh thu chịu thuế / (chịu thuế + KCT) của kỳ. DN không có doanh thu KCT thì tỷ lệ = 1.

**Bộ gắn nhãn:**
- **Nexa** (Agent 6, `agent6_tax_labeler.md`): mỗi lô 80 sản phẩm; nhãn kèm độ tin và căn cứ ≤ 15 từ.
- **Luật từ khóa** (`aiMode=Heuristic`, khi không có LLM): độ tin thấp, luôn chờ duyệt.

**Kết quả thật — MST 0312303803:**
- Nexa gắn **219 nhãn trong 3 lượt gọi** (~32 nghìn token, 29 giây), sau đó thêm 2 nhãn theo NCC (dòng không tên hàng). Phân bố:
  - mua vào: 125 `sxkd_chiu_thue`, 36 `phuc_loi` (khám sức khỏe, bia tiếp khách / tiệc, áo đồng phục);
  - bán ra: 60 `dich_vu` (toàn bộ hàng bán ra).
  - Áo đồng phục bị gắn "phúc lợi" là ca đáng bàn; kế toán sửa nếu cần.
- Toàn bộ nhãn đang **chờ kế toán duyệt** (chưa có ai duyệt trên dữ liệu thật). Thuế đầu vào ước tính được khấu trừ:

| Tháng | Thuế mua vào | Có | Có điều kiện (≥ 5tr, cần chứng từ CK) | Cần xác nhận | Ước tính được khấu trừ |
|---|---|---|---|---|---|
| 08/2026 | 8,35 tr | 2,25 tr | 5,66 tr | 0,44 tr | 7,91 tr |
| 09/2026 | 30,41 tr | 8,49 tr | 20,47 tr | 1,44 tr | 28,97 tr |
| 10/2026 | 35,85 tr | 17,32 tr | 15,27 tr | 3,27 tr | 32,59 tr |
| 11/2026 | 23,74 tr | 8,44 tr | 15,30 tr | — | 23,74 tr |

**Trang "🏷 Duyệt nhãn thuế" trên mock app** (menu trái, nhóm "MASTER DATA THUẾ (AI)"; `src/Catalog.MockApp/LabelsPage.cs`):
- **Ô số liệu:**
  - số nhãn chờ duyệt và giá trị giao dịch của chúng;
  - được khấu trừ / thuế vào (ước tính) của tháng gần nhất đủ dữ liệu mua vào;
  - phần cần xác nhận và phần có điều kiện.
  - Dòng dưới các ô ghi độ phủ dữ liệu của 4 tháng gần nhất.
- **Lọc:** đang chờ / đã duyệt / tất cả; mục đích mua vào / nhóm ngành bán ra; ô tìm (Ctrl + F).
- **Bảng:** loại, sản phẩm, nhãn (tên ngắn), độ tin (< 0,7 tô đỏ), căn cứ, giá trị, số HĐ, nguồn (AI / Luật từ khóa / Kế toán), trạng thái. Nhãn khác mặc định (phúc lợi, dùng chung…) tô cam. Giá trị lớn xếp trước.
- **Thao tác:**
  - **Enter** = đồng ý;
  - **phím 1–6** hoặc nút **Đổi nhãn ▾** = đổi nhãn (chọn nhiều bằng Ctrl / Shift; các nhãn chọn phải cùng loại);
  - **Đồng ý tất cả đang lọc** (có hỏi lại);
  - **AI gợi ý nhãn mới** (dùng `AiMode` trong Kết nối; trống = theo API);
  - **Lấy đủ hóa đơn theo kỳ…**: chọn nhanh Quý này / Quý trước / Tháng này / Tháng trước, rồi chạy job. Tiến độ hiện ở thanh job và nhật ký như khi tạo danh mục.
- **Ô chi tiết** (dưới bảng, làm lại 19/11/2026 cho dễ đọc; trước đó là một khối chữ thô). Từ trên xuống:
  1. **Tiêu đề:** thẻ loại (MUA VÀO xanh ngọc / BÁN RA xanh dương), tên sản phẩm (chữ đậm), giá trị và số HĐ ở bên phải. Khóa nhãn kỹ thuật (`sp:` / `mh:` / `ncc:`) chuyển vào tooltip của tên.
  2. **Nhãn hiện tại:** "AI gợi ý mục đích / nhóm ngành:" hoặc "Nhãn kế toán chọn:", rồi đến chip nhãn tô màu theo hệ quả thuế, chip trạng thái (● Chờ duyệt / ✓ Đã duyệt), độ tin, nguồn, thời điểm và người duyệt. Nếu độ tin < 0,7 thì có thêm chip đỏ "Độ tin thấp — nên xem kỹ".
  3. **Căn cứ:** lý do AI đưa ra (tự xuống dòng).
  4. **Ô ảnh hưởng tới thuế:** nền nhạt, vạch màu bên trái, tiêu đề đậm và giải thích ngắn. Màu theo hệ quả:

     | Nhãn | Màu | Tiêu đề |
     |---|---|---|
     | `sxkd_chiu_thue` | xanh lá | ✓ Thuế GTGT đầu vào ĐƯỢC KHẤU TRỪ (kèm điều kiện ≥ 5 triệu phải chuyển khoản) |
     | `dung_chung` | cam | ◐ Khấu trừ MỘT PHẦN (theo tỷ lệ doanh thu chịu thuế) |
     | `phuc_loi`, `du_an_dau_tu` | tím | ? CẦN XÁC NHẬN |
     | `sxkd_khong_chiu_thue`, `khong_lien_quan` | đỏ | ✖ KHÔNG được khấu trừ |
     | Nhóm ngành bán ra | xanh dương | ℹ "Không ảnh hưởng số thuế của doanh nghiệp này" với DN khấu trừ; "Phương pháp trực tiếp: thuế = x% × doanh thu" với DN trực tiếp |

  5. **Nút thao tác:**
     - **✓ Đồng ý nhãn này (Enter)**; khi chọn nhiều dòng thì thành "Đồng ý n nhãn đang chọn".
     - "hoặc đổi thành:" kèm 1 nút cho mỗi giá trị cùng loại, đánh số trùng phím tắt (1–6 cho mua vào, 1–4 cho bán ra). Nút của nhãn hiện tại viền đậm cùng màu.
     - Bấm một nút sẽ áp cho mọi dòng đang chọn cùng loại. Bấm đúng nhãn hiện tại thì chỉ là "đồng ý", nguồn vẫn ghi AI.
     - Các dòng đang chọn khác loại thì ẩn nút đổi và hiện lời nhắc chọn cùng loại.
  - Cửa sổ hẹp: nút tự xuống dòng, ô có thanh cuộn dọc riêng (cuộn được bằng con lăn). Không có cuộn ngang.
  - Trạng thái rỗng: "Không có nhãn nào…" / "Không có nhãn khớp bộ lọc…" / "Chọn một dòng…".
- **Đã kiểm tra:**
  - Dựng trang ngoài màn hình với dữ liệu thật (chỉ đọc): 221 nhãn; lọc ngành + tìm "T-VAN" ra 8 nhãn.
  - Trên MST test: AI gợi ý 51 nhãn → đồng ý 1, đổi 1 → còn 49 chờ; nút lấy theo kỳ chạy job thành công, độ phủ tháng 9 = đủ.

- **Đã thử luồng duyệt** trên MST test:
  - đồng ý ✓;
  - sửa nhãn → dòng mua vào và kết luận khấu trừ đổi theo ✓;
  - sửa sai loại nhãn (VD gán `dich_vu` cho nhãn mục đích) bị chặn ✓;
  - gợi ý lại không ghi đè nhãn đã có ✓.
  - Dữ liệu test đã xóa.

## 12. v2 — Lấy đủ hóa đơn theo kỳ

**Rà soát cách lấy cũ (phục vụ danh mục):**

| Nguồn | Cách cũ | Vấn đề với tờ khai |
|---|---|---|
| WinInvoice | Lùi từ hôm nay tới khi đủ `outputLimit` (300) HĐ | MST nhiều HĐ chỉ lấy được 10–20 ngày (VD tháng 10 chỉ có từ 26/10) |
| HĐĐV | ≤ 200 HĐ / 3 tháng; chi tiết dòng ~120 HĐ / lần, tối đa 3 HĐ / NCC | Thiếu HĐ khi kỳ nhiều HĐ; thiếu dòng hàng của HĐ không được chọn |

**Cách mới** (chỉ dùng cho master data; danh mục giữ cách cũ):
- `POST /api/masterdata/{mst}/fetch` với body `{ "from": "2026-07-01", "to": "2026-09-30", "winInvoice": {...}, "includeInput": true, "tct": {...} }` tạo job nền:
  1. WinInvoice: lấy **mọi** cửa sổ 15 ngày giao với kỳ (cửa sổ cũ hơn 45 ngày đọc lại từ cache), không giới hạn số HĐ.
  2. HĐĐV: tra danh sách đủ cả kỳ (đoạn 10 ngày), lấy **chi tiết dòng cho mọi HĐ**. HĐ đã có chi tiết thì không gọi lại; HĐ mới mất khoảng 2,2 giây / HĐ.
  3. Dựng lại master data. Log của job ghi độ phủ từng tháng trong kỳ.
- Mỗi đoạn ngày HĐĐV đã tra đủ được ghi vào `fetch_window` (`source = hddv`), nên độ phủ kỳ chính xác hơn.
- Nguồn nào lỗi thì vẫn dựng từ phần đã có và ghi cảnh báo.
- Cần token TCT còn hạn, hoặc truyền `tct` để HĐĐV tự đăng nhập lại. Dùng Partner Key (không có Internal Key) thì vẫn bị giới hạn 5 lượt tra / ngày.

**Chạy thật 19/11/2026 — MST 0312303803, kỳ 01/10–18/11/2026** (20 giây):
- WinInvoice: **1.652 HĐ** đầu ra (4 lần gọi, 2 HĐ hủy).
- HĐĐV: 120 HĐ đầu vào. Chi tiết của cả 120 đã có trong cache, nên không gọi TCT lấy chi tiết; phiên đăng nhập TCT tự làm mới.
- Master data: 1.983 HĐ → 2.378 dòng.

| Tháng | Bán ra | Mua vào |
|---|---|---|
| 10/2026 (**đủ kỳ** cả 2 chiều; trước chỉ có 216 HĐ từ 26/10) | 1.000 HĐ · 954,9 tr · thuế 76,4 tr (toàn bộ 8%) · giảm thuế NĐ 19,1 tr · 9 HĐ điều chỉnh giảm | 81 HĐ · thuế 35,85 tr → ước tính được khấu trừ 32,59 tr |
| 11/2026 (đến 18/11, chưa hết kỳ) | 672 HĐ · 1.047,6 tr · thuế 83,8 tr · giảm thuế 21,0 tr · 2 HĐ hủy | 39 HĐ · thuế 23,74 tr |

Sau khi lấy thêm hóa đơn:
- 88% dòng hàng khớp sản phẩm danh mục (2.044 / 2.329). Danh mục được tạo từ 300 HĐ gần nhất, nên mặt hàng bán từ 01–25/10 chưa có trong danh mục; vẫn gắn nhãn được theo tên hàng.
- 34 mặt hàng bán ra mới chưa có nhãn (187,7 tr). Đã chạy "AI gợi ý nhãn mới": Nexa gắn **34 nhãn trong 1 lượt** (~5,3 nghìn token, 12 giây), cả 34 đều `dich_vu`.
  Giờ 100% hàng bán ra đã có nhãn ngành; tổng **255 nhãn chờ kế toán duyệt** (161 mục đích mua vào, 94 nhóm ngành bán ra).

### 12.1 Tạo / bổ sung danh mục từ kỳ đã lấy đủ (`source = stored`)

Danh mục sản phẩm mặc định chỉ tạo từ **mẫu** N HĐ gần nhất. Sau khi lấy đủ hóa đơn của kỳ, những mặt hàng nằm ngoài mẫu chưa có mã sản phẩm: MST thử nghiệm có 12% dòng hàng chưa khớp. Cách xử lý:
- **API:** `POST /api/catalog/jobs` với `source = "stored"` cùng `from`, `to`. Job dùng hóa đơn **đã lưu** trong kỳ (đầu vào đọc lại từ chi tiết gốc), **không gọi WinInvoice / HĐĐV**, nên cũng không cần tài khoản.
  - `mode = incremental` (bổ sung): chỉ xử lý HĐ chưa có trong danh mục; khớp mã cũ / tên / thói quen trước, AI chỉ xếp mặt hàng thật sự mới; giữ chỉnh sửa của kế toán; mục tự áp vào "Chờ duyệt thay đổi".
  - `mode = full`: tạo lại danh mục từ toàn bộ HĐ của kỳ.
  - Xong job danh mục (cả cách cũ lẫn cách mới), **master data tự dựng lại** để dòng hàng khớp mã sản phẩm mới.
- **Mock app:**
  - Trang Kết nối có mục **"Nguồn hóa đơn"**: lấy mẫu N HĐ gần nhất, **hoặc** dùng hóa đơn đã lấy đủ theo kỳ (từ ngày – đến ngày). Hai nút "Tạo danh mục" / "Cập nhật hóa đơn mới" làm theo lựa chọn này.
  - Trang Duyệt nhãn thuế có nút **"📦 Bổ sung danh mục từ kỳ…"**.
- **Nhãn không mất:** mặt hàng từng gắn nhãn theo tên, nay có mã sản phẩm, vẫn dùng nhãn cũ (kể cả nhãn đã duyệt).

**Chạy thật 19/11/2026 — MST 0312303803, bổ sung từ HĐ đã lưu 01/08–18/11** (23 giây):
- 1.455 HĐ chưa có trong danh mục; 97 mặt hàng mới:
  - 32 khớp mã cũ / tên / sản phẩm quay lại;
  - 65 mặt hàng hỏi Nexa (**2 lượt**) → **60 sản phẩm mới**.
- Danh mục 181 → 231 sản phẩm; **67 mục chờ duyệt** ở trang "Chờ duyệt thay đổi".
- Master data: **khớp mã sản phẩm 88% → 99,7%** (2.323 / 2.329 dòng hàng). Không dòng nào mất nhãn; vẫn 255 nhãn, không phải gắn lại.
- Thử trên MST giả lập: tạo danh mục chỉ từ HĐ đã lưu tháng 9 → khớp 84,4%; bổ sung tháng 9–10 → 98,7%. Phần còn lại là HĐ nằm ngoài kỳ bổ sung. Không gọi nguồn; tham số sai bị chặn.

**Đã kiểm tra** (server WinInvoice + HĐĐV giả lập, tháng 9/2026):
- WinInvoice: đủ 247 HĐ (3 lần gọi);
- HĐĐV: 3 lần tra, chi tiết 6/6 HĐ, 9/9 dòng có thuế gốc;
- độ phủ tháng 9 = `du` cả 2 chiều;
- chạy lần 2 không tải lại chi tiết (0 lần gọi);
- luồng tạo danh mục cũ (có đầu vào) vẫn đúng.

## 13. Bước tiếp

1. ~~Trang duyệt nhãn trên mock app~~: đã xong (mục 11).
2. **Trạng thái MST của NCC tại ngày HĐ** (tra cứu MST, trường `risk`), đưa vào luật khấu trừ.
3. Nhãn địa bàn công trình (kê khai vãng lai): cần dữ liệu hợp đồng / công trình, không suy được từ hóa đơn.
4. ~~Gắn mã sản phẩm cho dòng chưa khớp~~: đã xong bằng "bổ sung danh mục từ kỳ đã lấy đủ" (mục 12.1; khớp 99,7%).
5. Tầng luật 01/GTGT (mục 7) và **đối chiếu với tờ khai đã nộp** (XML `HSoKhaiThue`) để đo tỉ lệ khớp từng chỉ tiêu. Dùng job lấy theo kỳ (mục 12) để có đủ HĐ của kỳ cần đối chiếu.
6. **Nhãn con do kế toán tự đặt** (đề xuất 19/11/2026, chờ chốt).

   Câu hỏi: "Nếu trong các nhóm không có nhóm kế toán cần thì có tạo nhóm mới được không, hay các nhóm cố định theo tờ khai?" Trả lời:
   - **Nhóm ngành bán ra: cố định.** Luật chỉ có 4 tỷ lệ của phương pháp trực tiếp (1 / 5 / 3 / 2%). Thêm nhóm thì không có tỷ lệ để tính.
   - **Mục đích mua vào: không thêm tùy ý.** Mỗi nhóm gắn với đúng một cách xử lý thuế (được trừ / một phần / cần xác nhận / không được trừ). Nhóm mới không có luật thì hệ thống không biết đưa thuế đầu vào vào chỉ tiêu nào.
   - **Đề xuất:** cho kế toán tạo **nhãn con** (VD "Đồng phục nhân viên", "Chi tiếp khách", "Thiết bị IT"). Mỗi nhãn con bắt buộc chọn 1 trong 6 mục đích gốc làm "cha". Thuế tính theo cha, báo cáo và lọc theo nhãn con. AI học dần để gợi ý đúng nhãn con cho hàng mới.
   - Phân loại theo **tài khoản hạch toán** (641, 642, 211…) là việc của agent hạch toán sau này, không phải nhãn thuế.
