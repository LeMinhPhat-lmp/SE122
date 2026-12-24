using System.Text;
using Application.DTOs.Agent.Requests;
using Application.Interfaces.Validation;
using Application.Options;
using FluentValidation;
using Microsoft.Extensions.Options;
using Application.Validation;

namespace Application.Validators;

public sealed class CapabilitySubmissionValidator : AbstractValidator<CapabilitySubmission>
{
  private const string NamePattern = @"^[A-Za-z][A-Za-z0-9_.-]{0,99}\z";

  public CapabilitySubmissionValidator(
    IOptions<RegistrationLimitsOptions> limitsOptions,
    ISchemaMetaValidator schemaValidator)
  {
    var maxSchemaBytes = limitsOptions.Value.MaxSchemaBytes;

    RuleFor(entity => entity.Name)
      .Cascade(CascadeMode.Stop)
      .NotEmpty().WithMessage("'name' must not be empty.")
      .Matches(NamePattern).WithMessage("'name' must match ^[A-Za-z][A-Za-z0-9_.-]{0,99}$.");

    RuleFor(entity => entity.InputSchema)
      .Cascade(CascadeMode.Stop)
      .Must(schema => Encoding.UTF8.GetByteCount(schema.GetRawText()) <= maxSchemaBytes)
        .WithMessage($"'inputSchema' must be at most {maxSchemaBytes} bytes.")
      .Custom((schema, context) =>
      {
        var safetyErrors = JsonSchemaSafetyInspector.InspectSchema(schema);
        foreach (var error in safetyErrors)
          context.AddFailure(context.PropertyPath + error.Path, error.Message);
        if (safetyErrors.Count == 0 && !schemaValidator.IsValidDraft202012Schema(schema))
          context.AddFailure(context.PropertyPath, "'inputSchema' is not a valid JSON Schema Draft 2020-12 document.");
      });

    RuleFor(entity => entity.OutputSchema)
      .Cascade(CascadeMode.Stop)
      .Must(schema => Encoding.UTF8.GetByteCount(schema.GetRawText()) <= maxSchemaBytes)
        .WithMessage($"'outputSchema' must be at most {maxSchemaBytes} bytes.")
      .Custom((schema, context) =>
      {
        var safetyErrors = JsonSchemaSafetyInspector.InspectSchema(schema);
        foreach (var error in safetyErrors)
          context.AddFailure(context.PropertyPath + error.Path, error.Message);
        if (safetyErrors.Count == 0 && !schemaValidator.IsValidDraft202012Schema(schema))
          context.AddFailure(context.PropertyPath, "'outputSchema' is not a valid JSON Schema Draft 2020-12 document.");
      });
  }
}
