# Hướng dẫn giám sát AERS

Hướng dẫn này dùng monitoring stack tùy chọn của AERS. Stack không thay đổi cách chạy mặc định; Prometheus scrape trực tiếp các instance trên mạng Docker, còn Grafana, Prometheus và Jaeger UI chỉ bind vào loopback máy chạy Docker.

## Khởi động và dừng

1. Tạo `deploy/.env` từ mẫu và điền các giá trị bắt buộc. Không commit file này:

   ```bash
   cp deploy/.env.example deploy/.env
   ```

   Bắt buộc có `AERS_REGISTRATION_KEY`, `POSTGRES_PASSWORD` và `GRAFANA_ADMIN_PASSWORD`. `REDIS_PASSWORD` được exporter đọc nếu có; Compose hiện cho phép để trống cho đến khi T-05 bật xác thực Redis.

2. Khởi động base stack, cấu hình demo (cần cho demo đệ quy) và monitoring override:

   ```bash
   docker compose --env-file deploy/.env \
     -f deploy/docker-compose.yml \
     -f deploy/docker-compose.demo.yml \
     -f deploy/docker-compose.observability.yml \
     up --build -d
   ```

3. Dừng stack nhưng giữ dữ liệu:

   ```bash
   docker compose --env-file deploy/.env \
     -f deploy/docker-compose.yml \
     -f deploy/docker-compose.demo.yml \
     -f deploy/docker-compose.observability.yml down
   ```

   Xóa cả dữ liệu Prometheus, Grafana và PostgreSQL chỉ khi thực sự muốn bắt đầu lại:

   ```bash
   docker compose --env-file deploy/.env \
     -f deploy/docker-compose.yml \
     -f deploy/docker-compose.demo.yml \
     -f deploy/docker-compose.observability.yml down -v
   ```

   Có thể kiểm tra cấu hình và chạy smoke test bằng `scripts/observability/validate.sh` và `scripts/observability/smoke.sh`. Smoke test dùng demo đệ quy để tạo một trace nhiều span, sau đó tự dừng stack và xóa volume của lần chạy.

## URL

| Thành phần | URL | Ghi chú |
|---|---|---|
| Load balancer AERS | `http://localhost:8080` | API và SignalR; `/metrics` phải trả 404. |
| Grafana | `http://127.0.0.1:3000` | Đăng nhập `admin` bằng `GRAFANA_ADMIN_PASSWORD`; anonymous access tắt. |
| Prometheus | `http://127.0.0.1:9090` | Targets, PromQL và trạng thái alert. |
| Jaeger | `http://127.0.0.1:16686` | Chọn service `aers`, tìm theo trace ID của `RootTaskId`. |

Exporter, Jaeger OTLP và endpoint metrics của AERS không publish port ra host. `/metrics` được scrape trực tiếp trong mạng Docker; không scrape qua load balancer. Các target AERS lấy từ `deploy/observability/targets/aers.json`. Mặc định file chỉ liệt kê `aers-1` và `aers-2`; file-based discovery không tạo target giả cho instance chưa chạy. Khi T-09 thêm instance, công cụ scale cần cập nhật file này cùng cấu hình dịch vụ tương ứng.

## Dashboard AERS overview

| Panel | Bình thường | Khi bất thường |
|---|---|---|
| Instances up | Mỗi instance được cấu hình có giá trị `1`. | Chọn instance lỗi, kiểm tra `/health`, trạng thái container và log ứng dụng; xử lý theo [AersInstanceDown](#aersinstancedown). |
| HTTP request rate | Tăng khi có tải; có thể bằng 0 khi không có client. | Nếu tải dự kiến nhưng bằng 0, kiểm tra load balancer, health và lỗi scrape. |
| HTTP server error ratio | Gần 0; không có ngưỡng SLO được khẳng định ở đây. | Lọc instance và thời gian, đối chiếu log 5xx với trace/task; xem [AersHighServerErrorRate](#aershighservererrorrate). |
| HTTP request p95 latency | Ổn định theo workload; giá trị phụ thuộc môi trường. | So sánh từng instance, sau đó xem dashboard Tasks và tài nguyên hạ tầng trước khi thay đổi cấu hình. |
| Tasks created per second | Phản ánh lưu lượng tạo task; 0 là bình thường khi nhàn rỗi. | Nếu client gửi task nhưng giá trị không tăng, kiểm tra API/policy, metrics scrape và log `task.created`. |
| Terminal tasks per second by status | `completed` và `failed` thay đổi theo workload. | Tăng `failed` bất thường: phân loại theo log `ErrorCode`, task timeout và lỗi relay; không coi mọi task fail là lỗi server. |
| Hub connections by instance | Không âm; thường phân bố giữa các instance đang phục vụ agent. | Một instance về 0 hoặc giảm mạnh: kiểm tra kết nối, Redis backplane và alert [AersHubConnectionsDrop](#aershubconnectionsdrop). |
| Dependency availability | PostgreSQL và Redis có giá trị `1`. | Xác định dependency trong label, kiểm tra health/container/log và kết nối từ AERS; xem [AersDependencyDown](#aersdependencydown). |

## Dashboard AERS tasks

| Panel | Bình thường | Khi bất thường |
|---|---|---|
| Task lifetime histogram | Mật độ tập trung trong khoảng phù hợp với workload; chưa có SLO mặc định. | Chọn thời gian và status, tìm task chậm bằng log/trace; xem percentile và database/target. |
| Task lifetime percentiles | p50 thấp hơn p95; có thể thiếu điểm khi chưa có terminal task. | Nếu p95 tăng kéo dài, kiểm tra các span con, timeout và độ trễ relay; xem [AersTaskLatencyHigh](#aerstasklatencyhigh). |
| Task dispatch histogram | Phần lớn dispatch ngắn; phân bố thay đổi theo tải và tình trạng target. | Đối chiếu lỗi relay, trạng thái agent và độ trễ của hub; tránh kết luận chỉ từ histogram. |
| Task dispatch percentiles | p50/p95 ổn định trong cùng workload. | Tìm instance hoặc khoảng thời gian có đuôi dài; kiểm tra connectivity và relay failures. |
| Task depth distribution | Độ sâu phù hợp với chuỗi gọi; task root nằm ở depth 0. | Độ sâu tăng khác thường: kiểm tra policy `MaxRecursionDepth` và trace của chuỗi task. |
| Policy rejections by code | Có thể xuất hiện từ chối nghiệp vụ dự kiến; mã lỗi nằm trong tập đóng của ứng dụng. | Phân loại theo `code`, xác nhận client/policy có chủ đích; không xử lý như 5xx mặc định. |
| Task timeouts per second | 0 hoặc rất thấp trong workload bình thường. | Kiểm tra deadline, target có hoạt động, lỗi phụ thuộc và trace; xem [AersTaskTimeoutsRising](#aerstasktimeoutsrising). |
| Result redeliveries per second | Thường 0; có thể tăng khi agent reconnect/chưa ack kết quả. | Kiểm tra reconnect, ack và log `task.redelivered`; xác nhận agent cuối cùng xử lý kết quả. |
| Active tasks by status | Số lượng thay đổi theo tải và trở về thấp sau khi task kết thúc. | Nếu `working` không giảm, truy vấn task theo thời gian và xem [AersActiveTasksStuck](#aersactivetasksstuck). |

## Dashboard AERS infrastructure

| Panel | Bình thường | Khi bất thường |
|---|---|---|
| Container CPU cores | Dao động theo request; cAdvisor có một chuỗi cho mỗi container. | Xác định container dẫn đầu và đối chiếu request rate, latency, GC và log. |
| Container working-set memory | Tương đối ổn định sau warm-up; giá trị phụ thuộc giới hạn máy. | Kiểm tra container nào tăng liên tục, GC heap, PostgreSQL và dung lượng host trước khi tăng giới hạn. |
| Container network throughput | Thay đổi theo request, relay, backplane và scrape. | Xác định container/chiều truyền tăng bất thường; kiểm tra reconnect storm hoặc lưu lượng phụ thuộc. |
| Redis operations per second | Theo heartbeat, state, rate limit và SignalR backplane; thấp khi nhàn rỗi. | Đối chiếu số kết nối, hub, task và lỗi Redis; kiểm tra cấu hình backplane. |
| Redis memory | Ổn định theo key/TTL và workload. | Kiểm tra xu hướng memory, TTL/key growth và giới hạn container; không xóa dữ liệu tùy tiện. |
| PostgreSQL connections by state | Số kết nối hoạt động thấp hơn khả năng pool/DB và biến thiên theo tải. | Kiểm tra connection pool, query đang chạy, lock và lỗi health; không tăng pool trước khi xác định nguyên nhân. |
| PostgreSQL transactions | Commit thường chiếm đa số; rollback cần được giải thích theo workload. | Đối chiếu audit/error logs và lỗi transaction; rollback đơn lẻ không đồng nghĩa sự cố. |
| .NET GC collections | Tăng theo allocation và GC generation; không có ngưỡng cố định. | So sánh với CPU, heap và request rate; tìm allocation pressure trước khi đổi GC settings. |
| .NET GC heap size | Dao động và có thể giữ memory sau collection. | Xem xu hướng dài hạn và working set cùng lúc; heap tăng liên tục cần profiling. |
| .NET thread pool queue and threads | Queue thường gần 0; thread count thích ứng workload. | Queue tăng kéo dài: kiểm tra blocking, downstream latency và CPU saturation. |

Các panel hạ tầng dùng exporter metrics và cAdvisor; chúng không phải metric AERS. Biến `$instance` lọc các series ứng dụng có nhãn instance; exporter/container series được đọc theo nhãn riêng của exporter.

## Từ log đến trace đến metric cho một task lỗi

1. Lấy `CorrelationId` từ response `X-Correlation-Id` hoặc log của request; lấy `RootTaskId` và `TaskId` từ log scope. Không nhầm correlation ID của HTTP request với ID của cây task.
2. Tìm log có cùng `CorrelationId` hoặc `RootTaskId`, giới hạn theo instance và thời gian:

   ```bash
   docker compose --env-file deploy/.env -f deploy/docker-compose.yml logs --since=15m aers-1 aers-2 \
     | jq --arg correlation "$CORRELATION_ID" --arg root "$ROOT_TASK_ID" \
       'select(.CorrelationId == $correlation or .RootTaskId == $root)'
   ```

   Log JSON không chứa payload hoặc credential. Ghi lại `TaskId`, `ErrorCode`, `Depth` và `InstanceId`.

3. Trace ID bằng `RootTaskId` bỏ dấu gạch nối. Mở Jaeger, chọn service `aers`, dán trace ID để xem `task.create`, `task.dispatch`, `task.result` và `task.lifetime`. So sánh span/task theo depth và instance. Span ID phát sinh bởi `ActivitySource` không phải task ID; dùng trace ID và các tag lineage có sẵn.
4. Quay lại Prometheus/Grafana trong cùng khoảng thời gian: xem task timeout/terminal, dispatch/lifetime histogram, active tasks, relay errors và dependency gauges. Ví dụ:

   ```promql
   sum by (error_code) (rate(aers_tasks_terminal_total[5m]))
   ```

   Dùng metric để xác định phạm vi/tần suất; dùng log và trace để tìm task/call cụ thể. Không suy ra nguyên nhân chỉ từ một counter.

## Alert runbooks

Các ngưỡng dưới đây là ngưỡng khởi đầu vận hành, không phải cam kết SLO hoặc số liệu benchmark. Điều chỉnh sau khi có dữ liệu thực tế và review.

| Alert | Ý nghĩa | Ba kiểm tra đầu tiên | Giảm thiểu |
|---|---|---|---|
| [AersInstanceDown](#aersinstancedown) | Instance cấu hình không scrape được hoặc gauge liveness bằng 0. | 1) Compose health/log instance; 2) Prometheus target/error; 3) PostgreSQL/Redis và mạng Docker. | Khôi phục dependency hoặc restart instance lỗi; xác minh target up trước khi đóng alert. |
| [AersHighServerErrorRate](#aershighservererrorrate) | Tỷ lệ 5xx vượt 5% trong cửa sổ 5 phút. | 1) Log 5xx theo instance/CorrelationId; 2) trace/task lỗi; 3) dependency và thay đổi cấu hình gần nhất. | Khắc phục lỗi gốc; giảm tải/đưa instance lỗi khỏi phục vụ chỉ theo quy trình vận hành hiện có. |
| [AersTaskTimeoutsRising](#aerstasktimeoutsrising) | Task có `TASK_TIMEOUT` đang tăng. | 1) Task deadline/timeout config; 2) trạng thái target/agent; 3) spans và dependency latency. | Khôi phục target/downstream hoặc xử lý workload; không tăng timeout khi chưa hiểu nguyên nhân. |
| [AersTargetUnavailableBurst](#aerstargetunavailableburst) | Có ít nhất 5 task `TARGET_UNAVAILABLE` trong 5 phút. | 1) Agent registration/connection; 2) hub connections và instance liveness; 3) Redis backplane/log relay. | Khôi phục agent hoặc backplane; kiểm tra lại task mới và redelivery. |
| [AersDependencyDown](#aersdependencydown) | AERS báo PostgreSQL hoặc Redis không sẵn sàng. | 1) Label `dependency`; 2) container health/log; 3) kết nối từ instance và dung lượng host. | Khôi phục dependency; xác nhận `/health/ready` và gauge đều trở lại 1. |
| [AersAuthFailureBurst](#aersauthfailureburst) | Authentication failures vượt 30/phút. | 1) Label `scheme`/`reason`; 2) log giới hạn `auth.failed`; 3) thay đổi client/key hoặc nguồn request qua log proxy. | Chặn/điều tra caller theo quy trình, sửa cấu hình key; không ghi credential vào log. |
| [AersThrottleActive](#aerthrottleactive) | Có request bị throttle trong 5 phút. | 1) Label `kind`; 2) request/connection rate; 3) log `auth.throttled` hoặc `hub.throttled`. | Giảm tốc độ client hoặc xử lý flooding; chỉ đổi limit sau khi xác minh tải hợp lệ. |
| [AersHubConnectionsDrop](#aershubconnectionsdrop) | Tổng hub connections giảm hơn một nửa so với 5 phút trước. | 1) Instance gauges; 2) restart/health và Nginx; 3) Redis SignalR backplane và client reconnect. | Khôi phục instance/backplane; xác nhận connections phân bố lại và agent reconnect. |
| [AersTaskLatencyHigh](#aerstasklatencyhigh) | Completed task p95 vượt ngưỡng ban đầu 5 giây trong 10 phút. | 1) Task lifetime/dispatch percentiles; 2) trace span chậm nhất; 3) CPU/GC/DB/Redis. | Giảm áp lực ở bottleneck đã xác định; theo dõi lại cùng workload, không xem ngưỡng này là SLO. |
| [AersActiveTasksStuck](#aersactivetasksstuck) | Có task `working` nhưng không có terminal progress trong 10 phút. | 1) Active task gauge và DB status; 2) timeout worker/log lỗi; 3) target connections và dependency health. | Khôi phục worker/dependency; kiểm tra task terminal và caller notification trước khi xử lý lại. |

### AersInstanceDown

Kiểm tra `/health/ready`, `docker compose ps` và target detail của instance cụ thể. `up=0` là scrape/endpoint failure; `aers_instance_up=0` là gauge do ứng dụng chủ động báo.

### AersHighServerErrorRate

Biểu thức cảnh báo dùng tỷ lệ HTTP 5xx trên tổng request; nếu không có request, mẫu số được chặn để tránh chia cho 0. Xác nhận lỗi có phải lỗi ứng dụng hay upstream.

### AersTaskTimeoutsRising

Alert kích hoạt khi rate timeout khác 0 được duy trì; một vài timeout rời rạc cũng cần được đánh giá theo workload, không tự động thay timeout cấu hình.

### AersTargetUnavailableBurst

Ngưỡng là ít nhất năm terminal task `TARGET_UNAVAILABLE` trong năm phút. Đối chiếu liveness của target trước khi kết luận lỗi AERS.

### AersDependencyDown

Gauge dependency có nhãn đóng `postgres` hoặc `redis`. Probe cache hết hạn sẽ hiện 0 nếu không cập nhật được trong thời gian quy định.

### AersAuthFailureBurst

Alert tổng hợp theo tốc độ, không gắn nhãn IP hoặc credential. Điều tra qua các log auth đã giới hạn tần suất và log Nginx theo chính sách truy cập.

### AersThrottleActive

Metric phân biệt `auth`, `hub` và `rate_limit`. Throttle có thể là bảo vệ đang hoạt động đúng, không nhất thiết là lỗi dịch vụ.

### AersHubConnectionsDrop

So sánh tổng kết nối hiện tại với giá trị cách đây năm phút. Khi không có kết nối hiện tại, alert này không kích hoạt; dùng health/instance alerts để phát hiện toàn cụm mất kết nối.

### AersTaskLatencyHigh

Đây là alert mức `info` với ngưỡng ban đầu 5 giây, không phải mục tiêu hiệu năng đã đo. Histogram chỉ chứa task đã terminal và có thể thiếu dữ liệu khi tải quá thấp.

### AersActiveTasksStuck

Alert cần đồng thời có task `working` và không có terminal task trong 10 phút. Kiểm tra DB và worker trước; gauge active được làm mới định kỳ nên có độ trễ.

## Retention, dung lượng và thêm metric

- Prometheus giữ dữ liệu 15 ngày mặc định (`PROMETHEUS_RETENTION` có thể override); volume `aers-prometheus-data` tồn tại qua `down` và bị xóa bởi `down -v`.
- Grafana lưu dữ liệu trong `aers-grafana-data`. Jaeger đang dùng bộ nhớ (`SPAN_STORAGE_TYPE=memory`): trace sẽ mất khi container restart, không coi Jaeger hiện tại là kho lưu trữ bền vững.
- Theo dõi dung lượng Docker volume và đĩa host; retention chỉ giới hạn thời gian dữ liệu Prometheus, không giới hạn tổng dung lượng các container/volume khác.
- Khi thêm metric: đăng ký trong `AersMetricCatalog`, giữ tên/unit/labels nhất quán, cập nhật catalog sinh tự động và thêm panel/alert chỉ khi metric xuất hiện trong catalog hoặc allowlist có nguồn rõ ràng. Label phải là tập giá trị đóng; tuyệt đối không dùng `TaskId`, `RootTaskId`, `AgentId`, capability, domain, URL, payload, credential hoặc chuỗi tự do làm metric label. Chạy `scripts/observability/validate.sh` trước khi merge.
