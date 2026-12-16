using AgentLogbook.Api.Site;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace AgentLogbook.OpenApi;

internal static class ApiDocument
{
	public const string Name = "agent-logbook";
	public const string Version = "0.0.0";
}

/// <summary>Sets the title of the document.</summary>
internal sealed class ApiDocumentTransformer : IOpenApiDocumentTransformer
{
	public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken cancellationToken)
	{
		document.Info = new OpenApiInfo { Title = "Agent Logbook API", Version = ApiDocument.Version };
		return Task.CompletedTask;
	}
}

/// <summary>
/// Adds what ASP.NET Core cannot read from the site routes. Those routes read their query string and write their bodies themselves,
/// so the <see cref="SiteOperation"/> metadata of each route states the query parameters and the other bodies of HTTP 200.
/// </summary>
internal sealed class SiteOperationTransformer : IOpenApiOperationTransformer
{
	private static readonly SiteQueryParameter[] CommonQuery =
	[
		new("project", false, "The project identity of the request."),
		new("tenant", false, "The tenant of the login. Another tenant is answered as unavailable or unsupported."),
	];

	public async Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
	{
		var site = context.Description.ActionDescriptor.EndpointMetadata.OfType<SiteOperation>().SingleOrDefault();
		if (site is null)
		{
			return;
		}

		operation.Summary = site.Summary;
		operation.Tags = null;
		var pathParameters = operation.Parameters?.Where(parameter => parameter.In == ParameterLocation.Path).ToList() ?? [];
		operation.Parameters = pathParameters;
		var queryParameters = site.IncludeCommonQuery
			? CommonQuery.Where(common => site.Query.All(own => own.Name != common.Name)).Concat(site.Query)
			: site.Query;
		foreach (var parameter in queryParameters)
		{
			operation.Parameters.Add(new OpenApiParameter
			{
				Name = parameter.Name,
				In = ParameterLocation.Query,
				Required = parameter.Required,
				Description = parameter.Description,
				Schema = new OpenApiSchema { Type = JsonSchemaType.String },
			});
		}

		if (site.Alternatives.Count > 0)
		{
			var content = operation.Responses!["200"].Content![site.ContentType];
			var schemas = new List<IOpenApiSchema> { content.Schema! };
			foreach (var alternative in site.Alternatives)
			{
				schemas.Add(await context.GetOrCreateSchemaAsync(alternative, null, cancellationToken));
			}

			content.Schema = new OpenApiSchema { OneOf = schemas };
		}
	}
}
