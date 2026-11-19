-- =====================================================================================================
-- v3 — Master Data từ hóa đơn (docs/05_master-data.md). Chạy tự động khi API khởi động, chạy lại không sao.
-- =====================================================================================================

-- ---------------------------------------------------------------- Giữ thêm field thuế / thanh toán của hóa đơn
ALTER TABLE aicat.invoice
    ADD COLUMN IF NOT EXISTS vat_vnd             numeric(20,2),   -- tổng thuế GTGT ghi trên HĐ
    ADD COLUMN IF NOT EXISTS discount_vnd        numeric(20,2),   -- tổng chiết khấu thương mại
    ADD COLUMN IF NOT EXISTS payment_method      text,            -- hình thức thanh toán (nguyên văn)
    ADD COLUMN IF NOT EXISTS currency            text,
    ADD COLUMN IF NOT EXISTS exchange_rate       numeric(20,6),
    ADD COLUMN IF NOT EXISTS tax_authority_code  text,            -- mã của CQT
    ADD COLUMN IF NOT EXISTS signed_date         date,
    ADD COLUMN IF NOT EXISTS issue_kind          text,            -- co_ma | khong_ma | mtt
    ADD COLUMN IF NOT EXISTS related_key         text,            -- HĐ gốc bị điều chỉnh / thay thế
    ADD COLUMN IF NOT EXISTS related_date        date;

ALTER TABLE aicat.invoice_line
    ADD COLUMN IF NOT EXISTS tax_category        text,            -- 10 | 8 | 5 | 0 | KCT | KKKNT | KHAC | ''
    ADD COLUMN IF NOT EXISTS vat_vnd             numeric(20,2),   -- tiền thuế của dòng ghi trên HĐ
    ADD COLUMN IF NOT EXISTS discount_vnd        numeric(20,2);

-- Định dạng dữ liệu của cửa sổ đã lấy: cửa sổ lưu trước v3 (fmt = 1) thiếu field thuế → lấy lại 1 lần từ nguồn.
ALTER TABLE aicat.fetch_window ADD COLUMN IF NOT EXISTS fmt int NOT NULL DEFAULT 1;

-- ---------------------------------------------------------------- Master Data
-- Mỗi dòng = 1 dòng hóa đơn đã chuẩn hóa + các field tính toán. HĐ đầu vào chưa có chi tiết → 1 dòng line_no = 0 (chỉ số tổng).
CREATE TABLE IF NOT EXISTS aicat.md_line (
    mst                 text          NOT NULL,
    direction           text          NOT NULL,              -- Out bán ra | In mua vào
    inv_key             text          NOT NULL,
    line_no             int           NOT NULL,
    source              text          NOT NULL,              -- wininvoice | hddv
    inv_date            date          NOT NULL,
    period_month        text          NOT NULL,              -- 2026-11
    period_quarter      text          NOT NULL,              -- 2026-Q4
    form                text,
    serial              text,
    number              text,
    tax_authority_code  text,
    issue_kind          text,
    signed_date         date,
    inv_status          text          NOT NULL,              -- goc | thay_the | dieu_chinh_tang | dieu_chinh_giam | dieu_chinh_thong_tin | huy
    related_key         text,
    related_period      text,                                -- kỳ (tháng) của HĐ gốc bị điều chỉnh / thay thế
    partner_mst         text,
    partner_name        text,
    partner_type        text,                                -- to_chuc | ca_nhan | khong_mst
    item_code           text,
    item_name           text,
    unit                text,
    quantity            numeric(20,4),
    unit_price_vnd      numeric(20,4),
    line_kind           text          NOT NULL,              -- hang_hoa | khuyen_mai | chiet_khau | ghi_chu | dieu_chinh | tong_hd
    kind_from_source    boolean       NOT NULL DEFAULT false,
    tax_category        text          NOT NULL DEFAULT '',
    amount_vnd          numeric(20,2) NOT NULL DEFAULT 0,    -- tiền chưa thuế, có dấu (chiết khấu / điều chỉnh giảm âm)
    vat_vnd             numeric(20,2) NOT NULL DEFAULT 0,
    vat_source          text          NOT NULL,              -- nguon | tinh | tong_hd | khong
    reduced_vat_vnd     numeric(20,2) NOT NULL DEFAULT 0,    -- thuế GTGT được giảm theo NĐ (dòng 8%), ước tính
    discount_vnd        numeric(20,2),
    payment_method      text,
    payment_kind        text,                                -- tien_mat | chuyen_khoan | hon_hop | can_tru | khac | ''
    invoice_total_vnd   numeric(20,2),
    product_code        text,
    product_name        text,
    category_path       text,
    item_type           text,
    has_detail          boolean       NOT NULL,
    flags               text[]        NOT NULL DEFAULT '{}',
    built_at            timestamptz   NOT NULL DEFAULT now(),
    PRIMARY KEY (mst, direction, inv_key, line_no)
);
ALTER TABLE aicat.md_line ADD COLUMN IF NOT EXISTS invoice_type text;   -- gtgt (mẫu 1) | ban_hang (mẫu 2) | … — xem docs/05
CREATE INDEX IF NOT EXISTS ix_md_line_month ON aicat.md_line (mst, period_month, direction);
CREATE INDEX IF NOT EXISTS ix_md_line_product ON aicat.md_line (mst, product_code);

-- Chỉ tiêu chung theo kỳ (tháng / quý), chưa gắn với tờ khai nào. data = JSON các nhóm số liệu (xem docs/05).
CREATE TABLE IF NOT EXISTS aicat.md_period (
    mst        text        NOT NULL,
    kind       text        NOT NULL,                         -- thang | quy
    period     text        NOT NULL,
    data       jsonb       NOT NULL,
    built_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (mst, kind, period)
);

-- Lần dựng master data gần nhất của MST: phạm vi dữ liệu, độ phủ, chất lượng.
CREATE TABLE IF NOT EXISTS aicat.md_build (
    mst        text        PRIMARY KEY,
    built_at   timestamptz NOT NULL DEFAULT now(),
    date_from  date,
    date_to    date,
    invoices   int         NOT NULL,
    lines      int         NOT NULL,
    report     jsonb       NOT NULL
);

INSERT INTO aicat.schema_version (version, note) VALUES (3, 'master data: field thuế của hóa đơn, md_line, md_period, md_build')
ON CONFLICT (version) DO NOTHING;

-- ---------------------------------------------------------------- v4 — Nhãn nghiệp vụ (AI gợi ý, kế toán duyệt)
ALTER TABLE aicat.md_line
    ADD COLUMN IF NOT EXISTS purpose            text,     -- mua vào: mục đích sử dụng
    ADD COLUMN IF NOT EXISTS purpose_status     text,     -- '' | pending | accepted
    ADD COLUMN IF NOT EXISTS industry_group     text,     -- bán ra: nhóm ngành (tỷ lệ % trực tiếp)
    ADD COLUMN IF NOT EXISTS industry_status    text,
    ADD COLUMN IF NOT EXISTS deductible         text,     -- mua vào: co | co_dieu_kien | mot_phan | khong | can_xac_nhan | chua_ro | khong_ap_dung
    ADD COLUMN IF NOT EXISTS deductible_reason  text;

-- Nhãn theo sản phẩm / mặt hàng của 1 MST. Không bị xóa khi dựng lại master data; nhãn đã duyệt không bị AI ghi đè.
CREATE TABLE IF NOT EXISTS aicat.md_label (
    mst         text          NOT NULL,
    kind        text          NOT NULL,                  -- purpose | industry
    key         text          NOT NULL,                  -- sp:{mã SP} | mh:{tên chuẩn hóa|ĐVT} | ncc:{MST}
    id          text          NOT NULL UNIQUE,
    name        text,
    direction   text,                                    -- In | Out
    value       text          NOT NULL,
    reason      text,
    confidence  real,
    source      text          NOT NULL,                  -- ai | heuristic | user
    status      text          NOT NULL,                  -- pending | accepted
    decided_by  text,
    decided_at  timestamptz,
    amount_vnd  numeric(20,2),
    invoices    int,
    created_at  timestamptz   NOT NULL DEFAULT now(),
    updated_at  timestamptz   NOT NULL DEFAULT now(),
    PRIMARY KEY (mst, kind, key)
);

INSERT INTO aicat.schema_version (version, note) VALUES (4, 'master data: nhãn nghiệp vụ md_label + cột nhãn trong md_line')
ON CONFLICT (version) DO NOTHING;
