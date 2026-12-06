# Level 4 — Manual cases T1–T13 (scripted)

**Result: PARTIAL** — not every item has direct evidence

| Field | Value |
|---|---|
| Run id | 20261206-123103 |
| Date (UTC) | 2026-12-06T12:38:24Z |
| Git commit | f110e64ac6072db246af0403a3449211bef01d4c (dirty: True) |
| OS | Linux 7.3.3-200.fc44.x86_64 x86_64 |
| dotnet | 10.0.400 |
| Container engine | docker Docker version 29.9.3, build 1.fc44 |
| Server | running at http://localhost:8080 (settings: unknown) |
| Raw log | `evidence/raw/level-4-manual-scenarios.log` |

| Item | Result | Reason |
|---|---|---|
| T1 | PASS | caller received failed TASK_TIMEOUT |
| T2 | PASS | result redelivered on connect, still unacknowledged without auto-ack |
| T3 | PASS | TASK_ACCESS_FORBIDDEN, TASK_NOT_FOUND, TASK_STATE_CONFLICT, then a valid ack |
| T4 | PASS | target reconnected in time and answered |
| T5 | PASS | failed TARGET_UNAVAILABLE after the grace period |
| T6 | PASS | child deadline never later than the parent |
| T7 | PASS | acks beyond the limit were rejected with RATE_LIMITED |
| T8 | PASS | fail-closed during the outage, working after the restart |
| T9 | PASS | the child call back to A was rejected and audited |
| T10 | PASS | root task created while working carries orphanSuspect |
| T11 | PASS | revoked key cannot connect or call REST |
| T12 | PARTIAL | responses and database verified; set AERS_API_LOG to verify the log lines |
| T13 | PARTIAL | set AERS_API_LOG and register a capability whose outputSchema the echo output violates |

### T1 evidence

- [19:35:15.492] ACK: {"accepted":true,"taskId":"44242f15-87d9-43c8-bd67-451fdd4dd434","status":"working","error":null} [19:35:23.620] RECEIVED task.result: {"taskId":"44242f15-87d9-43c8-bd67-451fdd4dd434","status":"failed","output":null,"error":{"code":"TASK_TIMEOUT","message":"The task did not complete before its deadline.","details":null,"retryable":false}} [19:35:23.620] RESULT (pushed): {"taskId":"44242f15-87d9-43c8-bd67-451fdd4dd434","status":"failed","output":null,"error":{"code":"TASK_TIMEOUT","message":"The task did not complete before its deadline.","details":null,"retryable":false}}
- row: 3|TASK_TIMEOUT

### T2 evidence

- task=6aa72402-717f-49e5-948f-e02a859c5b0c acknowledged_at before watch: ''
- watch output: 2 task.result line(s)

### T3 evidence

- forbidden/unknown/working/valid outputs captured

### T4 evidence

- [19:35:43.836] RECEIVED task.result: {"taskId":"0c951f2f-1269-49a0-be70-b2412d305064","status":"completed","output":{"echo":{"message":"hi"}},"error":null} [19:35:43.836] RESULT (pushed): {"taskId":"0c951f2f-1269-49a0-be70-b2412d305064","status":"completed","output":{"echo":{"message":"hi"}},"error":null}

### T5 evidence

- row: 3|TARGET_UNAVAILABLE|true
- disconnected set:

### T6 evidence

- children bound by parent: 1, children with a later deadline: 0

### T7 evidence

- RATE_LIMITED acks: 85
- keys: aers:ratelimit:bc8e1293-e3b6-4329-a3af-8a1d6c90530c:1796560570

### T8 evidence

- with Redis stopped:    at Program.<Main>$(String[] args) in /home/leminhphat/Learning/UIT/SE122/SE122/src/AERS.HubProbe/Program.cs:line 100    at Program.<Main>(String[] args)
- after restart: [19:36:28.958] RECEIVED task.result: {"taskId":"698b9c9d-44a3-451c-9a38-f8682c4cc8bb","status":"completed","output":{"echo":{"message":"hi"}},"error":null} [19:36:28.959] RESULT (pushed): {"taskId":"698b9c9d-44a3-451c-9a38-f8682c4cc8bb","status":"completed","output":{"echo":{"message":"hi"}},"error":null}

### T9 evidence

- CYCLE_DETECTED audit rows for C: 1

### T10 evidence

- orphanSuspect rows for B: 1

### T11 evidence

- DELETE=204, REST with revoked key=401, reconnect: CONNECT FAILED: WebSocketException: The server returned status code '401' when status code '101' was expected.

### T12 evidence

- 30 of 30 wrong-key requests returned 401

### T13 evidence

- [19:36:49.487] RECEIVED task.result: {"taskId":"6c2a60d3-30e1-4bea-af7b-49786644e0fe","status":"completed","output":{"echo":{"message":"hi"}},"error":null} [19:36:49.502] ACK: {"accepted":false,"taskId":null,"status":null,"error":{"code":"VALIDATION_ERROR","message":"The request is invalid.","details":{"errors":[{"path":"/payload/targetAgentId","message":"targetAgentId must be a UUID."}]},"retryable":null}}
