# Kiểm thử phân quyền Giáo Viên

Frontend: chạy `node node_modules/@angular/cli/bin/ng.js test --watch=false`
trong repository frontend. Kiểm thử kiểm tra ba menu, URL trực tiếp, điều
hướng sau đăng nhập và các nút trên màn hình Học sinh.

Backend: dùng database PostgreSQL trống và riêng cho kiểm thử. Chạy backend
để khởi tạo schema, sau đó chạy `teacher-permissions.fixture.sql` trên
database thử đó. Chạy Node 22:

```bash
node tests/teacher-permissions.integration.mjs http://127.0.0.1:18881
```

URL phải trỏ tới frontend hoặc backend sử dụng database thử. Script đăng
nhập bằng admin được seed trong database trống, yêu cầu đúng hai học kỳ tên
`__teacher_permissions_test__` và `__teacher_permissions_other_semester__`
trước khi ghi dữ liệu. Không chạy trên VPS
hoặc database thật. Script tạo tài khoản, lớp, học sinh, điểm danh, điểm,
phạt và cập nhật quyền; bỏ database thử sau khi kết thúc.

Các trường hợp kiểm tra gồm nhập điểm/sửa thông tin liên hệ trong phạm vi
lớp được phân công dạy (kể cả khi nhiều giáo viên dạy cùng một môn); lọc theo
học kỳ; giữ nguyên lớp, lịch sử nhập học và khen thưởng khi sửa;
từ chối thêm/xóa học sinh, xóa điểm, cấu hình khen thưởng và truy cập ngoài
phạm vi; giữ nguyên quyền quản lý của Manager.
