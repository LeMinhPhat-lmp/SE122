using System.Text.Json;
using Application.Constants;
using Application.DTOs.Result.Enums;
using Application.DTOs.Result.Responses;
using Application.DTOs.Tasks;
using Application.Interfaces.Features;
using Application.Interfaces.Realtime;
using Application.Logging;
using Application.Mappings;
using Application.Models;
using Application.Tasks;
using Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Application.Services;

public sealed class TaskMessageService(
  ITaskService taskService,
  ITaskNotifier taskNotifier,
  ILogger<TaskMessageService> logger) : ITaskMessageService
{
  public async Task<EnvelopeAck> HandleAsync(TaskEnvelope envelope, AuthenticatedAgentContext sender, CancellationToken cancellationToken = default)
  {
    var correlationId = CorrelationIdNormalizer.Normalize(envelope?.CorrelationId);
    var messageType = envelope is not null && TaskMessageTypes.All.Contains(envelope.MessageType) ? envelope.MessageType : "unknown";
    using var scope = logger.BeginScope(new Dictionary<string, object?>
    {
      ["CallerAgentId"] = sender.AgentId,
      ["CorrelationId"] = correlationId,
      ["MessageType"] = messageType
    });
    try
    {
      if (sender.AgentId is null)
        return Reject(Result.Failure(ResultStatus.Unauthorized, ErrorCodes.AuthenticationFailed, "Authentication failed."));

      var normalizedEnvelope = envelope is null ? null : envelope with { CorrelationId = correlationId };
      var invalid = ValidateEnvelope(normalizedEnvelope);
      if (invalid is not null)
        return Reject(invalid);

      return normalizedEnvelope!.MessageType switch
      {
        TaskMessageTypes.Create => await HandleCreateAsync(normalizedEnvelope.Payload, sender, cancellationToken),
        TaskMessageTypes.Result => await HandleResultAsync(normalizedEnvelope.Payload, sender, cancellationToken),
        TaskMessageTypes.Ack => await HandleAckAsync(normalizedEnvelope.Payload, sender, cancellationToken),
        _ => await HandleStatusEventAsync(normalizedEnvelope.Payload, sender, cancellationToken)
      };
    }
    catch (OperationCanceledException)
    {
      throw;
    }
    catch (Exception ex)
    {
      // Decision A38: the connection stays open and nothing from the envelope is logged.
      LogEvents.UnhandledException(logger, ex.GetType().Name, ErrorCodes.InternalError);
      return new EnvelopeAck(false, null, null, new ErrorPayload(ErrorCodes.InternalError, "An unexpected error occurred."));
    }
  }

  private async Task<EnvelopeAck> HandleCreateAsync(JsonElement payload, AuthenticatedAgentContext sender, CancellationToken cancellationToken)
  {
    var parsed = EnvelopePayloadParser.ParseCreate(payload);
    if (!parsed.IsSuccess)
      return Reject(parsed);

    var created = await taskService.CreateAsync(parsed.Data!, sender, cancellationToken);
    if (!created.IsSuccess)
      return Reject(created);

    var dispatched = await taskService.DispatchAsync(created.Data!, cancellationToken);
    if (!dispatched.IsSuccess)
      return Reject(dispatched);

    // The notifier is best effort and never throws, so no push can change the ack (A29, A41).
    var outcome = dispatched.Data!;
    if (outcome.ResultToPush is not null)
      await taskNotifier.NotifyResultAsync(outcome.CallerAgentId, outcome.ResultToPush, cancellationToken);
    else if (outcome.Status == AgentTaskStatus.Working)
      await taskNotifier.NotifyWorkingAsync(outcome.CallerAgentId, outcome.TaskId, cancellationToken);

    return new EnvelopeAck(true, outcome.TaskId.ToString(), outcome.Status.ToWire(), outcome.Error);
  }

  private async Task<EnvelopeAck> HandleResultAsync(JsonElement payload, AuthenticatedAgentContext sender, CancellationToken cancellationToken)
  {
    var parsed = EnvelopePayloadParser.ParseResult(payload);
    if (!parsed.IsSuccess)
      return Reject(parsed);

    var received = await taskService.ReceiveResultAsync(parsed.Data!, sender, cancellationToken);
    if (!received.IsSuccess)
    {
      var properties = new Dictionary<string, object?> { ["TargetAgentId"] = sender.AgentId };
      if (Guid.TryParseExact(parsed.Data!.TaskId, "D", out var taskId))
        properties["TaskId"] = taskId;
      using var scope = logger.BeginScope(properties);
      LogEvents.TaskResultRejected(logger, received.ErrorCode ?? "UNKNOWN", 0);
      return Reject(received);
    }

    // Best effort: the target's ack is never changed by what happens to the caller's push (decision A29).
    var outcome = received.Data!;
    await taskNotifier.NotifyResultAsync(outcome.CallerAgentId, outcome.ResultToForward, cancellationToken);

    return new EnvelopeAck(true, outcome.TaskId.ToString(), outcome.Status.ToWire(), null);
  }

  private async Task<EnvelopeAck> HandleAckAsync(JsonElement payload, AuthenticatedAgentContext sender, CancellationToken cancellationToken)
  {
    var parsed = EnvelopePayloadParser.ParseAck(payload);
    if (!parsed.IsSuccess)
      return Reject(parsed);

    var acknowledged = await taskService.AcknowledgeAsync(parsed.Data!, sender, cancellationToken);
    if (!acknowledged.IsSuccess)
      return Reject(acknowledged);

    var outcome = acknowledged.Data!;
    return new EnvelopeAck(true, outcome.TaskId.ToString(), outcome.Status.ToWire(), null);
  }

  private async Task<EnvelopeAck> HandleStatusEventAsync(JsonElement payload, AuthenticatedAgentContext sender, CancellationToken cancellationToken)
  {
    var parsed = EnvelopePayloadParser.ParseStatusEvent(payload);
    if (!parsed.IsSuccess)
      return Reject(parsed);

    var received = await taskService.ReceiveStatusEventAsync(parsed.Data!, sender, cancellationToken);
    if (!received.IsSuccess)
      return Reject(received);

    var outcome = received.Data!;
    return new EnvelopeAck(true, outcome.TaskId.ToString(), outcome.Status.ToWire(), null);
  }

  // Known type, a direction clients may use, and an object payload (decisions A22, A23, A37).
  private static Result? ValidateEnvelope(TaskEnvelope? envelope)
  {
    ErrorDetail? problem = null;

    if (envelope is null)
      problem = new ErrorDetail("", "The envelope is required.");
    else if (string.IsNullOrEmpty(envelope.MessageType))
      problem = new ErrorDetail("/messageType", "messageType is required.");
    else if (!TaskMessageTypes.All.Contains(envelope.MessageType))
      problem = new ErrorDetail("/messageType", "Unknown message type.");
    else if (!TaskMessageTypes.ClientToServer.Contains(envelope.MessageType))
      problem = new ErrorDetail("/messageType", "This message type cannot be sent by an agent.");
    else if (envelope.Payload.ValueKind == JsonValueKind.Undefined)
      problem = new ErrorDetail("/payload", "payload is required.");
    else if (envelope.Payload.ValueKind != JsonValueKind.Object)
      problem = new ErrorDetail("/payload", "payload must be an object.");

    return problem is null
      ? null
      : Result.Failure(ResultStatus.ValidationError, ErrorCodes.ValidationError, "The request is invalid.", [problem]);
  }

  // The one place where a failed Result becomes a rejected ack.
  private static EnvelopeAck Reject(Result failure) => new(false, null, null, failure.ToErrorPayload());
}
