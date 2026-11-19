# Quy tắc riêng theo doanh nghiệp

Mỗi doanh nghiệp có thể có 1 file `{MST}.md` trong thư mục này (VD `0317229078.md`). Khi tạo danh mục cho MST đó,
nội dung file được chèn vào đầu input của cả 5 agent, trong cặp thẻ `<rules>…</rules>`, và **ưu tiên hơn quy tắc chung** trong `agent*.md`.

Dùng cho kiến thức sản phẩm riêng của doanh nghiệp mà AI không tự suy ra được:
- Mã gói / tên gọi khác nhau nhưng là cùng 1 sản phẩm → ghi rõ tên chuẩn muốn dùng.
- Hai thứ trông giống nhau nhưng là 2 sản phẩm khác → ghi rõ "không gộp".
- Cách đặt tên nhóm mong muốn ("dòng NEX xếp vào nhóm Phần mềm kế toán").

Không ghi quy tắc chung (đúng cho mọi khách) ở đây; quy tắc chung để trong `agent2_classifier.md`, `agent3_deduper.md`.
Sửa file là có hiệu lực ở lần tạo danh mục kế tiếp, không cần build lại.
