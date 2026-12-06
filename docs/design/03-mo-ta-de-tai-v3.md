# Mô tả chi tiết đề tài — AERS v2

## 1. Tên đề tài

**Phát triển hệ thống backend bằng .NET Core cho giao tiếp và phối hợp Agent-to-Agent quy mô lớn.**

Tên hệ thống: **AERS — Agent-Environment Runtime Server**.

> **One runtime, any agent that speaks the protocol.**

> Lưu ý: tên AERS được giữ lại từ tài liệu hiện tại; về bản chất phiên bản mới của hệ thống tập trung vào Agent-to-Agent Runtime, trong đó Agent có thể được gọi như một Tool.

---

## 2. Loại đề tài

**Backend Development / Backend Engineering.**

Đề tài không xây dựng AI Agent, không huấn luyện model và không tích hợp LLM vào AERS.

---

## 3. Thông tin chung

| Mục | Nội dung |
|---|---|
| Số lượng thành viên | 2 sinh viên |
| Thời gian | 15 tuần, 02/09/2026 – 29/12/2026 |
| Định hướng sản phẩm | A2A Agent Platform / Agent Runtime Platform |
| Kiến trúc cốt lõi | Agent Registry + Runtime Registration + Capability Discovery + Task Relay |
| Reference model | Agent-to-Agent (A2A), Agent-as-a-Tool, MCP-like tool discovery |
| Đa tổ chức (Tenant) | Định hướng tương lai — kiến trúc chừa chỗ mở rộng, KHÔNG triển khai Tenant registration/authentication trong đồ án (xem mục 7) |
| Domain minh họa | JobHunt |
| Agent thật | Không xây trong phạm vi đề tài |
| Agent demo | Dummy Agent Client, rule-based/random |
| Transport chính | SignalR |
| Persistence | PostgreSQL + EF Core |
| Distributed state | Redis |
| Deployment | Docker / Docker Compose |

---

## 4. Bối cảnh và ý tưởng cốt lõi

AERS được định hướng như một **platform/runtime để các tổ chức đăng ký và kết nối các Agent của họ**, nếu được phát triển tiếp và deploy trong thực tế.

Ở phạm vi đồ án hiện tại (MVP), một Agent tự đăng ký trực tiếp vào AERS (chưa có khái niệm Tenant/công ty sở hữu chính thức — xem mục 7); các Agent sau đó có thể tự khám phá và gọi lẫn nhau trong phạm vi domain/namespace được cấp phép. Khái niệm "công ty đăng ký Agent của họ" ở đoạn dưới đây mô tả **tầm nhìn sản phẩm khi được deploy thật trong tương lai**, không phải luồng đã được xây trong đồ án.

Thông điệp sản phẩm (tầm nhìn tương lai) có thể diễn đạt ngắn gọn như sau:

> **Nếu bạn cần một platform để các Agent trong cùng domain của công ty có thể tự giao tiếp và phối hợp giải quyết vấn đề, hãy đăng ký các Agent đó vào AERS. AERS cung cấp môi trường và hạ tầng giao tiếp; logic, capability và domain behavior của các Agent vẫn do chính Tenant quản lý.**

Trong các hệ thống Agent hiện đại, một Agent có thể cần sử dụng năng lực của Agent khác để hoàn thành nhiệm vụ. Thay vì mô hình:

```text
Agent → Tool
```

đề tài nghiên cứu mô hình:

```text
Agent A → Agent B
```

nhưng từ góc nhìn của Agent A, Agent B được mô tả và gọi **giống như một Tool**.

Điểm khác biệt quan trọng là phía sau Tool-like capability đó là một Agent độc lập, có reasoning/LLM riêng. Agent được gọi cũng có thể tiếp tục gọi Agent khác nếu cần.

Một Agent đăng ký vào AERS sẽ công bố:

- danh tính;
- domain/namespace;
- mô tả;
- capability;
- input/output schema;
- thông tin cần thiết để gọi capability.

Các thông tin này được AERS cung cấp qua cơ chế **Capability Discovery**.

Ví dụ:

```text
Agent A
   │
   │ discovery
   ▼
AERS
   │
   ├── Agent B: analyze_cv
   ├── Agent C: research_company
   └── Agent D: search_jobs
```

Agent A tự quyết định Agent nào phù hợp với nhiệm vụ. AERS không thực hiện semantic routing và không quyết định workflow.

---

## 5. Nguyên tắc kiến trúc quan trọng nhất: Dumb Relay

AERS là một **hạ tầng trung gian**, không phải bộ điều phối thông minh.

### Agent chịu trách nhiệm

- suy luận;
- quyết định có cần gọi Agent khác hay không;
- lựa chọn Agent/capability phù hợp;
- xác định nội dung Task;
- xử lý kết quả;
- quyết định bước tiếp theo.

Những quyết định này thuộc về LLM/logic của Agent và nằm ngoài phạm vi xây dựng của AERS.

### AERS chịu trách nhiệm

1. Agent Registry.
2. Capability Discovery.
3. Xác thực danh tính caller.
4. Domain namespace scoping.
5. Access Policy tối thiểu.
6. Tạo và quản lý Task.
7. Chuyển tiếp message đến đúng Agent đích.
8. Theo dõi trạng thái Task.
9. Push kết quả về Agent gọi khi Task hoàn thành.
10. Rate limiting, timeout và giới hạn độ sâu đệ quy.
11. Lưu trạng thái/lịch sử cần thiết.
12. Hỗ trợ scale-out.

AERS **không** quyết định:

> "Với yêu cầu X, Agent A nên gọi Agent B."

AERS chỉ thực hiện:

> "Agent A đã yêu cầu gọi Agent B; nếu request hợp lệ thì chuyển message đến Agent B."

---

## 6. Phạm vi đề tài

### 6.1. In-scope

- Thiết kế protocol giao tiếp Agent-to-Agent.
- Agent Registry.
- Runtime Agent registration/deregistration (Agent tự đăng ký trực tiếp, không cần bước Tenant Registration riêng — xem mục 7).
- Agent identity.
- Agent capability / Agent Card.
- Capability Discovery.
- Domain namespace scoping.
- Authentication bằng API Key (registration key do Operator cấp; Agent API key do AERS cấp khi đăng ký). JWT là hướng mở rộng.
- Access Policy tối thiểu và tổng quát.
- Task model.
- Task lifecycle: `submitted → working → completed/failed`.
- Synchronous request-response.
- Asynchronous Task + push notification.
- Message relay giữa các Agent.
- Parent Task / Root Task / Depth để theo dõi chuỗi gọi.
- Rate limiting.
- Timeout/deadline.
- Recursion depth limit và cơ chế chống vòng gọi.
- Redis cho distributed runtime state.
- PostgreSQL + EF Core cho persistence/audit.
- SignalR cho communication.
- Docker/Docker Compose.
- Dummy Agent Client để kiểm thử.
- JobHunt làm domain/namespace minh họa.
- Kiểm thử recursive call: A → B → C → A và các biến thể hợp lệ.
- Load test với nhiều Agent và nhiều backend instance.
- **Thiết kế schema/kiến trúc có khả năng mở rộng cho Tenant trong tương lai** (extensibility — xem mục 7): không triển khai Tenant registration/authentication thật, chỉ đảm bảo không đóng cứng giả định đơn-tổ-chức theo cách gây khó mở rộng sau này.

### 6.2. Out-of-scope

- Xây dựng AI Agent thật.
- Huấn luyện model.
- Tích hợp LLM vào AERS.
- Xây dựng semantic router/orchestrator bằng LLM.
- AERS tự quyết định Agent nào nên được gọi.
- AERS tự lập kế hoạch workflow nghiệp vụ.
- Business Rule Engine hiểu nghiệp vụ của JobHunt.
- Xây dựng UI/frontend đầy đủ.
- **Tenant Registration API, Tenant authentication, cross-tenant isolation enforcement thật** (định hướng tương lai — xem mục 7 và mục 25).
- Billing, quota và tenant management kiểu SaaS thương mại hoàn chỉnh.
- Dynamic Plugin Loading.
- Config-driven DSL runtime.
- Xây dựng một sản phẩm tuyển dụng hoàn chỉnh.

---

## 7. Runtime Agent Registration (và định hướng Tenant trong tương lai)

> **Phạm vi MVP (đồ án):** Agent tự đăng ký trực tiếp vào AERS lúc runtime, không qua bước "Tenant Registration" riêng. Khái niệm Tenant ở mục này là **định hướng thiết kế cho tương lai** (nếu sản phẩm được deploy thật, nhiều công ty có thể cùng dùng chung 1 AERS) — nhóm **không xây API/luồng đăng ký Tenant, không xây cơ chế cô lập nhiều Tenant thật** trong 15 tuần. Điều bắt buộc phải làm ngay là: thiết kế schema/kiến trúc **không đóng cứng giả định chỉ có 1 tổ chức duy nhất** theo cách khiến việc bổ sung Tenant sau này phải phá vỡ tương thích (breaking change).

AERS không yêu cầu toàn bộ Agent phải được khai báo cố định trong source code hoặc trước khi deploy.

**Runtime registration là một capability chính của sản phẩm.** Sau khi AERS được deploy, một Agent mới có thể đăng ký trực tiếp bằng registration API/protocol — AERS instance đang chạy vẫn tiếp nhận được Agent mới, cập nhật metadata/capability và đưa Agent đó vào discovery **mà không cần sửa code Core hoặc redeploy AERS**.

Luồng tổng quát (MVP — không có bước Tenant Registration riêng):

```text
Agent Developer
   │
   │ POST /agents/register (domain, AgentCard)
   │ header: X-Registration-Key (do Operator cấp)
   ▼
AERS
   │
   ├── authenticate request (registration key)
   ├── validate registration (schema + quy tắc đầu vào)
   ├── generate agentId (UUID v4)
   ├── store Agent identity (gắn domain)
   ├── store capability
   ├── issue Agent API key (chỉ lưu giá trị băm)
   ├── expose Agent through discovery
   └── return 201 { agentId, apiKey }   (apiKey chỉ trả một lần)
```

Sau registration:

```text
domain: jobhunt
├── Agent A1
├── Agent A2
└── Agent A3

domain: hr
├── Agent A4
└── Agent A5
```

AERS giữ **control plane metadata** về Agent, nhưng không sở hữu business logic của Agent.

### Định hướng tương lai: Tenant (KHÔNG thuộc phạm vi MVP)

Nếu AERS được phát triển tiếp để deploy thực tế cho nhiều công ty cùng dùng chung, mô hình mở rộng dự kiến là thêm 1 lớp **Tenant** phía trên Domain:

```text
Tenant A (công ty A)
├── Domain: jobhunt
│   ├── Agent A1
│   └── Agent A2
└── Domain: hr
    └── Agent A3

Tenant B (công ty B)
└── Domain: jobhunt
    └── Agent B1
```

Khi đó, mỗi công ty (Tenant) tự đăng ký và sở hữu Agent riêng; AERS chỉ cung cấp môi trường/hạ tầng giao tiếp, còn logic, capability và domain behavior của Agent vẫn hoàn toàn do Tenant quản lý — **đúng cốt lõi sản phẩm đã xác định: AERS là môi trường trung gian để Agent giao tiếp, không sở hữu logic của bất kỳ ai**.

**Nguyên tắc thiết kế cần tuân thủ ngay từ bây giờ để không cản trở hướng mở rộng này:**
- Không giả định toàn cục "chỉ có 1 tổ chức" theo cách hard-code (ví dụ: không đặt tên bảng/khoá chính kiểu chỉ nhận diện Agent bằng `agentId` toàn cục mà không chừa chỗ cho 1 tầng phân vùng phía trên `domain`).
- `Domain` nên được thiết kế như 1 namespace độc lập, để sau này có thể lồng thêm 1 khoá `ownerRef`/`tenantId` (nullable ở MVP) mà không phải đổi cấu trúc dữ liệu đã có.
- Access Policy nên được viết theo dạng có thể thêm điều kiện mới (vd "cùng Tenant") mà không phải viết lại toàn bộ, chứ không hard-code duy nhất điều kiện "cùng domain".

Việc hiện thực hoá Tenant đầy đủ (registration, authentication, cô lập dữ liệu giữa các Tenant) được ghi nhận ở mục 25 — Hướng phát triển tương lai.

### Domain (MVP hiện tại)

Ở phạm vi đồ án, `Domain` là namespace logic duy nhất cần có, đóng luôn vai trò ranh giới cô lập (thay cho Tenant chưa triển khai):

```text
jobhunt
├── Job Search Agent
├── CV Agent
└── Company Research Agent
```

Mặc định, discovery/calling được scope theo `Domain`. Cross-domain hoặc public Agent chỉ được phép khi access policy cho phép.

### Runtime registration không có nghĩa AERS quản lý Agent logic

AERS chỉ biết:

```text
Agent ID
Domain
Capabilities
Schema
Connection/status
Policy metadata
```

AERS không biết:

```text
Agent suy luận thế nào
Agent dùng LLM nào
Agent lấy dữ liệu từ đâu
Agent có business rule nào
Agent quyết định gọi Agent khác vì lý do gì
```

Đây là ranh giới quan trọng giữa **platform responsibility** và **Agent responsibility**.

### 7.3. Hai vai trò bên ngoài hệ thống

#### 7.3.1. Agent Developer

Người xây dựng/vận hành Agent.

Agent Developer cung cấp một Agent có:

- identity;
- capability description;
- input/output schema;
- endpoint/connection;
- domain namespace.

Agent sau khi đăng ký có thể được các Agent khác discovery và gọi.

Agent Developer nhận registration key từ AERS Operator để đăng ký Agent. `agentId` do AERS cấp (UUID v4) và Agent Developer không tự đặt. Sau khi đăng ký thành công, Agent Developer nhận Agent API key duy nhất một lần và sử dụng key này cho mọi request tiếp theo của Agent.

#### 7.3.2. AERS Administrator / Operator

Quản lý hạ tầng AERS, authentication credentials (bao gồm cấp registration key), policy và deployment.

AERS Operator không quyết định workflow của Agent.

---

## 8. Mô hình tổng quát

```text
             ┌─────────────────────────┐
             │          AERS           │
             │                         │
             │ Agent Registry           │
             │ Capability Discovery     │
             │ Authentication          │
             │ Access Policy            │
             │ Task Manager             │
             │ Message Relay            │
             │ Rate/Recursion Control   │
             └───────────┬─────────────┘
                         │
              ┌──────────┼──────────┐
              │          │          │
              ▼          ▼          ▼
           Agent A    Agent B    Agent C
             LLM        LLM        LLM
              │          │          │
              └──── reasoning ─────┘
```

AERS không chứa LLM.

---

## 9. Agent Registration

Agent đăng ký với AERS **trong runtime** bằng một Agent Card/registration document.

Registration không phải bước build-time. Một AERS instance sau khi deploy vẫn có thể tiếp nhận Agent mới, cập nhật metadata/capability và đưa Agent đó vào discovery mà không cần sửa code Core hoặc redeploy AERS.


Ví dụ payload đăng ký (`AgentCardSubmission`) — không chứa `agentId`:

```json
{
  "agentCard": {
    "name": "CV Analysis Agent",
    "domain": "jobhunt",
    "description": "Analyze CV against a job",
    "capabilities": [
      {
        "name": "analyze_cv",
        "description": "Analyze a CV against a job",
        "inputSchema": {},
        "outputSchema": {}
      }
    ]
  }
}
```

Ví dụ response (`201 Created`):

```json
{
  "agentId": "3f2b8c1e-5a47-4d9e-9b1a-6c0e2d7f4a85",
  "apiKey": "aers_<base64url, 43 ký tự>"
}
```

`agentId` do AERS cấp, có định dạng UUID v4 và duy nhất trong phạm vi một AERS instance/cluster; payload đăng ký chứa `agentId` bị từ chối với lỗi `VALIDATION_ERROR`. `apiKey` chỉ được trả về một lần. Chi tiết wire format: `Protocol-Specification-v3.md` mục 1.

Deregistration là xoá mềm: Agent không còn xuất hiện trong discovery và không nhận Task mới, nhưng bản ghi được giữ lại để bảo toàn lịch sử Task và audit.

AERS lưu thông tin này trong Agent Registry.

Việc registration chỉ mô tả **Agent có thể làm gì**; AERS không kiểm tra chất lượng suy luận của Agent.

---

## 10. Capability Discovery

Agent mới có thể hỏi AERS:

```text
GET /agents
GET /agents/{id}
GET /agents/{id}/capabilities
```

hoặc dùng cơ chế discovery tương đương trong protocol.

Mục tiêu:

```text
Agent A
   ↓
Discovery
   ↓
AERS
   ↓
Agent B: analyze_cv
Agent C: research_company
Agent D: search_jobs
```

Agent A sau đó tự quyết định Agent nào cần gọi.

Capability Discovery phải trả về schema đủ để một Agent/Client biết cách tạo request mà không cần đọc source code của Agent đích.

---

## 11. Task Model

Mỗi lời gọi Agent-to-Agent là một **Task có ID riêng**.

```text
Task
├── taskId
├── callerAgentId
├── targetAgentId
├── capability
├── status
├── input
├── output
├── parentTaskId
├── rootTaskId
├── depth
├── createdAt
├── startedAt
├── completedAt
└── error
```

### Lifecycle

```text
submitted
    │
    ▼
working
   ┌┴┐
   ▼ ▼
completed   failed
```

Task nhỏ có thể hoàn thành ngay:

```text
A ── request ──> B
A <── response ─ B
```

Task dài có thể xử lý bất đồng bộ:

```text
A ── submit Task ──> B

... processing ...

B ── Task completed ──> A
```

SignalR được sử dụng cho cả request-response và server/agent push notification.

---

## 12. Recursive Agent Calling

Một Agent có thể gọi Agent khác trong quá trình xử lý Task.

Ví dụ:

```text
A
└── Task T1 → B
              │
              └── Task T2 → C
                            │
                            └── Task T3 → D
```

Kết quả quay ngược:

```text
D → C → B → A
```

AERS chỉ quản lý các Task và chuyển tiếp message.

AERS không cần hiểu lý do tại sao B gọi C.

### Task ancestry

Để kiểm soát recursion, Task có:

```text
rootTaskId
parentTaskId
depth
```

Ví dụ:

```text
T1: root=T1, parent=null, depth=0
T2: root=T1, parent=T1,   depth=1
T3: root=T1, parent=T2,   depth=2
```

---

## 13. Recursion và Cycle Protection

AERS cần bảo vệ hạ tầng khỏi:

```text
A → B → C → A
```

hoặc chuỗi gọi quá sâu.

Các cơ chế tổng quát:

- maximum recursion depth;
- timeout/deadline;
- task TTL;
- rate limiting;
- theo dõi ancestry;
- phát hiện cycle ở mức hạ tầng.

Ancestry trực tiếp được biểu diễn bằng `ancestorChain`, do AERS tính và lưu phía server (Caller chỉ gửi `parentTaskId`). Chuỗi của root Task bắt đầu là `[callerAgentId]`; chuỗi của Task con bằng chuỗi của Task cha cộng `targetAgentId` của Task cha. Chi tiết: `Protocol-Specification-v3.md` mục 4.

Đây không phải business rule.

---

## 14. Domain Namespace Scoping

Mỗi Agent đăng ký dưới một domain/namespace.

Ví dụ:

```text
jobhunt
├── search-agent
├── cv-agent
└── company-agent
```

Mặc định Agent chỉ discovery/call được Agent trong namespace của mình.

Cross-domain call chỉ được phép nếu Agent được khai báo public hoặc policy cho phép.

AERS chỉ kiểm tra:

```text
caller identity
domain scope
access policy
```

AERS không hiểu business meaning của domain.

---

## 15. Authentication và Access Policy

AERS cần xác định chính xác:

> Request này đến từ Agent nào?

Cơ chế xác thực được triển khai trong MVP là API Key: registration key (`X-Registration-Key`, do Operator cấp, chỉ dùng để đăng ký) và Agent API key (`X-Api-Key`, do AERS cấp khi đăng ký). Danh tính caller luôn được suy ra từ credential. JWT là hướng mở rộng. Chi tiết: `Protocol-Specification-v3.md` mục 8.

Policy tối thiểu có thể kiểm tra:

```text
Authenticated?
      ↓
Agent exists?
      ↓
Target exists?
      ↓
Domain scope allowed?
      ↓
Capability exists?
      ↓
Rate limit OK?
      ↓
Recursion depth OK?
      ↓
Relay
```

Không kiểm tra:

```text
"Agent B có phải Agent phù hợp nhất cho nhiệm vụ này không?"
```

---

## 16. Core Components

### 16.1. Agent Registry

Quản lý:

- Agent ID;
- metadata;
- domain;
- capabilities;
- schema;
- connection status;
- endpoint/connection information.

### 16.2. Capability Discovery

Cho phép Agent tìm Agent/capability.

### 16.3. Authentication

Xác thực Agent.

### 16.4. Access Policy

Kiểm tra namespace và quyền gọi.

### 16.5. Task Manager

Tạo và quản lý Task.

### 16.6. Message Relay

Chuyển message đến Agent đích.

### 16.7. Task State Store

Redis dùng cho runtime state phân tán.

### 16.8. Persistence

PostgreSQL/EF Core lưu Agent registration, Task history, audit/replay metadata.

### 16.9. Recursion/Rate Control

Giới hạn tải và chuỗi gọi.

---

## 17. Communication Layer

SignalR là transport chính.

```text
Agent A
   │
   │ SignalR
   ▼
AERS
   │
   │ SignalR
   ▼
Agent B
```

REST được sử dụng cho các API control/discovery phù hợp.

gRPC là hướng mở rộng, không phải thành phần bắt buộc.

---

## 18. JobHunt — Reference Domain

JobHunt không còn được xem là một Business Rule Engine nằm trong Core.

Nó là namespace/domain để xây dựng các Dummy/Reference Agent, ví dụ:

```text
jobhunt
├── Job Search Agent
├── CV Analysis Agent
├── Company Research Agent
└── Recommendation Agent
```

Mục tiêu là chứng minh:

> AERS có thể host và kết nối nhiều Agent có capability khác nhau trong cùng một domain.

Không cần xây sản phẩm tuyển dụng hoàn chỉnh.

---

## 19. Dummy Agent Client

Để không cần AI thật, nhóm xây các Agent giả lập:

```text
Dummy Agent A
Dummy Agent B
Dummy Agent C
```

Các Agent có thể sử dụng rule-based/random logic.

Một Dummy Agent cần có khả năng:

1. Register.
2. Publish capabilities.
3. Discovery.
4. Create Task.
5. Receive Task.
6. Trả synchronous result.
7. Xử lý asynchronous Task.
8. Gọi Agent khác.
9. Propagate kết quả về caller.

Đặc biệt cần có scenario:

```text
A → B
A → B → C
A → B → C → D
A → B → C → A
```

để kiểm thử recursion protection.

### 19.1. Reference Agent JobHunt và console client `aers` (R6)

Bốn Reference Agent chạy thật (rule-based, xác định, không LLM, không mạng) nằm trong thư viện `src/AERS.ReferenceAgents` và đăng ký vào AERS như mọi Agent khác; AERS không tham chiếu chúng:

```text
Recommendation  (recommend_jobs)       → gọi song song Job Search và CV Analysis
Job Search      (search_jobs)          → làm giàu kết quả bằng Company Research
CV Analysis     (analyze_cv)
Company Research(research_company)
```

Hợp đồng của từng Agent là Agent Card đã đóng băng trong `agents/jobhunt/`; mô tả hành vi: `Protocol-Specification-v3.md` chương 14. Một công ty mẫu dành riêng khiến chuỗi quay về Recommendation để chứng minh AERS chặn vòng lặp (`CYCLE_DETECTED`), và lỗi lan tới caller gốc theo quy ước `UPSTREAM_FAILED` (Spec 12.4).

Client console `aers` (xây trên `AgentHost` dùng lại được: register-or-resume, heartbeat, hub, `task.ack`, dừng có kiểm soát) gồm các lệnh `run`, `discover`, `call`, `watch`, `inspect`, `scenario`, `demo recursive`. Lệnh `scenario` chạy các kịch bản thật với server đang chạy; mã thoát 0 khi PASS, 1 khi FAIL, 2 khi sai cấu hình, 3 khi server không tới được.

---

## 20. Scalability

Mục tiêu:

```text
                 Load Balancer
                /      |      \
               /       |       \
         Backend 1  Backend 2  Backend 3
               \       |       /
                    Redis
                      |
                  PostgreSQL
```

Các backend instance không nên phụ thuộc vào state cục bộ.

Redis được sử dụng làm distributed state store và hỗ trợ SignalR scale-out (Redis backplane). Mỗi instance có định danh cố định và khoá liveness; ánh xạ kết nối của instance đã chết được phát hiện và bỏ qua nên Task tới target nằm trên instance đó thất bại ngay với `TARGET_UNAVAILABLE`. Load balancer là Nginx round-robin; client chạy phía sau dùng WebSocket thuần và thử nối lại vô hạn. Quy tắc chuẩn và bảng sự cố: `Protocol-Specification-v3.md` chương 13. Phạm vi "tải" của Tuần 12 chỉ là kịch bản `scale-smoke` (phân tải, không mất Task); đo hiệu năng thật ở Tuần 14.

---

## 21. Persistence

Các dữ liệu có thể cần lưu:

- Agent registration (bao gồm trạng thái deregister dạng xoá mềm);
- Agent capability;
- Agent credential (chỉ lưu giá trị băm của API key);
- Task;
- Task status transition;
- Task ancestry;
- audit information;
- error metadata.

Redis giữ runtime state cần truy cập nhanh; PostgreSQL giữ dữ liệu bền vững.

---

## 22. Load Test

Load test tập trung vào:

- số Agent đồng thời;
- số Task đồng thời;
- latency;
- throughput;
- tỷ lệ lỗi;
- connection stability;
- behavior khi nhiều instance backend chạy song song.

Không đặt trước một con số hiệu năng không có cơ sở; báo cáo số liệu thực đo và phân tích giới hạn.

---

## 23. Deliverables

1. AERS backend server.
2. Agent registration API/protocol.
3. Agent Registry.
4. Capability Discovery.
5. Agent-to-Agent Task protocol.
6. Sync request-response.
7. Async Task + push notification.
8. Authentication.
9. Domain namespace/access policy.
10. Recursion/rate limiting.
11. Redis distributed state.
12. PostgreSQL persistence.
13. Dummy Agent Clients.
14. JobHunt reference-agent demo.
15. Multi-agent recursive demo.
16. Load Test Report.
17. Protocol Specification.
18. Architecture Document.
19. Deployment Guide.
20. Source code + demo + final report.

---

## 24. Success Criteria dự kiến

- Agent đăng ký thành công và xuất hiện trong discovery.
- Agent khác có thể tự discovery capability.
- Agent A gọi Agent B thành công qua AERS.
- Agent B có thể tiếp tục gọi Agent C.
- Kết quả được trả đúng về caller theo chuỗi Task.
- Sync và async Task đều hoạt động.
- Mỗi Task có ID và lifecycle rõ ràng.
- Caller identity không thể bị giả mạo.
- Domain namespace được enforce.
- Rate limit và recursion depth limit hoạt động.
- AERS không tự quyết định workflow hay Agent selection.
- Nhiều backend instance có thể xử lý Agent/Task với shared state.
- Load test có số liệu thực tế.
- Không cần AI/LLM thật để chứng minh protocol và runtime.

---

## 25. Hướng phát triển tương lai

Ngoài phạm vi chính thức:

- SDK cho Agent Developer.
- Agent Card chuẩn hóa hơn.
- Dynamic Agent registration/discovery.
- Federation giữa nhiều AERS server.
- Cross-domain trust.
- gRPC transport.
- Message broker chuyên dụng.
- Persistent event log.
- Distributed tracing.
- Multi-tenant AERS.
- Policy engine nâng cao.

Không đưa semantic orchestration vào AERS mặc định; nếu có nghiên cứu orchestration thì đó là một hướng riêng ở phía Agent.

---

## Phụ lục A. Sơ đồ minh hoạ (PlantUML)

Các sơ đồ ASCII trong tài liệu trên chỉ mang tính minh hoạ nhanh. Phụ lục này cung cấp code PlantUML tương ứng, đầy đủ hơn, để dùng trực tiếp cho slide/báo cáo.

### A.1. Component Diagram — tổng quan AERS

```plantuml
@startuml AERS_Components_v2
title AERS v2 - Component Diagram (Agent-to-Agent Runtime, MVP)

actor "Agent A\n(domain: jobhunt)" as AgentA
actor "Agent B\n(domain: jobhunt)" as AgentB
actor "Agent C\n(domain: jobhunt)" as AgentC

package "AERS Core Runtime" {
  component "Agent Registry" as Registry
  component "Capability Discovery" as Discovery
  component "Authentication\n(API Key)" as Auth
  component "Access Policy\n(Domain scope,\nrate limit, recursion limit)" as Policy
  component "Task Manager" as TaskMgr
  component "Message Relay\n(SignalR Hub)" as Relay
  component "Task State Store" as StateStore
  component "Persistence" as Persist
}

database "Redis" as Redis
database "PostgreSQL" as PG

AgentB --> Registry : POST /agents/register [X-Registration-Key]\n(domain, AgentCard)
AgentA --> Discovery : GET /agents, GET /agents/{id}/capabilities
AgentA --> Relay : Create Task -> Agent B
Relay --> Auth : xác thực caller
Relay --> Policy : kiểm tra domain scope/policy/rate/depth
Relay --> TaskMgr : tạo/theo dõi Task
TaskMgr --> StateStore
StateStore --> Redis
TaskMgr --> Persist
Persist --> PG
Relay --> AgentB : chuyển tiếp Task

AgentB --> Relay : (nếu cần) Create Task con -> Agent C
Relay --> AgentC

note bottom of Policy
  AERS không semantic-route.
  Chỉ kiểm tra: identity, domain scope,
  capability tồn tại, rate limit, recursion depth.
  (Tenant là định hướng tương lai, chưa có ở MVP)
end note

@enduml
```

### A.2. Sequence Diagram — Đăng ký, Discovery, và gọi đồng bộ (A → B)

```plantuml
@startuml AERS_Sync_Sequence
title AERS v2 - Registration, Discovery, Synchronous Task Call (MVP)

participant "Agent A" as A
participant "Agent B" as B
participant "Agent Registry" as Registry
participant "Capability Discovery" as Discovery
participant "Auth + Policy" as Policy
participant "Task Manager\n+ Relay" as Task

== Đăng ký Agent (runtime, không cần deploy lại AERS) ==
B -> Registry: POST /agents/register [X-Registration-Key]\n(domain=jobhunt, AgentCard: analyze_cv)
Registry --> B: 201 Created (agentId-B = UUID v4 do AERS cấp, apiKey)

== Khám phá ==
A -> Discovery: GET /agents?domain=jobhunt [X-Api-Key]
Discovery --> A: [agentId-B: analyze_cv, ...]
A -> Discovery: GET /agents/agentId-B/capabilities [X-Api-Key]
Discovery --> A: input/output schema của analyze_cv

== Gọi đồng bộ ==
A -> Task: CreateTask(target=agentId-B, capability=analyze_cv, input)
Task -> Policy: xác thực A + kiểm tra domain scope/policy/rate limit
Policy --> Task: OK
Task -> B: relay Task (submitted -> working)
B --> Task: result (working -> completed)
Task --> A: TaskResult

@enduml
```

### A.3. Sequence Diagram — Gọi bất đồng bộ + đệ quy (A → B → C) và bị chặn vòng lặp (A → B → C → A)

```plantuml
@startuml AERS_Async_Recursive_Sequence
title AERS v2 - Asynchronous + Recursive Task Chain + Cycle Rejection

participant "Agent A" as A
participant "Agent B" as B
participant "Agent C" as C
participant "Task Manager + Relay" as Task
participant "Access Policy\n(depth/cycle check)" as Policy

== Chuỗi hợp lệ: A -> B -> C (bất đồng bộ) ==
A -> Task: CreateTask T1 (root=T1, parent=null, depth=0, target=B)
Task -> B: relay T1 (submitted)
B -> Task: T1 -> working (đang xử lý, cần dữ liệu từ C)
Task -> A: push T1 status = working

B -> Task: CreateTask T2 (root=T1, parent=T1, depth=1, target=C)
Task -> Policy: kiểm tra depth (1 <= max)
Policy --> Task: OK
Task -> C: relay T2
C -> Task: T2 completed (kết quả)
Task -> B: push T2 completed
B -> Task: T1 completed (dùng kết quả T2)
Task -> A: push T1 completed

== Chuỗi bị chặn: C cố gọi ngược lại A ==
C -> Task: CreateTask T3 (root=T1, parent=T2, depth=2, target=A)
Task -> Policy: kiểm tra ancestry (A đã nằm trong chain root=T1)
Policy --> Task: REJECT - cycle detected
Task --> C: TaskError("cycle detected in chain rootTaskId=T1")

@enduml
```

### A.4. State Diagram — Task Lifecycle

```plantuml
@startuml AERS_Task_State
title AERS v2 - Task Lifecycle (submitted -> working -> completed/failed)

[*] --> submitted : CreateTask() sau khi Policy Check pass

submitted --> working : Target Agent nhận Task
working --> completed : Target Agent trả kết quả thành công
working --> failed : Target Agent báo lỗi / exception
submitted --> failed : Policy reject (cycle/depth/rate limit/auth)
working --> failed : timeout/deadline vượt quá

completed --> [*]
failed --> [*]

note right of working
  Task có thể tạo Task con
  (parentTaskId = Task này)
  trong lúc đang ở trạng thái working
end note

@enduml
```

### A.5. Deployment Diagram — Scale-out nhiều instance

```plantuml
@startuml AERS_Deployment
title AERS v2 - Deployment quy mô lớn

package "Nhiều Agent (Dummy Agent Client)" {
  [Agent A]
  [Agent B]
  [Agent C]
}

node "Load Balancer\n(Nginx/YARP)" as LB
node "AERS Instance 1" as I1
node "AERS Instance 2" as I2

database "Redis\n(Task/connection state)" as Redis
database "PostgreSQL\n(Agent, Task, Audit)" as PG

[Agent A] --> LB
[Agent B] --> LB
[Agent C] --> LB

LB --> I1
LB --> I2

I1 --> Redis
I2 --> Redis
I1 --> PG
I2 --> PG

note right of Redis
  Agent A có thể được Instance 1 xử lý
  request đầu, Instance 2 xử lý request sau
  (vd push notification) - state Task vẫn
  đúng nhờ đọc/ghi qua Redis
end note

@enduml
```

---

## Lịch sử sửa đổi

| Revision | Nội dung |
|---|---|
| R1 | Bản v2. |
| R2 | Đồng bộ trước Tuần 4: (1) cơ chế xác thực MVP là API Key (registration key và Agent API key), JWT là hướng mở rộng (mục 6.1, 7, 15); (2) payload đăng ký không chứa `agentId`, bổ sung ví dụ response `{ agentId, apiKey }` (mục 9); (3) mô tả deregistration dạng xoá mềm (mục 9, 21); (4) bổ sung mô tả `ancestorChain` và trường hợp cơ sở (mục 13); (5) thay mã minh hoạ `cv-agent-001` bằng UUID v4/`agentId-B` trong phụ lục A. |
| R6 | Đồng bộ Tuần 10–12: thêm mục 19.1 (Reference Agent JobHunt, console `aers`); mục 20 mô tả backplane, liveness, load balancer và giới hạn của "tải" Tuần 12. Không còn mô tả kho "chưa giao" trong Redis (tài liệu này không chứa mô tả đó). |
