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
        string full_name "Display name as printed on the cover"
        int16 birth_year
        datetime created_at
    }
    book {
        int32 book_id PK
        string isbn
        string title
        int32 publisher_id
        date published_on
        decimal list_price
        boolean is_in_print
    }
    book_author {
        int32 book_id PK
        int32 author_id PK
        int16 author_rank
    }
    customer {
        uuid customer_id PK
        string email
        date joined_on
    }
    order_line {
        int64 order_id PK
        int16 line_no PK
        int32 book_id
        int32 quantity
        decimal unit_price
    }
    publisher {
        int32 publisher_id PK
        string name
        string country_code
    }
    sales_order {
        int64 order_id PK
        uuid customer_id
        datetime ordered_at
        string status
    }
    book_catalog {
        int32 book_id
        string title
        string publisher
        decimal list_price
    }
```
