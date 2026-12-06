# Báo cáo đồng bộ tài liệu — Task T-11 (Tuần 10–12)

**Đề tài:** Phát triển hệ thống backend cho Agent-to-Agent Runtime (AERS)
**Phạm vi:** đưa bộ tài liệu thiết kế khớp với những gì đã xây trong lô gộp Tuần 10 + 11 + 12 (T-01…T-10) và các quyết định đã Accepted.
**Kết quả:** Revision R6 của các tài liệu bên dưới. Tài liệu không liệt kê không thay đổi (Project Charter v3: nội dung ở mức charter không mâu thuẫn với R6).
**Tài liệu liên quan:** `05-decision-log-v3.md` (quyết định), `Protocol-Specification-v3.md` (chuẩn), `docs/week-10-implementation.md` (mã).

## 1. Thay đổi theo từng tệp

| Tệp | Thay đổi | Lý do |
|---|---|---|
| `Protocol-Specification-v3.md` (R3 → R6) | Mục 2.3–2.4: `GET /health` trả `instance`; header `X-Aers-Instance` | Quyết định D12-06 / A88 |
| | Mục 3.1: Policy từ chối không tạo Task; cạnh `submitted → failed` chỉ còn timeout và lỗi dispatch | Giải quyết OD-3; khớp mã (`FailWithTargetUnavailableAsync` ở trạng thái `submitted`) |
| | Mục 6.6: gửi lại dựa trên `acknowledged_at`, quy tắc client (xử lý idempotent, ack sau khi xử lý) | F9, D-ACK |
| | Mục 6.7 (mới): phương thức hub `Whoami` | A88, chẩn đoán, ngoài giao thức Task |
| | Mục 8.4: chốt `X-Api-Key` trên negotiate/transport, không dùng query string | Giải quyết OP-1 |
| | Mục 9.3: bổ sung `Tasks.*`, `Relay`, `Discovery`, `Redis.UseBackplane`, `Instance.*` và ràng buộc kiểm tra khi khởi động | Bảng cấu hình thiếu các tham số đã thêm từ R3 |
| | Mục 9.4: ghi chú lệch so với thứ tự cũ của R2 (rate limit trước khi tra target) và lý do | Yêu cầu T-11; ADR-W8-01 |
| | Mục 11.2, 12.2: `TASK_STATE_CONFLICT`, `UPSTREAM_FAILED`, `CHILD_CALL_FAILED`, `CAPABILITY_NOT_FOUND` phía client | Mã đã dùng trong mã nguồn nhưng chưa nằm trong bảng |
| | Mục 12.4 (mới): quy ước mức Agent `UPSTREAM_FAILED`, ngoại lệ bảo vệ của Job Search | D10-05, D10-09, A78 |
| | Chương 13 (mới): triển khai nhiều instance | A89–A94, D12-01…D12-05 |
| | Chương 14 (mới): hợp đồng Reference Agent theo card đóng băng | A75, D10-09 |
| `05-decision-log-v3.md` (R3 → R6) | Mục 3B: D10-01…D10-09, D11-01, D12-01…D12-08, D-ACK (Approved (uỷ quyền)); ADR Tuần 7–9 ghi là Approved; OD-3, OP-1, OP-2, OP-3 chuyển sang "đã giải quyết"; OP-4 còn mở | Yêu cầu T-11 |
| `AERS-Design-Diagrams-v3.md` (R3 → R6) | D2, D7, D11, D12, D15, D16 cập nhật; thêm D17–D21 | Liveness, backplane, ack, OD-3, Nginx + migrator, đồ thị gọi, demo, relay chéo instance, crash, dừng có kiểm soát |
| `Protocol-Sequence-Diagrams-v3.md` (R3 → R6) | Mục 1 bỏ nguyên nhân Policy khỏi cạnh `submitted → failed`; thêm mục 10 (load balancer, `X-Aers-Instance`, `Whoami`) | OD-3, A88 |
| `01-ke-hoach-15-tuan-v3.md` (R3 → R6) | Mục "Trạng thái thực tế" ghi nhận việc gộp Tuần 10–12 và trạng thái từng tuần | Yêu cầu T-11 |
| `02-tech-stack-v3.md` (R2 → R6) | Backplane (gói NuGet), liveness, Nginx, sơ đồ Compose có `migrator`, Testcontainers với công tắc, scenario runner, script chaos/evidence | Khớp mã |
| `03-mo-ta-de-tai-v3.md` (R2 → R6) | Mục 19.1 (Reference Agent JobHunt, console `aers`); mục 20 (nhiều instance) | Khớp mã |
| `04-tong-quan-component-va-tham-khao-v3.md` (R2 → R6) | Component #11 (bốn Agent), #12 (console), #13 (Nginx, liveness); ghi chú `IInstanceLiveness` | Khớp mã |
| `scripts/docs/check-design-docs.sh` (mới) | Chạy lại các kiểm tra nhất quán của báo cáo T4-00 | Yêu cầu T-11 mục 6 |

Các tệp `02`, `03`, `04` không có bản trong `docs/design/` của kho trước đợt này; bản R6 được thêm vào thư mục đó từ bộ tài liệu chuẩn của dự án (R2) và là bản đầy đủ, không phải bản vá.

## 2. Lệch so với yêu cầu T-11 (cần biết)

1. **`submitted → failed` không bị xoá khỏi state diagram.** T-11 yêu cầu "remove `submitted → failed` per OD-3", nhưng mã vẫn tạo cạnh này khi không relay được tới target lúc dispatch và khi Task quá hạn trước khi `working` (`TaskService`, Spec 3.1). Chỉ nguyên nhân "Policy reject" bị gỡ. Giữ cạnh để tài liệu đúng với mã.
2. **Spec không có R4/R5 riêng.** Bản Spec trong kho dừng ở R3; R6 hợp nhất mọi thay đổi sau R3 (các thay đổi Tuần 8–9 vốn đã nằm trong R3). Bảng sửa đổi ghi rõ điều này.
3. **Thứ tự Policy không đổi so với R3.** Việc "rate limit trước khi tra target" đã có từ R3; R6 chỉ thêm đoạn ghi nhận lệch so với thứ tự R2 và lý do.
4. **Không có khoá Redis nào bị xoá khỏi D7.** Mọi khoá trong D7 đều còn được mã dùng; chỉ các ghi chú "ĐỀ XUẤT" đã chốt bị bỏ và TTL `lastbeat` được sửa thành 24 giờ như Spec.

## 3. Quyết định cần chủ dự án xác nhận

| ID | Nội dung | Trạng thái |
|---|---|---|
| `D12-09` | Giữ cạnh `submitted → failed` trong Spec 3.1 và state diagram D15 cho hai nguyên nhân phát sinh thực tế từ mã (`TaskService.FailWithTargetUnavailableAsync` lúc dispatch thất bại và `TaskTimeoutWorker` khi Task quá hạn trước lúc `working`); chỉ gỡ nguyên nhân Policy reject theo OD-3. | **Adopted R6 — cần chủ dự án xác nhận** |

Toàn bộ các mục còn lại ở `05-decision-log-v3.md` mục 3B (`D10-01…D10-09`, `D11-01`, `D12-01…D12-08`, `D-ACK`) đã được uỷ quyền trước (Approved (uỷ quyền)).

## 4. Vấn đề còn mở và khoảng trống còn lại (liệt kê trung thực)

| Mục | Tình trạng |
|---|---|
| Load test thật | **Chưa có.** `scale-smoke` chỉ chứng minh phân tải và không mất Task; đo hiệu năng ở Tuần 14 |
| Render PlantUML | **Đạt kiểm tra cú pháp (`-checkonly`).** Toàn bộ 43 diagram trong 4 tệp thiết kế đã biên dịch thành công qua `plantuml/plantuml` (PlantUML 1.2026.10, mã thoát 0) |
| `task.invoke` không được gửi lại sau reconnect của target; `task.invoke` đang bay lúc instance chết có thể mất | Giới hạn đã biết, ghi ở Spec 13.5 |
| Instance crash không để lại dấu ngắt kết nối nên target không quay lại thì Task kết thúc bằng `TASK_TIMEOUT` | Giới hạn đã biết, Spec 13.5 |
| OP-4 (xoay vòng key, JWT) | Còn mở, ngoài phạm vi MVP |
| Biên dịch và chạy mã nguồn | Toàn bộ bộ kiểm thử đơn vị (`333/333`), kiểm thử tích hợp Testcontainers (`520/520`), kiểm tra kiến trúc, Compose smoke, failure drill và demo đệ quy đã chạy và đạt trong đợt xác minh (`note/20261206-123103/`; xem `docs/week-10-implementation.md`). Mức 4 giữ trạng thái `PARTIAL` cho T12–T13 do không xuất `AERS_API_LOG` ra tệp |
| Mã của T-06, T-07, T-08 trong kho | Toàn bộ `deploy/`, `src/AERS.AgentConsole/Demo`, `InstanceHeaderMiddleware`, test `IT_W11_*` (`Demo/` và `Recursion/`) và `ArchitectureTests` đều đã có đầy đủ trong kho và được tham chiếu trong `SE122.slnx` |

## 5. Kiểm tra sau đồng bộ (`scripts/docs/check-design-docs.sh docs/design`)

| Hạng mục | Kết quả |
|---|---|
| Khối code fence cân bằng trong mọi tệp | Đạt (8 tệp) |
| Số `@startuml` = `@enduml` trong mọi tệp | Đạt (Design Diagrams: 22; Sequence: 10; Mô tả đề tài: 5; Tổng quan: 6; tổng 43) |
| Toàn bộ khối JSON parse được | Đạt (35 khối: Spec 33, Mô tả đề tài 2) |
| Không còn mô tả kho "chưa giao" của Redis là hành vi hiện tại | Đạt (chỉ còn các câu phủ định trong Spec 6.6 và ADR-W7-02) |
| Kiểm tra cú pháp PlantUML (`plantuml -checkonly`) | Đạt (43/43 diagram biên dịch thành công qua PlantUML 1.2026.10) |
