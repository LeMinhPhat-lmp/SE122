# Tổng quan Component, Diagram & Sản phẩm tham khảo — AERS v2 (Agent-to-Agent)

AERS là môi trường trung gian để các Agent **tự đăng ký, tự khám phá nhau, và gọi nhau như gọi Tool**.

---

## 1. Các Component bắt buộc phải xây dựng

| # | Component | Vai trò | Vì sao cần | Bắt buộc? |
|---|---|---|---|---|
| 1 | **Agent Registry** | Lưu identity, metadata, domain, capability, connection/online status của từng Agent đã đăng ký | Không có sổ đăng ký thì không ai biết Agent nào tồn tại | ✅ Bắt buộc |
| 2 | **Runtime Registration API** (`POST /agents/register`, heartbeat, deregister) | Cho phép Agent tự đăng ký/rút lui **lúc AERS đang chạy**, không cần build/deploy lại server; AERS cấp `agentId` (UUID v4) và Agent API key khi đăng ký; deregister là xoá mềm | Đây là điều kiện tiên quyết để đúng tinh thần "agent tự giao tiếp" | ✅ Bắt buộc |
| 3 | **Capability Discovery** (`GET /agents`, `GET /agents/{id}/capabilities`) | Cho Agent tự tìm ra "hiện có Agent nào, làm được gì, input/output ra sao" | Agent phải tự khám phá được, không được hard-code danh sách Agent khác | ✅ Bắt buộc |
| 4 | **Authentication** (API Key: registration key + Agent API key; JWT là hướng mở rộng) | Xác minh danh tính Agent gọi đến; danh tính caller luôn suy ra từ credential | Không xác thực = không biết ai đang gọi, không chặn được giả mạo | ✅ Bắt buộc |
| 5 | **Access Policy** | Kiểm tra domain namespace scope, capability có tồn tại không, rate limit, giới hạn độ sâu đệ quy | Đây là "luật chơi" duy nhất AERS được phép biết — thuần hạ tầng, **không hiểu nghiệp vụ** | ✅ Bắt buộc |
| 6 | **Task Manager** | Tạo, theo dõi, cập nhật trạng thái Task (`submitted → working → completed/failed`) | Mỗi lời gọi Agent-to-Agent là 1 Task có vòng đời riêng, cần theo dõi được | ✅ Bắt buộc |
| 7 | **Message Relay** (SignalR Hub) | Chuyển tiếp Task/message giữa Agent gọi và Agent đích | Đây là "đường ống" giao tiếp — **AERS chỉ relay, không tự quyết định gọi ai** (nguyên tắc Dumb Relay) | ✅ Bắt buộc |
| 8 | **Recursion/Cycle Protection** | Theo dõi `parentTaskId`/`rootTaskId`/`depth`, chặn vòng lặp gọi vô hạn (A→B→C→A) | Rủi ro kỹ thuật đặc thù của mô hình cho phép Agent gọi đệ quy Agent khác | ✅ Bắt buộc |
| 9 | **Task State Store** (Redis) | Lưu trạng thái Task/kết nối dùng chung giữa nhiều instance backend | Điều kiện để scale nhiều instance mà Task vẫn nhất quán | ✅ Bắt buộc |
| 10 | **Persistence** (PostgreSQL/EF Core) | Lưu Agent, credential (dạng băm), Task, lịch sử trạng thái Task, audit log | Phục vụ audit, debug, và bằng chứng số liệu khi báo cáo | ✅ Bắt buộc |
| 11 | **Reference Agents — JobHunt** (Job Search, CV Analysis, Company Research, Recommendation) | Bốn Agent rule-based xác định (KHÔNG chứa LLM thật) đăng ký vào AERS để minh hoạ; hợp đồng là các Agent Card đóng băng trong `agents/jobhunt/`; Recommendation gọi song song Job Search và CV Analysis, Job Search gọi Company Research | Là "bằng chứng khả dụng" chứng minh AERS chạy đúng trong 1 kịch bản đa Agent thật | ✅ Bắt buộc |
| 12 | **Dummy Agent Client** và **console client `aers`** | Dummy Agent gọi Agent khác qua AERS để kiểm thử/load test; `aers` (xây trên `AgentHost`) chạy Reference Agent, discovery, gọi Task, xem Task, chạy scenario thật và demo đệ quy | Đề tài không xây AI thật — cần cái này để test toàn bộ luồng | ✅ Bắt buộc |
| 13 | **Scaling Layer** (Docker Compose: Nginx, ≥2 instance, Redis backplane, `migrator`; khoá liveness theo instance) | Chạy nhiều bản sao AERS cùng lúc; phát hiện instance chết để không gửi tin vào ánh xạ cũ | Cần để đo và chứng minh khả năng chịu tải nhiều Agent/Task đồng thời | ✅ Bắt buộc (Docker Compose là đủ) |
| 14 | Message Broker (RabbitMQ/Kafka) | Xử lý workload phụ/audit event nếu SignalR không đáp ứng đủ | Không đưa vào đường đi bắt buộc của Task relay nếu SignalR đã đủ | ⚙️ Tuỳ chọn |
| 15 | Observability (Serilog/Prometheus/Grafana/OpenTelemetry) | Giám sát log, đo hiệu năng trực quan | Điểm cộng cho báo cáo, không phải điều kiện "chạy đúng" | ⚙️ Tuỳ chọn |
| 16 | API Gateway/Reverse Proxy (YARP/Nginx), Kubernetes | Định tuyến nhiều instance, orchestration chuyên nghiệp | Docker Compose đã đủ minh hoạ khái niệm ở quy mô đồ án | ⚙️ Tuỳ chọn |

### Ghi chú quan trọng
- Component #5 (Access Policy) và #11 (Reference Agents JobHunt) là **2 thứ tách biệt hoàn toàn** — đây là ranh giới cốt lõi của kiến trúc: Access Policy chỉ kiểm tra hạ tầng (identity, scope, rate limit, depth), **không bao giờ hiểu** "CV này có đủ điều kiện ứng tuyển job này không" — cái đó là việc của Reference Agent, không phải của AERS.
- **Tenant KHÔNG nằm trong danh sách trên** — đây là quyết định có chủ đích (xem `03-mo-ta-de-tai-v3.md` mục 7): Tenant là định hướng tương lai, phạm vi hiện tại chỉ cần Domain namespace. Schema Agent/Domain nên chừa cột mở rộng (`OwnerRef`, nullable) để không cản trở việc thêm Tenant thật sau này.

---

## 2. Diagram mô tả đề tài (PlantUML)

Sáu diagram dưới đây nhìn AERS từ 6 góc độ khác nhau.

### 2.1. Component Diagram — toàn cảnh AERS

```plantuml
@startuml AERS_Components_v2
title AERS v2 - Component Diagram (Agent-to-Agent Runtime)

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

AgentB --> Registry : POST /agents/register\n(domain, AgentCard)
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
  (Tenant là định hướng tương lai, chưa triển khai)
end note

@enduml
```

### 2.2. Sequence Diagram — Đăng ký, Discovery, gọi đồng bộ (A → B)

```plantuml
@startuml AERS_Sync_Sequence
title AERS v2 - Registration, Discovery, Synchronous Task Call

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

### 2.3. Sequence Diagram — Gọi bất đồng bộ + đệ quy, và bị chặn vòng lặp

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

### 2.4. State Diagram — Task Lifecycle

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

### 2.5. Deployment Diagram — Scale-out nhiều instance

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

### 2.6. Class/Interface Diagram — cấu trúc code lõi

```plantuml
@startuml AERS_CoreInterfaces
title AERS v2 - Interface lõi & cách Reference Agent implement

interface IAgentRegistry {
  + Register(agentCardSubmission) : RegisterAgentResult(agentId, apiKey)
  + Deregister(agentId) : void
  + Heartbeat(agentId) : void
  + Get(agentId) : AgentDetail
  + FindByDomain(domain) : List<AgentCard>
}

interface IAgentCardProvider {
  + GetCard(agentId) : AgentCard
  + GetCapabilitySchema(agentId, capability) : JsonSchema
}

interface ITaskManager {
  + CreateTask(caller, target, capability, input, parentTaskId?) : Task
  + UpdateStatus(taskId, status, result?) : void
  + GetTask(taskId) : Task
}

interface IPolicyEngine {
  + Authorize(caller, target, capability) : PolicyResult
  + CheckRateLimit(caller) : bool
  + CheckRecursionDepth(rootTaskId, depth) : bool
  + CheckCycle(rootTaskId, ancestorChain, target) : bool
}

interface IMessageRelay {
  + Send(task) : void
  + PushNotification(taskId, status) : void
}

class TaskOrchestrationHub {
  - registry : IAgentRegistry
  - policy : IPolicyEngine
  - taskManager : ITaskManager
  - relay : IMessageRelay
  + OnCreateTask(request)
  + OnTaskResult(taskId, result)
}

TaskOrchestrationHub --> IAgentRegistry
TaskOrchestrationHub --> IPolicyEngine
TaskOrchestrationHub --> ITaskManager
TaskOrchestrationHub --> IMessageRelay

package "Redis / PostgreSQL Implementation" {
  class RedisTaskStateStore implements ITaskManager
  class PostgresAgentRegistry implements IAgentRegistry
}

package "Reference Agent: JobHunt (bên ngoài AERS, tự vận hành)" {
  class "CV Analysis Agent" as CVAgent
  class "Job Search Agent" as JobAgent
  class "Company Research Agent" as CompanyAgent
}

CVAgent .up.> IAgentCardProvider : công bố AgentCard qua registration
JobAgent .up.> IAgentCardProvider
CompanyAgent .up.> IAgentCardProvider

note bottom of CVAgent
  Logic bên trong các Agent này
  (regex/stub, KHÔNG LLM thật)
  hoàn toàn nằm ngoài AERS —
  AERS không tham chiếu các class này.
end note

@enduml
```

**Vì sao diagram này quan trọng:** `TaskOrchestrationHub` chỉ phụ thuộc vào 4 interface tổng quát, hoàn toàn không biết `CVAgent`/`JobAgent`/`CompanyAgent` là gì — đây là bằng chứng trực quan cho nguyên tắc **Dumb Relay** và tính domain-agnostic của AERS.

`IPolicyEngine.CheckCycle` nhận `ancestorChain` — đường đi tổ tiên trực tiếp theo `parentTaskId`, do AERS tự tính phía server; Agent không tự gửi hay chỉnh sửa giá trị này (chi tiết ngữ nghĩa: `Protocol-Specification-v3.md` mục 4). Chuỗi của root Task bắt đầu là `[callerAgentId]`; chuỗi của Task con bằng chuỗi của Task cha cộng `targetAgentId` của Task cha. Interface trong sơ đồ là mức khái niệm; định nghĩa interface cho triển khai nằm ở `AERS-Design-Diagrams-v3.md` (D5). Từ Tuần 12 có thêm `IInstanceLiveness` (đánh dấu và kiểm tra instance còn sống) dùng cho việc loại ánh xạ kết nối của instance đã chết (Spec chương 13); sơ đồ khái niệm ở trên không thể hiện nó.

---

## 3. Sản phẩm/giao thức tương tự để tham khảo

| Sản phẩm/Khái niệm | Loại | Mô tả ngắn | Điểm tương đồng với AERS | Điểm khác biệt cần lưu ý |
|---|---|---|---|---|
| **[Google Agent2Agent (A2A) Protocol](https://a2a-protocol.org/)** | Protocol (mở, do Linux Foundation quản lý) | Chuẩn hoá cách Agent công bố Agent Card, discovery lẫn nhau, và trao đổi qua Task có lifecycle (`submitted/working/completed/failed`) | **Đây chính là mô hình tham chiếu trực tiếp của AERS** — Agent Card, Task, discovery gần như song song 1-1 với thiết kế AERS | A2A là 1 protocol/spec, không phải 1 server cụ thể — AERS là **1 cách hiện thực hoá cụ thể** tinh thần A2A bằng .NET, có thêm Access Policy/Recursion Protection là phần AERS tự thiết kế thêm |
| **[Model Context Protocol (MCP)](https://modelcontextprotocol.io/specification/2025-06-18)** | Protocol (Anthropic) | Chuẩn hoá cách 1 LLM client khám phá và gọi Tool từ 1 MCP server | Nguồn cảm hứng cho cơ chế Capability Discovery (mô tả input/output schema của 1 capability) | MCP là mô hình **1 client gọi Tool tĩnh**, không có khái niệm Tool tự gọi đệ quy Tool khác, không có Task lifecycle dài hạn/bất đồng bộ như AERS |
| **[OpenAI Agents SDK](https://github.com/openai/openai-agents-python)** (kế thừa Swarm) | SDK (thư viện, không phải backend network) | Cung cấp cơ chế "handoff" — 1 Agent tự chuyển giao (handoff) nhiệm vụ cho Agent chuyên biệt khác | Cùng ý tưởng cốt lõi: Agent tự quyết định khi nào cần "nhường" việc cho Agent khác, không có bộ não trung tâm ép buộc | Khác biệt quan trọng: các Agent trong OpenAI Agents SDK chạy **trong cùng 1 tiến trình/runtime Python**, handoff là lời gọi hàm nội bộ — AERS thiết kế cho các Agent **độc lập, chạy trên hạ tầng riêng, giao tiếp qua mạng**, đúng bài toán "quy mô lớn" của đề tài |
| **[AutoGen](https://github.com/microsoft/autogen) / [LangGraph](https://github.com/langchain-ai/langgraph)** | Framework orchestration đa Agent | Cung cấp 1 "orchestrator" trung tâm (thường có LLM riêng) quyết định thứ tự Agent nào chạy, dữ liệu truyền ra sao | Cùng bài toán nhiều Agent phối hợp | **Đối lập trực tiếp với nguyên tắc Dumb Relay của AERS**: các framework này để chính framework/orchestrator ra quyết định điều phối (có thể có "trí tuệ" ở tầng trung tâm), trong khi AERS **cố tình không làm việc đó** — quyết định gọi ai luôn thuộc về Agent gọi. Nên dùng làm ví dụ đối chiếu khi giải thích vì sao AERS chọn Dumb Relay trong báo cáo |
| **Service Discovery (Consul/Eureka) + Service Mesh (Envoy/Istio)** | Hạ tầng microservice (không phải AI) | Consul/Eureka: registry cho service tự đăng ký/tự khám phá nhau. Envoy/Istio: proxy relay request giữa các service mà không hiểu nghiệp vụ bên trong | Ẩn dụ hạ tầng rất sát 2 nguyên tắc lõi của AERS: **Agent Registry** ≈ Service Registry, **Message Relay (Dumb Relay)** ≈ Sidecar proxy chỉ route, không hiểu payload | Đây là hạ tầng cho microservice thông thường, không có khái niệm Task lifecycle dài hạn, không có Agent Card mô tả "capability kiểu AI", không có recursion depth/cycle protection đặc thù cho lời gọi đệ quy giữa các "bộ não" |
| **[Microsoft.RulesEngine](https://github.com/microsoft/RulesEngine)** | Thư viện .NET | Rule engine JSON-based, thực thi biểu thức điều kiện từ dữ liệu khai báo | Ứng viên cho "Policy Engine nâng cao" ở mục Hướng phát triển tương lai (`03-mo-ta-de-tai-v3.md` mục 25), nếu muốn Access Policy có thể cấu hình thay vì hard-code | Không phải hệ thống Agent-to-Agent, chỉ là công cụ hỗ trợ viết policy linh hoạt hơn |

### Gợi ý thứ tự đọc để hình dung nhanh nhất
1. Đọc **A2A Protocol** trước — đây là mô hình tham chiếu trực tiếp, đọc xong sẽ thấy AERS gần như "dịch" A2A sang 1 server .NET cụ thể.
2. Đọc lướt **MCP** để hiểu rõ hơn phần Capability Discovery (mô tả schema của 1 capability).
3. Đọc **OpenAI Agents SDK (handoffs)** để thấy rõ ranh giới: cùng ý tưởng "agent nhường việc cho agent khác", nhưng khác hẳn về vị trí chạy (cùng tiến trình vs qua mạng) — đây là điểm nên nêu rõ trong báo cáo để làm nổi bật giá trị kỹ thuật riêng của AERS.
4. Đọc **AutoGen/LangGraph** chỉ để hiểu rõ "cái AERS cố tình không làm" (semantic orchestration ở tầng trung tâm) — dùng làm đối trọng giải thích nguyên tắc Dumb Relay.
5. Nếu quen microservice, liên hệ nhanh với **Consul/Envoy** — sẽ thấy 2 nguyên tắc lõi của AERS (Registry + Dumb Relay) không hề mới trong ngành, chỉ là áp dụng cho "Agent" thay vì "service" thông thường.

---

## Lịch sử sửa đổi

| Revision | Nội dung |
|---|---|
| R1 | Bản v2. |
| R2 | Đồng bộ trước Tuần 4: cập nhật mô tả component #2, #4, #10; thay mã minh hoạ `cv-agent-001` bằng `agentId-B` (UUID v4 do AERS cấp); bổ sung header xác thực vào sequence; cập nhật `IAgentRegistry` (kết quả đăng ký gồm `apiKey`, bổ sung `Get`); bổ sung trường hợp cơ sở của `ancestorChain`; sửa tham chiếu tên tệp. |
| R6 | Đồng bộ Tuần 10–12: cập nhật mô tả component #11 (bốn Reference Agent, hợp đồng theo card), #12 (console `aers`), #13 (Nginx, backplane, liveness) và ghi chú `IInstanceLiveness` ở mục 2.6. |
