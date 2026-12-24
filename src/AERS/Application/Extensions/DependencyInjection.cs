using System.Reflection;
using Application.Exceptions;
using Application.Interfaces.Errors;
using Application.Interfaces.Features;
using Application.Interfaces.Observability;
using Application.Interfaces.Policies;
using Application.Interfaces.Realtime;
using Application.Logging;
using Application.Policies;
using Application.Options;
using Application.Services;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Application.Extensions;

public static class DependencyInjection
{
  public static IServiceCollection AddApplicationServices(this IServiceCollection services)
  {
    services.TryAddSingleton(TimeProvider.System);
    services.TryAddSingleton<DependencyLogLimiter>();
    services.TryAddSingleton<IAersMetrics, NullAersMetrics>();
    services.TryAddSingleton<ITaskTracer, NullTaskTracer>();
    services.AddScoped<IAgentRegistryService, AgentRegistryService>();
    services.AddScoped<ITaskService, TaskService>();
    services.AddScoped<ITaskMessageService, TaskMessageService>();
    services.AddScoped<ITaskNotifier, TaskNotifier>();
    services.AddScoped<ITaskRecoveryService, TaskRecoveryService>();

    services.AddSingleton<IDomainAccessPolicy, DomainAccessPolicy>();
    services.AddSingleton<ITaskPolicyEvaluator, TaskPolicyEvaluator>();

    // Each layer registers its own IExceptionClassifier; ErrorClassifier runs them all.
    services.AddSingleton<IExceptionClassifier, ApplicationExceptionClassifier>();
    services.AddSingleton<IErrorClassifier, ErrorClassifier>();

    return services;
  }

  public static IServiceCollection AddApplicationValidators(this IServiceCollection services)
  {
    services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());

    return services;
  }

  public static IServiceCollection AddApplicationOptions(this IServiceCollection services, IConfiguration configuration)
  {
    services.AddOptions<AuthOptions>().Bind(configuration.GetSection(AuthOptions.SectionName));
    services.AddSingleton<IValidateOptions<SecurityOptions>, SecurityOptionsValidator>();
    services
      .AddOptions<SecurityOptions>()
      .Bind(configuration.GetSection(SecurityOptions.SectionName))
      .ValidateOnStart();
    services.AddOptions<RegistrationLimitsOptions>().Bind(configuration.GetSection(RegistrationLimitsOptions.SectionName));
    services
      .AddOptions<AersPolicyOptions>()
      .Bind(configuration.GetSection(AersPolicyOptions.SectionName))
      .Validate(AersPolicyOptionsValidator.IsValid, "Aers:Policy contains an invalid domain access policy.")
      .ValidateOnStart();
    services
      .AddOptions<RelayOptions>()
      .Bind(configuration.GetSection(RelayOptions.SectionName))
      .Validate(options => options.MaxMessageBytes >= 1, "Aers:Relay:MaxMessageBytes must be at least 1.")
      .ValidateOnStart();
    services.AddSingleton<IValidateOptions<TaskOptions>, TaskOptionsValidator>();
    services
      .AddOptions<TaskOptions>()
      .Bind(configuration.GetSection(TaskOptions.SectionName))
      .ValidateOnStart();
    services.AddSingleton<IValidateOptions<InstanceOptions>, InstanceOptionsValidator>();
    services
      .AddOptions<InstanceOptions>()
      .Bind(configuration.GetSection(InstanceOptions.SectionName))
      .PostConfigure(options =>
      {
        // An empty instance id falls back to the machine name (decision A31).
        if (string.IsNullOrWhiteSpace(options.Id))
          options.Id = Environment.MachineName;
      })
      .ValidateOnStart();
    services
      .AddOptions<DiscoveryOptions>()
      .Bind(configuration.GetSection(DiscoveryOptions.SectionName))
      .Validate(options => options.MaxPageSize >= 1, "Aers:Discovery:MaxPageSize must be at least 1.")
      .Validate(options => options.DefaultPageSize >= 1 && options.DefaultPageSize <= options.MaxPageSize,
        "Aers:Discovery:DefaultPageSize must be between 1 and MaxPageSize.")
      .ValidateOnStart();

    return services;
  }
}
