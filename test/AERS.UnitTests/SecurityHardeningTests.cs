using System.Diagnostics;
using System.Text;
using System.Text.Json;
using API.Exceptions;
using Application.Exceptions;
using Application.Interfaces.Errors;
using Application.DTOs.Agent.Requests;
using Application.Interfaces.Validation;
using Application.Options;
using Application.Validation;
using Application.Validators;
using API.Realtime;
using FluentValidation;
using Infrastructure.Validation;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AERS.UnitTests;

public sealed class SecurityHardeningTests
{
  [Theory]
  [InlineData("change-me")]
  [InlineData("dev-registration-key-change-me")]
  [InlineData("integration-registration-key")]
  [InlineData("short")]
  public void StartupSecretPolicyRejectsShortAndPlaceholderKeys(string key)
  {
    Assert.False(AuthOptionsValidator.IsValidOutsideDevelopment([key]));
  }

  [Fact]
  public void StartupSecretPolicyAcceptsLongNonPlaceholderKey()
  {
    Assert.True(AuthOptionsValidator.IsValidOutsideDevelopment(["operator-generated-registration-key-2026"]));
  }

  [Fact]
  public void AuthFailureThrottleUsesTimeProviderForFixedWindows()
  {
    var time = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
    var firstWindow = Infrastructure.Runtime.RedisAuthFailureThrottle.GetWindowStart(time.GetUtcNow(), 60);

    time.Advance(TimeSpan.FromSeconds(59));
    Assert.Equal(firstWindow, Infrastructure.Runtime.RedisAuthFailureThrottle.GetWindowStart(time.GetUtcNow(), 60));
    time.Advance(TimeSpan.FromSeconds(1));
    Assert.Equal(firstWindow + 60, Infrastructure.Runtime.RedisAuthFailureThrottle.GetWindowStart(time.GetUtcNow(), 60));
  }

  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ExceptionResponsesNeverExposeExceptionMessages(bool badRequest)
  {
    var classifier = new ErrorClassifier(badRequest ? [new BadHttpRequestExceptionClassifier()] : []);
    var handler = new GlobalExceptionHandler(classifier, NullLogger<GlobalExceptionHandler>.Instance);
    var context = new DefaultHttpContext();
    await using var body = new MemoryStream();
    context.Response.Body = body;
    Exception exception = badRequest
      ? new BadHttpRequestException("private request parser details")
      : new InvalidOperationException("private exception details");

    await handler.TryHandleAsync(context, exception, CancellationToken.None);

    body.Position = 0;
    using var reader = new StreamReader(body);
    var response = await reader.ReadToEndAsync();
    Assert.DoesNotContain("private", response, StringComparison.Ordinal);
    Assert.DoesNotContain("Exception", response, StringComparison.Ordinal);
  }

  [Fact]
  public void HubThrottleConsumesBurstRefillsAndRemovesConnectionState()
  {
    var time = new TestTimeProvider();
    var throttle = CreateHubThrottle(time, maxPerSecond: 2, burst: 2);

    Assert.True(throttle.TryAcquire("connection-1").Allowed);
    Assert.True(throttle.TryAcquire("connection-1").Allowed);
    Assert.False(throttle.TryAcquire("connection-1").Allowed);

    time.Advance(TimeSpan.FromMilliseconds(500));
    Assert.True(throttle.TryAcquire("connection-1").Allowed);
    throttle.Remove("connection-1");
    Assert.True(throttle.TryAcquire("connection-1").Allowed);
    Assert.True(throttle.TryAcquire("connection-1").Allowed);
  }

  [Fact]
  public void HubThrottleAbortsAfterFiveSecondsOfContinuousEmptyBucket()
  {
    var time = new TestTimeProvider();
    var throttle = CreateHubThrottle(time, maxPerSecond: 1, burst: 1);
    Assert.True(throttle.TryAcquire("connection-1").Allowed);
    Assert.True(throttle.TryAcquire("connection-1").FirstRejection);

    for (var index = 0; index < 5; index++)
    {
      time.Advance(TimeSpan.FromSeconds(1));
      Assert.True(throttle.TryAcquire("connection-1").Allowed);
      var rejection = throttle.TryAcquire("connection-1");
      Assert.False(rejection.Allowed);
      Assert.False(rejection.FirstRejection);
    }

    Assert.True(throttle.IsContinuouslyThrottled("connection-1"));
  }

  [Fact]
  public void SchemaRegistrationRejectsRemoteRefsAndReportsTheirJsonPointer()
  {
    using var schema = JsonDocument.Parse("""{"type":"object","$ref":"https://example.invalid/schema.json"}""");
    var validator = CreateCapabilityValidator();

    var result = validator.Validate(Capability(schema.RootElement));

    var failure = Assert.Single(result.Errors, error => error.PropertyName.EndsWith("/$ref", StringComparison.Ordinal));
    Assert.Contains("Only local", failure.ErrorMessage, StringComparison.Ordinal);
  }

  [Fact]
  public void SchemaRegistrationRejectsFileRefsAndOverlongPatterns()
  {
    using var fileRef = JsonDocument.Parse("""{"type":"object","$ref":"file:///etc/passwd"}""");
    using var longPattern = JsonDocument.Parse(JsonSerializer.Serialize(new
    {
      type = "string",
      pattern = new string('a', JsonSchemaSafetyInspector.MaxPatternLength + 1)
    }));
    var validator = CreateCapabilityValidator();

    Assert.NotEmpty(validator.Validate(Capability(fileRef.RootElement)).Errors);
    Assert.Contains(validator.Validate(Capability(longPattern.RootElement)).Errors,
      error => error.ErrorMessage!.Contains("must not exceed 256", StringComparison.Ordinal));
  }

  [Fact]
  public void TenThousandLevelSchemaAndInputAreRejectedBeforeEvaluation()
  {
    var nested = string.Concat(Enumerable.Repeat("{\"a\":", 10_000)) + "0" + new string('}', 10_000);
    using var document = JsonDocument.Parse(nested, new JsonDocumentOptions { MaxDepth = 20_000 });
    var schemaResult = CreateCapabilityValidator().Validate(Capability(document.RootElement));
    using var shallowSchema = JsonDocument.Parse("""{"type":"object"}""");
    var inputErrors = new JsonSchemaInputValidator().Validate(shallowSchema.RootElement, document.RootElement);

    Assert.Contains(schemaResult.Errors, error => error.ErrorMessage!.Contains("Schema nesting", StringComparison.Ordinal));
    Assert.Contains(inputErrors, error => error.Message.Contains("Input/output nesting", StringComparison.Ordinal));
  }

  [Fact]
  public void CatastrophicRegexHasABoundedValidationTime()
  {
    using var schema = JsonDocument.Parse("""{"type":"string","pattern":"^(a|aa)+$"}""");
    using var input = JsonDocument.Parse(JsonSerializer.Serialize(new string('a', 70) + "!"));
    var validator = new JsonSchemaInputValidator(Options.Create(new SecurityOptions { SchemaValidationTimeoutMs = 2000 }));
    var timer = Stopwatch.StartNew();

    var errors = validator.Validate(schema.RootElement, input.RootElement);

    timer.Stop();
    Assert.Contains(errors, error => error.Message == "schema validation timed out");
    Assert.True(timer.Elapsed < TimeSpan.FromSeconds(4));
  }

  [Fact]
  public void LargeEnumAndRequiredArraysWithinSchemaByteLimitRemainValid()
  {
    var required = Enumerable.Range(0, 1000).Select(index => $"p{index}").Append("code").ToArray();
    var properties = required.ToDictionary<string, string, object>(name => name, name =>
      name == "code" ? new { type = "integer", @enum = Enumerable.Range(0, 6000).ToArray() } : new { type = "string" });
    var schema = JsonSerializer.SerializeToElement(new
    {
      type = "object",
      required,
      properties,
      additionalProperties = false
    });
    var json = schema.GetRawText();
    Assert.True(Encoding.UTF8.GetByteCount(json) < new RegistrationLimitsOptions().MaxSchemaBytes);
    var validInstance = required.ToDictionary<string, string, object>(name => name, name => name == "code" ? 5999 : "ok");
    using var instance = JsonDocument.Parse(JsonSerializer.Serialize(validInstance));
    var validator = new JsonSchemaInputValidator();

    Assert.Empty(validator.Validate(schema, instance.RootElement));
  }

  private static HubMessageThrottle CreateHubThrottle(TestTimeProvider time, int maxPerSecond, int burst) =>
    new(Options.Create(new SecurityOptions { Hub = new SecurityOptions.HubThrottleOptions { MaxMessagesPerSecond = maxPerSecond, Burst = burst } }), time);

  private static IValidator<CapabilitySubmission> CreateCapabilityValidator() =>
    new CapabilitySubmissionValidator(Options.Create(new RegistrationLimitsOptions()), new JsonSchemaMetaValidator());

  private static CapabilitySubmission Capability(JsonElement schema) =>
    new("echo", "Echo", schema.Clone(), JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());

}
