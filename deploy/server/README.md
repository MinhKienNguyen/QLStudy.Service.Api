# Gói chạy QLStudy trên VPS

Gói này dành cho VPS Ubuntu/Linux x64 đã có Docker Engine, Docker Compose v2
và PostgreSQL 17 cài bằng apt với database `qlstudy` đã restore.

Chỉ có hai image:

- `qlstudy-frontend:1.0.3`: bản build Angular và Nginx, có sẵn cấu hình proxy.
- `qlstudy-backend:1.0.3`: API .NET runtime.

Để những lần cập nhật sau chỉ chuyển hai file image, dùng script
`deploy/build-update-images.ps1` trên local. Đổi `APP_VERSION=latest` trong
`.env` server một lần, rồi mỗi lần upload hai file mới chạy `docker load` cho
cả hai trước khi `docker compose down` và `docker compose up -d --pull never`.
Quy trình này giữ Compose và `.env` hiện tại; không gọi `start.sh` hoặc dùng
`images.sha256` của gói cũ. Xem `deploy/UPDATE-IMAGES.md` trong source backend.

## Đưa lên server và chạy

Giải nén gói vào một thư mục riêng, ví dụ `/opt/qlstudy-release`:

```bash
mkdir -p /opt/qlstudy-release
tar -xzf qlstudy-server-1.0.3-linux-amd64.tar.gz -C /opt/qlstudy-release
cd /opt/qlstudy-release
nano .env
sudo sh ./start.sh
```

Điền username/password PostgreSQL trên VPS trong `POSTGRES_CONNECTION_STRING`.
Account cần quyền đọc/ghi dữ liệu và cập nhật schema theo logic khởi động API.
Khóa `JWT_SECRET` trong file `.env` của gói đã được tạo ngẫu nhiên. Giữ nguyên
khóa này qua các lần cập nhật để tránh mất hiệu lực phiên đăng nhập.

Mặc định web dùng cổng 80, backend chỉ lắng nghe loopback cổng 8080. Nếu cổng
đã bị dùng, đổi `WEB_PORT` hoặc `BACKEND_PORT` trong `.env` rồi chạy lại.
Nếu đổi database hoặc port PostgreSQL, cập nhật cả `BACKUP_DATABASE` và
`BACKUP_POSTGRES_PORT` tương ứng. Các giá trị port/backup trong `.env` để dạng
không quote như mẫu.

`start.sh` kiểm tra cấu hình, checksum image và cổng; backup database bằng
account `postgres` trên host; load hai image rồi khởi động Compose. Script chờ
healthcheck của frontend, backend và kết nối database thành công. Không cần
source code, Dockerfile, npm, .NET SDK hoặc file Nginx rời trên server.

API hiện cập nhật schema và seed dữ liệu lúc khởi động. Backup được tạo trước
khi khởi động container để bảo vệ database đã restore. Khi khởi tạo schema
lỗi, healthcheck trả lỗi và lệnh khởi động không báo hệ thống sẵn sàng.

Mở `http://SERVER_IP` nếu dùng cổng 80. Đăng nhập bằng tài khoản trong database
đã restore. Đặt HTTPS khi gắn domain.

## Quản lý

```bash
docker compose --env-file .env -f docker-compose.yml ps
docker compose --env-file .env -f docker-compose.yml logs --tail=100 -f
docker stats --no-stream
docker compose --env-file .env -f docker-compose.yml down
```

PostgreSQL và dữ liệu của nó vẫn do dịch vụ apt trên VPS quản lý. Giữ lại thư
mục `backups` và không thêm `-v` khi cần giữ volume log.

Gói `.tar.gz` chứa `.env` và khóa JWT: giữ trong nơi riêng và không commit.
File `BUILD-NOTES.md` ghi các cảnh báo dependency còn tồn tại; cần xử lý trước
khi công khai production. Kiểm tra tải trên VPS trước khi cam kết độ ổn định.

## Cập nhật từ bản 1.0.1 hoặc 1.0.2 bằng gói đầy đủ

Giải nén bản 1.0.3 đè lên thư mục đang chứa `docker-compose.yml` sau khi
giữ bản sao `.env` đang sử dụng. Khôi phục `.env` cũ rồi đổi riêng
`APP_VERSION=1.0.3`; giữ nguyên database, `JWT_SECRET`, cổng và các cấu hình
khác. Chạy `sudo sh ./start.sh` trong thư mục đó. Script backup database
trước khi cập nhật hai container; không cần dừng hoặc restore PostgreSQL.

Nếu giải nén sang thư mục mới, dùng `.env` từ bản đang chạy, đổi
`APP_VERSION=1.0.3` và chạy script trong thư mục mới. Compose sử dụng cùng
tên project `qlstudy-production` để cập nhật các container hiện có.

Bản 1.0.3 giới hạn vai trò Giáo Viên còn Điểm danh, Phạt và Học sinh.
Học sinh cho phép nhập điểm và sửa họ tên/điện thoại/email trong phạm vi lớp
được phân công; Giáo Viên không được thêm/xóa học sinh, xóa điểm hoặc cấu
hình khen thưởng. Việc sửa thông tin liên hệ không thay đổi lớp học, trạng
thái nhập học hoặc khen thưởng. Giáo Viên đăng nhập vào trang Điểm danh.
Đăng xuất/đăng nhập lại hoặc tải lại trình duyệt sau khi cập nhật.

Bộ lọc lớp tại Điểm danh và Học sinh chỉ hiển thị lớp có giáo viên phụ trách
đúng tài khoản đang đăng nhập. Danh sách học sinh và quyền nhập điểm/chỉnh sửa
cũng áp dụng phạm vi này, kể cả khi nhiều giáo viên cùng dạy một môn. Học sinh
thuộc nhiều lớp chỉ hiển thị thông tin lớp của giáo viên đó. Quyền Admin giữ
nguyên. Tài khoản giáo viên chưa được phân công lớp sẽ thấy danh sách trống.
