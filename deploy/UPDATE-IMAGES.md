# Cập nhật server bằng hai file image

Mỗi lần build xuất đúng hai file Linux amd64 trong `deploy/out/update-images`:

- `backend-linux-amd64.tar`, chứa `qlstudy-backend:latest`.
- `frontend-linux-amd64.tar`, chứa `qlstudy-frontend:latest` và cấu hình Nginx.

Compose và `.env` được giữ trên server. File image không chứa `.env`, thông tin
kết nối database test hoặc khóa JWT. PostgreSQL vẫn dùng dịch vụ apt trên VPS.

## Build trên máy local

Chạy trong repository backend:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\deploy\build-update-images.ps1
```

Script build từ source hiện tại, xuất cả hai image rồi thay thế hai file của
lần build trước. SHA256 của từng file được in ra cuối lệnh để có thể kiểm tra
sau khi upload bằng `sha256sum` mà không cần chuyển thêm file checksum.

## Cấu hình server một lần

Với server đang dùng `docker-compose.yml` của gói `qlstudy-server-1.0.x`, chạy
trong thư mục triển khai hiện tại:

```bash
cd ~/ql_study
cp .env .env.before-latest
sed -i 's/^APP_VERSION=.*/APP_VERSION=latest/' .env
```

Kiểm tra `.env` đã có dòng `APP_VERSION=latest`. Compose hiện tại sử dụng biến
này cho cả hai image nên không cần thay Compose. Giữ nguyên database, JWT,
cổng và các cấu hình khác. Đây là bước chuyển đổi từ tag phiên bản sang tag
cố định; các lần cập nhật tiếp theo không cần sửa `.env` nữa.

## Mỗi lần cập nhật

Upload đúng hai file mới vào thư mục chứa `docker-compose.yml` và `.env`,
ghi đè hai file image cũ sau khi upload hoàn tất. Chạy:

```bash
cd ~/ql_study
docker load -i backend-linux-amd64.tar &&
docker load -i frontend-linux-amd64.tar &&
docker compose down &&
docker compose up -d --pull never --wait --wait-timeout 120
```

Các lệnh được nối bằng `&&`: nếu file lỗi hoặc nạp image thất bại, container
đang chạy sẽ không bị dừng. Docker bắt buộc phải `load` file `.tar`; chỉ chạy
`down` và `up` không thể tự nạp image. `--pull never` sử dụng image vừa nạp
trên server. `--wait` chờ frontend healthcheck xác nhận API và database sẵn sàng.

```bash
docker compose ps
```

Hai container cần dùng `qlstudy-backend:latest`, `qlstudy-frontend:latest`;
frontend phải có trạng thái `healthy`. Không cần upload lại `.env`, Compose,
`images.sha256` hoặc gọi `start.sh`. `start.sh` dành cho gói đầy đủ có checksum
và backup tự động; chuỗi lệnh cập nhật bằng hai image không tự backup database.
Database và volume log được giữ lại khi dùng `down` như trên.

`latest` là tên cố định cho bản vừa build. Docker vẫn tạo container mới sau
`down` và `up`, ngay cả khi tên image giữ nguyên. Cách này dành cho cập nhật
code với cấu hình triển khai hiện tại; nếu thêm biến môi trường hoặc dịch vụ
mới thì cần cập nhật cấu hình server tương ứng.
