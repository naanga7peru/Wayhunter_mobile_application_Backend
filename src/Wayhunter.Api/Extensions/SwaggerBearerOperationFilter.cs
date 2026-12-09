using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using Wayhunter.Api.Controllers.Mobile.Games;

namespace Wayhunter.Api.Extensions;

public sealed class SwaggerBearerOperationFilter : IOperationFilter
{
    public const string Scheme = "Bearer";

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var action = context.ApiDescription.ActionDescriptor;
        if (action is Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor controller &&
    controller.ControllerTypeInfo.AsType() == typeof(GameDraftsController))
        {
            operation.Parameters ??= [];

            if (controller.ActionName == nameof(GameDraftsController.Create))
            {
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = "Idempotency-Key",
                    In = ParameterLocation.Header,
                    Required = true,
                    Description = "Unique key for game draft creation.",
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String
                    }
                });
            }

            if (controller.ActionName is nameof(GameDraftsController.Update) or nameof(GameDraftsController.Submit))
            {
                operation.Parameters.Add(new OpenApiParameter
                {
                    Name = "If-Match",
                    In = ParameterLocation.Header,
                    Required = false,
                    Description = controller.ActionName == nameof(GameDraftsController.Update)
                        ? "Current draft revision. Required for SQL-backed drafts."
                        : "Current draft revision. When provided, the submitted draft must match this revision.",
                    Schema = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String
                    }
                });
            }
        }
        var usesGameDraftFilter = action.FilterDescriptors.Any(descriptor =>
            descriptor.Filter is ServiceFilterAttribute filter &&
            filter.ServiceType == typeof(GameDraftAuthenticationFilter));
        var requiresAuthorization =
            action.EndpointMetadata.OfType<IAuthorizeData>().Any() &&
            !action.EndpointMetadata.OfType<IAllowAnonymous>().Any();

        if (!requiresAuthorization && !usesGameDraftFilter)
            return;

        operation.Security ??= [];
        operation.Security.Add(new OpenApiSecurityRequirement
        {
            [new OpenApiSecuritySchemeReference(Scheme, context.Document)] = []
        });

        operation.Responses ??= new OpenApiResponses();
        operation.Responses.TryAdd("401", new OpenApiResponse { Description = "Unauthorized" });
        if (action.EndpointMetadata.OfType<IAuthorizeData>().Any(data =>
                !string.IsNullOrEmpty(data.Policy) || !string.IsNullOrEmpty(data.Roles)))
        {
            operation.Responses.TryAdd("403", new OpenApiResponse { Description = "Forbidden" });
        }
    }
}
