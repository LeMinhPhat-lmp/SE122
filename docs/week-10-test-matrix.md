# Week 10 test matrix

One place that maps every test id to its requirement, its file and how to run it. Docker-backed tests run only with
`AERS_RUN_INTEGRATION_TESTS=1` (decision A71). Every test id appears once in the generated catalog below; the evidence tool fails
when a document mentions an `IT_W<n>_<nn>` id that no test defines (`EvidenceReport --check-docs`, run by `scripts/evidence/run-all.sh`
and `scripts/verify.sh`).

**"Last known result"** comes from the trx files of the latest folder under `note/` and reads `not run` when no such run exists.
Refresh the catalog after an evidence run:

```bash
dotnet run --project tools/EvidenceReport -c Release -- --matrix --repo .
```

## Requirement to test groups

| Group | Requirement / decision | Where | How to run |
|---|---|---|---|
| `IT_W6_*` | Task model, hub, relay (A21, A22, Week 6) | `TaskHubIntegrationTests.cs` | `AERS_RUN_INTEGRATION_TESTS=1 dotnet test --filter "FullyQualifiedName~TaskHubIntegrationTests"` |
| `IT_W7_*` | Async task, state, redelivery, timeout, disconnect grace (ADR-W7-01…04) | `AsyncIntegrationTests.cs` | same, `~AsyncIntegrationTests` |
| `IT_W8_*` | Authentication, policy, rate limit, revocation (ADR-W8-01…04) | `SecurityIntegrationTests.cs` | same, `~SecurityIntegrationTests` |
| `IT_W10_01…12, 20…39` | Reference agents, discovery, rate limit fixtures, `AgentHost` (A70…A81) | `DiscoveryIntegrationTests.cs`, `RateLimiterIntegrationTests.cs`, `AgentHostIntegrationTests.cs`, `ScenarioIntegrationTests.cs` | same, `~IT_W10` |
| `IT_W11_01…08` | Recursive demo acts 1, 2, 3, 4, 5a, 5b, 5c and JSON report (A82, A83) | `Demo/RecursiveDemoIntegrationTests.cs` (task T-06) | same, `~RecursiveDemoIntegrationTests` |
| `IT_W11_20…50` | Recursive chains, dumb relay (A84, A85, D11-01) | `Recursion/` (task T-07) | same, `~IT_W11`; architecture tests run without Docker |
| `IT_W12_*` | Instance identity, backplane, liveness, failover (A86…A94) | `MultiInstance/` | same, `~MultiInstance` |
| `IT_W13_*` | Structured logging, safe fields, correlation, levels, catalog (A97, A98, A98b) | `StructuredLoggingTests.cs`, `SecurityIntegrationTests.cs` | same, `~W13` |
| Unit | Everything else (no Docker) | `test/AERS.UnitTests`, `tools/EvidenceReport.Tests` | `dotnet test` |

## Scenarios (`aers scenario <name>`, demo profile)

| Name | Requirement | Last known result |
|---|---|---|
| `async-ab`, `caller-offline`, `timeout`, `target-reconnect`, `target-vanishes`, `child-deadline` | Week 7 async semantics | see `note/<run>/03-agent-simulation-result.md` (`scenario all`) |
| `chain-abc`, `cycle`, `self-call`, `depth`, `rate-limit`, `cross-domain`, `revoked-key`, `orphan-root` | Week 6–8 policy | same |
| `jobhunt-register`, `jobhunt-search`, `jobhunt-recommend`, `jobhunt-loopback` | A75…A77, A81 | same |
| `lb-distribution`, `scale-smoke`, `instance-failover`, `caller-failover`, `redis-restart` (`scenario multi`) | A93, A94 | `note/<run>/06-failure-drill-result.md` |

## Manual cases and drills

| Id | What | How to run | Last known result |
|---|---|---|---|
| T1…T13 | Manual cases of `docs/archive/week-07-manual-testing.md` | `scripts/evidence/manual-cases.sh` (level 4) | `note/<run>/04-manual-test-result.md`; `not run` without a run |
| S9-jobhunt | Registration and discovery of the four cards | level 3 | `note/<run>/03-agent-simulation-result.md` |
| compose-smoke | Stack starts from clean, both instances answer | `scripts/deploy/smoke.sh` (level 5) | `note/<run>/05-compose-smoke-result.md` |
| failure-drill | Kill instance, restart Redis, pause PostgreSQL, scale smoke | `scripts/chaos/run-drill.sh` (level 6) | `note/<run>/06-failure-drill-result.md` |
| recursive-demo | Seven verdict rows | `aers demo recursive --json` (level 7) | `note/<run>/07-recursive-demo-result.md` |

## Generated catalog

<!-- BEGIN GENERATED CATALOG -->

| Id | Method | File | Needs Docker | Last known result |
|---|---|---|---|---|
| IT_W10_01 | `IT_W10_01_HostResumesTheSameIdentityAfterARestart` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_02 | `IT_W10_02_AcknowledgedResultIsNotRedeliveredAfterReconnects` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_03 | `IT_W10_03_DeregisteredAgentsHostStopsWithTheRightReason` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_04 | `IT_W10_04_HostAnswersATaskAndRejectsNothingItShouldAnswer` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_05 | `IT_W10_05_HostResumesIdentityAfterRestartWithoutSecondRegistration` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_06 | `IT_W10_06_RedeliveredResultAfterReconnectIsAckedAndNotRedeliveredAgain` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_07 | `IT_W10_07_CallerSeesOutcomeBeforeAckIsSent` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_08 | `IT_W10_08_RecommendationHostAnswersTaskEndToEnd` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_09 | `IT_W10_09_CallAsyncReturnsTaskIdBeforeCompletion` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_10 | `IT_W10_10_DeregisteredAgentsHostStopsWithAgentDeregistered` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_11 | `IT_W10_11_RevokedKeyStopsHostWithCredentialRevoked` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_12 | `IT_W10_12_InvalidInputAnswersValidationErrorWithoutCallingHandler` | `AERS.UnitTests/AgentHostIntegrationTests.cs` | yes | not run |
| IT_W10_20 | `IT_W10_20_AsyncAb` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_21 | `IT_W10_21_CallerOffline` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_22 | `IT_W10_22_Timeout` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_23 | `IT_W10_23_TargetReconnect` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_24 | `IT_W10_24_TargetVanishes` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_25 | `IT_W10_25_ChildDeadline` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_26 | `IT_W10_26_ChainAbc` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_27 | `IT_W10_27_Cycle` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_28 | `IT_W10_28_SelfCall` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_29 | `IT_W10_29_Depth` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_30 | `IT_W10_30_RateLimit` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_31 | `IT_W10_31_CrossDomain` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_32 | `IT_W10_32_RevokedKey` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_33 | `IT_W10_33_OrphanRootWithAuditProbe` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_34 | `IT_W10_34_JobHuntRegister` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_35 | `IT_W10_35_JobHuntSearch` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_36 | `IT_W10_36_JobHuntRecommend` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_37 | `IT_W10_37_JobHuntLoopback` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_38 | `IT_W10_38_DepthFailsWhenTheServerLimitIsTooHigh` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W10_39 | `IT_W10_39_TimeoutFailsWhenTheServerTimeoutIsTooLong` | `AERS.UnitTests/ScenarioIntegrationTests.cs` | yes | not run |
| IT_W11_01 | `IT_W11_01_Act1_AToB` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_02 | `IT_W11_02_Act2_AToBToC` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_03 | `IT_W11_03_Act3_FourLevelsAndParallelChildren` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_04 | `IT_W11_04_Act4_CycleIsRejectedAndRootFails` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_05 | `IT_W11_05_Act5a_DepthOverflow` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_06 | `IT_W11_06_Act5b_SilentMiddleAgent` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_07 | `IT_W11_07_Act5c_DroppingAgent` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_08 | `IT_W11_08_AllActsPassAndJsonParses` | `AERS.UnitTests/Demo/RecursiveDemoIntegrationTests.cs` | yes | not run |
| IT_W11_20 | `IT_W11_20_ChainLength2_CallerToCompanyResearch` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_21 | `IT_W11_21_ChainLength3_CallerToJobSearchToCompanyResearch` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_22 | `IT_W11_22_ChainLength4_CallerToRecommendationToJobSearchToCompanyResearch` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_23 | `IT_W11_23_ParallelFanOut_ChildrenRunConcurrently` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_24 | `IT_W11_24_ParallelFanOut_ChildrenCompleteIndependently` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_25 | `IT_W11_25_Cycle_A_A_RootSelfCallIsRejected` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_26 | `IT_W11_26_Cycle_A_B_A_IsRejected` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_27 | `IT_W11_27_Cycle_A_B_C_A_IsRejected` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_28 | `IT_W11_28_Cycle_A_B_C_B_IsRejected` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_29 | `IT_W11_29_Cycle_A_B_B_SelfCallInsideChainIsRejected` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_30 | `IT_W11_30_NotACycle_SiblingBranchesCallTheSameAgentConcurrently` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_31 | `IT_W11_31_NotACycle_SameAgentAppearsInTwoSequentialBranches` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_32 | `IT_W11_32_Depth_LastTaskExactlyAtTheLimitCompletes` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_33 | `IT_W11_33_Depth_OneAboveTheLimitIsRejectedWithoutARow` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_34 | `IT_W11_34_Failure_UpstreamFailedThroughThreeLevelsKeepsTheChildCode` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_35 | `IT_W11_35_Failure_OrdinaryEnrichmentFailureIsSkippedAndSearchCompletes` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_36 | `IT_W11_36_Failure_CycleDetectedFromEnrichmentIsNeverSkipped` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_37 | `IT_W11_37_Failure_DepthExceededOnEnrichmentIsNeverSkipped` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_38 | `IT_W11_38_Failure_UpstreamFailedWithCycleChildCodeIsNeverSkipped` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_39 | `IT_W11_39_Timeout_SilentDeepDescendantExpiresTheWholeChainAndItsLateResultIsRejected` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_40 | `IT_W11_40_Recovery_MiddleAgentDropsAndReconnectsWithinGraceAndTheChainCompletes` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_41 | `IT_W11_41_Recovery_ResultReachesADisconnectedRootCallerAfterReconnectAndIsAcknowledgedOnce` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_42 | `IT_W11_42_RateLimit_FanOutBurstIsLimitedPerCaller` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_43 | `IT_W11_43_TwoConcurrentRootsDoNotShareAncestry` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_44 | `IT_W11_44_RuntimeState_CarriesTheTerminalStatusAndTtlForEveryTaskOfAChain` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_45 | `IT_W11_45_Output_FlowsBackToTheRootCallerThroughEveryLevel` | `AERS.UnitTests/Recursion/RecursiveMatrixIntegrationTests.cs` | yes | not run |
| IT_W11_50 | `IT_W11_50_AuditOnlyShowsRelayedWork` | `AERS.UnitTests/Recursion/DumbRelayIntegrationTests.cs` | yes | not run |
| IT_W12_01 | `IT_W12_01_HealthContainsInstance` | `AERS.UnitTests/MultiInstance/InstanceIdentityIntegrationTests.cs` | yes | not run |
| IT_W12_02 | `IT_W12_02_EveryHttpResponseCarriesTheInstanceHeader` | `AERS.UnitTests/MultiInstance/InstanceIdentityIntegrationTests.cs` | yes | not run |
| IT_W12_03 | `IT_W12_03_TwoInstancesReportTheirOwnId` | `AERS.UnitTests/MultiInstance/InstanceIdentityIntegrationTests.cs` | yes | not run |
| IT_W12_04 | `IT_W12_04_WhoamiOverTheHubReturnsTheConfiguredId` | `AERS.UnitTests/MultiInstance/InstanceIdentityIntegrationTests.cs` | yes | not run |
| IT_W12_05 | `IT_W12_05_HeaderCanBeDisabledByConfiguration` | `AERS.UnitTests/MultiInstance/InstanceIdentityIntegrationTests.cs` | yes | not run |
| IT_W12_10 | `IT_W12_10_CallerOnOneInstanceCallsTargetOnTheOther_BothDirections` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_11 | `IT_W12_11_WhoamiReturnsTheInstanceOfEachConnection` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_12 | `IT_W12_12_EachInstanceKeepsItsLivenessKeyFresh` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_20 | `IT_W12_20_DeadInstance_TaskToItsTargetFailsAtOnceAsTargetUnavailable` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_21 | `IT_W12_21_StaleMappingIsRemovedLazily_ButNeverWhileItsInstanceIsAlive` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_22 | `IT_W12_22_GracefulStop_ReleasesMappings_AndTheWorkingTaskCompletesAfterTheTargetReconnects` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_30 | `IT_W12_30_ResultCompletedOnOneInstanceReachesACallerOnTheOtherLive_AndRedeliveryWorksAcrossInstances` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_31 | `IT_W12_31_AcknowledgedResultIsNotRedeliveredAfterReconnectingToAnotherInstance` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_32 | `IT_W12_32_RevocationOnOneInstanceAbortsTheConnectionHeldByTheOther` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_33 | `IT_W12_33_TwoWorkersOnOneDatabase_EachExpiredTaskTransitionsExactlyOnce` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_34 | `IT_W12_34_RateLimitIsSharedBetweenInstances` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_35 | `IT_W12_35_LostMappingOfALiveConnectionIsRepaired` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_40 | `IT_W12_40_WithoutTheBackplaneARelayAcrossInstancesDoesNotWork` | `AERS.UnitTests/MultiInstance/BackplaneIntegrationTests.cs` | yes | not run |
| IT_W12_50 | `IT_W12_50_TargetsInstanceDies_TargetReconnectsAndStillAnswersWithinTheGrace` | `AERS.UnitTests/MultiInstance/InstanceFailoverIntegrationTests.cs` | yes | not run |
| IT_W12_51 | `IT_W12_51_TargetsInstanceDies_TargetNeverReturns_TaskEndsWithAnOutcomeAllowedByA93` | `AERS.UnitTests/MultiInstance/InstanceFailoverIntegrationTests.cs` | yes | not run |
| IT_W12_52 | `IT_W12_52_CallerInstanceDies_ResultIsPersistedAndRedeliveredAfterReconnectingToTheOther` | `AERS.UnitTests/MultiInstance/InstanceFailoverIntegrationTests.cs` | yes | not run |
| IT_W12_53 | `IT_W12_53_ATaskCreatedAfterTheKillCompletesOnTheSurvivor` | `AERS.UnitTests/MultiInstance/InstanceFailoverIntegrationTests.cs` | yes | not run |
| IT_W12_60 | `IT_W12_60_Distribution_ManyAgentsAndTasksAcrossBothInstances_NoneLostNoneHandledTwice` | `AERS.UnitTests/MultiInstance/InstanceFailoverIntegrationTests.cs` | yes | not run |
| IT_W13_01 | `IT_W13_01_Correlation_header_is_echoed_only_after_normalization` | `AERS.UnitTests/StructuredLoggingTests.cs` | no | not run |
| IT_W13_02 | `IT_W13_02_Formatter_emits_configured_event_with_instance_and_version` | `AERS.UnitTests/StructuredLoggingTests.cs` | no | not run |
| IT_W13_03 | `IT_W13_03_Policy_rejection_is_logged_at_information` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W13_04 | `IT_W13_04_Task_logs_keep_correlation_and_exclude_payloads_and_credentials` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W6_01 | `IT_W6_01_ValidApiKeyConnects` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_02 | `IT_W6_02_MissingApiKeyIsRejected` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_03 | `IT_W6_03_RegistrationKeyIsRejectedAsApiKey` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_04 | `IT_W6_04_DeregisteredAgentCannotConnect` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_05 | `IT_W6_05_DisconnectCompletes` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_06 | `IT_W6_06_ClosingOlderConnectionDoesNotBreakNewerConnection` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_07 | `IT_W6_07_StartupPurgeFixtureIsAvailable` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_08 | `IT_W6_08_SynchronousCreateAndCompletedResult` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_09 | `IT_W6_09_TaskInvokeHasAncestryContextButNoAncestorChain` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_10 | `IT_W6_10_FailedResultIsForwarded` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_11 | `IT_W6_11_ImmediateTargetResultIsNotLost` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_12 | `IT_W6_12_RegisteredOfflineTargetReturnsTargetUnavailable` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_13 | `IT_W6_13_CrossDomainWithoutRuleIsRejected` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_14 | `IT_W6_14_CreateAckHasExactProperties` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_15 | `IT_W6_15_RejectedCreateHasNullTaskFields` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_16 | `IT_W6_16_ForwardedResultHasExplicitNullError` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_17 | `IT_W6_17_WorkingStatusEventIsAcceptedWithoutStateChange` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_18 | `IT_W6_18_UnknownTargetIsRejected` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_20 | `IT_W6_20_UnknownCapabilityIsRejected` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_21 | `IT_W6_21_InvalidInputIncludesPayloadPath` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_22 | `IT_W6_22_UnknownMessageTypeIsRejected` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_23 | `IT_W6_23_OversizedInputIsRejected` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_24 | `IT_W6_24_ClientTaskInvokeDirectionIsRejected` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_25 | `IT_W6_25_NonTargetResultIsForbidden` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_26 | `IT_W6_26_UnknownResultTaskIsNotFound` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_28 | `IT_W6_28_InvalidResultLeavesTaskWorking` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_34 | `IT_W6_34_TaskQueryOmitsInputAndAncestry` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_35 | `IT_W6_35_ThirdAgentCannotReadTask` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_36 | `IT_W6_36_UnknownTaskReturnsNotFound` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_37 | `IT_W6_37_MalformedTaskIdReturnsBadRequest` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W6_38 | `IT_W6_38_TaskQueryWithoutKeyIsUnauthorized` | `AERS.UnitTests/TaskHubIntegrationTests.cs` | yes | not run |
| IT_W7_01 | `IT_W7_01_WorkingStatusEvent` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_02 | `IT_W7_02_AsyncCompletionAfterWorking` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_03 | `IT_W7_03_NoStatusEventForTerminalState` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_04 | `IT_W7_04_UnavailableTargetFailsWithoutWorkingEvent` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_05 | `IT_W7_05_CallerDisconnectDoesNotCancelTask` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_06 | `IT_W7_06_RuntimeStateHashAfterCreation` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_07 | `IT_W7_07_RuntimeStateTtlTracksDeadline` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_08 | `IT_W7_08_RuntimeStateAfterCompletion` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_09 | `IT_W7_09_RedisOutagePreservesOutcome` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_10 | `IT_W7_10_RuntimeStateAlwaysHasTtl` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_11 | `IT_W7_11_SilentTargetTimesOut` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_12 | `IT_W7_12_TimeoutResultIsPushed` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_13 | `IT_W7_13_GetTaskAfterTimeout` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_14 | `IT_W7_14_LateResultAfterTimeoutIsRejected` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_15 | `IT_W7_15_CompletedTaskIsNotExpired` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_16 | `IT_W7_16_SubmittedTaskCanExpire` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_17 | `IT_W7_17_ChildDeadlineIsBoundByParent` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_18 | `IT_W7_18_RootDeadlineUsesDefaultTimeout` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_19 | `IT_W7_19_TwoHostsExpireTasksExactlyOnce` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_20 | `IT_W7_20_WorkerSurvivesRepositoryFailure` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_21 | `IT_W7_21_OfflineCallerResultIsRecoverable` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_22 | `IT_W7_22_ReconnectRedeliversAndAcknowledges` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_23 | `IT_W7_23_OnlineCallerReceivesOnce` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_24 | `IT_W7_24_OfflineTimeoutIsRedelivered` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_25 | `IT_W7_25_WorkingTaskAckIsRejected` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_26 | `IT_W7_26_CrossCallerAckIsRejected` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_27 | `IT_W7_27_RedeliveryBatchIsBounded` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_28 | `IT_W7_28_TargetReconnectKeepsTaskAccepted` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_29 | `IT_W7_29_TargetDisconnectUsesGracePeriod` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W7_30 | `IT_W7_30_Week6GetTaskNotFoundPrecedesForbidden` | `AERS.UnitTests/AsyncIntegrationTests.cs` | yes | not run |
| IT_W8_01 | `IT_W8_01_ThreeLevelChain` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_02 | `IT_W8_02_CycleIsRejected` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_03 | `IT_W8_03_CycleDetailsContainOnlyRootTask` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_04 | `IT_W8_04_RootSelfCycleIsRejected` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_05 | `IT_W8_05_AncestorCycleIsRejected` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_06 | `IT_W8_06_SiblingBranchIsAccepted` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_07 | `IT_W8_07_DepthLimitIsEnforced` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_08 | `IT_W8_08_DepthPrecedesCycle` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_09 | `IT_W8_09_RejectionsAreAuditedWithoutTaskRows` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_10 | `IT_W8_10_PolicyRejectionConsumesConfiguredQuota` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_11 | `IT_W8_11_FiveCreatesAreAcceptedThenLimited` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_12 | `IT_W8_12_RateLimitDetailsAreStructured` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_13 | `IT_W8_13_RateWindowReopens` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_14 | `IT_W8_14_CountersArePerAgent` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_15 | `IT_W8_15_NonCreateMessagesDoNotConsumeQuota` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_16 | `IT_W8_16_ConcurrentCreatesAreAtomic` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_17 | `IT_W8_17_RateLimitKeyHasTtl` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_18 | `IT_W8_18_ValidationOrderMatchesAdr` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_19 | `IT_W8_19_RedisOutageUsesConfiguredFailure` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_20 | `IT_W8_20_HubAuthenticationRejectsInvalidKeys` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_21 | `IT_W8_21_UnknownCallerPropertyIsRejected` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_22 | `IT_W8_22_NonTargetResultIsForbidden` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_23 | `IT_W8_23_DeregistrationClosesOpenConnection` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_24 | `IT_W8_24_DeregisteredKeyCannotReconnectOrRead` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_25 | `IT_W8_25_DisabledTerminatorRejectsSurvivingMessages` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_26 | `IT_W8_26_RevokedKeyFailsRestEndpoints` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_27 | `IT_W8_27_AuthenticationFailuresAreSafelyLogged` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_28 | `IT_W8_28_CrossDomainDefaultDenies` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_29 | `IT_W8_29_CrossDomainAllowlistIsDirectional` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |
| IT_W8_30 | `IT_W8_30_OrphanSuspectAuditFlagIsCorrect` | `AERS.UnitTests/SecurityIntegrationTests.cs` | yes | not run |

<!-- END GENERATED CATALOG -->

## Test intent (hand-written)

## W10 — AgentHost and CLI (T-04)

| Id | What is asserted |
|---|---|
| IT_W10_01 | host resumes the same `agentId` after restart and reports online |
| IT_W10_02 | acknowledged result is persisted (`acknowledged_at` non-null) and not redelivered across reconnects |
| IT_W10_03 | deregistered agent's host stops with `StopReason = "credential revoked"` when auth rejects its heartbeat |
| IT_W10_04 | host answers an incoming task over the real hub |
| IT_W10_05 | host restart with stored credential creates no second agent row in PostgreSQL |
| IT_W10_06 | result persisted while caller is offline is redelivered once on reconnect, acked (`acknowledged_at` non-null), and not redelivered on a later reconnect |
| IT_W10_07 | `TaskHandle.Completion` completes before `task.ack` is transmitted |
| IT_W10_08 | four hosted JobHunt reference agents answer `recommend_jobs` end to end |
| IT_W10_09 | `aers call --async` prints the task id and exits 0 before the slow target finishes |
| IT_W10_10 | deregistered agent receiving 404 on heartbeat stops with `StopReason = "agent deregistered"` |
| IT_W10_11 | revoked credential row in PostgreSQL stops the host with `StopReason = "credential revoked"` |
| IT_W10_12 | invalid input fails local schema validation (`VALIDATION_ERROR`) without invoking the handler |

## W11 — recursive demo (T-06)

| Id | Act | What is asserted |
|---|---|---|
| IT_W11_01 | Act 1 (A→B) | caller → Company Research completes and matches expectation |
| IT_W11_02 | Act 2 (A→B→C) | caller → Job Search → Company Research completes and traces depth 1 children |
| IT_W11_03 | Act 3 (A→B→C→D) | caller → Recommendation → {Job Search → Company Research, CV Analysis} completes with parallel children |
| IT_W11_04 | Act 4 (cycle) | `Loopback Industries` triggers `CYCLE_DETECTED` and reaches root as `UPSTREAM_FAILED` |
| IT_W11_05 | Act 5a (depth) | dummy chain overflows `MaxRecursionDepth` with `DEPTH_EXCEEDED` |
| IT_W11_06 | Act 5b (timeout) | silent middle agent propagates `TASK_TIMEOUT` with monotonic deadlines |
| IT_W11_07 | Act 5c (disconnect) | dropping middle agent propagates `TARGET_UNAVAILABLE` |
| IT_W11_08 | All acts + JSON | full run passes all 7 acts (`1,2,3,4,5a,5b,5c`) and emits valid typed JSON |

Common assertions of every `IT_W11_20…45` test (`ChainHarness.AssertInvariantsAsync`): tasks terminal; ancestry from the parent row; two history rows; one `task.created`, two `task.status_changed`; terminal TTL on `{prefix}task:{id}`.

## W11 — recursion and dumb relay (T-07)

| Id | Topology | What is asserted |
|---|---|---|
| IT_W11_20 | caller → Company Research | 1 row, depth 0, chain `[caller]`, completed |
| IT_W11_21 | caller → Job Search → Company Research | 1–3 children at depth 1, chain `[caller, JS]`, row count equals the trace |
| IT_W11_22 | caller → Recommendation → {Job Search → Company Research, CV Analysis} | depths 0/1/2, chains `[caller, Rec]`, `[caller, Rec, JS]` |
| IT_W11_23 | M → {B ∥ C} with a barrier | the chain completes only if both run concurrently; both rows created before either completes |
| IT_W11_24 | M → {B fast ∥ C slow} | B completes before C; M after C |
| IT_W11_25 | A → A (root self-call) | rejected `CYCLE_DETECTED` at creation, no row, one `policy.rejected`, no `task.created` |
| IT_W11_26 | A → B → A | B's child rejected; only T1 row; root fails `CYCLE_DETECTED` |
| IT_W11_27 | A → B → C → A | 2 rows, chain of T2 `[A, B]`, C's call rejected |
| IT_W11_28 | A → B → C → B | B is in the chain `[A, B]`; 2 rows, one rejection by C |
| IT_W11_29 | A → B → B | self-call inside a chain rejected |
| IT_W11_30 | M → {B ∥ C}, both → D | not a cycle; D has two rows with chains `[caller, M, B]` and `[caller, M, C]`; no rejection |
| IT_W11_31 | M → B → D, then M → C → D | not a cycle; branches sequential; 5 rows |
| IT_W11_32 | linear chain, last task depth 3 (limit 3) | 4 rows, depths 0–3, all completed |
| IT_W11_33 | linear chain, would reach depth 4 | root fails `DEPTH_EXCEEDED` with `maxDepth=3, depth=4`; 4 rows, no row for depth 4; one `policy.rejected` |
| IT_W11_34 | caller → Rec → JS → CR(Loopback) → Rec | `UPSTREAM_FAILED` at root and middle, `childCode` `UPSTREAM_FAILED`, leaf `childCode=CYCLE_DETECTED`, `childTaskId` links down the rows |
| IT_W11_35 | JS with a failing stub Company Research | ordinary failure skipped; search completes without company notes |
| IT_W11_36 | stub fails with `CYCLE_DETECTED` | never skipped; `UPSTREAM_FAILED`, `childCode=CYCLE_DETECTED` |
| IT_W11_37 | X1 → X2 → X3 → JS, enrichment at depth 4 | AERS rejects `DEPTH_EXCEEDED`; JS fails `UPSTREAM_FAILED`; no Company Research row |
| IT_W11_38 | stub fails `UPSTREAM_FAILED{childCode=CYCLE_DETECTED}` | never skipped |
| IT_W11_39 | B → C → D(silent), timeout 2 s | all `TASK_TIMEOUT`; `deadline_at` monotonic; `completed_at ≥ deadline_at`; spread ≤ 1.5 s; late result `TASK_STATE_CONFLICT` |
| IT_W11_40 | B drops and reconnects within grace, then calls C | chain completes; B invoked once |
| IT_W11_41 | root caller away while the chain completes | result delivered after reconnect (≥ once), acked, `acknowledged_at` set, no second delivery |
| IT_W11_42 | M fans out 8 children, limit 5 per window | 5 child rows, 3 × `RATE_LIMITED` audit, root fails `RATE_LIMITED` |
| IT_W11_43 | two concurrent roots B → C | separate root ids and ancestry |
| IT_W11_44 | linear chain of 3 | Redis runtime state `status=completed` with terminal TTL for each task |
| IT_W11_45 | linear chain of 3 | output nests back to the root; every row has an output |
| IT_W11_50 | full JobHunt chain | only the five baseline audit types; every `task.created` names the agent that received the parent invocation; task count equals trace submissions + 1; no `policy.rejected` |
| ArchitectureTests | — | `ServerHasNoDomainKnowledge`, `ServerProjectsDoNotReferenceClients` (always run); `Scanner_FlagsAForbiddenTermAndNamesIt`, `AllowList_IsLimitedToConfigurationAndDocs` |

## W12 — instance identity (T-08)

| Id | What is asserted |
|---|---|
| IT_W12_01 | `GET /health` body has `status` and `instance` only |
| IT_W12_02 | `X-Aers-Instance` on health, discovery, 401 and 404 responses |
| IT_W12_03 | two hosts report their own ids |
| IT_W12_04 | hub `Whoami` returns the configured id; the connection mapping names the same instance |
| IT_W12_05 | `ExposeHeader=false` removes the header, `/health` still names the instance |

## T-09 / T-10 additions

| Test | What it proves |
|---|---|
| IT_W12_10 | caller on instance 1, target on instance 2: working event and result cross the backplane, both directions |
| IT_W12_11 | Whoami and the mapping name the right instance for each connection |
| IT_W12_12 | liveness key stays fresh beyond one TTL |
| IT_W12_20 | dead instance: a task to its target fails `TARGET_UNAVAILABLE` at once |
| IT_W12_21 | stale mapping removed lazily; mapping of a live instance kept |
| IT_W12_22 | graceful stop releases mappings; the working task completes after the target reconnects elsewhere |
| IT_W12_30 | live push across instances; redelivery to a different instance than before |
| IT_W12_31 | acknowledged result is not redelivered |
| IT_W12_32 | revocation aborts a connection held by another instance |
| IT_W12_33 | two workers: each expired task transitions once (history, audit, push counts) |
| IT_W12_34 | rate limit shared between instances |
| IT_W12_35 | lost mapping of a live connection is repaired |
| IT_W12_40 | without the backplane a cross-instance relay is lost (timeout) |
| IT_W12_50 | target's instance dies; target answers within the grace |
| IT_W12_51 | target never returns: outcome allowed by A93 |
| IT_W12_52 | caller's instance dies: persisted, redelivered, acknowledged |
| IT_W12_53 | task created after the kill completes |
| IT_W12_60 | 100 tasks over both instances: none lost, none handled twice, at least 20 % cross |
| AgentClientLongOutageTests | reconnect policy never gives up; client survives repeated reconnects |
