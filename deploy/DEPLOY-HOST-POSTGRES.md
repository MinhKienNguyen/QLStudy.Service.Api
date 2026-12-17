# Dùng PostgreSQL 17 đã cài trên VPS

Cấu hình này dành cho server Ubuntu/Linux x64 có PostgreSQL đã được cài bằng
apt và database `qlstudy` đã restore. Chỉ chạy web và API bằng Docker.

API và Nginx dùng `network_mode: host`. Trên Linux, container dùng chung mạng
với host nên API kết nối PostgreSQL qua `127.0.0.1:5432`. API chỉ lắng nghe
`127.0.0.1:8080`; Nginx công khai cổng 80 và chuyển `/api/` vào API. Không cần
đổi PostgreSQL sang lắng nghe trên mọi IP hoặc mở cổng 5432 ra Internet.

Đây là cấu hình khởi đầu cho VPS 1 vCPU, 2 GB RAM; chưa có kết quả kiểm thử tải
trên VPS. API giới hạn RAM 768 MiB, Nginx 128 MiB; có thể chỉnh qua file env.
Log Docker xoay tối đa 3 file x 10 MiB mỗi container; log file API tối đa 7 file
x 10 MiB. PostgreSQL và các dịch vụ host dùng phần RAM còn lại.

## Chuẩn bị

Chép các file sau vào cùng thư mục, ví dụ `/opt/qlstudy`:

- `qlstudy-app-images-1.0.0-linux-amd64.tar`
- `compose.host-postgres.yml`
- `nginx.host-postgres.conf`
- `.env.host-postgres.example`

Kiểm tra dịch vụ và cổng trước khi chạy:

```bash
sudo systemctl status postgresql@17-main --no-pager
sudo ss -ltnp | grep -E ':(80|8080|5432)\b'
```

Cổng 80 cần trống để Nginx container sử dụng. Nếu đã có reverse proxy trên host,
chỉnh `listen 80` trong `nginx.host-postgres.conf` sang một cổng loopback khác,
ví dụ `listen 127.0.0.1:8081`, cập nhật healthcheck của web trong Compose sang
cổng đó, rồi cấu hình reverse proxy trỏ vào cổng mới. Không dừng dịch vụ sẵn có
khi chưa xác định nó đang phục vụ ứng dụng nào.

Backup trước lần khởi động API đầu tiên, vì mã nguồn hiện tự sửa schema và seed
dữ liệu khi khởi động; `SeedExcelOnStartup=false` chỉ tắt import Excel.

```bash
sudo -u postgres pg_dump -d qlstudy -Fc > qlstudy-before-deploy.dump
sudo -u postgres psql -d qlstudy -c 'SELECT count(*) FROM public."Students";'
sudo -u postgres psql -d qlstudy -c 'SELECT count(*) FROM public."Users";'
```

Các số 459 học sinh và 6 user trong thông tin agent là số đã được ghi nhận trước
đó; đối chiếu với kết quả hiện tại trước và sau triển khai.

## Cấu hình và chạy

```bash
cd /opt/qlstudy
docker load --input qlstudy-app-images-1.0.0-linux-amd64.tar
cp .env.host-postgres.example .env.production
nano .env.production
chmod 600 .env.production
```

Đặt `POSTGRES_CONNECTION_STRING` thành thông tin account PostgreSQL đã có trên
server. Dùng tài khoản database của ứng dụng, không dùng tài khoản panel VPS.
Account cần đăng nhập TCP trên loopback theo `pg_hba.conf` và có quyền sửa schema
theo logic khởi động hiện tại. Nếu mật khẩu có ký tự đặc biệt, tuân theo cú pháp
connection string Npgsql và giữ nguyên cách quote của file env.

Đặt `JWT_SECRET` riêng cho production, ví dụ tạo bằng `openssl rand -hex 48`.
Image đã được build lại để không chứa secret trong `appsettings*.json`.
Các giá trị thật chỉ được Compose đọc từ `.env.production` và truyền vào API.

```bash
docker compose --env-file .env.production -f compose.host-postgres.yml config --quiet
docker compose --env-file .env.production -f compose.host-postgres.yml up -d
docker compose --env-file .env.production -f compose.host-postgres.yml ps
docker compose --env-file .env.production -f compose.host-postgres.yml logs --tail=100 api web
curl -I http://127.0.0.1/
```

Mở `http://SERVER_IP` và đăng nhập bằng tài khoản trong database đã restore.
Kiểm tra màn hình học sinh để xác nhận ứng dụng đang sử dụng đúng dữ liệu.
Nếu log có `An error occurred during database migration or seeding`, cần xử lý
lỗi trước khi sử dụng, dù container vẫn có trạng thái Running.

Archive chỉ chứa hai image web/API. Dữ liệu PostgreSQL vẫn do dịch vụ apt trên
VPS quản lý. Xem `BUILD-NOTES.md` để biết các
cảnh báo dependency đã ghi nhận; xử lý trước khi công khai production và đặt
HTTPS khi gắn domain.

## Theo dõi và dừng

```bash
docker stats --no-stream
free -h
df -h /
docker compose --env-file .env.production -f compose.host-postgres.yml down
```

Lệnh down chỉ dừng hai container; không dừng dịch vụ PostgreSQL trên host.
Không thêm `-v` khi cần giữ volume log.

Tài liệu: [Docker host networking](https://docs.docker.com/engine/network/drivers/host/)
và [Docker log rotation](https://docs.docker.com/engine/logging/drivers/json-file/).

## Build lại ở máy local

Chạy từ thư mục `QLStudy.Service.Api`:

```powershell
powershell -ExecutionPolicy Bypass -File .\deploy\build-images.ps1 -Version 1.0.0 -AppOnly
```

Cấu hình Compose, Nginx và luồng host networking đã được kiểm tra trong môi
trường Docker thử với PostgreSQL mới trên loopback: web, SPA, đăng nhập và các
API chính đều thành công. Chưa truy cập VPS hoặc kiểm tra bản database đã
restore trên VPS.
