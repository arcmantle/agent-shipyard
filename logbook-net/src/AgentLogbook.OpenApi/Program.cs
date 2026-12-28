using System.Net;
using System.Text.Json.Serialization;
using AgentLogbook.Api.Site;
using AgentLogbook.Api;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Tenants;
using AgentLogbook.OpenApi;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Microsoft.OpenApi;
using Npgsql;

// Writes the OpenAPI document of the API to the file named by the first argument. The tool maps the routes of the
// API host on a host that never starts, so it needs no running server and no database: the data source below
// never opens a connection.
if (args.Length != 1)
{
	await Console.Error.WriteLineAsync("Usage: AgentLogbook.OpenApi <output file>");
	return 2;
}

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
builder.Services.AddOpenApi(ApiDocument.Name, options =>
{
	options.AddDocumentTransformer<ApiDocumentTransformer>();
	options.AddOperationTransformer<SiteOperationTransformer>();
	// A property that is left out when null is not required on the wire.
	options.AddSchemaTransformer((schema, context, _) =>
	{
		if (schema.Required is { Count: > 0 } required && context.JsonTypeInfo.Kind == System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object)
		{
			foreach (var property in context.JsonTypeInfo.Properties.Where(property => property.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), true).Cast<JsonIgnoreAttribute>().Any(attribute => attribute.Condition == JsonIgnoreCondition.WhenWritingNull) == true))
			{
				required.Remove(property.Name);
			}
		}

		return Task.CompletedTask;
	});
	options.ShouldInclude = description => description.ActionDescriptor.EndpointMetadata.OfType<SiteOperation>().Any();
});
builder.Services.ConfigureHttpJsonOptions(options =>
{
	// The wire has plain numbers: the schema must not allow a number written as a string.
	options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
	options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
});
var routes = new MappedRoutes();
builder.Services.AddSingleton<EndpointDataSource>(routes);
await using var dataSource = NpgsqlDataSource.Create("Host=openapi.invalid;Database=openapi");
await using var app = builder.Build();
ApiHost.MapEndpoints(app, new ApiHostOptions
{
	AuthProvider = new NeverCalledAuthProvider(),
	DataSource = dataSource,
	// The hosted routes are part of the document. They are never called either.
	TenantAdministration = new HostedTenantAdministration(
		new PostgresControlStore(dataSource),
		(_, _, _) => throw new NotSupportedException("The document tool serves no request.")),
	ToolVersion = ApiDocument.Version,
	ListenAddress = IPAddress.Loopback,
});

routes.Sources = ((IEndpointRouteBuilder)app).DataSources;

var provider = app.Services.GetRequiredKeyedService<IOpenApiDocumentProvider>(ApiDocument.Name);
var document = await provider.GetOpenApiDocumentAsync();
await using (var stream = File.Create(args[0]))
{
	await document.SerializeAsJsonAsync(stream, OpenApiSpecVersion.OpenApi3_1);
	stream.WriteByte((byte)'\n');
}

return 0;

/// <summary>The routes are never called, so the provider needs no behavior.</summary>
internal sealed class NeverCalledAuthProvider : IAuthProvider
{
	public object Metadata => new { provider = "openapi" };

	public bool RequiresLoopback => false;

	public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context) => throw new InvalidOperationException("The OpenAPI tool never handles a request.");
}

/// <summary>
/// The endpoints of the host. A host adds its route data sources to the routing only when it starts, and this host never starts,
/// so the API description reads them through this source.
/// </summary>
internal sealed class MappedRoutes : EndpointDataSource
{
	public ICollection<EndpointDataSource> Sources { get; set; } = [];

	public override IReadOnlyList<Endpoint> Endpoints => [.. Sources.SelectMany(source => source.Endpoints)];

	public override IChangeToken GetChangeToken() => Microsoft.Extensions.FileProviders.NullChangeToken.Singleton;
}
