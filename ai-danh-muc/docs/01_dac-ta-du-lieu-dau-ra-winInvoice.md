# Đặc tả dữ liệu hóa đơn đầu ra: WinInvoice → AI Catalog Service

**Người đọc:** team backend WinInvoice
**Mục đích:** cung cấp hóa đơn đầu ra gần nhất của 1 doanh nghiệp để AI tạo **danh mục sản phẩm** và **danh mục đối tác (khách hàng)**.
**Tên field:** giữ nguyên tên trong tài liệu *WinInvoice API v3.8.5* (`add_type_2`, `get_inv_ex`, `check_signed`), nên team không phải map lại.

---

## 1. Endpoint: dùng hàm có sẵn `get_signed_inv`

```
POST {{quanly_site}}/api/invoice/get_signed_inv        (quanly_site = https://quanly.wininvoice.vn)
Authorization: Basic base64(<ClientID>:<ClientSecret>)  ← giả định giống các hàm /api/invoice/* khác, CẦN XÁC NHẬN
Content-Type: application/json

{ "fromDate": "2026-01-01", "toDate": "2026-01-15" }
```

Hàm này **chưa có trong tài liệu v3.8.5**. Mục 3 là danh sách field bên AI cần: team WinInvoice đối chiếu với response hiện tại, field nào chưa có thì đề nghị bổ sung.

**Lấy "300 tờ gần nhất" bằng hàm theo khoảng ngày** (bên AI tự làm, không cần sửa API):

1. Gọi lùi từng cửa sổ **15 ngày** (giới hạn của hàm, đã kiểm chứng ở mục 9) từ hôm nay về trước.
2. Lọc từng cửa sổ theo mục 2, cộng dồn đến khi **đủ 300 tờ** hoặc đã lùi quá **12 tháng** thì dừng.
3. Sắp xếp `invDate` giảm dần, rồi `invCode` giảm dần, cắt 300 tờ.

**Tham số bổ sung nếu làm được** (không bắt buộc, để giảm số lần gọi):

| Tham số | Ý nghĩa |
|---|---|
| `limit` | Lấy N tờ mới nhất, không cần khoảng ngày |
| `pageSize`, `cursor` | Phân trang khi khoảng ngày có nhiều hóa đơn |
| `includeBranches` | Lấy cả hóa đơn của chi nhánh (MST 13 số), nếu hệ thống có |
| `includeCatalogs` | Trả kèm danh mục hàng hóa / khách hàng đã khai báo (mục 6) |

---

## 2. Quy tắc chọn "300 tờ gần nhất" (bên AI tự lọc nếu response có đủ `deleted`, `option`, `relate`)

1. Chỉ lấy hóa đơn **đã ký số** (`signed = 1`) và **không bị hủy** (`deleted = 0`).
2. Bỏ hóa đơn nháp (`invCode = "0000000"`).
3. **Bỏ hóa đơn đã bị thay thế**, tức hóa đơn có `relate` với `relType = "by"` và `option = 4`. Giữ hóa đơn thay thế (bản mới).
4. Bỏ hóa đơn `option = 1` (chỉ điều chỉnh thông tin, không có hàng hóa).
5. **Giữ** hóa đơn điều chỉnh tăng/giảm (`option = 2/3`) và trả đủ `option`, `relate`. Bên AI sẽ tự xử lý, không tạo sản phẩm mới từ dòng điều chỉnh.
6. Sắp xếp `invDate` giảm dần, rồi `invCode` giảm dần, lấy 300 tờ đầu. Khách có ít hơn 300 tờ thì trả hết số đang có.
7. Lấy tất cả mẫu số (`invName` 1, 2, 6…) và trả `invName` để bên AI phân biệt. Mẫu 6 (phiếu xuất kho) vẫn có ích cho danh mục sản phẩm, nhưng không tính là khách hàng.

---

## 3. Response

```json
{
  "isSuccess": true,
  "errorMessage": "",
  "data": {
    "seller":   { ... },        // mục 3.1
    "total": 300,
    "nextCursor": "....",       // null khi hết
    "invoices": [ { ... } ],    // mục 3.2 + 3.3 + 3.4
    "catalogs": { ... }         // mục 6, chỉ khi includeCatalogs = true
  }
}
```

**Mức ưu tiên:** 🔴 bắt buộc · 🟡 nên có · ⚪ có thì tốt

### 3.1 `seller`: doanh nghiệp (1 lần cho cả response)

| Field | Kiểu | Mức | AI dùng để |
|---|---|---|---|
| `sellerTax` | string | 🔴 | Gốc của cây danh mục (MST) |
| `sellerName` | string | 🔴 | Tên hiển thị ở gốc cây |
| `sellerAddress` | string | 🟡 | Hồ sơ doanh nghiệp cho Agent 1 |
| `branches[]` `{tax, name}` | array | ⚪ | Gom chi nhánh về MST mẹ |

### 3.2 Thông tin chung hóa đơn (mỗi phần tử `invoices[]`)

| Field | Kiểu | Mức | AI dùng để |
|---|---|---|---|
| `oid` | string | 🔴 | Khóa duy nhất trong WinInvoice; truy ngược hóa đơn gốc trên UI |
| `invRef` | string | 🟡 | Khóa tích hợp; truy ngược |
| `sellerTax` | string | 🟡 | Cần khi `includeBranches = true` (biết hóa đơn của chi nhánh nào) |
| `invName` | string | 🔴 | Mẫu số (1 GTGT, 2 bán hàng, 6 phiếu xuất kho…) |
| `invSerial` | string | 🔴 | Ký hiệu; ghép khóa hóa đơn `sellerTax + invName + invSerial + invCode` |
| `invCode` | string | 🔴 | Số hóa đơn |
| `invDate` | date `yyyy-mm-dd` | 🔴 | Lọc kỳ, thống kê giao dịch đầu/cuối với đối tác |
| `govCode` | string | 🟡 | Mã CQT; đối chiếu với dữ liệu TCT nếu cần |
| `signed` / `deleted` | 1\|0 | 🟡 | Kiểm tra lại quy tắc ở mục 2 |
| `option` | int 0–4 | 🔴 | Biết hóa đơn thường / điều chỉnh / thay thế |
| `invCurrency` | string | 🔴 | Quy đổi giá về VND trước khi thống kê |
| `invExchangeRate` | number | 🔴 | Như trên |
| `invSubTotal` | number | 🔴 | Doanh số theo đối tác (hạng A/B/C) |
| `invVatAmount` | number | 🟡 | Đối soát |
| `invTotalAmount` | number | 🔴 | Doanh số theo đối tác |
| `invVatRate` | number | ⚪ | Thuế suất chung (khi dòng hàng không có) |
| `invPayment` | string | ⚪ | Hồ sơ đối tác (TM/CK) |
| `isDscnForSaleInv` | 1\|0 | ⚪ | Nhận diện hóa đơn bán hàng có giảm thuế |

### 3.3 Người mua: dùng cho **danh mục đối tác**

| Field | Kiểu | Mức | AI dùng để |
|---|---|---|---|
| `buyerTax` | string | 🔴 | **Khóa đối tác**. Rỗng = khách lẻ / cá nhân |
| `buyerCompany` | string | 🔴 | Tên công ty người mua |
| `buyerCode` | string | 🔴 | Mã khách hàng nội bộ của doanh nghiệp; gom khách lẻ không có MST |
| `buyerAddress` | string | 🟡 | Phân biệt khách trùng tên; khu vực |
| `invCustomer` | 1\|0 | 🔴 | Là cá nhân → đưa vào nhóm "Khách lẻ" |
| `govUnitCode` | string | 🟡 | Có mã ĐVQHNS → nhóm khách "Cơ quan / đơn vị nhà nước" |
| `buyerKey` | string | 🟡 | **Đề xuất thêm:** mã băm (SHA-256) của CCCD hoặc số điện thoại, dùng để gom **khách cá nhân** mà không gửi dữ liệu cá nhân thật |

### 3.4 `items[]`: dòng hàng, dùng cho **danh mục sản phẩm** (quan trọng nhất)

| Field | Kiểu | Mức | AI dùng để |
|---|---|---|---|
| `itemNo` | int | 🔴 | Thứ tự dòng |
| `itemCode` | string | 🔴 | **Mã hàng của chính doanh nghiệp**: tín hiệu gom trùng mạnh nhất |
| `itemName` | string | 🔴 | Tên hàng: đầu vào chính của AI |
| `itemUnit` | string | 🔴 | ĐVT; gom trùng (tên + ĐVT) |
| `itemQuantity` | number | 🔴 | Thống kê số lượng |
| `itemPrice` | number | 🔴 | Giá TB/min/max: phân biệt hàng cùng tên khác quy cách, nhận diện TSCĐ / CCDC |
| `itemAmountNoVat` | number | 🔴 | Doanh số theo sản phẩm |
| `itemVatRate` | number | 🔴 | 0/5/8/10, -1 không chịu thuế, -2 không kê khai: gợi ý nhóm hàng |
| `itemVatAmnt` | number | 🟡 | Đối soát |
| `itemDscnAmnt` | number | 🟡 | Giá thực sau giảm |
| `itemPromo` | 1\|0 | 🔴 | Hàng khuyến mại: vẫn là sản phẩm, đánh dấu riêng |
| `isDscnItem` | 1\|0 | 🔴 | Dòng chiết khấu: **không** tạo sản phẩm |
| `isNoteItem` | 1\|0 | 🔴 | Dòng ghi chú: **bỏ** |
| `adjustType` | `PRICE`\|`QTTY` | 🟡 | Dòng điều chỉnh: không tạo sản phẩm mới |
| `specialGoodsType` | int 0–3 | 🟡 | 1 ô tô/xe máy, 2–3 vận chuyển: gợi ý nhóm sản phẩm |
| `itemPack` | string | 🟡 | Có số lô → gợi ý dược phẩm / thực phẩm; giúp tách số lô khỏi tên hàng |
| `itemDate` | string | 🟡 | Có hạn dùng → như trên |
| `itemNote` | string | ⚪ | Mô tả thêm (quy cách, màu, size…) |

### 3.5 `relate[]`: hóa đơn liên quan (giữ nguyên cấu trúc `get_inv_ex`)

`relType` (`by`|`for`), `option`, `invCode`, `invDate`, `invName`, `invSerial`, `invRef`. Mức: 🔴 với hóa đơn có `option ≥ 2`.

---

## 4. KHÔNG gửi các field sau

AI không cần các field này, và chúng là dữ liệu cá nhân hoặc dữ liệu nhạy cảm. Hạn chế truyền chúng ra khỏi hệ thống hóa đơn là cách an toàn nhất theo quy định bảo vệ dữ liệu cá nhân.

| Field | Lý do |
|---|---|
| `buyerName` khi `invCustomer = 1` (cá nhân) | Họ tên cá nhân; thay bằng `buyerCode` / `buyerKey`. Với khách là công ty, `buyerName` (người liên hệ) cũng không cần |
| `buyerEmail`, `buyerPhone`, `buyerFax` | Thông tin liên lạc cá nhân |
| `buyerAcc`, `buyerBank` | Tài khoản ngân hàng |
| `buyerCitizenIDNumber`, `buyerPassportNumber` | Giấy tờ tùy thân (chỉ gửi bản băm qua `buyerKey`) |
| `privateCode` | Mã tra cứu: ai có mã này đều xem được hóa đơn |
| `privateNote` | Ghi chú nội bộ |
| `specialGoodsInfo` | Số khung, số máy, biển số, người gửi: chỉ cần `specialGoodsType` |

---

## 5. Ví dụ 1 hóa đơn

```json
{
  "oid": "A1B2C3",
  "invRef": "HD2610-000123",
  "sellerTax": "0100000000",
  "invName": "1",
  "invSerial": "C26TAA",
  "invCode": "0000123",
  "invDate": "2026-10-28",
  "govCode": "00A1B2C3D4E5F6",
  "signed": 1,
  "deleted": 0,
  "option": 0,
  "invCurrency": "VND",
  "invExchangeRate": 1,
  "invSubTotal": 18500000,
  "invVatAmount": 1480000,
  "invTotalAmount": 19980000,
  "invPayment": "CK",
  "buyerTax": "0300000001",
  "buyerCompany": "Công ty CP Xây dựng B",
  "buyerCode": "KH0015",
  "buyerAddress": "Q.7, TP.HCM",
  "invCustomer": 0,
  "govUnitCode": "",
  "items": [
    {
      "itemNo": 1, "itemCode": "XM-HT40", "itemName": "Xi măng Hà Tiên PCB40 bao 50kg",
      "itemUnit": "Bao", "itemQuantity": 200, "itemPrice": 92500, "itemAmountNoVat": 18500000,
      "itemVatRate": 8, "itemVatAmnt": 1480000, "itemDscnAmnt": 0,
      "itemPromo": 0, "isDscnItem": 0, "isNoteItem": 0,
      "adjustType": null, "specialGoodsType": 0, "itemPack": "", "itemDate": "", "itemNote": ""
    }
  ],
  "relate": []
}
```

---

## 6. `catalogs`: danh mục có sẵn trong WinInvoice (nếu có)

Menu **"Danh mục dùng chung"** trên quanly.wininvoice.vn có thể đã chứa danh mục hàng hóa / khách hàng do khách tự khai báo. Nếu có, đây là **dữ liệu chuẩn có sẵn**: AI dùng làm mốc, giúp gom trùng chính xác hơn và tốn ít lượt gọi LLM hơn.

| Danh mục | Field mong muốn |
|---|---|
| `products[]` | `itemCode`, `itemName`, `itemUnit`, `itemPrice` (giá mặc định), `itemVatRate`, nhóm hàng (nếu có), `active` |
| `customers[]` | `buyerCode`, `buyerTax`, `buyerCompany`, `buyerAddress`, nhóm khách (nếu có), `active`. Không gửi email/điện thoại/tài khoản như mục 4 |

---

## 7. Yêu cầu kỹ thuật

- **Kích thước:** 300 hóa đơn × ~10 dòng ≈ 1–2 MB JSON → phân trang 100 tờ/trang.
- **Thời gian:** < 10 giây/trang (đọc DB, không gọi CQT).
- **Mã hóa ký tự:** UTF-8, Unicode dựng sẵn (NFC). Nếu DB còn dữ liệu cũ dạng tổ hợp thì cứ trả nguyên, bên AI sẽ chuẩn hóa.
- **Số tiền / số lượng:** kiểu số (không phải chuỗi có dấu phân cách), dấu chấm thập phân.
- **Lỗi:** giữ cấu trúc chung `isSuccess` / `errorMessage` / `ErrorCode` như API hiện tại.

## 8. Câu hỏi cho team WinInvoice

0. **Về `get_signed_inv`:**
   - Gửi giúp 1 response mẫu, che hết dữ liệu cá nhân.
   - Response có trả `items[]`, thông tin người mua, `option` / `relate` không?
   - Có trả hóa đơn đã hủy hoặc bị thay thế không?
   - Khoảng ngày tối đa mỗi lần gọi là bao nhiêu, có phân trang không?
   - **Xác thực bằng gì?** Nếu dùng ClientID/Secret riêng của từng khách thì khách nào chưa tạo tài khoản API (tab API) sẽ không lấy được. Khi khách bấm "Tạo danh mục" lúc đang đăng nhập trên quanly, backend nên lấy quyền truy cập theo cơ chế nội bộ.
1. Một MST có thể có nhiều tài khoản/đơn vị phát hành trên WinInvoice không (chi nhánh, nhiều mẫu số)? → quyết định `includeBranches`.
2. "Danh mục dùng chung" có danh mục hàng hóa / khách hàng không, và tỷ lệ khách có dùng là bao nhiêu? → quyết định mục 6.
3. Trường `buyerKey` (băm CCCD/SĐT) có làm được không? Nếu không, bên AI chỉ gom khách lẻ theo `buyerCode`.

---

## 9. Kết quả test thực tế `get_signed_inv` (16/11/2026, tài khoản test)

**Gọi API:** khoảng 3 tháng (17/08 → 16/11/2026), 7 lần gọi × 15 ngày, mỗi lần ~1,1 giây, 5–180 KB/lần.
- Gọi 1 lần cho cả 3 tháng → `isSuccess=false`, `"Vui lòng lấy dữ liệu trong tối đa 15 ngày."` → **tối đa 15 ngày/lần**.
- Không có phân trang (15 ngày nhiều nhất trả 132 hóa đơn trong 1 lần).

**Số liệu:**

| Chỉ số | Giá trị |
|---|---|
| Hóa đơn (đã ký) | **592** / 3 tháng → 300 tờ gần nhất ≈ 6–7 tuần |
| Dòng hàng | 678 (TB 1,1 dòng/HĐ, tối đa 4) |
| Tên hàng khác nhau | 81 · `itemCode` khác nhau: 37 · dòng không có mã: 262 (39%) |
| MST người mua khác nhau | 499 · HĐ không có MST người mua: 27 · `invCustomer = 1`: 12 |
| HĐ điều chỉnh (`option = 3`) | 6 · thay thế / hủy: 0 |
| Mẫu số / ký hiệu | 1 mẫu (`1`), 1 ký hiệu |

**Field thực tế khác tài liệu v3.8.5:**

| Tài liệu / đặc tả | Response thực tế |
|---|---|
| `invCode` | `invNumber` (int) |
| `buyerCode` | `buyCode`: **rỗng 100%** |
| `signed`, `deleted` | `invIsSigned`, `invIsCancel` (+ `invIsAdjust`, `invIsChange`, `adjustInvCode`, `changeInvCode`) |
| `relate[]` | Không có. Hóa đơn thay thế/điều chỉnh mang `invCodeOld`, `invNameOld`, `invSignOld`, `invDateOld` |
| `sellerTax`, `sellerName` | Không có (suy từ tài khoản gọi API) |
| Thêm | `odate`, `invRefDate`, `custype` ("DF"), `invDscnAmnt`, `govCode`, `govTranID`; `items[].oid` |

**Còn thiếu so với nhu cầu (đề nghị WinInvoice bổ sung, theo thứ tự ưu tiên):**

1. 🔴 `items[].itemPromo`, `isDscnItem`, `isNoteItem`. Hiện **không có**, nên hàng khuyến mại chỉ nhận ra qua chữ trong tên ("(Hàng không thu tiền)", "KM:", "Tặng…") và giá 0. Cách này dễ sai, ví dụ "(miễn phí token)" là mô tả sản phẩm có tính tiền, không phải hàng tặng.
2. 🔴 `items[].adjustType`: biết dòng điều chỉnh giá hay số lượng. Hiện chỉ biết ở mức hóa đơn (`option = 3`), số tiền dòng vẫn là số dương.
3. 🟡 Tham số để **không trả** dữ liệu cá nhân. Hiện response có `buyerEmail` (100%), `buyerPhone` / `buyerFax` (21%), `buyerName` (4%). Bên AI sẽ xóa ngay khi nhận, nhưng tốt nhất là không truyền.
4. 🟡 `buyCode` luôn rỗng: hệ thống không lưu mã khách, hay field chưa được map?

**Đặc điểm dữ liệu cần xử lý (ghi vào prompt / tiền xử lý):**

- Hậu tố nhà cung cấp là nhiễu: "… - 1 năm" và "… - 1 năm (NCC: Wintech Solution)" là **cùng 1 sản phẩm**.
- Thời hạn / gói là **thuộc tính phân biệt**: "- 1 năm / 2 năm / 3 năm / 4 năm", "WIN-3K / WIN-5K / WIN-10K" là **các sản phẩm khác nhau** (giá khác nhau).
- Hóa đơn song ngữ: cùng mã `TVAN1Y` có tên tiếng Việt và tiếng Anh → gộp.
- `itemCode` **không hoàn toàn tin cậy**: 13/37 mã có nhiều hơn 1 tên, trong đó có trường hợp nhập nhầm (`WIN3K` gắn với tên "WIN-5K … (Hàng không thu tiền)").
- ĐVT không đồng nhất: "Gói" / "gói" / rỗng (14%, chủ yếu "Phí booking").

---

## 10. Đề nghị bổ sung cho `get_signed_inv` (gửi lead WinInvoice)

**Đo trên 300 HĐ gần nhất của tài khoản test** (01/10 → 16/11/2026): 442 KB JSON, 353 dòng hàng. Sau bước lọc + gom trùng bằng code, danh sách gửi AI chỉ còn **46 nhóm hàng ≈ 1.000 token**. Context không phải điểm nghẽn. Các bổ sung dưới đây nhằm **lọc đúng hơn, ít lần gọi hơn, cập nhật thêm nhanh hơn**.

| # | Bổ sung | Mức | Lợi ích (đo trên dữ liệu thật) |
|---|---|---|---|
| 1 | `items[]`: `itemPromo`, `isDscnItem`, `isNoteItem`, `adjustType` | 🔴 | Các field này **đã có trong input của `add_type_2`**, nên DB nhiều khả năng đã lưu; chỉ cần trả ra. Hiện 27/353 dòng (8%) là hàng tặng/giá 0, phải đoán bằng chữ trong tên. Có cờ thì code lọc chắc chắn, giảm **59 → 46 nhóm (-22%)** trước khi tới AI, không nhầm "(miễn phí token)" thành hàng tặng. |
| 2 | Tham số `limit` (lấy N tờ mới nhất, sắp `invDate` giảm dần; khi có `limit` thì bỏ giới hạn 15 ngày) | 🔴 | 1 lần gọi thay vì vòng lặp 15 ngày. Khách này cần 4 lần; khách nhỏ (~20 HĐ/tháng) cần **~30 lần** (15 tháng) mới đủ 300 tờ. |
| 3 | `items[].productId`: mã hàng trong "Danh mục dùng chung", khi dòng hàng được chọn từ danh mục | 🟡 | Khóa gom trùng chắc chắn. `itemCode` hiện không tin cậy (13/37 mã có nhiều hơn 1 tên, có mã gắn nhầm sản phẩm). |
| 4 | Lấy phần mới: `fromSignedTime` hoặc `afterOid` (hóa đơn ký sau mốc X) | 🟡 | Phase 2 chạy tăng dần mỗi ngày chỉ lấy hóa đơn mới, không quét lại cả kỳ. |
| 5 | `excludePii=1`: không trả `buyerEmail`, `buyerPhone`, `buyerFax`, `buyerName` | 🟡 | Payload **442 → 323 KB (-27%)** khi bỏ cả field không dùng; chủ yếu để không truyền dữ liệu cá nhân ra ngoài hệ thống hóa đơn. |
| 6 | (Tùy chọn) Hàm tổng hợp `get_item_summary {fromDate, toDate}`: GROUP BY mã/tên/ĐVT → số lần, tổng SL, giá min/max/TB, ngày đầu/cuối | ⚪ | Chỉ cần nếu muốn phủ **12 tháng** thay vì 300 tờ (bắt được hàng bán ít) mà payload vẫn nhỏ. |

**Không cần bổ sung:** `relate[]` (đã đủ với `invCodeOld/invNameOld/invSignOld/invDateOld`), thông tin người bán (suy từ tài khoản).

**Lưu ý tốc độ toàn pipeline:** lấy đầu ra từ WinInvoice chỉ mất ~5 giây (4 lần × 1,1 giây). Phần chậm thật nằm ở:
- **Tra cứu MST đối tác:** 300 tờ có **252 người mua khác nhau**. Mỗi MST tra qua TCNNT/captcha mất vài giây → 252 lần là nhiều phút. Hướng xử lý: dùng `buyerCompany`/`buyerAddress` có sẵn trên hóa đơn (98% có dữ liệu) để dựng danh mục ngay; chỉ tra trạng thái MST cho đối tác hạng A/B, chạy nền; cache dùng chung cho mọi khách của Wintech (một MST tra một lần).
- **Đầu vào từ TCT:** tải chi tiết từng hóa đơn (do `vitax_api_v2` lo, có cache và job nền).
- **Số lần gọi LLM:** với 46 nhóm hàng chỉ cần 1 batch cho Agent 2.

---

## 11. Kiểm tra lại sau khi WinInvoice bổ sung (16/11/2026)

Gọi lại `get_signed_inv` cho tài khoản test, khoảng 02/11 → 16/11 (106 HĐ, 118 dòng hàng):

| Đề nghị (mục 10) | Trạng thái |
|---|---|
| 1. Cờ dòng hàng `itemPromo`, `isDscnItem`, `isNoteItem`, `adjustType` | ✅ **Đã có** |
| 2. Tham số `limit` / bỏ giới hạn 15 ngày | ❌ Chưa: khoảng 46 ngày vẫn báo "tối đa 15 ngày"; gửi `limit: 5` vẫn trả 106 HĐ |
| 5. `excludePii` | ❌ Chưa: vẫn trả `buyerEmail` (106/106), `buyerPhone` (77), `buyerName` (8) |

**⚠ Cần lead kiểm tra: `itemPromo` = 0 ở cả 6 dòng hàng tặng rõ ràng.** Các dòng này có giá 0 và tên chứa "(Hàng không thu tiền)", "Tặng thêm 2 tháng…".
- Nếu người lập HĐ chỉ gõ chữ "không thu tiền" vào tên (TChat = 1) thì cờ = 0 là đúng dữ liệu.
- Nếu trong XML các dòng này là `TChat = 2` (khuyến mại) thì API đang map sai.

Bên AI đã xử lý tạm: chỉ tin cờ khi = 1, cờ = 0 thì vẫn nhận hàng tặng theo tên và giá. Kết quả: cả 6 dòng đều được nhận đúng.

Khác: `invIsAdjust` giờ trả `1` (trước trả `3`, trùng giá trị `option`); `adjustType` viết thường (`qtty`). Bên AI dùng `option`, có dự phòng bằng `invIsAdjust` / `invIsChange`.
