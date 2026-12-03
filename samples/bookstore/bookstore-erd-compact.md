# bookstore_sample ERD

Generated from **Postgres** `localhost:5432/bookstore_sample`

```mermaid
erDiagram
    publisher ||--o{ book : "book_publisher_id_fkey"
    author ||--o{ book_author : "book_author_author_id_fkey"
    book ||--o{ book_author : "book_author_book_id_fkey"
    book ||--o{ order_line : "order_line_book_id_fkey"
    sales_order ||--o{ order_line : "order_line_order_id_fkey"
    customer ||--o{ sales_order : "sales_order_customer_id_fkey"
    author {
        int32 author_id PK
    }
    book {
        int32 book_id PK
    }
    book_author {
        int32 book_id PK
        int32 author_id PK
    }
    customer {
        uuid customer_id PK
    }
    order_line {
        int64 order_id PK
        int16 line_no PK
    }
    publisher {
        int32 publisher_id PK
    }
    sales_order {
        int64 order_id PK
    }
```
