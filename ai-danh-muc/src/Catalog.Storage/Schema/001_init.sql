-- =====================================================================================================
-- Wintech AI Catalog — schema aicat (PostgreSQL + pgvector). Chạy tự động khi API khởi động, chạy lại không sao.
-- {{VEC}} được thay bằng halfvec (pgvector >= 0.7) hoặc vector — không cố định số chiều; cột dim ghi số chiều thực tế.
-- =====================================================================================================
CREATE EXTENSION IF NOT EXISTS vector;
CREATE SCHEMA IF NOT EXISTS aicat;

CREATE TABLE IF NOT EXISTS aicat.schema_version (
    version     int PRIMARY KEY,
    applied_at  timestamptz NOT NULL DEFAULT now(),
    note        text
);

-- ---------------------------------------------------------------- Hóa đơn (cache thay cho file JSON)
-- Hóa đơn đã chuẩn hóa từ mọi nguồn (WinInvoice đầu ra, HĐĐV đầu vào). Khóa: MST bán | mẫu số | ký hiệu | số.
CREATE TABLE IF NOT EXISTS aicat.invoice (
    owner_mst           text        NOT NULL,
    source              text        NOT NULL,              -- wininvoice | hddv
    inv_key             text        NOT NULL,
    direction           text        NOT NULL,              -- Out | In
    inv_date            date        NOT NULL,
    form                text,
    serial              text,
    number              text,
    option              smallint    NOT NULL DEFAULT 0,    -- 0 thường · 1 đc thông tin · 2 đc tăng · 3 đc giảm · 4 thay thế
    cancelled           boolean     NOT NULL DEFAULT false,
    replaces_key        text,
    partner_mst         text,
    partner_name        text,
    partner_address     text,
    partner_individual  boolean     NOT NULL DEFAULT false,
    subtotal_vnd        numeric(20,2),
    total_vnd           numeric(20,2),
    source_ref          text,
    line_count          int         NOT NULL DEFAULT 0,
    fetched_at          timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (owner_mst, source, inv_key)
);
CREATE INDEX IF NOT EXISTS ix_invoice_owner_date ON aicat.invoice (owner_mst, source, inv_date DESC);
CREATE INDEX IF NOT EXISTS ix_invoice_partner    ON aicat.invoice (owner_mst, partner_mst);

CREATE TABLE IF NOT EXISTS aicat.invoice_line (
    owner_mst         text          NOT NULL,
    source            text          NOT NULL,
    inv_key           text          NOT NULL,
    line_no           int           NOT NULL,
    item_code         text,
    item_name         text          NOT NULL,
    unit              text,
    quantity          numeric(20,4),
    unit_price_vnd    numeric(20,4),
    amount_vnd        numeric(20,2),
    vat_rate          numeric(6,2),
    kind              text          NOT NULL,              -- Goods | Promo | Discount | Note | Adjust
    kind_from_source  boolean       NOT NULL DEFAULT false,
    PRIMARY KEY (owner_mst, source, inv_key, line_no),
    FOREIGN KEY (owner_mst, source, inv_key) REFERENCES aicat.invoice ON DELETE CASCADE
);

-- Cửa sổ ngày đã lấy từ nguồn. frozen = cửa sổ đủ cũ → lần sau đọc từ bảng invoice, không gọi lại nguồn.
CREATE TABLE IF NOT EXISTS aicat.fetch_window (
    owner_mst      text        NOT NULL,
    source         text        NOT NULL,
    date_from      date        NOT NULL,
    date_to        date        NOT NULL,
    invoice_count  int         NOT NULL,
    frozen         boolean     NOT NULL,
    fetched_at     timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (owner_mst, source, date_from, date_to)
);

-- Dữ liệu gốc của nguồn (VD chi tiết HĐĐV invoice-detail) — thay thư mục App_Data/hddv_cache.
CREATE TABLE IF NOT EXISTS aicat.invoice_raw (
    owner_mst   text        NOT NULL,
    source      text        NOT NULL,                      -- hddv_detail
    inv_key     text        NOT NULL,
    raw         jsonb       NOT NULL,
    fetched_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (owner_mst, source, inv_key)
);

-- ---------------------------------------------------------------- Danh mục + nhật ký chỉnh sửa
-- Mỗi lần tạo / sửa / hoàn tác là 1 phiên bản; phiên bản lớn nhất là bản hiện tại. Giữ N bản gần nhất để hoàn tác.
CREATE TABLE IF NOT EXISTS aicat.catalog_version (
    mst          text        NOT NULL,
    version      int         NOT NULL,
    created_at   timestamptz NOT NULL DEFAULT now(),
    reason       text        NOT NULL,                     -- generate | incremental | edit | import
    products     int,
    categories   int,
    partners     int,
    data         jsonb       NOT NULL,
    PRIMARY KEY (mst, version)
);

-- Nhật ký chỉnh sửa của người dùng (chỉ thêm, không sửa) — nguồn gốc của bộ nhớ thói quen.
CREATE TABLE IF NOT EXISTS aicat.edit_event (
    id          text        PRIMARY KEY,
    mst         text        NOT NULL,
    at          timestamptz NOT NULL,
    username    text,
    op          text        NOT NULL,
    action      text,
    detail      text,
    payload     jsonb       NOT NULL,
    undone_at   timestamptz
);
CREATE INDEX IF NOT EXISTS ix_edit_event_mst_at ON aicat.edit_event (mst, at);

-- ---------------------------------------------------------------- Vector (BGE-M3) + bộ nhớ Zero-Mem
-- Cache vector theo nội dung, dùng chung mọi MST (vector đã chuẩn hóa độ dài 1).
CREATE TABLE IF NOT EXISTS aicat.embedding (
    model       text        NOT NULL,
    text_hash   bytea       NOT NULL,
    text        text        NOT NULL,
    dim         int,
    embedding   {{VEC}}     NOT NULL,
    created_at  timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (model, text_hash)
);

-- Đơn vị bộ nhớ: mỗi quyết định của người dùng (gộp / tách / đổi tên / chọn nhóm / quy tắc nhóm) + phân cấp thời gian.
CREATE TABLE IF NOT EXISTS aicat.mem_unit (
    mst          text        NOT NULL,
    unit_id      text        NOT NULL,
    kind         text        NOT NULL,
    text         text        NOT NULL,                     -- dòng bằng chứng đưa vào prompt (sinh tất định, không do LLM viết)
    result_name  text,
    result_code  text,
    result_path  text,
    family_key   text,
    axes         text[],
    sentences    text[],
    episode_id   text,                                     -- ngày
    window_id    text,                                     -- phiên sửa
    at           timestamptz,
    username     text,
    edit_id      text,
    dim          int,
    embedding    {{VEC}},                                  -- vector của câu đại diện (tên kết quả)
    indexed_at   timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (mst, unit_id)
);

-- Đồ thị thực thể ↔ đơn vị (trọng số = tần suất thực thể trong các câu của đơn vị / tổng).
CREATE TABLE IF NOT EXISTS aicat.mem_edge (
    mst      text NOT NULL,
    unit_id  text NOT NULL,
    entity   text NOT NULL,                                -- "loại:giá trị", VD head2:ao thun, size:xl, dur:24
    weight   real NOT NULL,
    PRIMARY KEY (mst, unit_id, entity)
);
CREATE INDEX IF NOT EXISTS ix_mem_edge_entity ON aicat.mem_edge (mst, entity);

INSERT INTO aicat.schema_version (version, note) VALUES (1, 'init: invoice cache, catalog versions, edit events, embeddings, Zero-Mem memory')
ON CONFLICT (version) DO NOTHING;
