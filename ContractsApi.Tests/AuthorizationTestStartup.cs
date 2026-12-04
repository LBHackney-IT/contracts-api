using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ContractsApi.Tests
{
    internal static class AuthorizationTestStartup
    {
        // WHY: Startup calls AddHackneyAuthorization, which registers a hosted service that reads
        // the group document from SSM Parameter Store while the host is starting. The test host
        // has no AWS Parameter Store, so that read would throw GroupDocumentLoadException and the
        // whole fixture would fail to start.
        //
        // WHAT: removes that hosted service (and only that one) from the service collection.
        // Everything else the package registered stays, including the empty group map, so the
        // app still starts. With an empty map every user-group check is denied.
        //
        // WHEN: call this from the test host's ConfigureServices. That callback runs after
        // Startup.ConfigureServices, so the loader is already registered and can be found.
        // Calling it earlier would find nothing to remove.
        //
        // LIMIT: only suitable for tests that never send a bearer token to a protected endpoint
        // (the gateway tests). A test that needs a user token to pass must supply a group
        // document instead of skipping the load.
        public static void SkipGroupDocumentLoad(IServiceCollection services)
        {
            var loaders = services
                .Where(descriptor => descriptor.ServiceType == typeof(IHostedService))
                .Where(descriptor =>
                {
                    var type = descriptor.ImplementationType
                        ?? descriptor.ImplementationFactory?.Method.DeclaringType;
                    return type?.Assembly.GetName().Name == "Hackney.Core.Authorization";
                })
                .ToList();

            foreach (var descriptor in loaders)
                services.Remove(descriptor);
        }
    }
}
