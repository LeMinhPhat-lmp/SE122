# Tech Stack — AERS v2

**Đề tài:** Phát triển hệ thống backend cho Agent-to-Agent Runtime  
**Hệ thống:** AERS (Agent-Environment Runtime Server)  
**Reference domain:** JobHunt

Nguyên tắc: công nghệ phải phục vụ kiến trúc **Agent Registry → Discovery → Task → Relay**. AERS không chứa LLM và không thực hiện semantic orchestration.

---

## A. Nhóm công nghệ chính

### A.1. Nền tảng

| Công nghệ | Mục đích |
|---|---|
| .NET 8 (LTS) | Runtime chính |
| C# | Ngôn ngữ chính |
| ASP.NET Core Web API | REST API cho registration, discovery, health, administration |
| SignalR | Communication layer giữa Agent ↔ AERS và AERS ↔ Agent |

---

## A.2. Agent-to-Agent Protocol

| Thành phần | Mục đích |
|---|---|
| JSON | Message format |
| Agent Card / Capability document | Mô tả Agent và capability |
| Task envelope | Định danh một lời gọi Agent-to-Agent |
| Task ID | Correlation/identity của từng Task |
| Parent Task ID | Liên kết Task con |
| Root Task ID | Xác định chuỗi gọi ban đầu |
| Depth | Kiểm soát recursion |
| Input/Output Schema | Mô tả contract của capability |
| Status | `submitted`, `working`, `completed`, `failed` |
| Error model | Chuẩn hóa lỗi |
| Correlation ID | Theo dõi message/request |

Protocol có thể tham khảo cách A2A và MCP mô tả Agent/Tool capability, nhưng đề tài không yêu cầu tương thích hoàn toàn với các chuẩn đó. Đặc tả wire-format đầy đủ nằm ở `Protocol-Specification-v3.md` (protocol v1.0, Revision R2).

---

## A.3. Agent Registry & Discovery

| Công nghệ | Mục đích |
|---|---|
| ASP.NET Core REST | Discovery/control API |
| PostgreSQL + EF Core | Persistence cho Agent metadata/capability |
| Redis | Runtime registry/cache, bao gồm trạng thái online/offline qua TTL key theo heartbeat |
| JSON Schema | Mô tả input/output của capability |
| JsonSchema.Net | Thư viện validate JSON Schema Draft 2020-12 (đăng ký/validate Agent Card, schema lồng bên trong capability, `input` theo `inputSchema`) |
| Swagger/OpenAPI | Tài liệu REST API của AERS |

API tối thiểu:

```text
POST /agents/register
POST /agents/{id}/heartbeat
DELETE /agents/{id}

GET /agents
GET /agents/{id}
GET /agents/{id}/capabilities
```

Danh sách endpoint, credential yêu cầu, mã trả về và mã lỗi được chốt tại `Protocol-Specification-v3.md` mục 2.3 và mục 12.

---

## A.4. Authentication & Access Policy

| Công nghệ | Mục đích |
|---|---|
| API Key | Cơ chế xác thực được triển khai trong MVP, gồm hai loại: registration key (`X-Registration-Key`, do Operator cấp, chỉ có hiệu lực với `POST /agents/register`) và Agent API key (`X-Api-Key`, do AERS cấp khi đăng ký, chỉ lưu dạng băm SHA-256) |
| JWT | Hướng mở rộng; không triển khai trong MVP |
| ASP.NET Core Authentication/Authorization | Middleware |
| Policy-based authorization | Domain namespace + access policy |

Chi tiết cơ chế credential: `Protocol-Specification-v3.md` mục 8.

Server kiểm tra:

- caller identity;
- target existence;
- namespace scope (domain);
- capability existence;
- rate limit;
- recursion limit.

**Ghi chú thiết kế (extensibility cho Tenant — định hướng tương lai):** Access Policy được viết theo dạng có thể thêm điều kiện mới (vd "cùng Tenant") sau này mà không phải viết lại toàn bộ, thay vì hard-code duy nhất điều kiện "cùng domain". Xem `03-mo-ta-de-tai-v3.md` mục 7.

Server không quyết định Agent nào phù hợp nhất với nhiệm vụ.

---

## A.5. Task & Message Relay

| Thành phần | Mục đích |
|---|---|
| SignalR Hub | Nhận/gửi message |
| Task Manager | Tạo và theo dõi Task |
| Task State Store | Runtime state |
| Message Relay | Chuyển Task đến Agent đích |
| Push notification | Thông báo Task completed/failed |
| Timeout/deadline | Bảo vệ runtime |

Luồng:

```text
Agent A
   ↓
AERS: Create Task
   ↓
Policy Check
   ↓
Relay
   ↓
Agent B
```

AERS chỉ relay đến target đã được Agent caller xác định; không semantic-route.

**API bổ sung (Task Query):**

```text
GET /tasks/{taskId}
```

Cho phép Agent (chỉ caller hoặc target của chính Task đó) tra cứu lại trạng thái/kết quả một Task đã
tồn tại — dùng để đối chiếu sau khi mất kết nối tạm thời, bổ sung cho cơ chế push qua SignalR chứ không
thay thế. Chi tiết schema/authorization: `Protocol-Specification-v3.md` mục 7.

---

## A.6. Distributed State

| Công nghệ | Mục đích |
|---|---|
| Redis | Task/session/connection runtime state |
| SignalR Redis backplane | Scale-out SignalR giữa các instance; gói NuGet `Microsoft.AspNetCore.SignalR.StackExchangeRedis` (cùng dòng phiên bản `10.0.x`), tiền tố kênh `{KeyPrefix}signalr`, bật bằng `Aers:Redis:UseBackplane` (mặc định `true`) |
| Khoá liveness của instance | `{prefix}instance:{id}:alive` (TTL 15 giây) để phát hiện instance chết và ánh xạ kết nối cũ |
| Docker | Chạy Redis local và toàn bộ stack triển khai |

Các dữ liệu cần tồn tại lâu dài phải được persistence vào PostgreSQL.

---

## A.7. Persistence

| Công nghệ | Mục đích |
|---|---|
| PostgreSQL | Database chính |
| Entity Framework Core | ORM |
| Migration | Version database; tự động áp dụng khi khởi động chỉ ở môi trường Development, các môi trường khác áp dụng bằng lệnh riêng (tránh nhiều instance migrate đồng thời) |
| Index | Agent ID, domain, capability, task ID, root task ID |
| Transaction | Các thao tác persistence cần tính nhất quán |

Dữ liệu chính:

```text
Agent (gắn 1 Domain namespace; schema chừa trường mở rộng nullable, vd `OwnerRef`, cho Tenant trong tương lai)
AgentCapability
AgentCredential (chỉ lưu giá trị băm của API key)
Task
TaskStatusHistory
AuditEvent
```

**Ghi chú thiết kế (xoá mềm):** `Agent` không bị xoá vật lý khi deregister; cột `deregistered_at` được đặt để bảo toàn tham chiếu từ `Task` và `AuditEvent`.

**Ghi chú thiết kế (extensibility cho Tenant — định hướng tương lai):** không xây bảng `Tenant` hay API `POST /tenants/register` riêng ở giai đoạn này. Điều cần làm ngay là thiết kế bảng `Agent`/`Domain` đủ linh hoạt (ví dụ 1 cột nullable `OwnerRef`) để bổ sung Tenant thật sau này mà không phải migrate phá vỡ dữ liệu cũ (xem `03-mo-ta-de-tai-v3.md` mục 7).

---

## A.8. Rate Limiting / Recursion Protection

| Thành phần | Mục đích |
|---|---|
| ASP.NET Core Rate Limiting | Giới hạn request |
| Redis counters | Distributed rate limit |
| Task depth | Giới hạn recursion |
| Parent/Root Task | Theo dõi call chain |
| Timeout/TTL | Ngăn Task tồn tại vô hạn |
| Cycle detection | Phát hiện vòng gọi trong call chain |

Giá trị cấu hình cụ thể (rate limit, max depth, timeout, heartbeat interval...) nằm trong
`Protocol-Specification-v3.md` mục 9.3, được đặt qua `appsettings`, không hard-code.

---

## A.9. Architecture

| Công nghệ / Pattern | Mục đích |
|---|---|
| Clean Architecture | Tách API/Application/Core/Infrastructure |
| Dependency Injection | Loose coupling |
| CQRS/MediatR | Chỉ sử dụng nếu thực sự làm rõ command/query; không bắt buộc cho mọi flow |
| Repository/Unit of Work | Chỉ dùng khi abstraction mang lại giá trị, tránh over-engineering |

Kiến trúc không chứa `JobHuntRuleEngine` trong Core.

---

## A.10. Deployment

| Công nghệ | Mục đích |
|---|---|
| Docker | Containerize AERS |
| Docker Compose | Multi-instance + Redis + PostgreSQL |
| Nginx (`nginx:1.27-alpine`) | Load balancer của stack Compose: round-robin, không sticky session, location của hub không retry upstream; client dùng WebSocket thuần |
| YARP | Phương án thay thế, không dùng trong bản hiện tại |
| Kubernetes | Chỉ là hướng mở rộng nếu còn thời gian |

Ví dụ:

```text
docker-compose
├── migrator        (một lần: API --migrate-only)
├── aers-1          (Aers__Instance__Id=aers-1)
├── aers-2          (Aers__Instance__Id=aers-2)
├── redis
├── postgres
└── lb              (nginx, cổng 8080)
```

Dockerfile nhiều giai đoạn (`dotnet/sdk:10.0` → `aspnet:10.0`, người dùng không phải root, `HEALTHCHECK` trên `/health`). Định danh instance cố định; chi tiết quy tắc nhiều instance: `Protocol-Specification-v3.md` chương 13.

---

## A.11. Testing

| Công nghệ | Mục đích |
|---|---|
| xUnit | Unit test |
| Testcontainers (PostgreSQL, Redis) | Integration test với dịch vụ thật trong container; chỉ chạy khi đặt `AERS_RUN_INTEGRATION_TESTS=1` (test Docker-backed bị skip bằng đúng lý do đó khi không đặt). Test nhiều instance dùng hai `WebApplicationFactory<Program>` chia sẻ một PostgreSQL và một Redis |
| Scenario runner (`AERS.DummyAgent.Core`) và console `aers` | Chạy kịch bản thật với server đang chạy; mã thoát theo PASS/FAIL |
| Script chaos/evidence (bash) | Failover, khởi động lại Redis, tạm dừng PostgreSQL; sinh thư mục bằng chứng `note/<run>/` |
| ASP.NET Core integration testing | API/runtime test |
| .NET Console App | Dummy Agent |
| k6 / NBomber | Có thể dùng cho load test chuyên dụng |

Test scenarios bắt buộc:

```text
Agent registration
Discovery
A → B
A → B → C
A → B → C → A
Sync Task
Async Task
Authentication failure
Domain scope violation
Rate limit
Depth limit
Agent disconnect
Multi-instance
```

---

## B. Có khả năng sử dụng

### B.1. Observability

- Serilog
- OpenTelemetry
- Prometheus
- Grafana
- Seq

### B.2. Message Broker

RabbitMQ/Kafka chỉ sử dụng nếu cần cho workload phụ hoặc event/audit. Không đưa message broker vào đường đi bắt buộc của Task relay nếu SignalR đáp ứng được.

### B.3. Transport mở rộng

- gRPC
- WebSocket thuần

SignalR vẫn là transport chính.

---

## C. Không thuộc phạm vi chính thức

- LLM provider.
- LangChain/LangGraph làm orchestrator cho AERS.
- AI planning engine trong server.
- Semantic router.
- Vector database cho routing.
- Dynamic plugin loading.
- Full multi-tenant SaaS.
- Kubernetes bắt buộc.

---

## D. Kiến trúc tổng quát

```text
                 Agent A
                    │
                    │ SignalR / Protocol
                    ▼
        ┌───────────────────────────────┐
        │              AERS             │
        │                               │
        │ Agent Registry                │
        │ Capability Discovery          │
        │ Authentication               │
        │ Access Policy                │
        │ Task Manager                 │
        │ Message Relay                │
        │ Rate / Recursion Control     │
        └──────────────┬────────────────┘
                       │
                       │ SignalR
                       ▼
                    Agent B
                       │
                       │ may create child Task
                       ▼
                    AERS
                       │
                       ▼
                    Agent C

        Infrastructure:
        Redis + PostgreSQL + Docker
```

---

## Lịch sử sửa đổi

| Revision | Nội dung |
|---|---|
| R1 | Bản v2. |
| R2 | Đồng bộ trước Tuần 4: API Key là cơ chế xác thực của MVP (hai loại credential), JWT chuyển thành hướng mở rộng; bổ sung `JsonSchema.Net`, `AgentCredential`, ghi chú xoá mềm và chính sách migration; cập nhật tham chiếu sang `Protocol-Specification-v3.md`; bổ sung Testcontainers. |
| R6 | Đồng bộ Tuần 10–12: bổ sung SignalR Redis backplane (gói và cấu hình), khoá liveness, Nginx làm load balancer (thay "Nginx/YARP nếu cần"), sơ đồ Compose có `migrator`, cách dùng Testcontainers với công tắc `AERS_RUN_INTEGRATION_TESTS`, scenario runner, console `aers` và script chaos/evidence. |
