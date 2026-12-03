# Sypac

Ứng dụng ghi và phát thao tác Roblox, hỗ trợ nhập profile Capys. Profile và bản ghi được lưu trên máy.

## Tải Sypac 2.0.1

- [Sypac.dmg cho Mac Apple Silicon](https://github.com/VuxSussy/Sypac/releases/download/v2.0.1/Sypac.dmg). Mở DMG rồi kéo Sypac vào Applications. Ứng dụng được ký cục bộ.
- [Sypac-Windows-x64.zip cho Windows](https://github.com/VuxSussy/Sypac/releases/download/v2.0.1/Sypac-Windows-x64.zip). Giải nén cả thư mục rồi mở `Sypac.exe`.

## Sử dụng

1. Đặt Roblox ở màn hình chính. Trong **Settings → Pick two corners**, chọn hai góc đối diện của vùng game.
2. Trong **Recorder**, bấm **Record** hoặc **F8** khi Sypac đang được chọn. Chuyển sang Roblox trong ba giây, thực hiện thao tác rồi nhấn **Esc** để lưu. Bạn cũng có thể nhập recording Capys v1 hoặc Loopline v1.
3. Với profile Capys, vào **Configs** để nhập file `Settings/Configs`, chọn map trong **Modes** rồi xem **Actions**. Nếu profile chưa có Action bật sẵn, thêm thao tác trong **Actions**. Mở đúng map trong Roblox trước khi chạy.
4. Bấm **Start** hoặc **F1** ở Sypac rồi chuyển lại Roblox trong ba giây. **F2** trong Roblox tạm dừng hoặc tiếp tục. **Esc** dừng và nhả phím, chuột đang giữ. **F10** ở Sypac phát thử một lượt ở tốc độ gốc.

Actions hỗ trợ đặt unit theo số slot và tọa độ, click, phím, đợi theo mili giây và phát recording đã nhập. Sypac kiểm tra cả danh sách trước khi chạy. Những dòng phụ thuộc nhận diện wave, nâng cấp tự động hoặc xử lý trạng thái trận sẽ báo cần logic bổ sung. **Completed macro runs** đếm số lượt phát hoàn tất. Các ô thắng, thua, challenge và vật phẩm thuộc phần giao diện tham chiếu.

Trên Mac, cấp quyền **Giám sát đầu vào** và **Trợ năng** nếu hệ thống hỏi. **Detection → Capture Roblox region** chụp một ảnh tĩnh và cần quyền **Ghi màn hình**. Bản ghi và profile đã nhập được lưu cục bộ trong thư mục dữ liệu ứng dụng Sypac.

## Đóng gói từ mã nguồn

Trên macOS Apple Silicon, cài Node.js và .NET 10 SDK, rồi chạy:

```sh
npm ci --ignore-scripts
npm run package
```

Gói macOS và Windows x64 được tạo trong `dist/2.0.1/`. Mã bộ ghi và phát từ Loopline nằm trong `Engine/Loopline/`.
