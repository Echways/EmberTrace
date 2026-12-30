using EmberTrace.Extensions.Hosting.Configuration;
using EmberTrace.Extensions.Hosting.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Microsoft.AspNetCore.Builder;

public static class EmberTraceEndpointRouteBuilderExtensions
{
    public static IEndpointConventionBuilder MapEmberTraceDump(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var options = endpoints.ServiceProvider
            .GetRequiredService<IOptions<EmberTraceOptions>>()
            .Value
            .Dump;

        var path = options.Path;
        var policy = options.AuthorizationPolicy;
        RequestDelegate handler = context => EmberTraceDumpEndpoint.HandleAsync(context, path, policy);
        var builder = endpoints.MapGet(path, handler).WithDisplayName("EmberTrace dump");

        if (!string.IsNullOrWhiteSpace(policy))
            builder.RequireAuthorization(policy);

        return builder;
    }
}