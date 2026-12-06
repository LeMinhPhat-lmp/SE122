# AERS — Decision Log (Sổ ghi nhận quyết định thiết kế)

**Đề tài:** Phát triển hệ thống backend cho Agent-to-Agent Runtime (AERS)
**Revision:** R6 — đồng bộ Tuần 10–12 (R3 đồng bộ Tuần 7; R2 lập trước Tuần 4). Tài liệu thay thế `05-schema-index-and-decisions.md` (đã chuyển vào `archive/`).
**Mục đích:** tập trung hoá các quyết định thiết kế đã được đưa ra, trạng thái xác nhận, căn cứ và tài liệu chịu ảnh hưởng, nhằm tránh việc quyết định bị phân tán qua nhiều tài liệu.

## 1. Quy ước trạng thái

| Trạng thái | Ý nghĩa |
|---|---|
| **Approved** | Đã được nhóm thống nhất; có hiệu lực bắt buộc đối với triển khai. |
| **Approved (uỷ quyền)** | Nhóm uỷ quyền cho bên soạn thảo đề xuất cách giải quyết; nội dung đề xuất có hiệu lực như Approved cho đến khi có thay đổi. |
| **Adopted R2** | Được đưa vào Revision R2 của bộ tài liệu như mặc định để triển khai Tuần 4; chưa có xác nhận riêng và có thể điều chỉnh bằng một revision sau. |
| **Open** | Chưa quyết định; không được triển khai theo một hướng cụ thể trước khi chốt. |

## 2. Quyết định đã chốt (Approved)

| ID | Quyết định | Căn cứ / Lý do | Tài liệu chịu ảnh hưởng |
|---|---|---|---|
| D-01 | `agentId` là UUID v4 do AERS sinh tại thời điểm đăng ký, duy nhất trong phạm vi một AERS instance/cluster (kể cả khác domain). Agent Developer không tự đặt `agentId`; payload đăng ký chứa `agentId` bị từ chối với `VALIDATION_ERROR`. Wire type là `string`; việc kiểm tra UUID v4 thực hiện ở tầng service (`Guid` + kiểm tra version/variant), không dùng regex trong schema. | Tránh trùng định danh, loại bỏ khả năng giả mạo identity qua payload; tránh hai nơi phải đồng bộ logic định dạng. | Spec 1.2–1.4; Mô tả đề tài 9 |
| D-02 | Toàn bộ schema dùng JSON Schema Draft 2020-12; thư viện validate là `JsonSchema.Net`. | Hỗ trợ Draft 2020-12 đầy đủ hơn các thư viện hướng draft cũ. | Spec; Tech Stack A.3 |
| D-03 | Ba lớp model không đồng nhất: Wire Protocol → Application DTO → Persistence Entity. | Cho phép thay đổi từng lớp độc lập. | Spec (phần mở đầu); Design Diagrams D3, D5 |
| D-04 | Xác thực MVP bằng API Key gồm hai loại credential: registration key (Operator cấp, header `X-Registration-Key`, chỉ cho `POST /agents/register`) và Agent API key (AERS cấp khi đăng ký, header `X-Api-Key`; 256-bit CSPRNG; chỉ lưu SHA-256; trả một lần). `agentId` của caller luôn suy ra từ credential. JWT không triển khai trong MVP. Không có rotate/recover key. | Nhóm uỷ quyền bên soạn thảo giải quyết. Khoảng trống ban đầu: endpoint đăng ký yêu cầu xác thực nhưng Agent chưa có identity, và response chỉ trả `agentId`. Giải pháp tối thiểu, không cần quản lý người dùng/Tenant. | Spec 1.4, 8; Tech Stack A.4; Mô tả đề tài 7, 15 |
| D-05 | Deregistration là xoá mềm (`deregistered_at`). Sau deregister: không còn trong discovery; `GET /agents/{id}` trả 404; không nhận Task mới; credential bị thu hồi; Task đang chạy không bị huỷ cưỡng bức. | Bảo toàn tham chiếu từ Task/Audit; audit phải tồn tại lâu hơn Agent. | Spec 2.2; Tech Stack A.7; Design Diagrams D6, D9 |
| D-06 | Trạng thái online/offline không lưu trong PostgreSQL; suy ra từ Redis key `aers:agent:{id}:alive` (TTL 45 giây, heartbeat 15 giây), không dùng background worker. | Giảm tải ghi DB; TTL tự dọn. | Spec 2.1 |
| D-07 | `ancestorChain_new = ancestorChain_parent + [targetAgentId của parent]`; caller chỉ gửi `parentTaskId`; `ancestorChain` là state phía server. Trường hợp cơ sở (Adopted R2): root Task có `ancestorChain = [callerAgentId]`. | Công thức do nhóm chốt. Trường hợp cơ sở được bổ sung vì nếu root bắt đầu bằng chuỗi rỗng thì vòng A→B→C→A không bị phát hiện (A ∉ `[B, C]`), trái với Success Criteria SC-05. | Spec 4; Sequence Diagrams 3; Design Diagrams D12 |
| D-08 | `Domain` là namespace dạng chuỗi có index; không có bảng `domains`/`tenants`. `ownerRef` là cột nullable giữ chỗ cho Tenant, không có hành vi trong MVP. | Tenant là định hướng tương lai, không thuộc phạm vi 15 tuần. | Mô tả đề tài 7; Tech Stack A.7 |
| D-09 | `PolicyContext.additionalProperties = true` có chủ đích; các schema còn lại `additionalProperties = false`. | Cho phép mở rộng điều kiện policy mà không phá protocol. | Spec 9.1 |
| D-10 | `error.code` là `string` tự do, không enum. | Tránh breaking change khi bổ sung mã. | Spec 12 |
| D-11 | Các tham số vận hành (heartbeat 15/45 giây, rate limit 100/60 giây, max depth 5, timeout 300 giây) cấu hình qua `appsettings`, không hard-code. | Hiệu chỉnh được sau Load Test Tuần 14. | Spec 9.3 |

### Các quyết định của Revision R1 được duy trì

| ID | Quyết định | Tham chiếu |
|---|---|---|
| D-12 | `TaskEnvelope` là discriminated union theo `messageType` (`task.create`, `task.invoke`, `task.result`, `task.status_event`) với trường `payload`; `correlationId` tuỳ chọn. | Spec 6.2 |
| D-13 | `TaskInvocation` là payload riêng AERS → Target Agent; không chứa `ancestorChain`. | Spec 6.3 |
| D-14 | `CycleCheckContext` là model nội bộ, không thuộc wire protocol; kiểm tra ở cấp Agent (`AgentOnly`). | Spec 4 |
| D-15 | Registration response: HTTP 201 (R2 bổ sung `apiKey`). | Spec 1.4 |
| D-16 | Deregistration request body rỗng (`maxProperties: 0`). | Spec 2.2 |
| D-17 | Rate limit: fixed window counter theo `callerAgentId` qua Redis `INCR` + `EXPIRE`; 100 `task.create` / 60 giây. | Spec 10 |
| D-18 | Deadline/timeout chỉ đặt ở `TaskRuntimeState`, không đưa vào `Task`/`TaskInvocation` gửi cho Agent; Redis key `aers:task:{taskId}`; TTL theo `deadlineAt`. | Spec 6.4, 11 |
| D-19 | Cross-domain: dùng `callerDomain`/`targetDomain` trong `PolicyContext`; allowlist cấu hình (`DenyByDefault`). | Spec 9.1, 9.3 |
| D-20 | Audit `eventType` baseline gồm năm loại: `agent.registered`, `agent.deregistered`, `task.created`, `task.status_changed`, `policy.rejected`; heartbeat không ghi audit. | Spec 6.5 |
| D-21 | MVP dùng safety-first waiting semantics; fire-and-forget là giới hạn được chấp nhận. | Spec 4 |

## 3. Quyết định được đưa vào Revision R2 (Adopted R2)

Các mục dưới đây được lập trong quá trình đồng bộ trước Tuần 4. Mỗi mục có thể điều chỉnh bằng một revision sau nếu nhóm không đồng ý.

| ID | Nội dung | Lý do | Tài liệu chịu ảnh hưởng |
|---|---|---|---|
| A1 | `GET /agents/{id}` triển khai từ Tuần 4; response là `AgentDetailResponse { agentCard, runtimeStatus }` (schema mới). | Cần cách quan sát trạng thái online/offline; `AgentCard` có `additionalProperties:false` nên không thể chứa trạng thái runtime. | Spec 1.7; Kế hoạch (Tuần 4–5) |
| A2 | Quyền đọc `GET /agents/{id}`: chính Agent đó, cùng domain, hoặc cặp domain nằm trong allowlist; còn lại `403 DOMAIN_FORBIDDEN`. Thứ tự: 404 trước 403. | Không để lộ dữ liệu cross-domain khi chưa có allowlist (`DenyByDefault`). | Spec 1.8 |
| A3 | Mã lỗi mới `AGENT_ACCESS_FORBIDDEN` (HTTP 403) khi Agent heartbeat/deregister thay Agent khác. | Spec chưa có mã cho tình huống này; `code` là chuỗi mở nên không breaking. | Spec 12.2 |
| A4 | Giới hạn đầu vào đăng ký: `name` 1–200; `domain` `^[a-z0-9][a-z0-9-]{0,63}$` (chuẩn hoá); 1–50 capability; tên capability `^[A-Za-z][A-Za-z0-9_.-]{0,99}$` và duy nhất trong Agent; mỗi schema ≤ 64 KiB và hợp lệ theo Draft 2020-12; body ≤ 1 MiB. | Bảo vệ hạ tầng khỏi payload bất thường; Spec trước đó chưa nêu. | Spec 1.2.1, 9.3 |
| A5 | Đăng ký thành công đánh dấu Agent online ngay; ghi Redis sau commit DB theo nguyên tắc best-effort (lỗi Redis không làm thất bại đăng ký). Heartbeat và `GET /agents/{id}` gặp lỗi Redis trả `500 INTERNAL_ERROR`. | Tránh trạng thái DB đã commit nhưng client nhận lỗi. | Spec 1.4, 2.1 |
| A6 | Heartbeat bỏ qua `timestamp` do client gửi (chỉ kiểm tra định dạng); dùng đồng hồ server. Bổ sung key `aers:agent:{id}:lastbeat` (TTL 24 giờ) để trả `lastHeartbeatAt`. | Không tin đồng hồ client; Spec chưa nêu nơi lưu `lastHeartbeatAt`. | Spec 2.1 |
| A7 | `DELETE /agents/{id}` yêu cầu body rỗng hoặc `{}`; thành công `204`. | Khớp `deregistration-request.schema`. | Spec 2.2 |
| A8 | Migration của Tuần 4 chỉ tạo bảng `agents`, `agent_capabilities`, `agent_credentials`, `audit_events`; `tasks`, `task_status_history` thêm ở Tuần 6. | Tránh dựng schema chưa sử dụng. | `.ai/week-04/week-04-tasks.md` |
| A9 | Migration tự động chỉ ở môi trường Development; môi trường khác áp dụng bằng lệnh riêng. | Tránh nhiều instance migrate đồng thời. | Tech Stack A.7 |
| A10 | Registration key đọc từ cấu hình `Aers:Auth:RegistrationKeys`; so sánh theo thời gian hằng số; ứng dụng từ chối khởi động nếu danh sách rỗng ngoài Development. | Không có "cửa mở" mặc định. | Spec 8.3, 9.3 |
| OD-5 | Bổ sung bước kiểm tra `input` theo `inputSchema` của capability vào thứ tự Policy (sau "Capability exists", trước "Rate limit"), lỗi `VALIDATION_ERROR`. | Phục vụ SC-02 và hợp đồng capability; Spec 9.4 trước đó không liệt kê. | Spec 9.4; Design Diagrams D14 |
| OD-6 | Persistence Entity của Task lưu thêm `ancestorChain` và `deadlineAt`; hai giá trị này không thuộc wire protocol. | Spec đã yêu cầu AERS "tính và lưu" `ancestorChain`; Timeout worker và truy vấn sau khi TTL Redis hết cần dữ liệu bền vững. | Spec 3.2; Design Diagrams D4, D6 |
| OD-7 | Loại bỏ định danh minh hoạ `cv-agent-001` và `agentId` khỏi payload đăng ký trong toàn bộ bộ tài liệu chuẩn. | Nhất quán với D-01. | Mô tả đề tài; Tổng quan component; Sequence Diagrams |
| OD-8 | Thống nhất tham chiếu tên tệp: hậu tố `-v3` là chỉ số bộ tài liệu; protocol giữ nhãn phiên bản `v1.0`. | Tên tệp và nhãn nội dung trước đó không khớp. | Toàn bộ bộ tài liệu |

## 3A. Quyết định Tuần 7–9 (Approved)

Các ADR dưới đây (`.ai/week-07/ADR-decisions`) do Lê Minh Phát (thành viên A) quyết định (gồm 9 tệp: `ADR-W7-01…04`, `ADR-W8-01…04`, `ADR-W9-02`). Các tệp ADR có thể vẫn ghi "Proposed" nhưng quyết định đã được chấp nhận; trong tài liệu này chúng có trạng thái **Approved**. Tài liệu chịu ảnh hưởng: Protocol Specification R3, Sequence Diagrams R3, Design Diagrams R3.

| ADR | Quyết định | Lý do | Tài liệu chịu ảnh hưởng |
|---|---|---|---|
| ADR-W7-01 | `TaskRuntimeState` trong Redis chỉ ghi; PostgreSQL là nguồn sự thật. Ghi sau mỗi commit thắng compare-and-set; lỗi Redis chỉ log. | Tránh hai nguồn sự thật; Redis dùng cho tuần 12 và debug. | Spec 6.4; Design D7 |
| ADR-W7-02 | Không có kho "chưa giao" trong Redis. Thêm `tasks.acknowledged_at` và message `task.ack`; khi Agent nối lại, gửi lại Task terminal chưa ack (ít nhất một lần, tối đa 100 mỗi lần nối). Push chỉ best-effort. | Một nguồn dữ liệu bền vững; client chủ động xác nhận thay vì suy đoán "đã giao". | Spec 3.2, 6.2, 6.6; Design D4, D6, D13 |
| ADR-W7-03 | Mất kết nối target: ghi dấu thời điểm ngắt trong Redis sorted set; sau ân hạn 30 giây mà chưa nối lại, worker fail Task `working` với `TARGET_UNAVAILABLE`. | Target có thể nối lại và vẫn trả kết quả; vẫn không để caller chờ đến hết deadline. | Spec 3.1, 11.2; Design D7, D13 |
| ADR-W7-04 | Chỉ chặn deadline Task con ≤ deadline Task cha (`min(now + timeout, deadline cha)`). | Tránh con sống lâu hơn cha mà không thêm cơ chế huỷ dây chuyền. | Spec 11.1 |
| ADR-W8-01 | Rate limit chạy ngay sau khi caller hợp lệ và trước khi tra target; Redis lỗi thì fail-closed (`INTERNAL_ERROR`, `retryable: true`). | Request bị từ chối sớm không tốn truy vấn DB; fail-closed an toàn hơn cho hạ tầng dùng chung. | Spec 9.4, 10; Design D14 |
| ADR-W8-02 | Không chặn root Task do Agent đang là target của Task `working`; chấp nhận hạn chế, rate limit chặn gián tiếp, audit `task.created` mang cờ `orphanSuspect`. | Không có cách hạ tầng xác minh Agent có bỏ `parentTaskId` hay không; không đưa ngữ nghĩa nghiệp vụ vào AERS. | Spec 6.5 |
| ADR-W8-03 | Deregister publish `agentId` lên Redis pub/sub `{prefix}agent:revoked`; mọi instance subscribe và abort kết nối đang giữ; mọi message còn kiểm tra Agent gửi vẫn active. | Kết nối SignalR có thể sống lâu hơn credential; multi-instance cần thông báo chéo. | Spec 8.5; Design D7, D9 |
| ADR-W8-04 | Log cảnh báo lỗi xác thực có cấu trúc, tối đa một log mỗi 10 giây cho mỗi (địa chỉ, lý do), tối đa 10.000 mục; không ghi DB, không ghi credential. | Chống làm đầy log/DB khi bị tấn công dò key. | Spec 8.5 |
| ADR-W9-02 | Kiểm tra `output` theo `outputSchema` chỉ ghi log cảnh báo; Task vẫn `completed`. | Không biến AERS thành bộ kiểm duyệt kết quả; vẫn có tín hiệu cho vận hành. | Spec (mục 5.2 không đổi) |

Kết quả cho các mục Open: OP-2 — key rate limit chốt là `{prefix}ratelimit:{callerAgentId}:{windowStart}` và ánh xạ kết nối là `{prefix}conn:{agentId}` (đã triển khai Tuần 6). OP-3 — ánh xạ HTTP chốt trong Spec 12.3 (`DEPTH_EXCEEDED`, `CYCLE_DETECTED`, `TASK_STATE_CONFLICT` 409; `TARGET_UNAVAILABLE` 503; `TASK_TIMEOUT` chỉ trong `task.result`).

## 3B. Quyết định lô Tuần 10–12 (Approved (uỷ quyền))

Lê Minh Phát (thành viên A) uỷ quyền cho bên soạn thảo giải quyết mọi lựa chọn của lô gộp Tuần 10 + 11 + 12; toàn bộ nội dung dưới đây có hiệu lực như Approved cho đến khi có revision điều chỉnh. Chi tiết ràng buộc: contract A70–A94 (`week-10/01-shared-contract.md`). Tài liệu chịu ảnh hưởng: Protocol Specification R6, Sequence Diagrams R6, Design Diagrams R6.

| ID | Quyết định | Lý do | Tài liệu chịu ảnh hưởng |
|---|---|---|---|
| D10-01 | Reference Agent nằm trong thư viện `src/AERS.ReferenceAgents` (net10.0), chỉ tham chiếu `AERS.AgentClient`; card trong `agents/jobhunt/*.agent-card.json` là nguồn sự thật, nhúng làm resource. | Giữ server không biết domain; một nơi chứa logic, dùng lại cho console, demo và test. | Spec 14; Design D17 |
| D10-02 | Logic rule-based xác định trên dữ liệu mẫu nhúng; không LLM, không mạng, không ngẫu nhiên, không đồng hồ trong đầu ra. | Test và demo tái lập được. | Spec 14 |
| D10-03 | Chuỗi độ dài bất kỳ: đồ thị JobHunt cho demo thật, kết hợp hành vi `chain` của Dummy Agent cho A→B→C→D→… | Card đóng băng; test độ sâu cần Agent tổng quát. | Design D17, D18 |
| D10-04 | Chu trình JobHunt do công ty mẫu dành riêng `Loopback Industries`: Company Research gọi `recommend_jobs` về Recommendation, AERS từ chối `CYCLE_DETECTED`. | Chu trình xác định, trung thực, nằm trong domain. | Spec 14; Design D18 |
| D10-05 | Lan truyền lỗi: Task con thất bại thì Agent trả `failed` với `UPSTREAM_FAILED` và `details { capability, childCode, childTaskId }`. | Test đọc được nguyên nhân gốc qua chuỗi. | Spec 12.4 |
| D10-06 | Client console `aers` xây trên `AgentHost` dùng lại được (register-or-resume, heartbeat, hub, ack, dừng có kiểm soát). | Một cài đặt vòng đời duy nhất. | Spec 6.6; Mô tả đề tài 19 |
| D10-07 | Scenario runner thật trong `AERS.DummyAgent.Core`, chạy với server đang chạy; exit code theo PASS/FAIL; cấu hình server lấy từ profile demo. | Thay thế dry-run. | Tài liệu demo |
| D10-08 | Demo chạy trong một tiến trình, ghi vết các invocation phía client; cây Task dựng từ dữ liệu `TaskInvocation`, không thêm endpoint REST. | Không đổi spec, không thêm bề mặt tấn công. | Design D18 |
| D10-09 | Card đóng băng thắng bảng schema cũ của contract; Job Search bỏ qua lỗi làm giàu thông thường nhưng không bao giờ nuốt `CYCLE_DETECTED`/`DEPTH_EXCEEDED`. | Card có `additionalProperties:false` và đã được test Tuần 9 dùng; chu trình Loopback phải tới caller gốc. | Spec 12.4, 14 |
| D11-01 | Chứng minh "AERS không orchestrate" bằng test kiến trúc (quét mã nguồn và assembly) cộng test runtime: audit chỉ có các sự kiện relay, mọi `task.created` do một Agent đã nhận `task.invoke` của Task cha tạo ra. | Bằng chứng cơ học cho báo cáo. | Mô tả đề tài 5; test matrix |
| D12-01 | Load balancer Nginx round-robin, client chỉ WebSocket (`SkipNegotiation`), không sticky session. | Đơn giản nhất; chạy được với backplane. | Spec 13.6; Design D16 |
| D12-02 | Scale-out SignalR bằng `Microsoft.AspNetCore.SignalR.StackExchangeRedis`, tiền tố kênh `{KeyPrefix}signalr`, kết nối riêng cho backplane. | Đã có Redis. | Spec 13.1; Tech Stack A.6 |
| D12-03 | Ánh xạ kết nối cũ của instance chết: khoá liveness `{prefix}instance:{id}:alive` (TTL 15 giây, làm mới mỗi 5 giây); ánh xạ của instance không sống bị coi là "không có kết nối". | SignalR bỏ qua âm thầm tin gửi tới connection id chết; cách này khôi phục `TARGET_UNAVAILABLE`. | Spec 13.3; Design D7 |
| D12-04 | Định danh instance cố định theo dịch vụ compose (`aers-1`, `aers-2`), không ngẫu nhiên. | Dọn khi khởi động và liveness cần định danh ổn định. | Spec 13.2 |
| D12-05 | Migration trong compose chạy bằng dịch vụ một lần `migrator` (`API --migrate-only`); các instance khởi động sau. | Không migrate đồng thời (A9). | Spec 13.7; Design D16 |
| D12-06 | Header `X-Aers-Instance` trên mọi response HTTP và phương thức hub `Whoami`. | Bằng chứng phân tải không cần đọc log. | Spec 2.4, 6.7 |
| D12-07 | Test nhiều instance: hai `WebApplicationFactory<Program>` dùng chung PostgreSQL và Redis Testcontainers (trong tiến trình), cộng script chaos bash cho stack compose thật. | Test nhanh kiểu CI và drill thực tế. | Test matrix |
| D12-08 | Phạm vi "tải" của Tuần 12 là scenario `scale-smoke` (20 Agent, 200 Task) chứng minh phân tải và không mất Task; load test thật ở Tuần 14. | Theo kế hoạch. | Kế hoạch Tuần 12, 14 |
| D-ACK | `AgentHost` gửi `task.ack` sau khi kết quả terminal đã được xử lý (trước đó không client nào gửi, kết quả bị gửi lại sau mọi lần nối). | Đóng khoảng trống của Tuần 7. | Spec 6.6; Design D11, D13 |
| D12-09 | **Adopted R6 — cần chủ dự án xác nhận:** giữ cạnh `submitted → failed` cho hai nguyên nhân thực tế trong mã nguồn: (1) lỗi dispatch tới target (`TARGET_UNAVAILABLE`, `retryable: true`) và (2) quá hạn `deadlineAt` trước khi chuyển sang `working` (`TASK_TIMEOUT`, `retryable: false`); chỉ bỏ nguyên nhân Policy reject theo OD-3. | Khớp hành vi thực tế của `TaskService` và `TaskTimeoutWorker`, dù bản T-11 ban đầu nêu "xoá cạnh `submitted → failed`". | Spec 3.1; Design D15; `sync-report-week-12.md` §3 |


## 4. Vấn đề còn mở (Open) và các mục đã giải quyết

### 4.1. Đã giải quyết (ID giữ nguyên)

| ID | Vấn đề | Kết luận (R6) |
|---|---|---|
| OD-3 | Khi Policy từ chối, có tạo Task ở trạng thái `failed` hay không. | **Không tạo Task.** Chỉ trả lỗi cho caller và ghi audit `policy.rejected { errorCode }`. Cạnh `submitted → failed` chỉ còn cho timeout và lỗi dispatch (Spec 3.1, 9.4; Design D15). |
| OP-1 | Cách truyền Agent API key tại bước thiết lập kết nối SignalR. | Header `X-Api-Key` trên request negotiate và transport; không bao giờ ở query string (Spec 8.4). |
| OP-2 | Định dạng key Redis. | `{prefix}ratelimit:{callerAgentId}:{windowStart}`; `{prefix}conn:{agentId}`; thêm `{prefix}instance:{id}:alive` và các kênh `{prefix}signalr*` (Design D7). |
| OP-3 | Ánh xạ HTTP status cho các mã lỗi Task khi phát sinh ở REST. | Chốt ở Spec 12.3 (ADR Tuần 7); không đổi ở R6. |

### 4.2. Còn mở

| ID | Vấn đề | Đề xuất tạm thời | Thời điểm cần chốt |
|---|---|---|---|
| OP-4 | Cơ chế xoay vòng/khôi phục Agent API key; hỗ trợ JWT. | Ngoài phạm vi MVP. | Sau MVP |

Quyết định duy nhất ở R6 cần chủ dự án xác nhận là **D12-09** (giữ cạnh `submitted → failed` cho lỗi dispatch và quá hạn trước `working`, xem `sync-report-week-12.md` §3); toàn bộ các mục còn lại trong mục 3B đã được uỷ quyền.

## 5. Lịch sử sửa đổi

| Revision | Nội dung |
|---|---|
| R2 | Lập tài liệu; hợp nhất các quyết định từ `05-schema-index-and-decisions.md` (archive), Protocol Specification R1 và các quyết định trước Tuần 4; bổ sung các mục Adopted R2 và Open. |
| R3 | Đồng bộ Tuần 7: thêm mục 3A (chín ADR Accepted); cập nhật OP-2 và OP-3. |
| R6 | Đồng bộ Tuần 10–12: thêm mục 3B (D10-01…D10-09, D11-01, D12-01…D12-08, D-ACK, Approved (uỷ quyền)); chuyển các ADR Tuần 7–9 sang trạng thái Approved; OD-3, OP-1, OP-2, OP-3 chuyển sang "đã giải quyết" (mục 4.1), OP-4 còn mở. |
