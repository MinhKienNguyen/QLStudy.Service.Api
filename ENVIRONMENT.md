# Cấu hình nhạy cảm qua dotenv

Khóa JWT và toàn bộ connection string đã được đưa khỏi `appsettings*.json`.
Các giá trị hiện tại nằm trong `.env`, `.env.Dev`, `.env.Refactor`, `.env.UAT`
tại thư mục gốc `QLStudy.Service.Api` trên máy local.

API đọc `.env` trước, rồi `.env.<ASPNETCORE_ENVIRONMENT>`. Biến môi trường của
tiến trình/container ghi đè hai file đó; tham số dòng lệnh có ưu tiên cao nhất.
Đây là cấu hình nạp lúc khởi động, nên cần restart API sau khi đổi secret.

File dotenv dùng tên khóa .NET với `__` thay cho `:`, ví dụ:

```dotenv
Jwt__SecretKey='YOUR_RANDOM_JWT_KEY'
ConnectionStrings__PostgresConnection='Host=127.0.0.1;Port=5432;Database=qlstudy;Username=YOUR_DB_USER;Password=YOUR_DB_PASSWORD'
ConnectionStrings__SqliteConnection='Data Source=qlstudy.db'
```

Khi lấy source mới, copy `.env.example` thành `.env` và điền giá trị thật.
Nếu dùng Dev, Refactor hoặc UAT, copy template tương ứng thành file dotenv
không có hậu tố `.example`. Môi trường Development dùng `.env` và có thể thêm
`.env.Development` nếu cần override.

API sẽ dừng ngay nếu thiếu khóa JWT có tối thiểu 32 byte UTF-8, hoặc thiếu
connection string cho database provider đang chọn. JWT không còn khóa dự phòng
trong mã nguồn. Có thể tạo khóa bằng `openssl rand -hex 48`.

## Docker và server đang có PostgreSQL

Trên server, file `.env.production` nằm cạnh file Compose. Copy từ
`deploy/.env.host-postgres.example`, điền `POSTGRES_CONNECTION_STRING` của
database đã restore và `JWT_SECRET`. Hai tên này là biến đầu vào của Compose;
Compose ánh xạ sang `ConnectionStrings__PostgresConnection` và `Jwt__SecretKey`
cho container API.

```bash
chmod 600 .env.production
docker compose --env-file .env.production -f compose.host-postgres.yml up -d
```

Dotenv thật không được commit, không nằm trong source archive và không được
đóng vào Docker image/publish output. Các file `*.example` chỉ chứa placeholder
và được giữ trong source để hỗ trợ cấu hình.

Hướng dẫn VPS: [deploy/DEPLOY-HOST-POSTGRES.md](deploy/DEPLOY-HOST-POSTGRES.md).
Thư viện đọc dotenv local: [DotNetEnv](https://github.com/tonerdo/dotnet-env).
