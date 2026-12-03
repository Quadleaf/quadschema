-- Synthetic sample schema for QuadSchema's samples/ folder.
-- Entirely fictional; contains no data. Load it into a disposable
-- PostgreSQL database and run the export commands in samples/README.md.

CREATE SCHEMA bookstore;

CREATE TABLE bookstore.author (
    author_id   integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    full_name   varchar(200) NOT NULL,
    birth_year  smallint,
    created_at  timestamptz  NOT NULL DEFAULT now()
);
COMMENT ON TABLE  bookstore.author IS 'People who write books';
COMMENT ON COLUMN bookstore.author.full_name IS 'Display name as printed on the cover';

CREATE TABLE bookstore.publisher (
    publisher_id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name         varchar(200) NOT NULL UNIQUE,
    country_code char(2)
);

CREATE TABLE bookstore.book (
    book_id      integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    isbn         char(13)      NOT NULL UNIQUE,
    title        varchar(300)  NOT NULL,
    publisher_id integer       NOT NULL REFERENCES bookstore.publisher (publisher_id),
    published_on date,
    list_price   numeric(10,2) NOT NULL CHECK (list_price >= 0),
    is_in_print  boolean       NOT NULL DEFAULT true
);
COMMENT ON TABLE bookstore.book IS 'Catalog of titles the store can sell';
CREATE INDEX ix_book_title ON bookstore.book (title);

CREATE TABLE bookstore.book_author (
    book_id     integer  NOT NULL REFERENCES bookstore.book (book_id),
    author_id   integer  NOT NULL REFERENCES bookstore.author (author_id),
    author_rank smallint NOT NULL DEFAULT 1,
    PRIMARY KEY (book_id, author_id)
);

CREATE TABLE bookstore.customer (
    customer_id uuid         PRIMARY KEY,
    email       varchar(320) NOT NULL UNIQUE,
    joined_on   date         NOT NULL
);

CREATE TABLE bookstore.sales_order (
    order_id    bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    customer_id uuid        NOT NULL REFERENCES bookstore.customer (customer_id),
    ordered_at  timestamptz NOT NULL,
    status      varchar(20) NOT NULL DEFAULT 'open'
);
CREATE INDEX ix_sales_order_customer ON bookstore.sales_order (customer_id, ordered_at);

CREATE TABLE bookstore.order_line (
    order_id   bigint        NOT NULL REFERENCES bookstore.sales_order (order_id),
    line_no    smallint      NOT NULL,
    book_id    integer       NOT NULL REFERENCES bookstore.book (book_id),
    quantity   integer       NOT NULL CHECK (quantity > 0),
    unit_price numeric(10,2) NOT NULL,
    PRIMARY KEY (order_id, line_no)
);

CREATE VIEW bookstore.book_catalog AS
SELECT b.book_id, b.title, p.name AS publisher, b.list_price
FROM bookstore.book b
JOIN bookstore.publisher p ON p.publisher_id = b.publisher_id
WHERE b.is_in_print;
