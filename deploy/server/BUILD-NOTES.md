# Ghi chú gói server 1.0.3

Gói chứa đúng hai image Linux amd64: `qlstudy-frontend:1.0.3` và
`qlstudy-backend:1.0.3`. PostgreSQL được sử dụng từ dịch vụ sẵn có trên VPS.

Frontend có sẵn Nginx template và đọc cổng/proxy từ biến môi trường. Backend
không có JWT signing key hoặc connection string trong appsettings; Compose
truyền cấu hình từ `.env` lúc chạy. `.env` không nằm trong hai image.

Readiness endpoint `/api/health/ready` chỉ báo sẵn sàng khi khởi tạo schema
thành công và database có thể kết nối. Frontend healthcheck đi qua Nginx tới
endpoint này. Script khởi động chờ healthcheck và backup PostgreSQL trên host
trước khi chạy API.

Các cảnh báo dependency đã ghi nhận ở mã nguồn hiện tại chưa được sửa trong
gói này: npm audit production có 4 cảnh báo high và 2 moderate ở các package
Angular; NuGet cảnh báo high cho Microsoft.OpenApi 2.0.0 và
SQLitePCLRaw.lib.e_sqlite3 2.1.11. Cần xử lý trước khi công khai production.

Kiểm thử container sử dụng PostgreSQL thử riêng trên loopback. Chưa kết nối
VPS hoặc kiểm thử tải trên cấu hình VPS 1 vCPU/2 GB RAM.

Đã kiểm tra trang chủ, route SPA, đăng nhập và các API chính với hai image;
checksum file image và cú pháp startup script đã được kiểm tra trên Linux.

Bản 1.0.3 cập nhật phân quyền Giáo Viên ở menu, điều hướng và API nhập điểm/
chỉnh sửa hồ sơ. Frontend có 7 kiểm thử đi qua. Kiểm thử API trên database
tạm xác nhận nhập điểm, chỉnh sửa thông tin liên hệ, điểm danh, phạt và từ
chối thao tác ngoài phạm vi; HTTP 403 được trả đúng thay cho lỗi 500 của
ForbidResult trong cơ chế xác thực thủ công hiện có.

Bản 1.0.3 bổ sung lọc theo giáo viên phụ trách lớp (Class.TeacherId) cho
Điểm danh và Học sinh, bao gồm quyền truy cập API và nhập điểm. Bộ kiểm thử
77 yêu cầu API đã đi qua với hai giáo viên cùng môn, giáo viên chưa có lớp,
học sinh thuộc nhiều lớp và hai học kỳ; kiểm tra hồi quy quyền Admin đi qua.
Frontend giữ nguyên mã đã được kiểm thử ở bản 1.0.2.
